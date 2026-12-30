/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Reflection;
using System.Text;
using System.Text.Json;

namespace BCU_agent;

public sealed class CliFrontend
{
    public async Task<int> RunAsync(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (SystemException) { }

        if (args.Length == 0)
        {
            WriteResult(HelpResult());
            return ExitCodes.Success;
        }
        var command = args[0].ToLowerInvariant();
        if (command is "help" or "--help" or "-h" or "/?")
        {
            WriteResult(HelpResult());
            return ExitCodes.Success;
        }
        if (command == "mcp")
        {
            var parsedMcp = ParsedArguments.Parse(args.Skip(1));
            parsedMcp.EnsureOnly();
            var runtime = AgentRuntime.Create(parsedMcp.GetOptional("dataDir"));
            return await McpServer.RunAsync(runtime).ConfigureAwait(false);
        }

        try
        {
            var result = await DispatchAsync(args).ConfigureAwait(false);
            WriteResult(result);
            return result.ExitCode;
        }
        catch (AgentException ex)
        {
            WriteResult(new CliResult
            {
                ExitCode = ex.ExitCode,
                Envelope = new AgentEnvelope { Ok = false, Command = command, Error = AgentError.From(ex) }
            });
            return ex.ExitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            WriteResult(new CliResult
            {
                ExitCode = ExitCodes.Internal,
                Envelope = new AgentEnvelope
                {
                    Ok = false, Command = command,
                    Error = new AgentError { Code = "INTERNAL_ERROR", Message = ex.Message }
                }
            });
            return ExitCodes.Internal;
        }
    }

    private static async Task<CliResult> DispatchAsync(string[] args)
    {
        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        if (command == "plan")
        {
            if (rest.Length == 0 || rest[0].StartsWith("--", StringComparison.Ordinal))
                throw new AgentException("INVALID_ARGUMENT", "Usage: bcu-agent plan <winget|file|uninstall|get> [options]", ExitCodes.Usage);
            var subcommand = rest[0].ToLowerInvariant();
            var options = ParsedArguments.Parse(rest.Skip(1));
            var runtime = AgentRuntime.Create(options.GetOptional("dataDir"));
            return subcommand switch
            {
                "winget" => await PlanWingetAsync(runtime, options).ConfigureAwait(false),
                "file" => await PlanFileAsync(runtime, options).ConfigureAwait(false),
                "uninstall" => await PlanUninstallAsync(runtime, options).ConfigureAwait(false),
                "get" => PlanGet(runtime, options),
                _ => throw new AgentException("INVALID_ARGUMENT", $"Unknown plan subcommand '{subcommand}'.", ExitCodes.Usage)
            };
        }

        var parsed = ParsedArguments.Parse(rest);
        var rt = AgentRuntime.Create(parsed.GetOptional("dataDir"));
        switch (command)
        {
            case "inventory":
            {
                parsed.EnsureOnly("refresh", "query", "limit", "offset");
                if (parsed.Has("help"))
                    return HelpResult();
                var limit = parsed.GetInt("limit", 50);
                var offset = parsed.GetInt("offset", 0);
                var (_, list) = await rt.Inventory.ListAsync(parsed.Has("refresh"), parsed.GetOptional("query"), offset, limit).ConfigureAwait(false);
                return Ok("inventory", list);
            }
            case "app":
            {
                parsed.EnsureOnly("id");
                var id = parsed.Get("id");
                var snapshot = await rt.Inventory.GetAsync(false).ConfigureAwait(false);
                return Ok("app", InventoryService.RequireApp(snapshot, id));
            }
            case "winget-search":
            {
                parsed.EnsureOnly("query");
                var output = await rt.Winget.SearchAsync(parsed.Get("query")).ConfigureAwait(false);
                if (output.ExitCode != 0)
                    throw new AgentException("WINGET_SEARCH_FAILED", $"winget search exited with code {output.ExitCode}.", ExitCodes.NotFoundOrAmbiguous, new { exitCode = output.ExitCode, output = output.Combined });
                return Ok("winget-search", new { exitCode = output.ExitCode, output = output.Combined });
            }
            case "inspect-installer":
            {
                parsed.EnsureOnly("url", "file", "sourceKind", "expectedSha256");
                var artifact = await rt.Installers.InspectAsync(
                    parsed.GetOptional("url"),
                    parsed.GetOptional("file"),
                    parsed.GetOptional("sourceKind"),
                    parsed.GetOptional("expectedSha256")).ConfigureAwait(false);
                return Ok("inspect-installer", new
                {
                    artifact,
                    needsExplicitApproval = artifact.TrustDecision == "needs-explicit-approval",
                    canPreviewPlan = artifact.TrustDecision is "accepted-valid-signature" or "accepted-integrity-pin" or "needs-explicit-approval",
                    guidance = artifact.TrustDecision == "needs-explicit-approval"
                        ? "Preview-only build. Inspect never accepts unsigned-installer risk. If the user explicitly accepts it for a preview plan, pass allowUnsigned=true to plan file; nothing will execute."
                        : "The artifact may be included in a preview-only install plan."
                });
            }
            case "plan":
                break;
            case "get-plan":
            {
                parsed.EnsureOnly("id");
                var plan = rt.Store.Load(parsed.Get("id"));
                return Ok("get-plan", new { plan });
            }
            case "audit":
            {
                parsed.EnsureOnly("limit");
                var limit = parsed.GetInt("limit", 50);
                if (limit is < 1 or > 500)
                    throw new AgentException("INVALID_ARGUMENT", "limit must be between 1 and 500.", ExitCodes.Usage);
                return Ok("audit", new { events = rt.Audit.Tail(limit) });
            }
            case "version":
            {
                parsed.EnsureOnly();
                var assembly = Assembly.GetExecutingAssembly();
                return Ok("version", new { name = "bcu-agent", version = assembly.GetName().Version?.ToString() ?? "unknown", framework = Environment.Version.ToString() });
            }
            default:
                throw new AgentException("INVALID_ARGUMENT", $"Unknown command '{command}'. Run 'bcu-agent help' for usage.", ExitCodes.Usage);
        }
        throw new AgentException("INVALID_ARGUMENT", $"Unknown command '{command}'.", ExitCodes.Usage);
    }

