/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BCU_agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class UniGetUiAiInterfaceTests
{
    private const string StatusVersion = "2027.1.0";
    private const string RawEndpointSecret = "pipe:raw-secret-endpoint-token";

    private static readonly string[] OldToolNames =
    {
        "software_inventory", "software_details", "search_winget", "inspect_installer",
        "plan_winget_install", "plan_file_install", "plan_uninstall", "get_plan", "audit_tail"
    };

    private static readonly string[] NewToolNames =
    {
        "unigetui_list_managers", "unigetui_search", "unigetui_updates", "unigetui_installed"
    };

    private static readonly Dictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld)> OldToolAnnotations = new()
    {
        ["software_inventory"] = (true, false, true, false),
        ["software_details"] = (true, false, true, false),
        ["search_winget"] = (true, false, true, true),
        ["inspect_installer"] = (true, false, true, true),
        ["plan_winget_install"] = (false, false, false, true),
        ["plan_file_install"] = (false, false, false, true),
        ["plan_uninstall"] = (false, false, false, false),
        ["get_plan"] = (true, false, true, false),
        ["audit_tail"] = (true, false, true, false)
    };

    [TestMethod]
    public async Task ListManagers_ProjectsSafeStatusManagerFieldsAndReadOnlyGuidance()
    {
        var backend = new FakeReadOnlyBackend
        {
            Status = new UniGetUiStatusInfo
            {
                Running = true,
                Version = StatusVersion,
                Transport = "named-pipe",
                BaseAddress = RawEndpointSecret
            }
        };
        backend.Managers.Add(new UniGetUiManagerInfo
        {
            Name = "winget", DisplayName = "WinGet", Enabled = true, Ready = true,
            HealthState = "healthy", HealthReason = string.Empty
        });
        backend.Managers.Add(new UniGetUiManagerInfo
        {
            Name = "scoop", DisplayName = "Scoop", Enabled = false, Ready = false,
            HealthState = "disabled", HealthReason = "manager disabled"
        });
        var tools = new UniGetUiAiTools(backend);

        var result = await tools.ListManagersAsync();

        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.ReadOnly);
        Assert.IsFalse(result.CanInstallOrUpgrade);
        Assert.IsTrue(result.BackendReady);
        Assert.AreEqual(StatusVersion, result.BackendVersion);
        Assert.IsTrue(result.Status.Running);
        Assert.AreEqual(StatusVersion, result.Status.Version);
        Assert.AreEqual("named-pipe", result.Status.Transport);
        Assert.AreEqual(2, result.Managers.Count);
        Assert.AreEqual("winget", result.Managers[0].Name);
        Assert.AreEqual("WinGet", result.Managers[0].DisplayName);
        Assert.IsTrue(result.Managers[0].Enabled);
        Assert.IsTrue(result.Managers[0].Ready);
        Assert.AreEqual("healthy", result.Managers[0].HealthState);
        Assert.AreEqual("disabled", result.Managers[1].HealthState);
        Assert.AreEqual("manager disabled", result.Managers[1].HealthReason);
        Assert.AreEqual(1, backend.ListCalls);
        Assert.AreEqual(1, backend.TotalCalls);
        StringAssert.Contains(result.Guidance, "只读");
        StringAssert.Contains(result.Guidance, "安全工具");
        StringAssert.Contains(result.Guidance, "安装与升级");
        StringAssert.Contains(result.Guidance, "没有写入工具");
        var json = JsonSerializer.Serialize(result, JsonDefaults.CompactOptions);
        StringAssert.Contains(json, "\"readOnly\":true");
        StringAssert.Contains(json, "\"canInstallOrUpgrade\":false");
        StringAssert.Contains(json, "\"backendReady\":true");
        Assert.IsFalse(json.Contains(RawEndpointSecret, StringComparison.Ordinal), "baseAddress/raw endpoint must not be exposed by the AI projection.");
        Assert.IsFalse(json.Contains("rawOutput", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Search_UsesDefaultTenResults_TrimsQuery_AndProjectsAllPackageFields()
    {
        var backend = new FakeReadOnlyBackend { BackendVersion = StatusVersion };
        backend.Packages.Add(Package(
            name: "Obsidian", id: "Obsidian.Obsidian", version: "1.16.2", newVersion: "1.17.0",
            source: "WinGet: winget", manager: "winget", upgradable: true, restartPending: true));
        backend.Packages.Add(Package(name: "7-Zip", id: "7zip.7zip", version: "26.07", manager: "winget"));
        var tools = new UniGetUiAiTools(backend);

        var result = await tools.SearchAsync("winget", "  Obsidian  ");

        Assert.AreEqual("winget", backend.LastManager);
        Assert.AreEqual("Obsidian", backend.LastQuery);
        Assert.AreEqual(10, backend.LastMaxResults);
        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.ReadOnly);
        Assert.IsFalse(result.CanInstallOrUpgrade);
        Assert.IsTrue(result.BackendReady);
        Assert.AreEqual(StatusVersion, result.BackendVersion);
        Assert.AreEqual("winget", result.Manager);
        Assert.AreEqual("Obsidian", result.Query);
        Assert.AreEqual(10, result.MaxResults);
        Assert.IsNull(result.Refresh);
        Assert.AreEqual(2, result.Packages.Count);
        var first = result.Packages[0];
        Assert.AreEqual("Obsidian", first.Name);
        Assert.AreEqual("Obsidian.Obsidian", first.Id);
        Assert.AreEqual("1.16.2", first.Version);
        Assert.AreEqual("1.17.0", first.NewVersion);
        Assert.AreEqual("WinGet: winget", first.Source);
        Assert.AreEqual("winget", first.Manager);
        Assert.IsTrue(first.IsUpgradable);
        Assert.IsTrue(first.SystemRestartPending);
        Assert.AreEqual("7-Zip", result.Packages[1].Name);
        Assert.IsFalse(result.Packages[1].IsUpgradable);
        Assert.IsFalse(result.Packages[1].SystemRestartPending);
        var json = JsonSerializer.Serialize(result, JsonDefaults.CompactOptions);
        StringAssert.Contains(json, "\"query\":\"Obsidian\"");
        StringAssert.Contains(json, "\"maxResults\":10");
        StringAssert.Contains(json, "\"newVersion\":\"1.17.0\"");
        StringAssert.Contains(json, "\"isUpgradable\":true");
        StringAssert.Contains(json, "\"systemRestartPending\":true");
        Assert.IsFalse(json.Contains("\"refresh\"", StringComparison.Ordinal), "Search must not claim an update refresh operation.");
        StringAssert.Contains(result.Guidance, "安全工具 → 安装与升级");
    }

    [TestMethod]
    public async Task Search_RejectsInvalidManagerQueryAndLimit_WithoutCallingBackend_AndAcceptsBoundaries()
    {
        var backend = new FakeReadOnlyBackend();
        var tools = new UniGetUiAiTools(backend);

        foreach (var manager in new string?[] { null, "", " ", "WINGET", "winget ", " brew", "brew", "winget;calc", "-winget", "winget --install", "winget\n", "unknown" })
        {
            var ex = await CaptureAgentAsync(() => tools.SearchAsync(manager, "query", 10));
            Assert.AreEqual(UniGetUiAiErrorCodes.InvalidArgument, ex.Code, "manager=" + (manager ?? "<null>"));
            Assert.AreEqual(ExitCodes.Usage, ex.ExitCode);
        }

        foreach (var query in new string?[] { null, "", "   ", "-dash", "bad\u0001query", "line\nbreak", new string('a', 101) })
        {
            var ex = await CaptureAgentAsync(() => tools.SearchAsync("winget", query, 10));
            Assert.AreEqual(UniGetUiAiErrorCodes.InvalidArgument, ex.Code, "query=" + (query ?? "<null>"));
            Assert.AreEqual(ExitCodes.Usage, ex.ExitCode);
        }

        foreach (var limit in new[] { 0, -1, 51, int.MaxValue })
        {
            var ex = await CaptureAgentAsync(() => tools.SearchAsync("winget", "query", limit));
            Assert.AreEqual(UniGetUiAiErrorCodes.InvalidArgument, ex.Code, "limit=" + limit);
            Assert.AreEqual(ExitCodes.Usage, ex.ExitCode);
        }

        Assert.AreEqual(0, backend.TotalCalls, "Invalid inputs must be rejected before touching the backend.");

        foreach (var manager in new[] { "winget", "scoop", "chocolatey", "npm", "pip", "dotnet-tool" })
        {
            var accepted = await tools.SearchAsync(manager, new string('q', 100), 1);
            Assert.IsTrue(accepted.Success);
            Assert.AreEqual(manager, accepted.Manager);
            Assert.AreEqual(1, accepted.MaxResults);
            Assert.AreEqual(new string('q', 100), accepted.Query);
        }
        var upperBoundary = await tools.SearchAsync("winget", "  " + new string('z', 100) + "  ", 50);
        Assert.IsTrue(upperBoundary.Success);
        Assert.AreEqual(50, upperBoundary.MaxResults);
        Assert.AreEqual(new string('z', 100), upperBoundary.Query);
        Assert.AreEqual(7, backend.TotalCalls);
    }

    [TestMethod]
    public async Task Updates_PassesRefreshDefaultAndExplicitFalse_AndProjectsAvailableUpdates()
    {
        var backend = new FakeReadOnlyBackend { BackendVersion = StatusVersion };
        backend.Packages.Add(Package(name: "Obsidian", id: "Obsidian.Obsidian", version: "1.16.2", newVersion: "1.17.0", manager: "winget", upgradable: true));
        var tools = new UniGetUiAiTools(backend);

        var defaultRefresh = await tools.UpdatesAsync("winget");
        Assert.IsTrue(backend.LastRefresh);
        Assert.AreEqual("winget", backend.LastManager);
        Assert.IsTrue(defaultRefresh.Success);
        Assert.IsTrue(defaultRefresh.ReadOnly);
        Assert.IsFalse(defaultRefresh.CanInstallOrUpgrade);
        Assert.AreEqual("winget", defaultRefresh.Manager);
        Assert.AreEqual(true, defaultRefresh.Refresh);
        Assert.IsNull(defaultRefresh.Query);
        Assert.IsNull(defaultRefresh.MaxResults);
        Assert.AreEqual(1, defaultRefresh.Packages.Count);
        Assert.AreEqual("1.17.0", defaultRefresh.Packages[0].NewVersion);
        Assert.IsTrue(defaultRefresh.Packages[0].IsUpgradable);

        var noRefresh = await tools.UpdatesAsync("winget", refresh: false);
        Assert.IsFalse(backend.LastRefresh);
        Assert.AreEqual(false, noRefresh.Refresh);
        Assert.AreEqual("winget", noRefresh.Manager);
        var json = JsonSerializer.Serialize(noRefresh, JsonDefaults.CompactOptions);
        StringAssert.Contains(json, "\"refresh\":false");
        StringAssert.Contains(json, "\"readOnly\":true");
        Assert.IsFalse(json.Contains("\"query\"", StringComparison.Ordinal), "Updates payload must not include search-only fields.");

        var invalid = await CaptureAgentAsync(() => tools.UpdatesAsync("brew"));
        Assert.AreEqual(UniGetUiAiErrorCodes.InvalidArgument, invalid.Code);
        Assert.AreEqual(ExitCodes.Usage, invalid.ExitCode);
        Assert.AreEqual(2, backend.TotalCalls);
    }

    [TestMethod]
    public async Task Installed_ProjectsPackagesAndEmptyList_WithReadOnlyContract()
    {
        var backend = new FakeReadOnlyBackend { BackendVersion = "2027.2.0" };
        backend.Packages.Add(Package(name: "7-Zip", id: "7zip.7zip", version: "26.07", source: "WinGet: winget", manager: "winget"));
        var tools = new UniGetUiAiTools(backend);

        var populated = await tools.InstalledAsync("winget");
        Assert.AreEqual("winget", backend.LastManager);
        Assert.IsTrue(populated.Success);
        Assert.IsTrue(populated.ReadOnly);
        Assert.IsFalse(populated.CanInstallOrUpgrade);
        Assert.AreEqual("2027.2.0", populated.BackendVersion);
        Assert.AreEqual("winget", populated.Manager);
        Assert.IsNull(populated.Query);
        Assert.IsNull(populated.MaxResults);
        Assert.IsNull(populated.Refresh);
        Assert.AreEqual(1, populated.Packages.Count);
        Assert.AreEqual("7zip.7zip", populated.Packages[0].Id);
        var json = JsonSerializer.Serialize(populated, JsonDefaults.CompactOptions);
        Assert.IsFalse(json.Contains("\"query\"", StringComparison.Ordinal));
        Assert.IsFalse(json.Contains("\"refresh\"", StringComparison.Ordinal));
        StringAssert.Contains(json, "\"guidance\"");

        var emptyBackend = new FakeReadOnlyBackend();
        var empty = await new UniGetUiAiTools(emptyBackend).InstalledAsync("scoop");
        Assert.IsTrue(empty.Success);
        Assert.IsNotNull(empty.Packages);
        Assert.AreEqual(0, empty.Packages.Count);
        Assert.AreEqual("scoop", emptyBackend.LastManager);

        var invalid = await CaptureAgentAsync(() => tools.InstalledAsync("not-a-manager"));
        Assert.AreEqual(UniGetUiAiErrorCodes.InvalidArgument, invalid.Code);
        Assert.AreEqual(1, backend.TotalCalls);
    }

    [TestMethod]
    public async Task BackendAndUnexpectedFailures_MapToStableAgentErrors_WithoutLeakingSecrets()
    {
        var cases = new (Exception Failure, string Code, int Exit, string LeakedSecret)[]
        {
            (new AgentException(UniGetUiAiErrorCodes.BackendMissing, "稳定：内置后端缺失；未执行任何安装。", ExitCodes.OperationIncomplete), UniGetUiAiErrorCodes.BackendMissing, ExitCodes.OperationIncomplete, ""),
            (new AgentException(UniGetUiAiErrorCodes.SessionFailed, "稳定：会话失败；未执行任何安装。", ExitCodes.OperationIncomplete), UniGetUiAiErrorCodes.SessionFailed, ExitCodes.OperationIncomplete, ""),
            (new InvalidOperationException("raw-secret-token=abc; at internal.Stack"), UniGetUiAiErrorCodes.ReadFailed, ExitCodes.OperationIncomplete, "raw-secret-token"),
            (new TimeoutException("raw-timeout-secret"), UniGetUiAiErrorCodes.ReadFailed, ExitCodes.OperationIncomplete, "raw-timeout-secret"),
            (new OperationCanceledException("raw-cancel-secret"), UniGetUiAiErrorCodes.Cancelled, ExitCodes.Cancelled, "raw-cancel-secret")
        };
        foreach (var item in cases)
        {
            var tools = new UniGetUiAiTools(new FakeReadOnlyBackend { Failure = item.Failure });
            var ex = await CaptureAgentAsync(() => tools.SearchAsync("winget", "query", 10));
            Assert.AreEqual(item.Code, ex.Code, item.Failure.GetType().Name);
            Assert.AreEqual(item.Exit, ex.ExitCode, item.Failure.GetType().Name);
            if (item.LeakedSecret.Length > 0)
                Assert.IsFalse(ex.Message.Contains(item.LeakedSecret, StringComparison.Ordinal), "Stable tool error leaked backend details.");
            Assert.IsFalse(ex.Message.Contains(" at ", StringComparison.OrdinalIgnoreCase));
            StringAssert.Contains(ex.Message, "未执行任何安装");
        }
    }

    [TestMethod]
    public async Task CliHelp_ListsCanonicalReadOnlyUniGetUiCommandsAndHumanConfirmationGuidance()
    {
        var (exit, root, stdout, stderr) = await RunCliAsync(null, "help");

        Assert.AreEqual(ExitCodes.Success, exit);
        Assert.AreEqual(string.Empty, stderr);
        Assert.IsTrue(root.GetProperty("ok").GetBoolean());
        Assert.AreEqual("help", root.GetProperty("command").GetString());
        var data = root.GetProperty("data");
        var commands = data.GetProperty("commands");
        foreach (var name in new[] { "unigetui-list-managers", "unigetui-search", "unigetui-updates", "unigetui-installed" })
        {
            Assert.IsTrue(commands.TryGetProperty(name, out var description), "Missing help entry: " + name);
            StringAssert.Contains(description.GetString(), "ead-only");
        }
        var commandNames = commands.EnumerateObject().Select(x => x.Name).ToList();
        Assert.IsFalse(commandNames.Any(x => x.StartsWith("unigetui-", StringComparison.Ordinal) && x is not ("unigetui-list-managers" or "unigetui-search" or "unigetui-updates" or "unigetui-installed")),
            "Help must not advertise any UniGetUI write command.");
        var workflow = data.GetProperty("workflow").EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList();
        Assert.IsTrue(workflow.Any(x => x.Contains("安全工具", StringComparison.Ordinal) && x.Contains("安装与升级", StringComparison.Ordinal) && x.Contains("no install or upgrade tool", StringComparison.OrdinalIgnoreCase)));
        StringAssert.Contains(stdout, "unigetui-list-managers");
        StringAssert.Contains(data.GetProperty("summary").GetString(), "never install");
    }

    [TestMethod]
    public async Task Cli_ListManagersSearchAndInstalled_ReturnReadOnlyJsonFromInjectedBackend()
    {
        var backend = SampleBackend();
        var factory = Factory(backend);

        var managers = await RunCliAsync(factory, "unigetui-list-managers");
        Assert.AreEqual(ExitCodes.Success, managers.Exit);
        Assert.AreEqual(string.Empty, managers.StdErr);
        Assert.IsTrue(managers.Root.GetProperty("ok").GetBoolean());
        Assert.AreEqual("unigetui-list-managers", managers.Root.GetProperty("command").GetString());
        var managerData = managers.Root.GetProperty("data");
        Assert.IsTrue(managerData.GetProperty("success").GetBoolean());
        Assert.IsTrue(managerData.GetProperty("readOnly").GetBoolean());
        Assert.IsFalse(managerData.GetProperty("canInstallOrUpgrade").GetBoolean());
        Assert.IsTrue(managerData.GetProperty("backendReady").GetBoolean());
        Assert.AreEqual(StatusVersion, managerData.GetProperty("backendVersion").GetString());
        Assert.AreEqual(2, managerData.GetProperty("managers").GetArrayLength());
        Assert.IsTrue(managerData.GetProperty("status").GetProperty("running").GetBoolean());
        Assert.IsFalse(managers.StdOut.Contains(RawEndpointSecret, StringComparison.Ordinal));
        StringAssert.Contains(managerData.GetProperty("guidance").GetString(), "安全工具 → 安装与升级");

        var alias = await RunCliAsync(factory, "unigetui-managers");
        Assert.AreEqual(ExitCodes.Success, alias.Exit);
        Assert.AreEqual("unigetui-list-managers", alias.Root.GetProperty("command").GetString());
        Assert.AreEqual(2, backend.ListCalls);

        var search = await RunCliAsync(factory, "unigetui-search", "--manager", "winget", "--query", " Obsidian ", "--maxResults", "5");
        Assert.AreEqual(ExitCodes.Success, search.Exit);
        Assert.IsTrue(search.Root.GetProperty("ok").GetBoolean());
        Assert.AreEqual("unigetui-search", search.Root.GetProperty("command").GetString());
        var searchData = search.Root.GetProperty("data");
        Assert.IsTrue(searchData.GetProperty("readOnly").GetBoolean());
        Assert.IsFalse(searchData.GetProperty("canInstallOrUpgrade").GetBoolean());
        Assert.AreEqual("winget", searchData.GetProperty("manager").GetString());
        Assert.AreEqual("Obsidian", searchData.GetProperty("query").GetString());
        Assert.AreEqual(5, searchData.GetProperty("maxResults").GetInt32());
        Assert.AreEqual("Obsidian", backend.LastQuery);
        Assert.AreEqual(5, backend.LastMaxResults);
        Assert.AreEqual(2, searchData.GetProperty("packages").GetArrayLength());
        Assert.AreEqual("1.17.0", searchData.GetProperty("packages")[0].GetProperty("newVersion").GetString());
        Assert.IsTrue(searchData.GetProperty("packages")[0].GetProperty("isUpgradable").GetBoolean());
        StringAssert.Contains(searchData.GetProperty("guidance").GetString(), "没有写入工具");

        var searchKebab = await RunCliAsync(factory, "unigetui-search", "--manager=scoop", "--query=7zip", "--max-results=1");
        Assert.AreEqual(ExitCodes.Success, searchKebab.Exit);
        Assert.AreEqual(1, searchKebab.Root.GetProperty("data").GetProperty("maxResults").GetInt32());
        Assert.AreEqual("scoop", backend.LastManager);

        var installed = await RunCliAsync(factory, "unigetui-installed", "--manager", "winget");
        Assert.AreEqual(ExitCodes.Success, installed.Exit);
        var installedData = installed.Root.GetProperty("data");
        Assert.IsTrue(installedData.GetProperty("readOnly").GetBoolean());
        Assert.IsFalse(installedData.GetProperty("canInstallOrUpgrade").GetBoolean());
        Assert.AreEqual("winget", installedData.GetProperty("manager").GetString());
        Assert.AreEqual(2, installedData.GetProperty("packages").GetArrayLength());
        Assert.IsFalse(installedData.TryGetProperty("query", out _));
        Assert.IsFalse(installedData.TryGetProperty("refresh", out _));
    }

    [TestMethod]
    public async Task Cli_Updates_DefaultsToRefreshTrue_AndParsesNoRefreshAndExplicitFalse()
    {
        var backend = SampleBackend();
        var factory = Factory(backend);

        var defaults = await RunCliAsync(factory, "unigetui-updates", "--manager", "winget");
        Assert.AreEqual(ExitCodes.Success, defaults.Exit);
        Assert.IsTrue(backend.LastRefresh);
        Assert.AreEqual(true, defaults.Root.GetProperty("data").GetProperty("refresh").GetBoolean());
        Assert.IsTrue(defaults.Root.GetProperty("data").GetProperty("readOnly").GetBoolean());
        Assert.AreEqual("1.17.0", defaults.Root.GetProperty("data").GetProperty("packages")[0].GetProperty("newVersion").GetString());
        StringAssert.Contains(defaults.Root.GetProperty("data").GetProperty("guidance").GetString(), "安全工具 → 安装与升级");

        var noRefresh = await RunCliAsync(factory, "unigetui-updates", "--manager", "winget", "--no-refresh");
        Assert.AreEqual(ExitCodes.Success, noRefresh.Exit);
        Assert.IsFalse(backend.LastRefresh);
        Assert.IsFalse(noRefresh.Root.GetProperty("data").GetProperty("refresh").GetBoolean());

        var explicitFalse = await RunCliAsync(factory, "unigetui-updates", "--manager", "winget", "--refresh=false");
        Assert.AreEqual(ExitCodes.Success, explicitFalse.Exit);
        Assert.IsFalse(backend.LastRefresh);
        Assert.IsFalse(explicitFalse.Root.GetProperty("data").GetProperty("refresh").GetBoolean());

        var explicitTrue = await RunCliAsync(factory, "unigetui-updates", "--manager", "winget", "--refresh=true");
        Assert.AreEqual(ExitCodes.Success, explicitTrue.Exit);
        Assert.IsTrue(backend.LastRefresh);
        Assert.AreEqual(4, backend.UpdatesCalls);
    }

    [TestMethod]
    public async Task Cli_InvalidArgumentsAndDisabledWriteLikeCommands_ReturnUsageErrorsWithoutCallingBackend()
    {
        using var workspace = new TempWorkspace();
        var backend = new FakeReadOnlyBackend();
        var factory = Factory(backend);
        var cases = new (string[] Args, string ExpectedCode)[]
        {
            (new[] { "unigetui-search", "--query", "x" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "brew", "--query", "x" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", "" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", "bad\nquery" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", new string('q', 101) }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", "x", "--max-results", "0" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", "x", "--max-results", "51" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", "x", "--max-results", "nope" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-search", "--manager", "winget", "--query", "x", "--install", "yes" }, "UNKNOWN_OPTION"),
            (new[] { "unigetui-installed", "--manager", "winget", "--refresh=false" }, "UNKNOWN_OPTION"),
            (new[] { "unigetui-installed" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-updates", "--no-refresh" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-updates", "--manager", "winget", "--refresh=false", "--no-refresh" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-updates", "--manager", "winget", "--refresh=maybe" }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-list-managers", "--manager", "winget" }, "UNKNOWN_OPTION"),
            (new[] { "unigetui-install", "--manager", "winget", "--data-dir", workspace.Root }, "INVALID_ARGUMENT"),
            (new[] { "unigetui-upgrade", "--manager", "winget", "--data-dir", workspace.Root }, "INVALID_ARGUMENT")
        };

        foreach (var item in cases)
        {
            var (exit, root, stdout, stderr) = await RunCliAsync(factory, item.Args);
            Assert.AreEqual(ExitCodes.Usage, exit, string.Join(" ", item.Args));
            Assert.IsFalse(root.GetProperty("ok").GetBoolean());
            Assert.AreEqual(item.Args[0], root.GetProperty("command").GetString());
            var error = root.GetProperty("error");
            Assert.AreEqual(item.ExpectedCode, error.GetProperty("code").GetString(), string.Join(" ", item.Args));
            Assert.IsFalse(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
            Assert.IsFalse(stdout.Contains(" at ", StringComparison.OrdinalIgnoreCase), "CLI error leaked a stack trace.");
            Assert.IsFalse(stderr.Contains("Exception", StringComparison.OrdinalIgnoreCase), "CLI error wrote an exception to stderr.");
        }
        Assert.AreEqual(0, backend.TotalCalls, "No invalid or write-like command may reach the backend.");
    }

    [TestMethod]
    public async Task Cli_BackendMissingSessionAndReadFailures_ReturnStableJsonWithoutLeakingInternals()
    {
        var cases = new (Exception Failure, string Code, string[] Args)[]
        {
            (new AgentException(UniGetUiAiErrorCodes.BackendMissing, "稳定：内置后端缺失；未执行任何安装。", ExitCodes.OperationIncomplete),
                UniGetUiAiErrorCodes.BackendMissing, new[] { "unigetui-list-managers" }),
            (new AgentException(UniGetUiAiErrorCodes.SessionFailed, "稳定：会话失败；未执行任何安装。", ExitCodes.OperationIncomplete),
                UniGetUiAiErrorCodes.SessionFailed, new[] { "unigetui-installed", "--manager", "winget" }),
            (new InvalidOperationException("raw-secret-output token=abc at Internal.Stack"),
                UniGetUiAiErrorCodes.ReadFailed, new[] { "unigetui-search", "--manager", "winget", "--query", "obsidian" }),
            (new TimeoutException("raw-secret-timeout"),
                UniGetUiAiErrorCodes.ReadFailed, new[] { "unigetui-updates", "--manager", "winget" })
        };

        foreach (var item in cases)
        {
            var backend = new FakeReadOnlyBackend { Failure = item.Failure };
            var (exit, root, stdout, stderr) = await RunCliAsync(() => backend, item.Args);
            Assert.AreEqual(ExitCodes.OperationIncomplete, exit, item.Failure.GetType().Name);
            Assert.AreEqual(string.Empty, stderr);
            Assert.IsFalse(root.GetProperty("ok").GetBoolean());
            Assert.AreEqual(item.Args[0], root.GetProperty("command").GetString());
            var error = root.GetProperty("error");
            Assert.AreEqual(item.Code, error.GetProperty("code").GetString());
            var message = error.GetProperty("message").GetString() ?? string.Empty;
            Assert.IsFalse(message.Contains("raw-secret", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("Internal.Stack", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("Exception", StringComparison.OrdinalIgnoreCase));
            StringAssert.Contains(message, "未执行任何安装");
            Assert.IsFalse(stdout.Contains(" at ", StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(1, backend.TotalCalls);
        }
    }

    [TestMethod]
    public async Task Mcp_ToolsList_KeepsOldNineAndAddsFourStrictlyReadOnlyTools()
    {
        var backend = new FakeReadOnlyBackend();
        using var workspace = new TempWorkspace();
        var runtime = AgentRuntime.Create(workspace.Root);
        var responses = await RunMcpAsync(
            runtime,
            () => backend,
            McpRequest(1, "initialize", new Dictionary<string, object?>
            {
                ["protocolVersion"] = "2025-06-18", ["capabilities"] = new Dictionary<string, object>(),
                ["clientInfo"] = new Dictionary<string, object?> { ["name"] = "tests", ["version"] = "1" }
            }),
            McpRequest(2, "tools/list", new Dictionary<string, object>()));

        Assert.AreEqual(2, responses.Count);
        var init = responses.Single(x => x.GetProperty("id").GetInt32() == 1).GetProperty("result");
        var instructions = init.GetProperty("instructions").GetString() ?? string.Empty;
        StringAssert.Contains(instructions, "NO executor");
        StringAssert.Contains(instructions, "安全工具 → 安装与升级");
        var tools = responses.Single(x => x.GetProperty("id").GetInt32() == 2).GetProperty("result").GetProperty("tools");
        var names = tools.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToList();
        Assert.AreEqual(13, names.Count);
        Assert.AreEqual(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        CollectionAssert.AreEquivalent(OldToolNames.Concat(NewToolNames).ToList(), names);
        foreach (var name in OldToolNames)
        {
            var old = tools.EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
            var oldAnnotations = old.GetProperty("annotations");
            var expected = OldToolAnnotations[name];
            Assert.AreEqual(expected.ReadOnly, oldAnnotations.GetProperty("readOnlyHint").GetBoolean(), name + " readOnlyHint");
            Assert.AreEqual(expected.Destructive, oldAnnotations.GetProperty("destructiveHint").GetBoolean(), name + " destructiveHint");
            Assert.AreEqual(expected.Idempotent, oldAnnotations.GetProperty("idempotentHint").GetBoolean(), name + " idempotentHint");
            Assert.AreEqual(expected.OpenWorld, oldAnnotations.GetProperty("openWorldHint").GetBoolean(), name + " openWorldHint");
        }

        foreach (var name in NewToolNames)
        {
            var tool = tools.EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
            var annotations = tool.GetProperty("annotations");
            Assert.IsTrue(annotations.GetProperty("readOnlyHint").GetBoolean(), name + " must be readOnly.");
            Assert.IsFalse(annotations.GetProperty("destructiveHint").GetBoolean(), name + " must not be destructive.");
            Assert.IsTrue(annotations.GetProperty("idempotentHint").GetBoolean(), name + " should be idempotent.");
            var expectedOpenWorld = name is "unigetui_search" or "unigetui_updates" or "unigetui_installed";
            Assert.AreEqual(expectedOpenWorld, annotations.GetProperty("openWorldHint").GetBoolean(), name + " openWorldHint");
            var description = tool.GetProperty("description").GetString() ?? string.Empty;
            StringAssert.Contains(description, "Read-only");
            StringAssert.Contains(description, "安全工具 → 安装与升级");
            StringAssert.Contains(description, "no write tool");
            Assert.IsFalse(description.Contains("unigetui_install", StringComparison.OrdinalIgnoreCase));
            var schema = tool.GetProperty("inputSchema");
            Assert.AreEqual("object", schema.GetProperty("type").GetString());
            Assert.IsFalse(schema.GetProperty("additionalProperties").GetBoolean());
            switch (name)
            {
                case "unigetui_list_managers":
                    Assert.AreEqual(0, schema.GetProperty("properties").EnumerateObject().Count());
                    Assert.IsFalse(schema.TryGetProperty("required", out _));
                    break;
                case "unigetui_search":
                    CollectionAssert.AreEquivalent(new[] { "manager", "query", "max_results" }, schema.GetProperty("properties").EnumerateObject().Select(x => x.Name).ToList());
                    CollectionAssert.AreEquivalent(new[] { "manager", "query" }, schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()!).ToList());
                    Assert.AreEqual("string", schema.GetProperty("properties").GetProperty("manager").GetProperty("type").GetString());
                    Assert.AreEqual("integer", schema.GetProperty("properties").GetProperty("max_results").GetProperty("type").GetString());
                    break;
                case "unigetui_updates":
                    CollectionAssert.AreEquivalent(new[] { "manager", "refresh" }, schema.GetProperty("properties").EnumerateObject().Select(x => x.Name).ToList());
                    CollectionAssert.AreEquivalent(new[] { "manager" }, schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()!).ToList());
                    Assert.AreEqual("boolean", schema.GetProperty("properties").GetProperty("refresh").GetProperty("type").GetString());
                    break;
                case "unigetui_installed":
                    CollectionAssert.AreEquivalent(new[] { "manager" }, schema.GetProperty("properties").EnumerateObject().Select(x => x.Name).ToList());
                    CollectionAssert.AreEquivalent(new[] { "manager" }, schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()!).ToList());
                    break;
            }
        }
        Assert.AreEqual(0, backend.TotalCalls);
    }

    [TestMethod]
    public async Task Mcp_NewTools_SuccessReturnsStructuredContentWithReadOnlyGuidance()
    {
        var backend = SampleBackend();
        using var workspace = new TempWorkspace();
        var runtime = AgentRuntime.Create(workspace.Root);
        var responses = await RunMcpAsync(
            runtime,
            Factory(backend),
            McpCall(1, "unigetui_list_managers"),
            McpCall(2, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget", ["query"] = " Obsidian ", ["max_results"] = 3 }),
            McpCall(3, "unigetui_updates", new Dictionary<string, object?> { ["manager"] = "winget", ["refresh"] = false }),
            McpCall(4, "unigetui_installed", new Dictionary<string, object?> { ["manager"] = "scoop" }));

        Assert.AreEqual(4, responses.Count);
        foreach (var response in responses)
        {
            Assert.IsFalse(response.TryGetProperty("error", out _), "Tool failures must be results with isError=true, not JSON-RPC protocol errors.");
            var result = response.GetProperty("result");
            Assert.IsFalse(result.GetProperty("isError").GetBoolean());
            var structured = result.GetProperty("structuredContent");
            Assert.IsTrue(structured.GetProperty("success").GetBoolean());
            Assert.IsTrue(structured.GetProperty("readOnly").GetBoolean());
            Assert.IsFalse(structured.GetProperty("canInstallOrUpgrade").GetBoolean());
            Assert.IsTrue(structured.GetProperty("backendReady").GetBoolean());
            Assert.AreEqual(StatusVersion, structured.GetProperty("backendVersion").GetString());
            StringAssert.Contains(structured.GetProperty("guidance").GetString(), "安全工具 → 安装与升级");
            var text = result.GetProperty("content")[0].GetProperty("text").GetString();
            Assert.IsNotNull(text);
            using var textDoc = JsonDocument.Parse(text);
            Assert.AreEqual(structured.GetRawText(), textDoc.RootElement.GetRawText());
        }

        var managerStructured = responses.Single(x => x.GetProperty("id").GetInt32() == 1).GetProperty("result").GetProperty("structuredContent");
        Assert.AreEqual(2, managerStructured.GetProperty("managers").GetArrayLength());
        Assert.IsTrue(managerStructured.GetProperty("status").GetProperty("running").GetBoolean());
        Assert.AreEqual("named-pipe", managerStructured.GetProperty("status").GetProperty("transport").GetString());
        Assert.IsFalse(managerStructured.GetRawText().Contains(RawEndpointSecret, StringComparison.Ordinal));

        var searchStructured = responses.Single(x => x.GetProperty("id").GetInt32() == 2).GetProperty("result").GetProperty("structuredContent");
        Assert.AreEqual("winget", searchStructured.GetProperty("manager").GetString());
        Assert.AreEqual("Obsidian", searchStructured.GetProperty("query").GetString());
        Assert.AreEqual(3, searchStructured.GetProperty("maxResults").GetInt32());
        Assert.AreEqual(2, searchStructured.GetProperty("packages").GetArrayLength());
        Assert.AreEqual("Obsidian", searchStructured.GetProperty("packages")[0].GetProperty("name").GetString());
        CollectionAssert.AreEqual(
            new[] { "list", "search:winget:Obsidian:3", "updates:winget:False", "installed:scoop" },
            backend.History);

        var updatesStructured = responses.Single(x => x.GetProperty("id").GetInt32() == 3).GetProperty("result").GetProperty("structuredContent");
        Assert.IsFalse(updatesStructured.GetProperty("refresh").GetBoolean());
        Assert.AreEqual("1.17.0", updatesStructured.GetProperty("packages")[0].GetProperty("newVersion").GetString());

        var installedStructured = responses.Single(x => x.GetProperty("id").GetInt32() == 4).GetProperty("result").GetProperty("structuredContent");
        Assert.AreEqual("scoop", installedStructured.GetProperty("manager").GetString());
        Assert.IsFalse(installedStructured.TryGetProperty("query", out _));
        Assert.IsFalse(installedStructured.TryGetProperty("refresh", out _));
        Assert.AreEqual("scoop", backend.LastManager);
        Assert.AreEqual(4, backend.TotalCalls);
    }

    [TestMethod]
    public async Task Mcp_NewTools_InvalidArgumentsReturnToolErrorsWithoutCallingBackend()
    {
        var backend = new FakeReadOnlyBackend();
        using var workspace = new TempWorkspace();
        var runtime = AgentRuntime.Create(workspace.Root);
        var calls = new[]
        {
            McpCall(1, "unigetui_search", new Dictionary<string, object?> { ["query"] = "x" }),
            McpCall(2, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget" }),
            McpCall(3, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget;whoami", ["query"] = "x" }),
            McpCall(4, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget", ["query"] = "x", ["max_results"] = 0 }),
            McpCall(5, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget", ["query"] = "x", ["max_results"] = 51 }),
            McpCall(6, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget", ["query"] = "bad\nquery" }),
            McpCall(7, "unigetui_installed"),
            McpCall(8, "unigetui_updates", new Dictionary<string, object?> { ["manager"] = "winget", ["refresh"] = "no" }),
            McpCall(9, "unigetui_list_managers", new Dictionary<string, object?> { ["manager"] = "winget" }),
            McpCall(10, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget", ["query"] = "x", ["install"] = true }),
            McpCall(11, "unigetui_installed", new Dictionary<string, object?> { ["manager"] = "brew" })
        };
        var responses = await RunMcpAsync(runtime, Factory(backend), calls);

        Assert.AreEqual(calls.Length, responses.Count);
        foreach (var response in responses)
        {
            Assert.IsFalse(response.TryGetProperty("error", out var rpcError), "Expected a tool-level error result, got JSON-RPC error: " + rpcError);
            var result = response.GetProperty("result");
            Assert.IsTrue(result.GetProperty("isError").GetBoolean());
            var structured = result.GetProperty("structuredContent");
            var error = structured.GetProperty("error");
            Assert.AreEqual(UniGetUiAiErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
            var message = error.GetProperty("message").GetString() ?? string.Empty;
            Assert.IsFalse(string.IsNullOrWhiteSpace(message));
            Assert.IsFalse(message.Contains(" at ", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("Exception", StringComparison.OrdinalIgnoreCase));
        }
        Assert.AreEqual(0, backend.TotalCalls, "Invalid MCP arguments must not reach the backend.");
    }

    [TestMethod]
    public async Task Mcp_NewTools_BackendMissingSessionAndUnexpectedFailuresReturnStableToolErrors()
    {
        using var workspace = new TempWorkspace();
        var runtime = AgentRuntime.Create(workspace.Root);
        var cases = new (Exception? Failure, string ExpectedCode, string[] Args)[]
        {
            (new AgentException(UniGetUiAiErrorCodes.BackendMissing, "稳定：内置后端缺失；未执行任何安装。", ExitCodes.OperationIncomplete),
                UniGetUiAiErrorCodes.BackendMissing, new[] { "unigetui_list_managers" }),
            (new AgentException(UniGetUiAiErrorCodes.SessionFailed, "稳定：会话失败；未执行任何安装。", ExitCodes.OperationIncomplete),
                UniGetUiAiErrorCodes.SessionFailed, new[] { "unigetui_search", "manager", "winget", "query", "obsidian" }),
            (new InvalidOperationException("raw-secret-token at Internal.Stack"),
                UniGetUiAiErrorCodes.ReadFailed, new[] { "unigetui_installed", "manager", "winget" }),
            (new TimeoutException("raw-timeout-secret"),
                UniGetUiAiErrorCodes.ReadFailed, new[] { "unigetui_updates", "manager", "winget" }),
            (new OperationCanceledException("raw-cancel-secret"),
                UniGetUiAiErrorCodes.Cancelled, new[] { "unigetui_search", "manager", "winget", "query", "obsidian" })
        };
        var id = 1;
        foreach (var item in cases)
        {
            var backend = new FakeReadOnlyBackend { Failure = item.Failure };
            var arguments = new Dictionary<string, object?>();
            for (var i = 1; i < item.Args.Length; i += 2)
                arguments[item.Args[i]] = item.Args[i + 1];
            var responses = await RunMcpAsync(runtime, () => backend, McpCall(id, item.Args[0], arguments));
            Assert.AreEqual(1, responses.Count);
            var result = responses[0].GetProperty("result");
            Assert.IsTrue(result.GetProperty("isError").GetBoolean());
            var error = result.GetProperty("structuredContent").GetProperty("error");
            Assert.AreEqual(item.ExpectedCode, error.GetProperty("code").GetString(), item.Failure?.GetType().Name);
            var message = error.GetProperty("message").GetString() ?? string.Empty;
            Assert.IsFalse(message.Contains("raw-secret", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("raw-timeout", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("raw-cancel", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("Internal.Stack", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(message.Contains("Exception", StringComparison.OrdinalIgnoreCase));
            StringAssert.Contains(message, "未执行任何安装");
            Assert.AreEqual(1, backend.TotalCalls);
            id++;
        }

        var factoryFailure = await RunMcpAsync(runtime, () => throw new InvalidOperationException("raw-secret-factory-token"), McpCall(99, "unigetui_list_managers"));
        var factoryResult = factoryFailure[0].GetProperty("result");
        Assert.IsTrue(factoryResult.GetProperty("isError").GetBoolean());
        var factoryError = factoryResult.GetProperty("structuredContent").GetProperty("error");
        Assert.AreEqual("TOOL_ERROR", factoryError.GetProperty("code").GetString());
        Assert.AreEqual("The tool failed unexpectedly.", factoryError.GetProperty("message").GetString());
        Assert.IsFalse(factoryResult.GetRawText().Contains("raw-secret-factory-token", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LiveBackend_MissingBundle_FailsStableBeforeCreatingSessionOrRunningProcess()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner();
        var service = new UniGetUiService(runner, temp.Path);
        var sessionFactoryCalls = 0;
        var backend = new UniGetUiReadOnlyBackend(
            () => service,
            _ =>
            {
                sessionFactoryCalls++;
                throw new InvalidOperationException("session factory must not be called for a missing bundle");
            });
        var tools = new UniGetUiAiTools(backend);

        var ex = await CaptureAgentAsync(() => tools.ListManagersAsync());

        Assert.AreEqual(UniGetUiAiErrorCodes.BackendMissing, ex.Code);
        Assert.AreEqual(ExitCodes.OperationIncomplete, ex.ExitCode);
        StringAssert.Contains(ex.Message, "未找到内置 UniGetUI");
        StringAssert.Contains(ex.Message, "未执行任何安装");
        Assert.AreEqual(0, sessionFactoryCalls);
        Assert.AreEqual(0, runner.Calls.Count);
    }

    [TestMethod]
    public async Task LiveBackend_ReusesExistingSession_AndSendsOnlyAllowlistedReadOnlyCommands()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var operations = new (ProcessOutput[] Outputs, Func<UniGetUiAiTools, Task<object>> Run, string[][] ExpectedArgs, int ExpectedPackages)[]
        {
            (
                new[] { StatusOutput(true), StatusOutput(true), ManagerListOutput() },
                async tools => await tools.ListManagersAsync(),
                new[] { new[] { "status" }, new[] { "status" }, new[] { "manager", "list" } },
                -1
            ),
            (
                new[] { StatusOutput(true), PackagesOutput(Package()) },
                async tools => await tools.SearchAsync("winget", "obsidian", 10),
                new[] { new[] { "status" }, new[] { "package", "search", "--manager", "winget", "--query", "obsidian", "--max-results", "10" } },
                1
            ),
            (
                new[] { StatusOutput(true), UpdatesOutput(Package(newVersion: "1.17.0", upgradable: true)) },
                async tools => await tools.UpdatesAsync("winget", true),
                new[] { new[] { "status" }, new[] { "package", "updates", "--manager", "winget", "--refresh" } },
                1
            ),
            (
                new[] { StatusOutput(true), UpdatesOutput(Package(newVersion: "1.17.0", upgradable: true)) },
                async tools => await tools.UpdatesAsync("winget", false),
                new[] { new[] { "status" }, new[] { "package", "updates", "--manager", "winget" } },
                1
            ),
            (
                new[] { StatusOutput(true), PackagesOutput(Package()) },
                async tools => await tools.InstalledAsync("winget"),
                new[] { new[] { "status" }, new[] { "package", "installed", "--manager", "winget" } },
                1
            )
        };

        foreach (var operation in operations)
        {
            var (tools, runner, capture) = CreateLiveTools(temp, operation.Outputs);
            var result = await operation.Run(tools);
            Assert.AreEqual(0, capture.StarterCalls, "Existing external UniGetUI session must be reused without launching.");
            Assert.AreEqual(0, capture.Processes.Count);
            Assert.AreEqual(operation.ExpectedArgs.Length, runner.Calls.Count);
            for (var i = 0; i < operation.ExpectedArgs.Length; i++)
                CollectionAssert.AreEqual(operation.ExpectedArgs[i], runner.Calls[i].Arguments, "call " + i);
            foreach (var call in runner.Calls)
            {
                Assert.IsFalse(call.Arguments.Any(x => x is "install" or "update-manager" or "update-all" or "uninstall" or "--force" or "--skip-hash" or "--interactive" or "--elevated"),
                    "Read-only AI backend sent a forbidden write argument.");
            }
            if (operation.ExpectedPackages >= 0)
            {
                var json = JsonSerializer.Serialize(result, JsonDefaults.CompactOptions);
                using var doc = JsonDocument.Parse(json);
                Assert.AreEqual(operation.ExpectedPackages, doc.RootElement.GetProperty("packages").GetArrayLength());
            }
        }
    }

    [TestMethod]
    public async Task LiveBackend_UpdatesAsync_ParsesOfficialUpdatesArrayWithNonEmptyUpgradablePackages()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var (tools, runner, capture) = CreateLiveTools(
            temp,
            StatusOutput(true),
            UpdatesOutput(Package(
                name: "Obsidian", id: "Obsidian.Obsidian", version: "1.16.2", newVersion: "1.17.0",
                source: "WinGet: winget", manager: "winget", upgradable: true, restartPending: true)));

        var result = await tools.UpdatesAsync("winget");

        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.ReadOnly);
        Assert.IsFalse(result.CanInstallOrUpgrade);
        Assert.AreEqual("winget", result.Manager);
        Assert.AreEqual(true, result.Refresh);
        Assert.AreEqual(StatusVersion, result.BackendVersion);
        Assert.AreEqual(1, result.Packages.Count, "Official package updates JSON exposes its array as updates, not packages.");
        var package = result.Packages[0];
        Assert.AreEqual("Obsidian", package.Name);
        Assert.AreEqual("Obsidian.Obsidian", package.Id);
        Assert.AreEqual("1.16.2", package.Version);
        Assert.AreEqual("1.17.0", package.NewVersion);
        Assert.AreEqual("WinGet: winget", package.Source);
        Assert.AreEqual("winget", package.Manager);
        Assert.IsTrue(package.IsUpgradable);
        Assert.IsTrue(package.SystemRestartPending);
        Assert.AreEqual(0, capture.StarterCalls);
        Assert.AreEqual(2, runner.Calls.Count);
        CollectionAssert.AreEqual(new[] { "status" }, runner.Calls[0].Arguments);
        CollectionAssert.AreEqual(
            new[] { "package", "updates", "--manager", "winget", "--refresh" },
            runner.Calls[1].Arguments);
    }

    [TestMethod]
    public async Task LiveBackend_SelfStartedHeadlessProcess_IsStoppedAfterSuccessAndAfterReadFailure()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var success = CreateLiveTools(temp,
            StatusOutput(false), StatusOutput(true), StatusOutput(true), ManagerListOutput());
        var result = await success.Tools.ListManagersAsync();

        Assert.AreEqual(2, result.Managers.Count);
        Assert.AreEqual(1, success.Capture.StarterCalls);
        Assert.AreEqual(1, success.Capture.Processes.Count);
        Assert.AreEqual(1, success.Capture.Processes[0].StopCalls, "Dispose must stop the UniGetUI process this call started.");
        Assert.AreEqual(1, success.Capture.Processes[0].DisposeCalls);
        Assert.IsTrue(success.Capture.Processes[0].HasExited);
        Assert.IsNotNull(success.Capture.StartInfo);
        Assert.AreEqual("UniGetUI.exe", Path.GetFileName(success.Capture.StartInfo!.FileName));
        Assert.AreEqual(success.Capture.StartInfo.WorkingDirectory, Path.GetDirectoryName(success.Runner.Calls[0].FileName));
        Assert.IsTrue(success.Capture.StartInfo.CreateNoWindow);
        Assert.IsFalse(success.Capture.StartInfo.UseShellExecute);
        CollectionAssert.AreEqual(new[] { "--headless" }, success.Capture.StartInfo.ArgumentList.ToArray());
        CollectionAssert.AreEqual(new[] { "status" }, success.Runner.Calls[0].Arguments);
        CollectionAssert.AreEqual(new[] { "status" }, success.Runner.Calls[1].Arguments);
        CollectionAssert.AreEqual(new[] { "status" }, success.Runner.Calls[2].Arguments);
        CollectionAssert.AreEqual(new[] { "manager", "list" }, success.Runner.Calls[3].Arguments);

        var failure = CreateLiveTools(temp,
            StatusOutput(false), StatusOutput(true), StatusOutput(true),
            new ProcessOutput(2, "{\"status\":\"error\",\"message\":\"raw-secret-read-failure\"}", "raw-secret-stderr"));
        var ex = await CaptureAgentAsync(() => failure.Tools.ListManagersAsync());
        Assert.AreEqual(UniGetUiAiErrorCodes.ReadFailed, ex.Code);
        Assert.AreEqual(ExitCodes.OperationIncomplete, ex.ExitCode);
        Assert.IsFalse(ex.Message.Contains("raw-secret", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(1, failure.Capture.StarterCalls);
        Assert.AreEqual(1, failure.Capture.Processes.Count);
        Assert.AreEqual(1, failure.Capture.Processes[0].StopCalls, "A read failure after self-start must still dispose and stop the owned process.");
        Assert.AreEqual(1, failure.Capture.Processes[0].DisposeCalls);
        Assert.IsTrue(failure.Capture.Processes[0].HasExited);
    }

    [TestMethod]
    public async Task LiveBackend_SessionStartFailure_MapsToStableSessionFailedAndDisposesHandle()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner().Enqueue(StatusOutput(false));
        var service = new UniGetUiService(runner, temp.Path);
        var process = new UniGetUiTestProcess { HasExited = true };
        var starterCalls = 0;
        var backend = new UniGetUiReadOnlyBackend(
            () => service,
            s => new UniGetUiSessionManager(s, _ =>
            {
                starterCalls++;
                return process;
            }, startupAttempts: 2, pollDelay: TimeSpan.Zero));
        var tools = new UniGetUiAiTools(backend);

        var ex = await CaptureAgentAsync(() => tools.InstalledAsync("winget"));

        Assert.AreEqual(UniGetUiAiErrorCodes.SessionFailed, ex.Code);
        Assert.AreEqual(ExitCodes.OperationIncomplete, ex.ExitCode);
        StringAssert.Contains(ex.Message, "未能启动或连接内置 UniGetUI headless 会话");
        Assert.IsFalse(ex.Message.Contains("提前退出", StringComparison.OrdinalIgnoreCase), "Raw session startup details must not be exposed.");
        StringAssert.Contains(ex.Message, "未执行任何安装");
        Assert.AreEqual(1, starterCalls);
        Assert.AreEqual(1, runner.Calls.Count);
        Assert.AreEqual(1, process.DisposeCalls);
        Assert.AreEqual(0, process.StopCalls, "An already-exited process must not be stopped again.");
    }

    [TestMethod]
    public async Task LiveBackend_ReadFailuresAndTimeouts_MapToStableReadFailedWithoutRawOutput()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var cases = new (string Name, ProcessOutput? Output, Exception? Throw)[]
        {
            ("non-zero", new ProcessOutput(2, "{\"status\":\"error\",\"message\":\"raw-secret-token=abc\"}", "raw-secret-stderr"), null),
            ("malformed-json", new ProcessOutput(0, "{broken raw-secret-json", ""), null),
            ("missing-packages", new ProcessOutput(0, "{\"status\":\"success\",\"raw\":\"raw-secret-raw\"}", ""), null),
            ("timeout", null, new AgentException("PROCESS_TIMEOUT", "raw-secret-timeout"))
        };
        foreach (var item in cases)
        {
            var runner = new UniGetUiTestRunner().Enqueue(StatusOutput(true));
            if (item.Throw != null) runner.EnqueueThrow(item.Throw);
            else runner.Enqueue(item.Output!);
            var service = new UniGetUiService(runner, temp.Path);
            var capture = new LiveOutputs();
            var tools = new UniGetUiAiTools(CreateLiveBackend(service, capture));

            var ex = await CaptureAgentAsync(() => tools.SearchAsync("winget", "obsidian", 10));

            Assert.AreEqual(UniGetUiAiErrorCodes.ReadFailed, ex.Code, item.Name);
            Assert.AreEqual(ExitCodes.OperationIncomplete, ex.ExitCode, item.Name);
            Assert.IsFalse(ex.Message.Contains("raw-secret", StringComparison.OrdinalIgnoreCase), item.Name);
            Assert.IsFalse(ex.Message.Contains("PROCESS_TIMEOUT", StringComparison.OrdinalIgnoreCase), item.Name);
            Assert.IsFalse(ex.Message.Contains("Exception", StringComparison.OrdinalIgnoreCase), item.Name);
            StringAssert.Contains(ex.Message, "未执行任何安装");
            Assert.AreEqual(2, runner.Calls.Count, item.Name);
            Assert.AreEqual(0, capture.StarterCalls, "Existing sessions must be reused for this read-failure coverage.");
        }
    }

    [TestMethod]
    public async Task McpStdio_RealProcess_ListsNewReadOnlyToolsAndRejectsInvalidUniGetUiCallsWithoutStartingBackend()
    {
        using var workspace = new TempWorkspace();
        var executable = Path.Combine(AppContext.BaseDirectory, "bcu-agent.exe");
        Assert.IsTrue(File.Exists(executable), "Missing refreshed agent apphost next to tests: " + executable);
        var info = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "mcp --data-dir \"" + workspace.Root + "\"",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        using var process = Process.Start(info);
        Assert.IsNotNull(process);
        await process.StandardInput.WriteLineAsync(McpRequest(1, "initialize", new Dictionary<string, object?>
        {
            ["protocolVersion"] = "2025-06-18", ["capabilities"] = new Dictionary<string, object>(),
            ["clientInfo"] = new Dictionary<string, object?> { ["name"] = "real-process-tests", ["version"] = "1" }
        }));
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        await process.StandardInput.WriteLineAsync(McpRequest(2, "tools/list", new Dictionary<string, object>()));
        await process.StandardInput.WriteLineAsync(McpCall(3, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget;whoami", ["query"] = "x", ["max_results"] = 5 }));
        await process.StandardInput.WriteLineAsync(McpCall(4, "unigetui_search", new Dictionary<string, object?> { ["manager"] = "winget", ["query"] = "x", ["max_results"] = 0 }));
        await process.StandardInput.WriteLineAsync(McpCall(5, "unigetui_installed"));
        await process.StandardInput.WriteLineAsync(McpCall(6, "unigetui_list_managers", new Dictionary<string, object?> { ["manager"] = "winget" }));
        await process.StandardInput.WriteLineAsync(McpCall(7, "unigetui_updates", new Dictionary<string, object?> { ["manager"] = "winget", ["refresh"] = "false" }));
        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        Assert.AreEqual(0, process.ExitCode, "MCP stderr: " + stderr);
        var messages = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => JsonDocument.Parse(x).RootElement.Clone()).ToList();
        Assert.AreEqual(7, messages.Count, "Unexpected MCP output: " + stdout);
        var tools = messages.Single(x => x.GetProperty("id").GetInt32() == 2).GetProperty("result").GetProperty("tools");
        Assert.AreEqual(13, tools.GetArrayLength());
        var names = tools.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToList();
        CollectionAssert.AreEquivalent(OldToolNames.Concat(NewToolNames).ToList(), names);
        foreach (var name in NewToolNames)
        {
            var annotations = tools.EnumerateArray().Single(x => x.GetProperty("name").GetString() == name).GetProperty("annotations");
            Assert.IsTrue(annotations.GetProperty("readOnlyHint").GetBoolean());
            Assert.IsFalse(annotations.GetProperty("destructiveHint").GetBoolean());
        }
        foreach (var id in new[] { 3, 4, 5, 6, 7 })
        {
            var response = messages.Single(x => x.GetProperty("id").GetInt32() == id);
            Assert.IsFalse(response.TryGetProperty("error", out var rpcError), "Expected tool result for id " + id + ", got: " + rpcError);
            var result = response.GetProperty("result");
            Assert.IsTrue(result.GetProperty("isError").GetBoolean(), "Invalid UniGetUI call id " + id + " must fail as a tool error.");
            var error = result.GetProperty("structuredContent").GetProperty("error");
            Assert.AreEqual("INVALID_ARGUMENT", error.GetProperty("code").GetString(), "id " + id);
            Assert.IsFalse(result.GetRawText().Contains(" at ", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(result.GetRawText().Contains("raw-secret", StringComparison.OrdinalIgnoreCase));
        }
        Assert.IsFalse(stdout.Contains("raw-secret", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Source_UniGetUiAiLayer_ExposesOnlyReadOnlyOperationsAndNoWriteWiring()
    {
        var root = FindRepoRoot();
        var toolsSource = ReadSource(root, "source/BCU-agent/UniGetUiAiTools.cs");
        var backendSource = ReadSource(root, "source/BCU-agent/UniGetUiReadOnlyBackend.cs");
        var cliSource = ReadSource(root, "source/BCU-agent/CliFrontend.cs");
        var mcpSource = ReadSource(root, "source/BCU-agent/McpServer.cs");
        var sources = new[] { toolsSource, backendSource, cliSource, mcpSource };

        foreach (var source in sources)
        {
            foreach (var forbidden in new[] { ".InstallAsync(", ".UpdateManagerAsync(", ".UpdateAllAsync(", ".UninstallAsync(", "PackageUninstall", "package\", \"install", "package\", \"uninstall", "update-manager", "update-all" })
            {
                Assert.IsFalse(source.Contains(forbidden, StringComparison.Ordinal), "Read-only AI source contains forbidden write wiring: " + forbidden);
            }
        }
        Assert.IsFalse(backendSource.Contains("Process.Start", StringComparison.Ordinal));
        Assert.IsFalse(backendSource.Contains("ProcessStartInfo", StringComparison.Ordinal));
        foreach (var allowed in new[] { "GetStatusAsync(", "GetManagersAsync(", "SearchAsync(", "GetUpdatesAsync(", "GetInstalledAsync(", "EnsureRunningAsync(" })
            StringAssert.Contains(backendSource, allowed);
        foreach (var writeTool in new[] { "unigetui_install", "unigetui_upgrade", "unigetui_uninstall", "unigetui_update_all", "unigetui_apply" })
        {
            Assert.IsFalse(mcpSource.Contains("\"" + writeTool + "\"", StringComparison.Ordinal), "MCP must not expose write tool " + writeTool);
            Assert.IsFalse(cliSource.Contains("\"" + writeTool.Replace('_', '-') + "\"", StringComparison.Ordinal), "CLI must not expose write command " + writeTool);
        }
    }

    private static UniGetUiPackageInfo Package(
        string name = "Obsidian",
        string id = "Obsidian.Obsidian",
        string version = "1.16.2",
        string newVersion = "",
        string source = "WinGet: winget",
        string manager = "winget",
        bool upgradable = false,
        bool restartPending = false) => new()
    {
        Name = name,
        Id = id,
        Version = version,
        NewVersion = newVersion,
        Source = source,
        Manager = manager,
        IsUpgradable = upgradable,
        SystemRestartPending = restartPending
    };

    private static FakeReadOnlyBackend SampleBackend()
    {
        var backend = new FakeReadOnlyBackend { Status = new UniGetUiStatusInfo { Running = true, Version = StatusVersion, Transport = "named-pipe", BaseAddress = RawEndpointSecret } };
        backend.Managers.Add(new UniGetUiManagerInfo { Name = "winget", DisplayName = "WinGet", Enabled = true, Ready = true, HealthState = "healthy", HealthReason = string.Empty });
        backend.Managers.Add(new UniGetUiManagerInfo { Name = "scoop", DisplayName = "Scoop", Enabled = false, Ready = false, HealthState = "disabled", HealthReason = "manager disabled" });
        backend.Packages.Add(Package(name: "Obsidian", id: "Obsidian.Obsidian", version: "1.16.2", newVersion: "1.17.0", source: "WinGet: winget", manager: "winget", upgradable: true));
        backend.Packages.Add(Package(name: "7-Zip", id: "7zip.7zip", version: "26.07", manager: "winget"));
        return backend;
    }

    private static Func<IUniGetUiReadOnlyBackend> Factory(FakeReadOnlyBackend backend) => () => backend;

    private static ProcessOutput StatusOutput(bool running, string version = StatusVersion) =>
        new(0, JsonSerializer.Serialize(new
        {
            status = "success",
            running,
            version,
            transport = "named-pipe",
            baseAddress = RawEndpointSecret
        }), string.Empty);

    private static ProcessOutput ManagerListOutput() =>
        new(0, JsonSerializer.Serialize(new
        {
            status = "success",
            managers = new[]
            {
                new { name = "winget", displayName = "WinGet", enabled = true, ready = true, health = new { state = "healthy", reason = "" } },
                new { name = "scoop", displayName = "Scoop", enabled = false, ready = false, health = new { state = "disabled", reason = "manager disabled" } }
            }
        }), string.Empty);

    private static ProcessOutput PackagesOutput(params UniGetUiPackageInfo[] packages) =>
        new(0, JsonSerializer.Serialize(new
        {
            status = "success",
            packages = packages.Select(p => new
            {
                name = p.Name,
                id = p.Id,
                version = p.Version,
                newVersion = p.NewVersion,
                source = p.Source,
                manager = p.Manager,
                isUpgradable = p.IsUpgradable,
                systemRestartPending = p.SystemRestartPending
            }).ToArray()
        }), string.Empty);

    private static ProcessOutput UpdatesOutput(params UniGetUiPackageInfo[] updates) =>
        new(0, JsonSerializer.Serialize(new
        {
            status = "success",
            updates = updates.Select(p => new
            {
                name = p.Name,
                id = p.Id,
                version = p.Version,
                newVersion = p.NewVersion,
                source = p.Source,
                manager = p.Manager,
                reportedScope = "user",
                isUpgradable = p.IsUpgradable,
                systemRestartPending = p.SystemRestartPending
            }).ToArray()
        }), string.Empty);

    private static (UniGetUiAiTools Tools, UniGetUiTestRunner Runner, LiveOutputs Capture) CreateLiveTools(
        UniGetUiTestTempDirectory temp, params ProcessOutput[] outputs)
    {
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner();
        foreach (var output in outputs)
            runner.Enqueue(output);
        var service = new UniGetUiService(runner, temp.Path);
        var capture = new LiveOutputs();
        var backend = CreateLiveBackend(service, capture);
        return (new UniGetUiAiTools(backend), runner, capture);
    }

    private static UniGetUiReadOnlyBackend CreateLiveBackend(UniGetUiService service, LiveOutputs capture) =>
        new(
            () => service,
            s => new UniGetUiSessionManager(
                s,
                psi =>
                {
                    capture.StarterCalls++;
                    capture.StartInfo = psi;
                    var process = new UniGetUiTestProcess();
                    capture.Processes.Add(process);
                    return process;
                },
                startupAttempts: 3,
                pollDelay: TimeSpan.Zero));

    private static async Task<(int Exit, JsonElement Root, string StdOut, string StdErr)> RunCliAsync(
        Func<IUniGetUiReadOnlyBackend>? factory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await new CliFrontend(factory, output, error).RunAsync(args).WaitAsync(TimeSpan.FromSeconds(15));
        var stdout = output.ToString();
        var stderr = error.ToString();
        using var document = JsonDocument.Parse(stdout);
        return (exit, document.RootElement.Clone(), stdout, stderr);
    }

    private static async Task<List<JsonElement>> RunMcpAsync(
        AgentRuntime runtime,
        Func<IUniGetUiReadOnlyBackend>? factory,
        params string[] requestLines)
    {
        using var input = new StringReader(string.Join("\n", requestLines) + "\n");
        using var output = new StringWriter();
        var exit = await McpServer.RunAsync(runtime, factory, input, output).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual(0, exit);
        var text = output.ToString();
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line =>
            {
                using var document = JsonDocument.Parse(line);
                return document.RootElement.Clone();
            })
            .ToList();
    }

    private static string McpRequest(int id, string method, object? parameters = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };
        if (parameters != null)
            payload["params"] = parameters;
        return JsonSerializer.Serialize(payload);
    }

    private static string McpCall(int id, string name, Dictionary<string, object?>? arguments = null) =>
        McpRequest(id, "tools/call", new Dictionary<string, object?>
        {
            ["name"] = name,
            ["arguments"] = arguments ?? new Dictionary<string, object?>()
        });

    private static async Task<AgentException> CaptureAgentAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (AgentException ex)
        {
            return ex;
        }
        Assert.Fail("Expected AgentException but the action returned normally.");
        return null!;
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "source", "BulkCrapUninstaller", "BulkCrapUninstaller.csproj")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root from " + AppContext.BaseDirectory);
    }

    private static string ReadSource(string root, string relativePath) =>
        File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private sealed class FakeReadOnlyBackend : IUniGetUiReadOnlyBackend
    {
        public UniGetUiStatusInfo Status { get; set; } = new() { Running = true, Version = StatusVersion, Transport = "named-pipe" };
        public List<UniGetUiManagerInfo> Managers { get; } = new();
        public List<UniGetUiPackageInfo> Packages { get; } = new();
        public string BackendVersion { get; set; } = StatusVersion;
        public Exception? Failure { get; set; }
        public int TotalCalls { get; private set; }
        public int ListCalls { get; private set; }
        public int SearchCalls { get; private set; }
        public int UpdatesCalls { get; private set; }
        public int InstalledCalls { get; private set; }
        public List<string> History { get; } = new();
        public string? LastManager { get; private set; }
        public string? LastQuery { get; private set; }
        public int? LastMaxResults { get; private set; }
        public bool? LastRefresh { get; private set; }

        public Task<UniGetUiReadOnlyManagers> ListManagersAsync(CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            ListCalls++;
            History.Add("list");
            if (Failure != null) throw Failure;
            return Task.FromResult(new UniGetUiReadOnlyManagers(Status, Managers.ToList()));
        }

        public Task<UniGetUiReadOnlyPackages> SearchAsync(string managerId, string query, int maxResults, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            SearchCalls++;
            History.Add($"search:{managerId}:{query}:{maxResults}");
            LastManager = managerId;
            LastQuery = query;
            LastMaxResults = maxResults;
            LastRefresh = null;
            if (Failure != null) throw Failure;
            return Task.FromResult(new UniGetUiReadOnlyPackages(Packages.ToList(), BackendVersion));
        }

        public Task<UniGetUiReadOnlyPackages> GetUpdatesAsync(string managerId, bool refresh, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            UpdatesCalls++;
            History.Add($"updates:{managerId}:{refresh}");
            LastManager = managerId;
            LastRefresh = refresh;
            LastQuery = null;
            LastMaxResults = null;
            if (Failure != null) throw Failure;
            return Task.FromResult(new UniGetUiReadOnlyPackages(Packages.ToList(), BackendVersion));
        }

        public Task<UniGetUiReadOnlyPackages> GetInstalledAsync(string managerId, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            InstalledCalls++;
            History.Add($"installed:{managerId}");
            LastManager = managerId;
            LastQuery = null;
            LastMaxResults = null;
            LastRefresh = null;
            if (Failure != null) throw Failure;
            return Task.FromResult(new UniGetUiReadOnlyPackages(Packages.ToList(), BackendVersion));
        }
    }

    private sealed class LiveOutputs
    {
        public int StarterCalls;
        public List<UniGetUiTestProcess> Processes { get; } = new();
        public ProcessStartInfo? StartInfo { get; set; }
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "bcu-agent-unigetui-ai-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
