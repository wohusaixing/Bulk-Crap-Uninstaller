/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License 2.0
*/

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class AgentCoreTests
{
    [TestMethod]
    public void AppIdentity_IsStableAndVersionSensitiveForDetectedApps()
    {
        var registered = SampleApp("Alpha", "Alpha-1");
        Assert.AreEqual(AppIdentity.Create(registered), AppIdentity.Create(SampleApp("Alpha", "Alpha-1")));
        Assert.AreNotEqual(AppIdentity.Create(registered), AppIdentity.Create(SampleApp("Alpha", "Alpha-2")));

        var record = AppRecord.FromEntry(registered);
        Assert.IsTrue(record.FingerprintEquals(AppRecord.FromEntry(registered)));
        Assert.IsFalse(record.FingerprintEquals(AppRecord.FromEntry(SampleApp("Alpha Pro", "Alpha-1"))));

        var detectedV1 = SampleApp("PortableTool", null, "1.0", @"C:\Tools\Portable");
        var detectedV2 = SampleApp("PortableTool", null, "2.0", @"C:\Tools\Portable");
        Assert.AreNotEqual(AppIdentity.Create(detectedV1), AppIdentity.Create(detectedV2));
    }

    [TestMethod]
    public void PlanStore_EnforcesCurrentStatusExpiryAndSafeIds()
    {
        using var workspace = new TempWorkspace();
        var clock = new FakeClock { Now = DateTimeOffset.Parse("2026-12-30T12:00:00Z") };
        var store = new AgentPathsFixture(workspace, clock).Store;
        var firstId = store.NewId();
        var first = NewPlan(store, firstId, clock);
        store.Save(first);
        Assert.IsNotNull(store.RequireCurrent(firstId));

        first.Status = "running";
        store.Save(first);
        var reused = Capture(() => store.RequireCurrent(firstId));
        Assert.AreEqual("PLAN_NOT_CURRENT", reused.Code);
        Assert.AreEqual(ExitCodes.PlanRejected, reused.ExitCode);

        var secondId = store.NewId();
        store.Save(NewPlan(store, secondId, clock));
        clock.Now = clock.Now.AddMinutes(31);
        var expired = Capture(() => store.RequireCurrent(secondId));
        Assert.AreEqual("PLAN_EXPIRED", expired.Code);
        Assert.AreEqual("INVALID_PLAN_ID", Capture(() => store.Load("../outside")).Code);
        Assert.AreEqual("PLAN_NOT_FOUND", Capture(() => store.Load("plan-20261230T120000-deadbeef")).Code);
    }

    [TestMethod]
    public async Task UninstallPlan_RequiresUniqueKnownUnprotectedApp_AndIsPreviewOnly()
    {
        using var workspace = new TempWorkspace();
        var safe = SampleApp("Safe App", "Safe-1");
        var protectedApp = SampleApp("Protected App", "Protected-1", isProtected: true);
        var noUninstaller = SampleApp("No Uninstaller", "No-Uninstall-1", uninstallable: false);
        var scanner = new FakeScanner { Entries = { safe, protectedApp, noUninstaller } };
        var runtime = AgentRuntime.Create(workspace.Root, new FakeRunner(), scanner, wingetLocator: new StaticWingetLocator());
        var safeId = AppIdentity.Create(safe);

        var plan = await runtime.Plans.CreateUninstallPlanAsync(new[] { safeId, safeId }, quiet: false);
        Assert.AreEqual(PlanKinds.Uninstall, plan.Kind);
        Assert.AreEqual(PlanStatuses.Planned, plan.Status);
        var payload = plan.Payload.Deserialize<UninstallPayload>(JsonDefaults.Options);
        Assert.IsNotNull(payload);
        Assert.AreEqual(1, payload.Targets.Count);
        Assert.AreEqual(safeId, payload.Targets[0].Id);
        Assert.IsTrue(plan.PreviewLines.Any(x => x.Contains("PREVIEW ONLY", StringComparison.Ordinal)));
        Assert.IsTrue(plan.ConfirmationHint.Contains("no executor", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(File.Exists(runtime.Paths.PlanFile(plan.Id)));
        Assert.IsTrue(runtime.Audit.Tail(10).Any(x => x.Event == "plan_created" && x.PlanId == plan.Id));

        Assert.AreEqual("APP_NOT_FOUND", (await CaptureAsync(() => runtime.Plans.CreateUninstallPlanAsync(new[] { "app-deadbeefdeadbeef" }, false))).Code);
        Assert.AreEqual("PROTECTED_APPLICATION", (await CaptureAsync(() => runtime.Plans.CreateUninstallPlanAsync(new[] { AppIdentity.Create(protectedApp) }, false))).Code);
        Assert.AreEqual("NOT_UNINSTALLABLE", (await CaptureAsync(() => runtime.Plans.CreateUninstallPlanAsync(new[] { AppIdentity.Create(noUninstaller) }, false))).Code);
    }

    [TestMethod]
    public async Task WingetInstallPlan_RejectsInstalledPackageAndNeverBuildsInstallCommand()
    {
        using var workspace = new TempWorkspace();
        var runner = new FakeRunner
        {
            Handler = (_, args) => args[0] == "list"
                ? new ProcessOutput(0, "1597 Name Id Version Available Source\nContoso Editor Contoso.Editor 2.1.0 2.2.0 winget\n", string.Empty)
                : new ProcessOutput(1, string.Empty, "unexpected")
        };
        var runtime = AgentRuntime.Create(workspace.Root, runner, new FakeScanner(), wingetLocator: new StaticWingetLocator());
        var error = await CaptureAsync(() => runtime.Plans.CreateWingetInstallPlanAsync("Contoso.Editor", null, null, null, false));
        Assert.AreEqual("ALREADY_INSTALLED", error.Code);
        Assert.AreEqual(ExitCodes.PlanRejected, error.ExitCode);
        Assert.IsTrue(runtime.Audit.Tail(10).All(x => x.Event != "anything"));
        Assert.IsTrue(runner.Calls.All(x => x.Args[0] == "list"));
        Assert.IsFalse(runner.Calls.Any(x => x.Args[0] == "install"));
    }

    [TestMethod]
    public async Task WingetPreviewPlan_ContainsEvidenceAndNeverExecutes()
    {
        using var workspace = new TempWorkspace();
        const string show = "Found Contoso Editor [Contoso.Editor]\nVersion: 2.1.0\nPublisher: Contoso\nPublisher Url: https://contoso.example\nInstaller Url: https://contoso.example/setup.exe\nInstaller SHA256: aabb\n";
        var runner = new FakeRunner
        {
            Handler = (_, args) => args[0] == "list"
                ? new ProcessOutput(-1597, "No installed package found matching input criteria.\n", string.Empty)
                : args[0] == "show" ? new ProcessOutput(0, show, string.Empty)
                : new ProcessOutput(1, string.Empty, "unexpected")
        };
        var runtime = AgentRuntime.Create(workspace.Root, runner, new FakeScanner(), wingetLocator: new StaticWingetLocator());
        var plan = await runtime.Plans.CreateWingetInstallPlanAsync("Contoso.Editor", "winget", null, "user", false);
        var payload = plan.Payload.Deserialize<WingetInstallPayload>(JsonDefaults.Options);
        Assert.IsNotNull(payload);
        Assert.AreEqual("Contoso.Editor", payload.PackageId);
        Assert.AreEqual("2.1.0", payload.DisplayVersion);
        Assert.AreEqual("user", payload.Scope);
        Assert.IsTrue(payload.ShowEvidence.Contains("Publisher: Contoso", StringComparison.Ordinal));
        Assert.IsTrue(plan.Summary.Contains("预览", StringComparison.Ordinal));
        Assert.IsTrue(plan.Summary.Contains("不执行安装", StringComparison.Ordinal));
        Assert.IsTrue(plan.PreviewLines.Any(x => x.Contains("PREVIEW ONLY", StringComparison.Ordinal)));
        Assert.IsTrue(plan.PreviewLines.Any(x => x.Contains("Installer SHA256", StringComparison.Ordinal)));
        Assert.IsTrue(runner.Calls.All(x => x.Args[0] is "list" or "show"));
    }

    [TestMethod]
    public void WingetOutputParsing_IsExplicitlyEvidenceOnly()
    {
        Assert.AreEqual("2.1.0", WingetService.ParseVersion("Version: 2.1.0\nPublisher: Contoso"));
        Assert.IsNull(WingetService.ParseVersion("Publisher: Contoso"));
        Assert.AreEqual(3, WingetService.EvidenceLines("Description:\n  long text\nVersion: 2.1.0\nPublisher: Contoso\nHomepage: https://example.test\n").Count);
        Assert.Throws<AgentException>(() => WingetService.ValidatePackageId("Bad Id\n"));
        Assert.Throws<AgentException>(() => WingetService.ValidateSource("bad source"));
        Assert.Throws<AgentException>(() => WingetService.ValidateVersion("bad version"));
    }

    [TestMethod]
    public async Task InstallerInspection_QuarantinesAndNeverAcceptsRiskAtInspectStage()
    {
        using var workspace = new TempWorkspace();
        var sourceInstaller = Path.Combine(workspace.Root, "candidate-setup.exe");
        await File.WriteAllBytesAsync(sourceInstaller, new byte[] { 0x4D, 0x5A, 0x01, 0x02, 0x03 });
        var signatures = new FakeSignatureVerifier { Status = "unsigned" };
        var runtime = AgentRuntime.Create(workspace.Root, new FakeRunner(), new FakeScanner { Entries = { SampleApp("Safe", "Safe-1") } }, signatureVerifier: signatures, wingetLocator: new StaticWingetLocator());

        var artifact = await runtime.Installers.InspectAsync(null, sourceInstaller, null, null);
        Assert.AreEqual("unsigned", artifact.SignatureStatus);
        Assert.AreEqual("needs-explicit-approval", artifact.TrustDecision);
        Assert.AreEqual(64, artifact.Sha256.Length);
        Assert.IsTrue(File.Exists(runtime.Installers.GetInstallerPath(artifact)));
        Assert.AreEqual(artifact.Sha256, await InstallerService.ComputeSha256Async(runtime.Installers.GetInstallerPath(artifact)));

        Assert.AreEqual("UNSIGNED_NOT_ALLOWED", (await CaptureAsync(() => runtime.Plans.CreateFileInstallPlanAsync(artifact.Id, string.Empty, false))).Code);
        var preview = await runtime.Plans.CreateFileInstallPlanAsync(artifact.Id, "/quiet", true);
        var payload = preview.Payload.Deserialize<FileInstallPayload>(JsonDefaults.Options);
        Assert.IsNotNull(payload);
        Assert.IsTrue(payload.AllowUnsigned);
        Assert.AreEqual("needs-explicit-approval", payload.SourceTrustDecision);
        Assert.AreEqual("needs-explicit-approval", runtime.Installers.LoadArtifact(artifact.Id).TrustDecision, "Inspect/plan must not mutate the artifact into a durable accepted state.");
        Assert.IsTrue(preview.PreviewLines.Any(x => x.Contains("PREVIEW ONLY", StringComparison.Ordinal)));

        await File.AppendAllTextAsync(runtime.Installers.GetInstallerPath(artifact), "tampered");
        Assert.AreEqual("ARTIFACT_CHANGED", (await CaptureAsync(() => runtime.Plans.CreateFileInstallPlanAsync(artifact.Id, string.Empty, true))).Code);
        var mismatch = await CaptureAsync(() => runtime.Installers.InspectAsync(null, sourceInstaller, null, new string('0', 64)));
        Assert.AreEqual("SHA256_MISMATCH", mismatch.Code);
        Assert.AreEqual(ExitCodes.VerificationFailed, mismatch.ExitCode);
    }

    [TestMethod]
    public async Task InstallerInspection_AcceptsValidSignatureAndPinsIndependentHash()
    {
        using var workspace = new TempWorkspace();
        var sourceInstaller = Path.Combine(workspace.Root, "signed-setup.exe");
        var bytes = new byte[] { 0x4D, 0x5A, 0x10, 0x20 };
        await File.WriteAllBytesAsync(sourceInstaller, bytes);
        var expected = await InstallerService.ComputeSha256Async(sourceInstaller);
        var signatures = new FakeSignatureVerifier { Status = "valid" };
        var runtime = AgentRuntime.Create(workspace.Root, new FakeRunner(), new FakeScanner(), signatureVerifier: signatures, wingetLocator: new StaticWingetLocator());

        var artifact = await runtime.Installers.InspectAsync(null, sourceInstaller, "local", expected.ToUpperInvariant());
        Assert.AreEqual("valid", artifact.SignatureStatus);
        Assert.AreEqual("accepted-valid-signature", artifact.TrustDecision);
        Assert.AreEqual(expected, artifact.Sha256);
        Assert.AreEqual(expected, artifact.ExpectedSha256);
        Assert.IsTrue(artifact.TrustReasons.Any(x => x.Contains("SHA256", StringComparison.Ordinal)));

        signatures.Status = "invalid";
        var invalid = await CaptureAsync(() => runtime.Installers.InspectAsync(null, sourceInstaller, null, null));
        Assert.AreEqual("INVALID_SIGNATURE", invalid.Code);
        Assert.AreEqual(ExitCodes.VerificationFailed, invalid.ExitCode);
        Assert.AreEqual("a".PadLeft(64, 'a'), InstallerService.NormalizeSha256("A".PadLeft(64, 'A')));
        Assert.IsNull(InstallerService.NormalizeSha256(null));
        Assert.Throws<AgentException>(() => InstallerService.NormalizeSha256("not-a-hash"));
    }

    [TestMethod]
    public async Task InstallerMetadata_RejectsInvalidSignatureEvenIfOtherFieldsAreSelfConsistent()
    {
        using var workspace = new TempWorkspace();
        var sourceInstaller = Path.Combine(workspace.Root, "signed-setup.exe");
        await File.WriteAllTextAsync(sourceInstaller, "fake installer");
        var signatures = new FakeSignatureVerifier { Status = "valid" };
        var runtime = AgentRuntime.Create(workspace.Root, new FakeRunner(), new FakeScanner(), signatureVerifier: signatures, wingetLocator: new StaticWingetLocator());
        var artifact = await runtime.Installers.InspectAsync(null, sourceInstaller, "local", null);

        var tampered = new InstallerArtifact
        {
            Id = artifact.Id,
            FileName = artifact.FileName,
            SourceKind = artifact.SourceKind,
            SourceUrl = artifact.SourceUrl,
            ExpectedSha256 = artifact.Sha256,
            Sha256 = artifact.Sha256,
            SizeBytes = artifact.SizeBytes,
            SignatureStatus = "invalid",
            TrustDecision = "accepted-integrity-pin",
            TrustReasons = artifact.TrustReasons,
            InspectedAtUtc = artifact.InspectedAtUtc
        };
        AtomicFile.WriteJson(runtime.Installers.GetArtifactMetadataPath(artifact.Id), tampered);
        Assert.AreEqual("CORRUPT_ARTIFACT", Capture(() => runtime.Installers.LoadArtifact(artifact.Id)).Code);

        AtomicFile.WriteJson(runtime.Installers.GetArtifactMetadataPath(artifact.Id), artifact);
        signatures.Status = "invalid";
        var changed = await CaptureAsync(() => runtime.Plans.CreateFileInstallPlanAsync(artifact.Id, string.Empty, false));
        Assert.AreEqual("ARTIFACT_CHANGED", changed.Code);
    }

    [TestMethod]
    public void TrustedWingetLocator_RequiresProtectedPathAndMicrosoftSignature()
    {
        using var workspace = new TempWorkspace();
        var root = Path.Combine(workspace.Root, "WindowsApps");
        Directory.CreateDirectory(root);
        var candidate = Path.Combine(root, "winget.exe");
        File.WriteAllText(candidate, "fake signed winget");
        var signatures = new FakeSignatureVerifier { Status = "valid", SignerSubject = "CN=Microsoft Corporation, O=Microsoft Corporation" };
        var locator = new TrustedWingetLocator(signatures, () => root, root);
        Assert.AreEqual(Path.GetFullPath(candidate), locator.ResolveExecutable());

        var outside = Path.Combine(workspace.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "winget.exe"), "outside fake");
        var outsideLocator = new TrustedWingetLocator(signatures, () => outside, root);
        Assert.AreEqual("WINGET_UNAVAILABLE", Capture(() => outsideLocator.ResolveExecutable()).Code);

        signatures.SignerSubject = "CN=Untrusted Publisher";
        Assert.AreEqual("WINGET_UNAVAILABLE", Capture(() => locator.ResolveExecutable()).Code);
        signatures.SignerSubject = "CN=Microsoft Corporation, O=Microsoft Corporation";
        signatures.Status = "unsigned";
        Assert.AreEqual("WINGET_UNAVAILABLE", Capture(() => locator.ResolveExecutable()).Code);
    }

    [TestMethod]
    public async Task InventoryCache_ReusesAValidEmptySnapshot()
    {
        using var workspace = new TempWorkspace();
        var scanner = new FakeScanner();
        var runtime = AgentRuntime.Create(workspace.Root, new FakeRunner(), scanner, wingetLocator: new StaticWingetLocator());
        var first = await runtime.Inventory.GetAsync(false);
        Assert.AreEqual(0, first.Count);
        Assert.AreEqual(1, scanner.ScanCount);
        var second = await runtime.Inventory.GetAsync(false);
        Assert.AreEqual(0, second.Count);
        Assert.AreEqual(1, scanner.ScanCount, "A valid empty snapshot must be reusable without rescanning.");
    }

    [TestMethod]
    public async Task InstallerDownload_FollowsAllowedGitHubRedirectAndHashesContent()
    {
        using var workspace = new TempWorkspace();
        var bytes = Encoding.ASCII.GetBytes("fake installer content");
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var handler = new SequenceHandler(
            _ => RedirectTo("https://objects.githubusercontent.com/releases/app.exe"),
            _ => OkBytes(bytes));
        var runtime = AgentRuntime.Create(workspace.Root, new FakeRunner(), new FakeScanner(), signatureVerifier: new FakeSignatureVerifier { Status = "valid" }, wingetLocator: new StaticWingetLocator(), httpClientFactory: () => new HttpClient(handler));
        var artifact = await runtime.Installers.InspectAsync("https://github.com/owner/repo/releases/download/v1/app.exe", null, "github", expected.ToLowerInvariant());
        Assert.AreEqual("accepted-valid-signature", artifact.TrustDecision);
        Assert.AreEqual("valid", artifact.SignatureStatus);
        Assert.AreEqual("https://objects.githubusercontent.com/releases/app.exe", artifact.FinalUrl);
        Assert.AreEqual("app.exe", artifact.FileName);
        Assert.AreEqual(expected, artifact.Sha256);
        Assert.AreEqual(2, handler.RequestedUris.Count);
    }

    [TestMethod]
    public async Task InstallerDownload_RejectsDowngradeForeignHostLoopAndBadResponses()
    {
        using var workspace = new TempWorkspace();
        var signatures = new FakeSignatureVerifier { Status = "valid" };
        AgentRuntime Runtime(SequenceHandler handler) => AgentRuntime.Create(workspace.Root, new FakeRunner(), new FakeScanner(), signatureVerifier: signatures, wingetLocator: new StaticWingetLocator(), httpClientFactory: () => new HttpClient(handler));

        var downgrade = Runtime(new SequenceHandler(_ => RedirectTo("http://github.com/owner/app.exe")));
        Assert.AreEqual("UNTRUSTED_DOWNLOAD_REDIRECT", (await CaptureAsync(() => downgrade.Installers.InspectAsync("https://github.com/owner/app.exe", null, "github", null))).Code);

        var foreign = Runtime(new SequenceHandler(_ => RedirectTo("https://evil.example/app.exe")));
        Assert.AreEqual("UNTRUSTED_GITHUB_HOST", (await CaptureAsync(() => foreign.Installers.InspectAsync("https://github.com/owner/app.exe", null, "github", null))).Code);

        var loopHandler = new SequenceHandler(Enumerable.Repeat<Func<HttpRequestMessage, HttpResponseMessage>>(_ => RedirectTo("https://github.com/owner/app.exe"), 20).ToArray());
        var loop = Runtime(loopHandler);
        Assert.AreEqual("DOWNLOAD_FAILED", (await CaptureAsync(() => loop.Installers.InspectAsync("https://github.com/owner/app.exe", null, "github", null))).Code);
        Assert.AreEqual(9, loopHandler.RequestedUris.Count);

        var missing = Runtime(new SequenceHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)));
        Assert.AreEqual("DOWNLOAD_FAILED", (await CaptureAsync(() => missing.Installers.InspectAsync("https://github.com/owner/app.exe", null, "github", null))).Code);

        var notFound = Runtime(new SequenceHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Assert.AreEqual("DOWNLOAD_FAILED", (await CaptureAsync(() => notFound.Installers.InspectAsync("https://github.com/owner/app.exe", null, "github", null))).Code);

        var oversized = Runtime(new SequenceHandler(_ =>
        {
            var response = OkBytes(new byte[] { 1 });
            response.Content.Headers.ContentLength = InstallerService.MaximumInstallerBytes + 1;
            return response;
        }));
        Assert.AreEqual("INSTALLER_TOO_LARGE", (await CaptureAsync(() => oversized.Installers.InspectAsync("https://github.com/owner/app.exe", null, "github", null))).Code);
    }

    [TestMethod]
    public void SystemProxyResolver_ReadsRuntimeShapeWithoutStoringAPort()
    {
        var plain = (WebProxy?)SystemProxyResolver.ParseProxyServer("127.0.0.1:54321");
        Assert.IsNotNull(plain);
        Assert.AreEqual(54321, plain.Address!.Port);
        var split = (WebProxy?)SystemProxyResolver.ParseProxyServer("http=127.0.0.1:1111;https=127.0.0.1:2222");
        Assert.IsNotNull(split);
        Assert.AreEqual(2222, split.Address!.Port);
        Assert.IsNull(SystemProxyResolver.ParseProxyServer(null));
        Assert.IsNull(SystemProxyResolver.ParseProxyServer("   "));
        Assert.IsNull(SystemProxyResolver.ParseProxyServer("not a uri"));
    }

    [TestMethod]
    public void CliParser_UsesNamedOptionsOnly()
    {
        var parsed = ParsedArguments.Parse(new[] { "--app", "a", "--app=b", "--quiet", "--limit", "5" });
        parsed.EnsureOnly("app", "quiet", "limit");
        CollectionAssert.AreEqual(new[] { "a", "b" }, parsed.GetMany("app").ToArray());
        Assert.IsTrue(parsed.Has("quiet"));
        Assert.AreEqual(5, parsed.GetInt("limit"));

        Assert.AreEqual("INVALID_ARGUMENT", Capture(() => ParsedArguments.Parse(new[] { "bare" })).Code);
        Assert.AreEqual("INVALID_ARGUMENT", Capture(() => ParsedArguments.Parse(new[] { "--limit" })).Code);
        var duplicate = ParsedArguments.Parse(new[] { "--query", "a", "--query", "b" });
        Assert.AreEqual("DUPLICATE_OPTION", Capture(() => duplicate.Get("query")).Code);
        Assert.AreEqual("UNKNOWN_OPTION", Capture(() => parsed.EnsureOnly("app")).Code);
        Assert.AreEqual("INVALID_ARGUMENT", Capture(() => ParsedArguments.Parse(new[] { "--quiet=maybe" })).Code);
        var badInteger = ParsedArguments.Parse(new[] { "--limit", "not-an-integer" });
        Assert.AreEqual("INVALID_ARGUMENT", Capture(() => badInteger.GetInt("limit", 1)).Code);
    }

    [TestMethod]
    public async Task McpStdio_InitializesPreviewToolsAndReturnsToolErrorsAsJson()
    {
        using var workspace = new TempWorkspace();
        var executable = Path.Combine(AppContext.BaseDirectory, "bcu-agent.exe");
        Assert.IsTrue(File.Exists(executable), "Missing agent apphost next to tests: " + executable);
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
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"tests\",\"version\":\"1\"}}}");
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}");
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"audit_tail\",\"arguments\":{\"limit\":5}}}");
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"software_details\",\"arguments\":{\"app_id\":123}}}");
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"software_inventory\",\"arguments\":[]}}");
        await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":null}");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var output = await stdout;
        var errorOutput = await stderr;
        Assert.AreEqual(0, process.ExitCode, "MCP stderr: " + errorOutput);
        var messages = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => JsonDocument.Parse(x).RootElement).ToList();
        Assert.AreEqual(6, messages.Count);
        var init = messages.Single(x => x.GetProperty("id").GetInt32() == 1).GetProperty("result");
        Assert.AreEqual("2025-06-18", init.GetProperty("protocolVersion").GetString());
        StringAssert.Contains(init.GetProperty("instructions").GetString(), "NO executor");
        var tools = messages.Single(x => x.GetProperty("id").GetInt32() == 2).GetProperty("result").GetProperty("tools");
        Assert.AreEqual(13, tools.GetArrayLength());
        Assert.IsFalse(tools.EnumerateArray().Any(x => x.GetProperty("name").GetString() is "apply_plan" or "get_result" or "plan_cleanup"));
        var detailsSchema = tools.EnumerateArray().Single(x => x.GetProperty("name").GetString() == "software_details").GetProperty("inputSchema");
        CollectionAssert.Contains(detailsSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToList(), "app_id");

        var call = messages.Single(x => x.GetProperty("id").GetInt32() == 3).GetProperty("result");
        Assert.IsFalse(call.GetProperty("isError").GetBoolean());
        Assert.AreEqual(JsonValueKind.Array, call.GetProperty("structuredContent").GetProperty("events").ValueKind);
        var invalidCall = messages.Single(x => x.GetProperty("id").GetInt32() == 4).GetProperty("result");
        Assert.IsTrue(invalidCall.GetProperty("isError").GetBoolean());
        Assert.AreEqual("INVALID_ARGUMENT", invalidCall.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
        foreach (var id in new[] { 5, 6 })
        {
            var rpcError = messages.Single(x => x.GetProperty("id").GetInt32() == id).GetProperty("error");
            Assert.AreEqual(-32602, rpcError.GetProperty("code").GetInt32());
        }
    }

    private static ApplicationUninstallerEntry SampleApp(string name, string? registryKey, string version = "1.0", string? installLocation = null, bool isProtected = false, bool uninstallable = true)
    {
        var app = new ApplicationUninstallerEntry
        {
            DisplayName = name,
            DisplayVersion = version,
            Publisher = "Test Publisher",
            UninstallerKind = UninstallerType.InnoSetup,
            IsProtected = isProtected,
            IsValid = true,
            IsRegistered = registryKey != null,
            InstallLocation = installLocation ?? (registryKey == null ? string.Empty : @"C:\Program Files\" + name),
            UninstallString = uninstallable ? "\"C:\\Program Files\\Test\\unins000.exe\"" : string.Empty,
            QuietUninstallString = uninstallable ? "\"C:\\Program Files\\Test\\unins000.exe\" /SILENT" : string.Empty
        };
        if (registryKey != null)
        {
            app.RegistryPath = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + registryKey;
            app.RegistryKeyName = registryKey;
        }
        return app;
    }

    private static ActionPlan NewPlan(PlanStore store, string id, FakeClock clock)
    {
        return new ActionPlan
        {
            Id = id,
            Kind = PlanKinds.Uninstall,
            ExpiresAtUtc = clock.Now.AddMinutes(30),
            Status = PlanStatuses.Planned,
            Summary = "preview",
            ConfirmationHint = "no executor",
            Payload = JsonDocument.Parse("{}").RootElement.Clone()
        };
    }

    private static AgentException Capture(Action action)
    {
        try
        {
            action();
        }
        catch (AgentException ex)
        {
            return ex;
        }
        Assert.Fail("Expected AgentException but the action returned normally.");
        return null!;
    }

    private static async Task<AgentException> CaptureAsync(Func<Task> action)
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

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "bcu-agent-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }
        public string Root { get; }
        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; }
        public DateTimeOffset Get() => Now;
    }

    private sealed class AgentPathsFixture
    {
        public AgentPathsFixture(TempWorkspace workspace, FakeClock clock)
        {
            Store = new PlanStore(new AgentPaths(workspace.Root), clock.Get);
        }
        public PlanStore Store { get; }
    }

    private sealed class FakeScanner : ISoftwareScanner
    {
        public List<ApplicationUninstallerEntry> Entries { get; } = new();
        public int ScanCount { get; private set; }
        public IReadOnlyList<ApplicationUninstallerEntry> Scan()
        {
            ScanCount++;
            return Entries.AsReadOnly();
        }
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public Func<string, IReadOnlyList<string>, ProcessOutput>? Handler { get; set; }
        public List<(string File, IReadOnlyList<string> Args)> Calls { get; } = new();
        public Task<ProcessOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null, string? outputLog = null, CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments.ToList()));
            if (Handler == null) throw new InvalidOperationException("FakeRunner called without a handler.");
            return Task.FromResult(Handler(fileName, arguments));
        }
    }

    private sealed class StaticWingetLocator : IWingetLocator
    {
        public string ResolveExecutable() => "winget";
    }

    private sealed class FakeSignatureVerifier : ISignatureVerifier
    {
        public string Status { get; set; } = "unsigned";
        public string SignerSubject { get; set; } = "CN=Test Signer";
        public SignatureEvidence Inspect(string filePath) => new(Status, SignerSubject, "test evidence");
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage>[] _responses;
        private int _index;
        public SequenceHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses) { _responses = responses; }
        public List<Uri> RequestedUris { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUris.Add(request.RequestUri!);
            if (_index >= _responses.Length)
                throw new InvalidOperationException("Unexpected extra HTTP request in tests.");
            var response = _responses[_index++](request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private static HttpResponseMessage RedirectTo(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static HttpResponseMessage OkBytes(byte[] bytes)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }
}