    private static async Task<CliResult> PlanWingetAsync(AgentRuntime runtime, ParsedArguments options)
    {
        options.EnsureOnly("id", "source", "version", "scope", "quiet");
        var plan = await runtime.Plans.CreateWingetInstallPlanAsync(
            options.Get("id"), options.GetOptional("source"), options.GetOptional("version"),
            options.GetOptional("scope"), options.Has("quiet")).ConfigureAwait(false);
        return Ok("plan winget", plan);
    }

    private static async Task<CliResult> PlanFileAsync(AgentRuntime runtime, ParsedArguments options)
    {
        options.EnsureOnly("artifact", "args", "allowUnsigned");
        var plan = await runtime.Plans.CreateFileInstallPlanAsync(
            options.Get("artifact"), options.GetOptional("args", string.Empty) ?? string.Empty, options.Has("allowUnsigned")).ConfigureAwait(false);
        return Ok("plan file", plan);
    }

    private static async Task<CliResult> PlanUninstallAsync(AgentRuntime runtime, ParsedArguments options)
    {
        options.EnsureOnly("app", "quiet");
        var plan = await runtime.Plans.CreateUninstallPlanAsync(options.GetMany("app"), options.Has("quiet")).ConfigureAwait(false);
        return Ok("plan uninstall", plan);
    }

    private static CliResult PlanGet(AgentRuntime runtime, ParsedArguments options)
    {
        options.EnsureOnly("id");
        var plan = runtime.Store.Load(options.Get("id"));
        return Ok("plan get", new { plan });
    }

    private static CliResult Ok(string command, object data)
    {
        return new CliResult { ExitCode = ExitCodes.Success, Envelope = new AgentEnvelope { Ok = true, Command = command, Data = data } };
    }

    private static CliResult HelpResult()
    {
        var help = new
        {
            name = "bcu-agent",
            summary = "Machine-readable read-only planning interface over BCU UninstallTools and winget. This build has no executor and never changes installed software.",
            workflow = new[]
            {
                "Read-only: inventory / app / winget-search / inspect-installer",
                "Create a preview plan and show its id and preview to the user: plan winget|file|uninstall",
                "There is no apply, UAC worker, installer/uninstaller execution, or leftover deletion in this build.",
                "Use get-plan and audit to review local evidence. Real system changes remain manual until a separately approved hardened executor exists."
            },
            commands = new Dictionary<string, string>
            {
                ["inventory"] = "[--refresh] [--query text] [--limit 1..500] [--offset n]",
                ["app"] = "--id APP_ID",
                ["winget-search"] = "--query text  (raw Winget evidence; not yet structured package records)",
                ["inspect-installer"] = "[--url HTTPS_URL --source-kind github|vendor | --file LOCAL_PATH] [--expected-sha256 hex64]",
                ["plan winget"] = "--id PACKAGE_ID [--source winget] [--version V] [--scope user|machine] [--quiet]",
                ["plan file"] = "--artifact inst-xxxxxxxxxxxxxxxx [--args \"...\"] [--allow-unsigned]",
                ["plan uninstall"] = "--app APP_ID [--app APP_ID ...] [--quiet]",
                ["get-plan"] = "--id PLAN_ID",
                ["audit"] = "[--limit 1..500]",
                ["mcp"] = "Start a stdio MCP server exposing the same operations as tools.",
                ["version"] = "Show interface version."
            },
            global = new { dataDir = "--data-dir DIR or BCU_AGENT_DATA_DIR; default %LOCALAPPDATA%\\BCU-Agent" },
            exitCodes = new Dictionary<int, string>
            {
                [0] = "success",
                [2] = "invalid usage",
                [3] = "not found / ambiguous",
                [5] = "preview plan rejected",
                [6] = "read-only operation failed (e.g. download)",
                [7] = "verification failed or installer source rejected",
                [13] = "unexpected internal error"
            }
        };
        return Ok("help", help);
    }

    private static void WriteResult(CliResult result)
    {
        Console.WriteLine(JsonSerializer.Serialize(result.Envelope, JsonDefaults.Options));
    }
}
