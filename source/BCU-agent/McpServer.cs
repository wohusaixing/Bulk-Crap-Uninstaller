/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Reflection;
using System.Text;
using System.Text.Json;

namespace BCU_agent;

/// <summary>
/// Dependency-free MCP stdio server. It exposes the same operations as the CLI; it never listens
/// on a network socket and never writes non-protocol text to stdout.
/// </summary>
public static class McpServer
{
    private static readonly string[] SupportedProtocolVersions = { "2024-11-05", "2025-03-26", "2025-06-18" };
    private static readonly string LatestProtocolVersion = SupportedProtocolVersions[^1];

    public static async Task<int> RunAsync(AgentRuntime runtime)
    {
        try
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (SystemException) { }

        string? line;
        while ((line = await Console.In.ReadLineAsync().ConfigureAwait(false)) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                await WriteErrorAsync(null, -32700, "Parse error").ConfigureAwait(false);
                continue;
            }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("method", out var methodElement) || methodElement.ValueKind != JsonValueKind.String)
                {
                    await WriteErrorAsync(null, -32600, "Invalid Request").ConfigureAwait(false);
                    continue;
                }
                var hasId = root.TryGetProperty("id", out var id);
                if (!hasId)
                    continue; // JSON-RPC notification; no response is allowed.
                var method = methodElement.GetString()!;
                try
                {
                    if (root.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                        throw new JsonRpcException(-32602, "params must be an object or null");
                    object result = method switch
                    {
                        "initialize" => Initialize(root),
                        "ping" => new { },
                        "tools/list" => new { tools = BuildTools() },
                        "tools/call" => await CallToolAsync(runtime, root).ConfigureAwait(false),
                        _ => throw new JsonRpcException(-32601, $"Method not found: {method}")
                    };
                    await WriteResultAsync(id, result).ConfigureAwait(false);
                }
                catch (JsonRpcException ex)
                {
                    await WriteErrorAsync(id, ex.Code, ex.Message).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await WriteErrorAsync(id, -32603, "Internal error").ConfigureAwait(false);
                }
            }
        }
        return 0;
    }

    private static object Initialize(JsonElement root)
    {
        var requested = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("protocolVersion", out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
        var selected = requested != null && SupportedProtocolVersions.Contains(requested) ? requested : LatestProtocolVersion;
        var assembly = Assembly.GetExecutingAssembly();
        return new
        {
            protocolVersion = selected,
            capabilities = new { tools = new { listChanged = false } },
            serverInfo = new { name = "bcu-agent", version = assembly.GetName().Version?.ToString() ?? "0.1.0" },
            instructions = "Read-only Windows software inventory and preview planning for AI agents. This build has NO executor: it cannot install, uninstall, delete leftovers, or request UAC. Inventory/inspect/plan operations never modify installed software. Use the plans only for discussion; actual changes must be made manually or by a future separately approved hardened executor."
        };
    }

    private static async Task<object> CallToolAsync(AgentRuntime runtime, JsonElement root)
    {
        if (!root.TryGetProperty("params", out var p) || p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
            throw new JsonRpcException(-32602, "tools/call requires params.name");
        var name = nameEl.GetString()!;
        var args = default(JsonElement);
        if (p.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind != JsonValueKind.Null)
        {
            if (argsEl.ValueKind != JsonValueKind.Object)
                throw new JsonRpcException(-32602, "tools/call params.arguments must be an object or null");
            args = argsEl;
        }
        try
        {
            (object data, int exitCode) = await DispatchToolAsync(runtime, name, args).ConfigureAwait(false);
            var isError = exitCode != 0;
            var text = JsonSerializer.Serialize(data, JsonDefaults.CompactOptions);
            object structured = data is JsonElement element && element.ValueKind == JsonValueKind.Object
                ? element
                : JsonSerializer.SerializeToElement(data, JsonDefaults.CompactOptions);
            return new
            {
                content = new[] { new { type = "text", text } },
                structuredContent = structured,
                isError
            };
        }
        catch (AgentException ex)
        {
            var payload = new { error = AgentError.From(ex) };
            return new
            {
                content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload, JsonDefaults.CompactOptions) } },
                structuredContent = JsonSerializer.SerializeToElement(payload, JsonDefaults.CompactOptions),
                isError = true
            };
        }
        catch (Exception)
        {
            var payload = new { error = new { code = "TOOL_ERROR", message = "The tool failed unexpectedly." } };
            return new
            {
                content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload, JsonDefaults.CompactOptions) } },
                structuredContent = JsonSerializer.SerializeToElement(payload, JsonDefaults.CompactOptions),
                isError = true
            };
        }
    }

    private static async Task<(object Data, int ExitCode)> DispatchToolAsync(AgentRuntime runtime, string name, JsonElement args)
    {
        switch (name)
        {
            case "software_inventory":
            {
                var limit = OptionalInt(args, "limit", 50);
                var (_, list) = await runtime.Inventory.ListAsync(OptionalBool(args, "refresh", false), OptionalString(args, "query"), OptionalInt(args, "offset", 0), limit).ConfigureAwait(false);
                return (list, 0);
            }
            case "software_details":
            {
                var appId = RequiredString(args, "app_id");
                var snapshot = await runtime.Inventory.GetAsync(false).ConfigureAwait(false);
                return (InventoryService.RequireApp(snapshot, appId), 0);
            }
            case "search_winget":
            {
                var output = await runtime.Winget.SearchAsync(RequiredString(args, "query")).ConfigureAwait(false);
                if (output.ExitCode != 0)
                    throw new AgentException("WINGET_SEARCH_FAILED", $"winget search exited with code {output.ExitCode}.", ExitCodes.NotFoundOrAmbiguous, new { exitCode = output.ExitCode, output = output.Combined });
                return (new { exitCode = output.ExitCode, output = output.Combined }, 0);
            }
            case "inspect_installer":
            {
                var artifact = await runtime.Installers.InspectAsync(
                    OptionalString(args, "url"), OptionalString(args, "path"), OptionalString(args, "source_kind"),
                    OptionalString(args, "expected_sha256")).ConfigureAwait(false);
                return (new
                {
                    artifact,
                    needsExplicitApproval = artifact.TrustDecision == "needs-explicit-approval",
                    canPreviewPlan = artifact.TrustDecision is "accepted-valid-signature" or "accepted-integrity-pin" or "needs-explicit-approval",
                    guidance = artifact.TrustDecision == "needs-explicit-approval"
                        ? "Preview-only build. Inspect never accepts unsigned risk. If the user explicitly accepts it for a preview plan, call plan_file_install with allow_unsigned=true; nothing will execute."
                        : "The artifact may be included in a preview-only install plan."
                }, 0);
            }
            case "plan_winget_install":
            {
                var plan = await runtime.Plans.CreateWingetInstallPlanAsync(
                    RequiredString(args, "package_id"), OptionalString(args, "source"), OptionalString(args, "version"),
                    OptionalString(args, "scope"), OptionalBool(args, "quiet", false)).ConfigureAwait(false);
                return (plan, 0);
            }
            case "plan_file_install":
            {
                var plan = await runtime.Plans.CreateFileInstallPlanAsync(
                    RequiredString(args, "artifact_id"), OptionalString(args, "arguments", string.Empty) ?? string.Empty,
                    OptionalBool(args, "allow_unsigned", false)).ConfigureAwait(false);
                return (plan, 0);
            }
            case "plan_uninstall":
            {
                var plan = await runtime.Plans.CreateUninstallPlanAsync(RequiredStringArray(args, "app_ids"), OptionalBool(args, "quiet", false)).ConfigureAwait(false);
                return (plan, 0);
            }
            case "get_plan":
            {
                var plan = runtime.Store.Load(RequiredString(args, "plan_id"));
                return (new { plan }, 0);
            }
            case "audit_tail":
            {
                var limit = OptionalInt(args, "limit", 50);
                if (limit is < 1 or > 500)
                    throw new AgentException("INVALID_ARGUMENT", "limit must be between 1 and 500.", ExitCodes.Usage);
                return (new { events = runtime.Audit.Tail(limit) }, 0);
            }
            default:
                throw new AgentException("UNKNOWN_TOOL", $"Unknown tool '{name}'.", ExitCodes.Usage);
        }
    }

    private static List<object> BuildTools()
    {
        return new List<object>
        {
            Tool("software_inventory", "List installed applications from the local BCU inventory snapshot. Use refresh=true to rescan (may take tens of seconds). Read-only.", Schema(("query", "string"), ("refresh", "boolean"), ("limit", "integer"), ("offset", "integer")), readOnly: true),
            Tool("software_details", "Show all recorded metadata for one application id from the current inventory.", Schema(("app_id", "string")), required: new[] { "app_id" }, readOnly: true),
            Tool("search_winget", "Search Winget and return its read-only textual evidence. Use an exact package id for planning, not a fuzzy display name.", Schema(("query", "string")), required: new[] { "query" }, readOnly: true),
            Tool("inspect_installer", "Download or inspect a local .exe/.msi installer into quarantine, compute SHA256, inspect Authenticode and publisher metadata. Read-only: never executes or accepts risk. Use source_kind github for GitHub release assets, vendor for the official vendor site, or local for a local path. Returns a preview-only artifact whose unsigned risk can only be acknowledged when creating a preview plan.", Schema(("url", "string"), ("path", "string"), ("source_kind", "string"), ("expected_sha256", "string")), readOnly: true),
            Tool("plan_winget_install", "Create a PREVIEW-ONLY plan for an absent Winget package. Rejects already-installed packages; upgrades are out of scope. None of the plan_* tools can execute anything. scope may be user, machine, or omitted.", Schema(("package_id", "string"), ("source", "string"), ("version", "string"), ("scope", "string"), ("quiet", "boolean")), required: new[] { "package_id" }, idempotent: false),
            Tool("plan_file_install", "Create a PREVIEW-ONLY plan for an inspected installer artifact. Nothing is executed. allow_unsigned=true acknowledges unsigned risk for this plan preview only; it does not grant execution capability.", Schema(("artifact_id", "string"), ("arguments", "string"), ("allow_unsigned", "boolean")), required: new[] { "artifact_id" }, idempotent: false),
            Tool("plan_uninstall", "Create a PREVIEW-ONLY uninstall plan for specific application ids from the current inventory. Protected/system components and entries without an uninstaller are rejected. Nothing is uninstalled and there is no cleanup operation in this build.", Schema(("app_ids", "array"), ("quiet", "boolean")), required: new[] { "app_ids" }, idempotent: false),
            Tool("get_plan", "Read a preview plan. Does not execute anything.", Schema(("plan_id", "string")), required: new[] { "plan_id" }, readOnly: true),
            Tool("audit_tail", "Return recent local audit events. Read-only.", Schema(("limit", "integer")), readOnly: true)
        };
    }

    private static object Tool(string name, string description, object inputSchema, bool readOnly = false, bool destructive = false, bool idempotent = true, string[]? required = null)
    {
        var schema = (InputSchema)inputSchema;
        if (required is { Length: > 0 })
            schema.Required = required;
        return new
        {
            name,
            description,
            inputSchema = schema,
            annotations = new
            {
                title = name.Replace('_', ' '),
                readOnlyHint = readOnly,
                destructiveHint = destructive,
                idempotentHint = idempotent,
                openWorldHint = name is "search_winget" or "inspect_installer" or "plan_winget_install" or "plan_file_install"
            }
        };
    }

    private static InputSchema Schema(params (string Name, string Type)[] properties)
    {
        var props = new Dictionary<string, object>();
        foreach (var property in properties)
        {
            props[property.Name] = property.Type == "array"
                ? new { type = "array", items = new { type = "string" } }
                : (object)new { type = property.Type };
        }
        return new InputSchema(props);
    }

    private sealed class InputSchema
    {
        public InputSchema(Dictionary<string, object> properties)
        {
            Properties = properties;
        }

        public string Type { get; } = "object";
        public Dictionary<string, object> Properties { get; }
        public string[]? Required { get; set; }
        public bool AdditionalProperties { get; } = false;
    }

    private static T Required<T>(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value))
            throw new AgentException("MISSING_ARGUMENT", $"Missing required tool argument '{name}'.", ExitCodes.Usage);
        try
        {
            return value.Deserialize<T>(JsonDefaults.Options)
                   ?? throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' has an invalid value.", ExitCodes.Usage);
        }
        catch (JsonException)
        {
            throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' has the wrong type or shape.", ExitCodes.Usage);
        }
    }

    private static string RequiredString(JsonElement args, string name) => Required<string>(args, name);
    private static List<string> RequiredStringArray(JsonElement args, string name) => Required<List<string>>(args, name);

    private static string? OptionalString(JsonElement args, string name, string? fallback = null)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return fallback;
        if (value.ValueKind != JsonValueKind.String)
            throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' must be a string.", ExitCodes.Usage);
        return value.GetString();
    }

    private static List<string>? OptionalStringArray(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        try
        {
            return value.Deserialize<List<string>>(JsonDefaults.Options) ?? throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' must be an array of strings.", ExitCodes.Usage);
        }
        catch (JsonException)
        {
            throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' must be an array of strings.", ExitCodes.Usage);
        }
    }

    private static bool OptionalBool(JsonElement args, string name, bool fallback)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return fallback;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' must be a boolean.", ExitCodes.Usage);
        return value.GetBoolean();
    }

    private static int OptionalInt(JsonElement args, string name, int fallback)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return fallback;
        if (!value.TryGetInt32(out var number))
            throw new AgentException("INVALID_ARGUMENT", $"Argument '{name}' must be an integer.", ExitCodes.Usage);
        return number;
    }

    private static async Task WriteResultAsync(JsonElement id, object result)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, JsonDefaults.CompactOptions));
        await Console.Out.FlushAsync().ConfigureAwait(false);
    }

    private static async Task WriteErrorAsync(JsonElement? id, int code, string message)
    {
        object? idValue = id.HasValue ? id.Value : null;
        Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = idValue, error = new { code, message } }, JsonDefaults.CompactOptions));
        await Console.Out.FlushAsync().ConfigureAwait(false);
    }

    private sealed class JsonRpcException : Exception
    {
        public JsonRpcException(int code, string message) : base(message) { Code = code; }
        public int Code { get; }
    }
}
