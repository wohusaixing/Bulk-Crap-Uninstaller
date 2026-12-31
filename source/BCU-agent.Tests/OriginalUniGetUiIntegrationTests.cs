/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

/// <summary>
/// Contract tests for the official bundled UniGetUI headless backend: fixed CLI argument vectors,
/// structured JSON/error mapping, install/update read-back verification, owned-session lifecycle
/// and the original-BCU dialog integration. All process starts and CLI calls are fakes; no real
/// package install, update, uninstall, UAC, or network operation is performed.
/// </summary>
[TestClass]
public sealed class UniGetUiServiceTests
{
    [TestMethod]
    public void Constructor_ResolvesBundleUnderAppBase_AndRequiresBothOfficialExecutables()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var defaultService = new UniGetUiService(new UniGetUiTestRunner());
        Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "unigetui"), defaultService.BundleDirectory);
        Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "unigetui", "uniget.exe"), defaultService.CliExecutablePath);
        Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "unigetui", "UniGetUI.exe"), defaultService.GuiExecutablePath);

        var service = new UniGetUiService(new UniGetUiTestRunner(), temp.Path);
        Assert.AreEqual(Path.GetFullPath(temp.Path), service.BundleDirectory);
        Assert.IsFalse(service.IsBundlePresent, "Empty directory must not be considered a bundle.");

        File.WriteAllText(Path.Combine(temp.Path, "uniget.exe"), "fixture");
        Assert.IsFalse(service.IsBundlePresent, "CLI alone is not a complete bundle.");

        File.WriteAllText(Path.Combine(temp.Path, "UniGetUI.exe"), "fixture");
        Assert.IsTrue(service.IsBundlePresent, "Both official executables make the bundle present.");
    }

    [TestMethod]
    public async Task ReadCommands_UseFixedArgumentVectorsBundleDirectoryAndParseOfficialJson()
    {
        using var temp = new UniGetUiTestTempDirectory();
        using var cts = new CancellationTokenSource();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"))
            .Enqueue(UniGetUiFixtures.ManagersOutput(
                UniGetUiFixtures.Manager("winget", "WinGet", enabled: true, ready: true, healthState: "healthy", healthReason: null),
                UniGetUiFixtures.Manager("scoop", "Scoop", enabled: false, ready: false, healthState: "needs-attention", healthReason: "Scoop is not installed.")))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.16.2", "", "WinGet: winget", "winget", false, false),
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "2.0.0", "2.1.0", "WinGet: contoso", "winget", true, true),
                UniGetUiFixtures.MinimalPackage("Minimal", "Minimal.App")))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "2.0.0", "2.1.0", "WinGet: contoso", "winget", true, true)))
            .Enqueue(UniGetUiFixtures.UpdatesOutput())
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("7-Zip", "7zip.7zip", "26.07", "", "WinGet: winget", "winget", false, false)));
        var service = new UniGetUiService(runner, temp.Path);

        var status = await service.GetStatusAsync(cts.Token);
        Assert.IsTrue(status.Success, status.Error);
        Assert.IsNotNull(status.Data);
        Assert.IsTrue(status.Data!.Running);
        Assert.AreEqual("2027.1.0", status.Data.Version);
        Assert.AreEqual("named-pipe", status.Data.Transport);
        Assert.AreEqual("http://localhost", status.Data.BaseAddress);
        CollectionAssert.AreEqual(new[] { "status" }, runner.Calls[0].Arguments);

        var managers = await service.GetManagersAsync(cts.Token);
        Assert.IsTrue(managers.Success, managers.Error);
        Assert.AreEqual(2, managers.Data!.Count);
        Assert.AreEqual("winget", managers.Data[0].Name);
        Assert.AreEqual("WinGet", managers.Data[0].DisplayName);
        Assert.IsTrue(managers.Data[0].Enabled);
        Assert.IsTrue(managers.Data[0].Ready);
        Assert.AreEqual("healthy", managers.Data[0].HealthState);
        Assert.AreEqual(string.Empty, managers.Data[0].HealthReason);
        Assert.AreEqual("scoop", managers.Data[1].Name);
        Assert.IsFalse(managers.Data[1].Enabled);
        Assert.IsFalse(managers.Data[1].Ready);
        Assert.AreEqual("needs-attention", managers.Data[1].HealthState);
        Assert.AreEqual("Scoop is not installed.", managers.Data[1].HealthReason);
        CollectionAssert.AreEqual(new[] { "manager", "list" }, runner.Calls[1].Arguments);

        var installed = await service.GetInstalledAsync("winget", cts.Token);
        Assert.IsTrue(installed.Success, installed.Error);
        Assert.AreEqual(3, installed.Data!.Count);
        var obsidian = installed.Data[0];
        Assert.AreEqual("Obsidian", obsidian.Name);
        Assert.AreEqual("Obsidian.Obsidian", obsidian.Id);
        Assert.AreEqual("1.16.2", obsidian.Version);
        Assert.AreEqual(string.Empty, obsidian.NewVersion);
        Assert.AreEqual("WinGet: winget", obsidian.Source);
        Assert.AreEqual("winget", obsidian.Manager);
        Assert.IsFalse(obsidian.IsUpgradable);
        Assert.IsFalse(obsidian.SystemRestartPending);
        var contoso = installed.Data[1];
        Assert.AreEqual("2.1.0", contoso.NewVersion);
        Assert.AreEqual("WinGet: contoso", contoso.Source);
        Assert.IsTrue(contoso.IsUpgradable);
        Assert.IsTrue(contoso.SystemRestartPending);
        var minimal = installed.Data[2];
        Assert.AreEqual("Minimal.App", minimal.Id);
        Assert.AreEqual(string.Empty, minimal.Version);
        Assert.AreEqual(string.Empty, minimal.Source);
        Assert.AreEqual(string.Empty, minimal.Manager);
        Assert.IsFalse(minimal.IsUpgradable);
        Assert.IsFalse(minimal.SystemRestartPending);
        CollectionAssert.AreEqual(new[] { "package", "installed", "--manager", "winget" }, runner.Calls[2].Arguments);

        var updates = await service.GetUpdatesAsync("winget", cancellationToken: cts.Token);
        Assert.IsTrue(updates.Success, updates.Error);
        Assert.AreEqual(1, updates.Data!.Count);
        Assert.AreEqual("Contoso.Editor", updates.Data[0].Id);
        Assert.AreEqual("2.0.0", updates.Data[0].Version);
        Assert.AreEqual("2.1.0", updates.Data[0].NewVersion);
        Assert.IsTrue(updates.Data[0].IsUpgradable);
        Assert.IsTrue(updates.Data[0].SystemRestartPending);
        CollectionAssert.AreEqual(new[] { "package", "updates", "--manager", "winget", "--refresh" }, runner.Calls[3].Arguments);

        var cachedUpdates = await service.GetUpdatesAsync("winget", refresh: false, cancellationToken: cts.Token);
        Assert.IsTrue(cachedUpdates.Success, cachedUpdates.Error);
        Assert.AreEqual(0, cachedUpdates.Data!.Count);
        CollectionAssert.AreEqual(new[] { "package", "updates", "--manager", "winget" }, runner.Calls[4].Arguments);

        var search = await service.SearchAsync("winget", "  7zip  ", cancellationToken: cts.Token);
        Assert.IsTrue(search.Success, search.Error);
        Assert.AreEqual(1, search.Data!.Count);
        Assert.AreEqual("7-Zip", search.Data[0].Name);
        Assert.AreEqual("7zip.7zip", search.Data[0].Id);
        CollectionAssert.AreEqual(
            new[] { "package", "search", "--manager", "winget", "--query", "7zip", "--max-results", "20" },
            runner.Calls[5].Arguments);

        Assert.AreEqual(6, runner.Calls.Count);
        for (var i = 0; i < runner.Calls.Count; i++)
        {
            var call = runner.Calls[i];
            Assert.AreEqual(service.CliExecutablePath, call.FileName, "Wrong executable for call " + i);
            Assert.AreEqual(service.BundleDirectory, call.WorkingDirectory, "Wrong working directory for call " + i);
            Assert.IsNotNull(call.Timeout, "Every backend command must have a timeout: " + i);
            Assert.IsTrue(call.Timeout!.Value > TimeSpan.Zero, "Timeout must be positive: " + i);
            Assert.AreEqual(cts.Token, call.CancellationToken, "CancellationToken must reach the runner: " + i);
        }
    }

    [TestMethod]
    public async Task ReadCommands_MapMalformedJsonFailureExitTimeoutAndMissingArraysToStructuredErrors()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var cases = new (string Name, Func<UniGetUiTestRunner> MakeRunner, string ExpectedErrorSubstring)[]
        {
            ("malformed-json", () => new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{not-json", "")), "无法解析的 JSON"),
            ("non-object-json", () => new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "[1,2,3]", "")), "不是 JSON 对象"),
            ("empty-stdout", () => new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "   ", "")), "没有返回任何内容"),
            ("non-zero-exit-message", () => new UniGetUiTestRunner().Enqueue(new ProcessOutput(2, "{\"status\":\"error\",\"message\":\"后端未运行\"}", "stderr detail")), "后端未运行"),
            ("error-status-field", () => new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(0, "permission denied")), "permission denied"),
            ("non-string-status-field", () => new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{\"status\":123,\"message\":\"bad-status-type\"}", "")), "失败状态"),
            ("timeout-exception", () => new UniGetUiTestRunner().EnqueueThrow(new AgentException("PROCESS_TIMEOUT", "simulated timeout")), "超时"),
            ("launch-exception", () => new UniGetUiTestRunner().EnqueueThrow(new Win32Exception("simulated launch failure")), "无法运行 UniGetUI 后端")
        };

        foreach (var item in cases)
        {
            var runner = item.MakeRunner();
            var service = new UniGetUiService(runner, temp.Path);
            var result = await service.GetStatusAsync();
            Assert.IsFalse(result.Success, item.Name + " must not be reported as success.");
            Assert.IsNull(result.Data, item.Name + " must not return parsed data.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error), item.Name + " must return a structured error.");
            StringAssert.Contains(result.Error, item.ExpectedErrorSubstring, item.Name + " error message");
            Assert.AreEqual(1, runner.Calls.Count, item.Name + " must not retry.");
        }

        var nonZero = await new UniGetUiService(
            new UniGetUiTestRunner().Enqueue(new ProcessOutput(2, "{\"status\":\"error\",\"message\":\"后端未运行\"}", "stderr detail")), temp.Path).GetStatusAsync();
        StringAssert.Contains(nonZero.Error, "退出码 2");
        StringAssert.Contains(nonZero.RawOutput, "stderr detail", "stderr evidence should be preserved.");

        var missingManagers = await new UniGetUiService(
            new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{\"status\":\"success\"}", "")), temp.Path).GetManagersAsync();
        Assert.IsFalse(missingManagers.Success);
        StringAssert.Contains(missingManagers.Error, "缺少 managers");

        var missingPackages = await new UniGetUiService(
            new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{\"status\":\"success\"}", "")), temp.Path).GetInstalledAsync("winget");
        Assert.IsFalse(missingPackages.Success);
        StringAssert.Contains(missingPackages.Error, "缺少 packages");

        var huge = "{\"running\":false,\"version\":\"2027.1.0\",\"padding\":\"" + new string('x', 30_000) + "\"}";
        var truncated = await new UniGetUiService(
            new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, huge, "")), temp.Path).GetStatusAsync();
        Assert.IsTrue(truncated.Success, truncated.Error);
        Assert.IsTrue(truncated.RawOutput.Length < 20_100, "Raw output must be clipped to keep UI/result payloads bounded.");
        StringAssert.Contains(truncated.RawOutput, "输出已截断");
    }

    [TestMethod]
    public async Task ReadCommands_RejectUnsupportedInputsWithoutInvokingBackend()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner();
        var service = new UniGetUiService(runner, temp.Path);

        var rejected = new (string Name, Func<Task<UniGetUiReadResult<IReadOnlyList<UniGetUiPackageInfo>>>> Call)[]
        {
            ("installed invalid manager", () => service.GetInstalledAsync("winget --force")),
            ("updates invalid manager", () => service.GetUpdatesAsync("scoop;notepad")),
            ("updates case-sensitive manager", () => service.GetUpdatesAsync("Winget")),
            ("search invalid manager", () => service.SearchAsync("bad", "7zip")),
            ("search empty query", () => service.SearchAsync("winget", "   ")),
            ("search option-like query", () => service.SearchAsync("winget", "-foo")),
            ("search control query", () => service.SearchAsync("winget", "a\nb")),
            ("search query too long", () => service.SearchAsync("winget", new string('a', 101))),
            ("search max zero", () => service.SearchAsync("winget", "7zip", 0)),
            ("search max too high", () => service.SearchAsync("winget", "7zip", 51))
        };
        foreach (var item in rejected)
        {
            var result = await item.Call();
            Assert.IsFalse(result.Success, item.Name + " must be rejected before invoking the CLI.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error), item.Name + " must explain rejection.");
        }
        Assert.AreEqual(0, runner.Calls.Count, "Invalid inputs must never reach uniget.exe.");
    }

    [TestMethod]
    public void InputValidators_EnforceFixedManagerWhitelistAndStrictCharacterAllowLists()
    {
        foreach (var manager in new[]
                 {
                     "winget", "scoop", "chocolatey", "powershell", "pwsh", "npm", "pip", "dotnet-tool",
                     "msstore", "uv", "cargo", "vcpkg", "bun", "winps", "installer"
                 })
        {
            Assert.IsTrue(UniGetUiService.IsSupportedManagerId(manager), "Expected supported manager: " + manager);
        }
        foreach (var badManager in new[] { null, "", "Winget", "winget ", "winget --force", "winget;calc", "unknown", "apt\n" })
            Assert.IsFalse(UniGetUiService.IsSupportedManagerId(badManager), "Manager must be rejected: " + badManager);

        foreach (var id in new[] { "Obsidian.Obsidian", "@scope/pkg", "Microsoft.VCRedist.2015+.x64", "a/b", "7zip.7zip" })
            Assert.IsTrue(UniGetUiService.TryValidatePackageId(id, out _), "Expected valid package id: " + id);
        foreach (var id in new[] { null, "", " ", "-x", "--force", "bad id", "a..b", "a/b;calc", "a&b", new string('a', 201) })
            Assert.IsFalse(UniGetUiService.TryValidatePackageId(id, out _), "Package id must be rejected: " + id);

        foreach (var version in new[] { null, "", "1.2.3", "26.02-v1.5.7-R2", "1:2.0~beta+1", new string('1', 100) })
            Assert.IsTrue(UniGetUiService.TryValidateVersion(version, out _), "Expected valid version: " + version);
        foreach (var version in new[] { "1.0 beta", "-1", "1;calc", "1.0\n2", new string('1', 101) })
            Assert.IsFalse(UniGetUiService.TryValidateVersion(version, out _), "Version must be rejected: " + version);

        foreach (var source in new[] { null, "", "WinGet: winget", "https://packages.example/feed", "my source 1" })
            Assert.IsTrue(UniGetUiService.TryValidateSource(source, out _), "Expected valid source: " + source);
        foreach (var source in new[] { "-winget", "bad;source", "bad\nsource", "bad\"quote", new string('s', 121) })
            Assert.IsFalse(UniGetUiService.TryValidateSource(source, out _), "Source must be rejected: " + source);

        foreach (var scope in new[] { null, "", "user", "local", "machine", "global", "Global" })
            Assert.IsTrue(UniGetUiService.TryValidateScope(scope, out _), "Expected valid scope: " + scope);
        foreach (var scope in new[] { "system", "user;calc", "admin", "global " })
            Assert.IsFalse(UniGetUiService.TryValidateScope(scope, out _), "Scope must be rejected: " + scope);

        Assert.IsTrue(UniGetUiService.TryValidateQuery("  7zip  ", out var normalized, out _));
        Assert.AreEqual("7zip", normalized);
        foreach (var query in new[] { null, "", "   ", "-x", "a\nb", new string('q', 101) })
            Assert.IsFalse(UniGetUiService.TryValidateQuery(query, out _, out _), "Query must be rejected: " + query);
    }

    [TestMethod]
    public async Task Install_VerifiedOnlyWhenExitZeroAndInstalledReadbackMatchesIdManagerAndVersion()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)));
        var service = new UniGetUiService(runner, temp.Path);

        var result = await service.InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");

        Assert.AreEqual(UniGetUiVerificationStatus.Verified, result.Verification);
        Assert.IsNull(result.Error);
        StringAssert.Contains(result.Summary, "Obsidian.Obsidian");
        StringAssert.Contains(result.Summary, "1.17.0");
        StringAssert.Contains(result.RawOutput, "op-fixture-1", "Raw install response must be retained as evidence.");
        Assert.AreEqual(0, result.RemainingUpdates.Count);
        Assert.AreEqual(2, runner.Calls.Count, "Install must perform exactly one command plus one read-back.");
        CollectionAssert.AreEqual(
            new[] { "package", "install", "--manager", "winget", "--id", "Obsidian.Obsidian", "--version", "1.17.0", "--wait", "true" },
            runner.Calls[0].Arguments);
        CollectionAssert.AreEqual(
            new[] { "package", "installed", "--manager", "winget" },
            runner.Calls[1].Arguments);
        foreach (var call in runner.Calls)
        {
            Assert.AreEqual(service.CliExecutablePath, call.FileName);
            Assert.AreEqual(service.BundleDirectory, call.WorkingDirectory);
            CollectionAssert.DoesNotContain(call.Arguments, "--skip-hash");
            CollectionAssert.DoesNotContain(call.Arguments, "--force");
            CollectionAssert.DoesNotContain(call.Arguments, "--interactive");
            CollectionAssert.DoesNotContain(call.Arguments, "--elevated");
        }
        Assert.AreEqual(1, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "install"));
    }

    [TestMethod]
    public async Task Install_DerivesVersionFromResponseWhenRequestedVersionOmitted_AndSupportsValidatedOptionalArguments()
    {
        using var temp = new UniGetUiTestTempDirectory();

        var noVersionRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "2.3.4"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "2.3.4", "", "WinGet: winget", "winget", false, false)));
        var noVersionService = new UniGetUiService(noVersionRunner, temp.Path);
        var derived = await noVersionService.InstallAsync("winget", "Obsidian.Obsidian");
        Assert.AreEqual(UniGetUiVerificationStatus.Verified, derived.Verification);
        CollectionAssert.AreEqual(
            new[] { "package", "install", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
            noVersionRunner.Calls[0].Arguments);

        var optionalRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Contoso.Editor", "3.0.0", "winget"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "3.0.0", "", "WinGet: contoso", "winget", false, false)));
        var optionalService = new UniGetUiService(optionalRunner, temp.Path);
        var optional = await optionalService.InstallAsync("winget", "Contoso.Editor", "3.0.0", "WinGet: contoso", "user");
        Assert.AreEqual(UniGetUiVerificationStatus.Verified, optional.Verification);
        CollectionAssert.AreEqual(
            new[]
            {
                "package", "install", "--manager", "winget", "--id", "Contoso.Editor", "--version", "3.0.0",
                "--source", "WinGet: contoso", "--scope", "user", "--wait", "true"
            },
            optionalRunner.Calls[0].Arguments);
        Assert.AreEqual(2, optionalRunner.Calls.Count);
    }

    [TestMethod]
    public async Task Install_ExitZeroWithMissingMismatchedOrUnknownVersionIsUnverified_NeverSuccessFromExitCodeAlone()
    {
        using var temp = new UniGetUiTestTempDirectory();

        var missingRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Other", "Other.App", "1.0.0", "", "WinGet: winget", "winget", false, false)));
        var missing = await new UniGetUiService(missingRunner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, missing.Verification);
        StringAssert.Contains(missing.Error, "未找到");
        Assert.AreEqual(2, missingRunner.Calls.Count);

        var wrongManagerRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "Scoop: main", "scoop", false, false)));
        var wrongManager = await new UniGetUiService(wrongManagerRunner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, wrongManager.Verification, "Matching id from another manager is not proof.");
        StringAssert.Contains(wrongManager.Error, "未找到");

        var mismatchRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.16.2", "", "WinGet: winget", "winget", false, false)));
        var mismatch = await new UniGetUiService(mismatchRunner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, mismatch.Verification);
        StringAssert.Contains(mismatch.Error, "不一致");
        StringAssert.Contains(mismatch.Summary, "1.16.2");
        StringAssert.Contains(mismatch.Summary, "1.17.0");

        var unknownVersionRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", version: null))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)));
        var unknownVersion = await new UniGetUiService(unknownVersionRunner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, unknownVersion.Verification, "No comparable version means no verification.");
        StringAssert.Contains(unknownVersion.Error, "未提供可核对的版本");
        StringAssert.Contains(unknownVersion.Summary, "1.17.0");

        var badReadbackRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(new ProcessOutput(0, "{broken-readback", ""));
        var badReadback = await new UniGetUiService(badReadbackRunner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, badReadback.Verification);
        StringAssert.Contains(badReadback.Error, "无法解析");
        StringAssert.Contains(badReadback.RawOutput, "[回读]");
        StringAssert.Contains(badReadback.RawOutput, "broken-readback");
        Assert.AreEqual(2, badReadbackRunner.Calls.Count);

        var missingArrayRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(new ProcessOutput(0, "{\"status\":\"success\"}", ""));
        var missingArray = await new UniGetUiService(missingArrayRunner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, missingArray.Verification);
        StringAssert.Contains(missingArray.Error, "缺少 packages");
    }

    [TestMethod]
    public async Task Install_CommandFailureErrorStatusMalformedJsonOrTimeoutIsFailedWithoutReadbackOrRetry()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var cases = new (string Name, UniGetUiTestRunner Runner, string ExpectedError)[]
        {
            ("non-zero-exit", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(1, "安装失败：许可未接受", stderr: "installer stderr")), "许可未接受"),
            ("error-status", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(0, "操作被拒绝")), "操作被拒绝"),
            ("malformed-json", new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{broken", "")), "无法解析的 JSON"),
            ("timeout", new UniGetUiTestRunner().EnqueueThrow(new AgentException("PROCESS_TIMEOUT", "simulated timeout")), "超时")
        };

        foreach (var item in cases)
        {
            var result = await new UniGetUiService(item.Runner, temp.Path).InstallAsync("winget", "Obsidian.Obsidian", "1.17.0");
            Assert.AreEqual(UniGetUiVerificationStatus.Failed, result.Verification, item.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error), item.Name + " must expose an error.");
            StringAssert.Contains(result.Error, item.ExpectedError, item.Name);
            Assert.AreEqual(1, item.Runner.Calls.Count, item.Name + " must not read back or retry after a failed install command.");
        }
    }

    [TestMethod]
    public async Task InstallAndUpdate_RejectInvalidArgumentsWithoutCallingBackend()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner();
        var service = new UniGetUiService(runner, temp.Path);

        var invalidInstalls = new (string Name, string Manager, string Id, string? Version, string? Source, string? Scope)[]
        {
            ("manager injection", "winget;calc", "Obsidian.Obsidian", "1.0.0", null, null),
            ("id option injection", "winget", "--force", "1.0.0", null, null),
            ("id traversal", "winget", "a..b", "1.0.0", null, null),
            ("version injection", "winget", "Obsidian.Obsidian", "1.0 beta", null, null),
            ("source injection", "winget", "Obsidian.Obsidian", "1.0.0", "bad;source", null),
            ("scope outside allow-list", "winget", "Obsidian.Obsidian", "1.0.0", null, "system")
        };
        foreach (var item in invalidInstalls)
        {
            var result = await service.InstallAsync(item.Manager, item.Id, item.Version, item.Source, item.Scope);
            Assert.AreEqual(UniGetUiVerificationStatus.Failed, result.Verification, item.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error), item.Name);
        }

        var invalidSingleUpdates = new (string Name, string Manager, string Id, string? TargetVersion)[]
        {
            ("single update manager injection", "winget;calc", "Obsidian.Obsidian", "1.17.0"),
            ("single update id option injection", "winget", "--force", "1.17.0"),
            ("single update id traversal", "winget", "a..b", "1.17.0"),
            ("single update empty target", "winget", "Obsidian.Obsidian", ""),
            ("single update whitespace target", "winget", "Obsidian.Obsidian", "   "),
            ("single update target injection", "winget", "Obsidian.Obsidian", "1.17.0 --force"),
            ("single update target invalid chars", "winget", "Obsidian.Obsidian", "1.0 beta")
        };
        foreach (var item in invalidSingleUpdates)
        {
            var result = await service.UpdatePackageAsync(item.Manager, item.Id, item.TargetVersion!);
            Assert.AreEqual(UniGetUiVerificationStatus.Failed, result.Verification, item.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error), item.Name + " must expose a validation error.");
            Assert.AreEqual(0, result.RemainingUpdates.Count, item.Name);
        }

        var badUpdateManager = await service.UpdateManagerAsync("winget --force", new[] { "Obsidian.Obsidian" });
        Assert.AreEqual(UniGetUiVerificationStatus.Failed, badUpdateManager.Verification);
        var timeoutTooLow = await service.UpdateManagerAsync("winget", new[] { "Obsidian.Obsidian" }, 29);
        Assert.AreEqual(UniGetUiVerificationStatus.Failed, timeoutTooLow.Verification);
        StringAssert.Contains(timeoutTooLow.Error, "30–7200");
        var timeoutTooHigh = await service.UpdateManagerAsync("winget", new[] { "Obsidian.Obsidian" }, 7201);
        Assert.AreEqual(UniGetUiVerificationStatus.Failed, timeoutTooHigh.Verification);
        Assert.AreEqual(0, runner.Calls.Count, "Rejected inputs must never invoke uniget.exe.");
    }

    [TestMethod]
    public async Task UpdatePackage_UsesFixedSinglePackageCommandThenVerifiesInstalledVersionAndDisappearance()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Other", "Other.App", "1.0.0", "", "WinGet: winget", "winget", false, false),
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Other App", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
        var service = new UniGetUiService(runner, temp.Path);

        var result = await service.UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");

        Assert.AreEqual(UniGetUiVerificationStatus.Verified, result.Verification, result.Error);
        Assert.IsNull(result.Error);
        StringAssert.Contains(result.Summary, "单包升级并已回读核验");
        StringAssert.Contains(result.Summary, "Obsidian（Obsidian.Obsidian）");
        StringAssert.Contains(result.Summary, "已升级至 1.17.0");
        StringAssert.Contains(result.Summary, "其他剩余 1 项未动");
        Assert.AreEqual(1, result.RemainingUpdates.Count);
        Assert.AreEqual("Other.App", result.RemainingUpdates[0].Id);
        Assert.AreEqual(3, runner.Calls.Count, "Single-package update must issue one fixed update command, then installed and updates read-backs.");
        CollectionAssert.AreEqual(
            new[] { "package", "update", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
            runner.Calls[0].Arguments);
        Assert.AreEqual(TimeSpan.FromMinutes(6), runner.Calls[0].Timeout, "Process timeout must cover the official CLI wait limit with buffer.");
        CollectionAssert.AreEqual(new[] { "package", "installed", "--manager", "winget" }, runner.Calls[1].Arguments);
        CollectionAssert.AreEqual(new[] { "package", "updates", "--manager", "winget", "--refresh" }, runner.Calls[2].Arguments);
        StringAssert.Contains(result.RawOutput, "[回读]");
        foreach (var call in runner.Calls)
        {
            foreach (var forbidden in new[]
            {
                "--version", "--source", "--scope", "--skip-hash", "--force", "--interactive", "--elevated",
                "update-manager", "update-all", "uninstall"
            })
                CollectionAssert.DoesNotContain(call.Arguments, forbidden);
            Assert.AreEqual(service.CliExecutablePath, call.FileName);
            Assert.AreEqual(service.BundleDirectory, call.WorkingDirectory);
        }
        Assert.AreEqual(1, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update"),
            "Single-package update must be submitted exactly once, without automatic retry.");
        Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update-manager"));
    }

    [TestMethod]
    public async Task UpdatePackage_TrimsTargetAndInstalledVersionAndMatchesIdentityCaseInsensitively()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdatePackageOutput("OBSIDIAN.OBSIDIAN", "1.17.0", manager: "WINGET"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "OBSIDIAN.OBSIDIAN", " 1.17.0 ", "", "WinGet: winget", "WINGET", false, false)))
            .Enqueue(UniGetUiFixtures.UpdatesOutput());
        var service = new UniGetUiService(runner, temp.Path);

        var result = await service.UpdatePackageAsync("winget", "Obsidian.Obsidian", " 1.17.0 ");

        Assert.AreEqual(UniGetUiVerificationStatus.Verified, result.Verification, result.Error);
        Assert.IsNull(result.Error);
        Assert.AreEqual(0, result.RemainingUpdates.Count);
        StringAssert.Contains(result.Summary, "OBSIDIAN.OBSIDIAN");
        StringAssert.Contains(result.Summary, "已升级至 1.17.0");
        StringAssert.Contains(result.Summary, "其他剩余 0 项未动");
        Assert.AreEqual(3, runner.Calls.Count);
        CollectionAssert.AreEqual(
            new[] { "package", "update", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
            runner.Calls[0].Arguments,
            "Expected target version is trimmed for validation/read-back; it must never be passed as --version.");
    }

    [TestMethod]
    public async Task UpdatePackage_InstalledVersionMismatchOrMissingIdentityIsUnverified_NeverRetried()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var scenarios = new (string Name, UniGetUiTestRunner Runner, string ExpectedSummary, string ExpectedError)[]
        {
            (
                "installed-version-old",
                new UniGetUiTestRunner()
                    .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
                    .Enqueue(UniGetUiFixtures.PackagesOutput(
                        UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.16.2", "", "WinGet: winget", "winget", false, false)))
                    .Enqueue(UniGetUiFixtures.UpdatesOutput(
                        UniGetUiFixtures.Package("Other App", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false))),
                "回读已安装版本为 1.16.2，与目标新版本 1.17.0 不一致",
                "不一致"
            ),
            (
                "installed-wrong-manager",
                new UniGetUiTestRunner()
                    .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
                    .Enqueue(UniGetUiFixtures.PackagesOutput(
                        UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "Scoop: main", "scoop", false, false)))
                    .Enqueue(UniGetUiFixtures.UpdatesOutput()),
                "回读已安装列表未找到 Obsidian.Obsidian",
                "未找到"
            ),
            (
                "installed-wrong-id",
                new UniGetUiTestRunner()
                    .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
                    .Enqueue(UniGetUiFixtures.PackagesOutput(
                        UniGetUiFixtures.Package("Different", "Different.App", "1.17.0", "", "WinGet: winget", "winget", false, false)))
                    .Enqueue(UniGetUiFixtures.UpdatesOutput()),
                "回读已安装列表未找到 Obsidian.Obsidian",
                "未找到"
            )
        };

        foreach (var item in scenarios)
        {
            var result = await new UniGetUiService(item.Runner, temp.Path).UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");
            Assert.AreEqual(UniGetUiVerificationStatus.Unverified, result.Verification, item.Name);
            Assert.IsNotNull(result.Error, item.Name + " must expose the verification problem.");
            StringAssert.Contains(result.Error, item.ExpectedError, item.Name);
            StringAssert.Contains(result.Summary, item.ExpectedSummary, item.Name);
            StringAssert.Contains(result.Summary, "结果未验证，不自动重试", item.Name);
            StringAssert.Contains(result.RawOutput, "[回读]", item.Name);
            Assert.AreEqual(3, item.Runner.Calls.Count, item.Name + " must read back both lists and never retry.");
            Assert.AreEqual(1, item.Runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update"),
                item.Name + " update must run at most once.");
        }
    }

    [TestMethod]
    public async Task UpdatePackage_StillListedOrEitherReadbackFailureIsUnverifiedWithEvidence()
    {
        using var temp = new UniGetUiTestTempDirectory();

        var stillRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Other App", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
        var still = await new UniGetUiService(stillRunner, temp.Path).UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, still.Verification, "A target still listed as upgradable must not be Verified even if the installed version matches.");
        Assert.IsNotNull(still.Error);
        StringAssert.Contains(still.Error, "仍出现在刷新后的可升级列表");
        StringAssert.Contains(still.Summary, "刷新后的可升级列表仍包含 Obsidian（Obsidian.Obsidian）");
        StringAssert.Contains(still.Summary, "结果未验证，不自动重试");
        Assert.AreEqual(2, still.RemainingUpdates.Count);
        Assert.AreEqual("Obsidian.Obsidian", still.RemainingUpdates[0].Id);
        Assert.AreEqual("Other.App", still.RemainingUpdates[1].Id);
        StringAssert.Contains(still.RawOutput, "[回读]");
        Assert.AreEqual(3, stillRunner.Calls.Count, "Unverified read-back still performs only one update command and no automatic retry.");
        Assert.AreEqual(1, stillRunner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update"));

        var installedBrokenRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(new ProcessOutput(0, "{broken-installed-readback", ""))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Other App", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
        var installedBroken = await new UniGetUiService(installedBrokenRunner, temp.Path).UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, installedBroken.Verification);
        Assert.IsNotNull(installedBroken.Error);
        StringAssert.Contains(installedBroken.Error, "已安装列表");
        StringAssert.Contains(installedBroken.Error, "无法解析");
        StringAssert.Contains(installedBroken.Summary, "无法回读已安装列表");
        StringAssert.Contains(installedBroken.Summary, "不自动重试");
        Assert.AreEqual(1, installedBroken.RemainingUpdates.Count, "Successful updates read-back should still be exposed as evidence.");
        Assert.AreEqual("Other.App", installedBroken.RemainingUpdates[0].Id);
        StringAssert.Contains(installedBroken.RawOutput, "broken-installed-readback");
        StringAssert.Contains(installedBroken.RawOutput, "[回读]");
        StringAssert.Contains(installedBroken.RawOutput, "Other.App");
        Assert.AreEqual(3, installedBrokenRunner.Calls.Count);

        var updatesBrokenRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "1.17.0"))
            .Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)))
            .Enqueue(new ProcessOutput(0, "{broken-updates-readback", ""));
        var updatesBroken = await new UniGetUiService(updatesBrokenRunner, temp.Path).UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, updatesBroken.Verification);
        Assert.IsNotNull(updatesBroken.Error);
        StringAssert.Contains(updatesBroken.Error, "可升级列表");
        StringAssert.Contains(updatesBroken.Error, "无法解析");
        StringAssert.Contains(updatesBroken.Summary, "无法重新查询该管理器的可升级列表");
        StringAssert.Contains(updatesBroken.Summary, "不自动重试");
        Assert.AreEqual(0, updatesBroken.RemainingUpdates.Count);
        StringAssert.Contains(updatesBroken.RawOutput, "broken-updates-readback");
        StringAssert.Contains(updatesBroken.RawOutput, "[回读]");
        Assert.AreEqual(3, updatesBrokenRunner.Calls.Count);
    }

    [TestMethod]
    public async Task UpdatePackage_ExplicitFailureIsFailed_WhileTimeoutOrTimeoutMessageIsUnverifiedWithoutReadbackOrRetry()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var failures = new (string Name, UniGetUiTestRunner Runner, string ExpectedError)[]
        {
            ("non-zero-exit", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(1, "单包升级失败：fixture-denied")), "fixture-denied"),
            ("error-status", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(0, "update rejected")), "update rejected"),
            ("malformed-json", new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{broken", "")), "无法解析的 JSON")
        };
        foreach (var item in failures)
        {
            var result = await new UniGetUiService(item.Runner, temp.Path).UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");
            Assert.AreEqual(UniGetUiVerificationStatus.Failed, result.Verification, item.Name);
            Assert.IsNotNull(result.Error);
            StringAssert.Contains(result.Error, item.ExpectedError, item.Name);
            Assert.AreEqual(0, result.RemainingUpdates.Count, item.Name);
            Assert.AreEqual(1, item.Runner.Calls.Count, item.Name + " must not read back or retry after explicit failure.");
            CollectionAssert.AreEqual(
                new[] { "package", "update", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
                item.Runner.Calls[0].Arguments);
        }

        var timeouts = new (string Name, UniGetUiTestRunner Runner, string ExpectedError)[]
        {
            ("process-timeout", new UniGetUiTestRunner().EnqueueThrow(new AgentException("PROCESS_TIMEOUT", "simulated timeout")), "超时"),
            ("status-timeout-message", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(0, "The operation timed out after 300 seconds")), "timed out"),
            ("stderr-timeout-exit", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(1, "", stderr: "request timeout")), "timeout")
        };
        foreach (var item in timeouts)
        {
            var result = await new UniGetUiService(item.Runner, temp.Path).UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0");
            Assert.AreEqual(UniGetUiVerificationStatus.Unverified, result.Verification, item.Name + " timeout must be Unverified, never Failed as a definite outcome.");
            Assert.IsNotNull(result.Error);
            StringAssert.Contains(result.Error, item.ExpectedError, item.Name);
            StringAssert.Contains(result.Summary, "可能仍在后台运行", item.Name);
            StringAssert.Contains(result.Summary, "结果未验证", item.Name);
            StringAssert.Contains(result.Summary, "不会自动重试", item.Name);
            Assert.AreEqual(0, result.RemainingUpdates.Count, item.Name);
            Assert.AreEqual(1, item.Runner.Calls.Count, item.Name + " must not read back or retry after timeout.");
            Assert.AreEqual(1, item.Runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update"),
                item.Name + " must submit the update at most once.");
        }
    }

    [TestMethod]
    public async Task GetUpdatesAsync_UsesOfficialUpdatesArray_AndRejectsMisnamedPackageArrays()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "2.0.0", "2.1.0", "WinGet: contoso", "winget", true, true, "user")));
        var service = new UniGetUiService(runner, temp.Path);

        var official = await service.GetUpdatesAsync("winget", refresh: false);

        Assert.IsTrue(official.Success, official.Error);
        Assert.IsNotNull(official.Data);
        Assert.AreEqual(1, official.Data!.Count);
        Assert.AreEqual("Contoso Editor", official.Data[0].Name);
        Assert.AreEqual("Contoso.Editor", official.Data[0].Id);
        Assert.AreEqual("2.0.0", official.Data[0].Version);
        Assert.AreEqual("2.1.0", official.Data[0].NewVersion);
        Assert.AreEqual("WinGet: contoso", official.Data[0].Source);
        Assert.AreEqual("winget", official.Data[0].Manager);
        Assert.IsTrue(official.Data[0].IsUpgradable);
        Assert.IsTrue(official.Data[0].SystemRestartPending);
        CollectionAssert.AreEqual(new[] { "package", "updates", "--manager", "winget" }, runner.Calls[0].Arguments);

        var legacy = await new UniGetUiService(
            new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Legacy App", "Legacy.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false))),
            temp.Path).GetUpdatesAsync("winget");
        Assert.IsFalse(legacy.Success, "package updates must use the official updates array, not packages.");
        Assert.IsNull(legacy.Data);
        StringAssert.Contains(legacy.Error, "缺少 updates 列表");

        var wrongArrayForInstalled = await new UniGetUiService(
            new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Wrong Array", "Wrong.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false))),
            temp.Path).GetInstalledAsync("winget");
        Assert.IsFalse(wrongArrayForInstalled.Success, "installed packages must continue to require the packages array.");
        Assert.IsNull(wrongArrayForInstalled.Data);
        StringAssert.Contains(wrongArrayForInstalled.Error, "缺少 packages 列表");
    }

    [TestMethod]
    public async Task UpdateManager_UsesFixedUpdateManagerCommandThenRefreshesAndVerifiesExpectedTargets()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdateManagerOutput(queued: 2, succeeded: 2))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Other App", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
        var service = new UniGetUiService(runner, temp.Path);

        var result = await service.UpdateManagerAsync("winget", new[] { "Obsidian.Obsidian", "Contoso.Editor" });

        Assert.AreEqual(UniGetUiVerificationStatus.Verified, result.Verification, result.Error);
        Assert.IsNull(result.Error);
        StringAssert.Contains(result.Summary, "另有 1 个其他可升级项");
        Assert.AreEqual(1, result.RemainingUpdates.Count);
        Assert.AreEqual("Other.App", result.RemainingUpdates[0].Id);
        Assert.AreEqual(2, runner.Calls.Count, "Update must perform exactly one update-manager command plus one refresh read-back.");
        CollectionAssert.AreEqual(
            new[] { "package", "update-manager", "--manager", "winget", "--wait", "true", "--timeout", "3600" },
            runner.Calls[0].Arguments);
        CollectionAssert.AreEqual(
            new[] { "package", "updates", "--manager", "winget", "--refresh" },
            runner.Calls[1].Arguments);
        Assert.AreEqual(TimeSpan.FromSeconds(3720), runner.Calls[0].Timeout, "Process timeout must exceed the official --timeout value.");
        StringAssert.Contains(result.RawOutput, "[回读]");
        Assert.AreEqual(1, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update-manager"));
        Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "uninstall"));
    }

    [TestMethod]
    public async Task UpdateManager_WithoutExpectedIdsRequiresEmptyRemainingListForVerified()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var emptyRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdateManagerOutput(queued: 2, succeeded: 2))
            .Enqueue(UniGetUiFixtures.UpdatesOutput());
        var verified = await new UniGetUiService(emptyRunner, temp.Path).UpdateManagerAsync("winget");
        Assert.AreEqual(UniGetUiVerificationStatus.Verified, verified.Verification, verified.Error);
        Assert.AreEqual(0, verified.RemainingUpdates.Count);
        StringAssert.Contains(verified.Summary, "已无可用更新");

        var nonEmptyRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdateManagerOutput(queued: 1, succeeded: 1))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "2.0.0", "2.1.0", "WinGet: contoso", "winget", true, false)));
        var unverified = await new UniGetUiService(nonEmptyRunner, temp.Path).UpdateManagerAsync("winget");
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, unverified.Verification);
        StringAssert.Contains(unverified.Error, "回读仍存在可升级项");
        Assert.AreEqual(1, unverified.RemainingUpdates.Count);
        StringAssert.Contains(unverified.Summary, "仍有 1 个可升级项");
        Assert.AreEqual(2, nonEmptyRunner.Calls.Count);

        var blankIdsRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdateManagerOutput(queued: 1, succeeded: 1))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "2.0.0", "2.1.0", "WinGet: contoso", "winget", true, false)));
        var blankIds = await new UniGetUiService(blankIdsRunner, temp.Path).UpdateManagerAsync("winget", new[] { "", "   " });
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, blankIds.Verification, "Blank expected IDs must not make an unverified refresh appear verified.");
        StringAssert.Contains(blankIds.Error, "回读仍存在可升级项");
        Assert.AreEqual(1, blankIds.RemainingUpdates.Count);
    }

    [TestMethod]
    public async Task UpdateManager_RemainingTargetsOrFailedReadbackIsUnverified_NeverRetried()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var stillRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdateManagerOutput(queued: 2, succeeded: 2))
            .Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.16.2", "1.17.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Other App", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
        var still = await new UniGetUiService(stillRunner, temp.Path).UpdateManagerAsync("winget", new[] { "Obsidian.Obsidian" });
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, still.Verification);
        StringAssert.Contains(still.Error, "仍有目标可升级");
        StringAssert.Contains(still.Summary, "Obsidian.Obsidian");
        Assert.AreEqual(2, still.RemainingUpdates.Count);
        Assert.AreEqual(2, stillRunner.Calls.Count, "An Unverified update must not be retried automatically.");
        Assert.AreEqual(1, stillRunner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "package" && c.Arguments[1] == "update-manager"));

        var badReadbackRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.UpdateManagerOutput())
            .Enqueue(new ProcessOutput(0, "{broken-update-readback", ""));
        var badReadback = await new UniGetUiService(badReadbackRunner, temp.Path).UpdateManagerAsync("winget", new[] { "Obsidian.Obsidian" });
        Assert.AreEqual(UniGetUiVerificationStatus.Unverified, badReadback.Verification);
        StringAssert.Contains(badReadback.Error, "无法解析");
        StringAssert.Contains(badReadback.RawOutput, "[回读]");
        Assert.AreEqual(0, badReadback.RemainingUpdates.Count);
        Assert.AreEqual(2, badReadbackRunner.Calls.Count);
    }

    [TestMethod]
    public async Task UpdateManager_CommandFailureErrorStatusMalformedJsonOrTimeoutIsFailedWithoutReadbackOrRetry()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var cases = new (string Name, UniGetUiTestRunner Runner, string ExpectedError)[]
        {
            ("non-zero-exit", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(1, "升级失败：管理器不可用")), "升级失败：管理器不可用"),
            ("error-status", new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.ErrorOutput(0, "update rejected")), "update rejected"),
            ("malformed-json", new UniGetUiTestRunner().Enqueue(new ProcessOutput(0, "{broken", "")), "无法解析的 JSON"),
            ("timeout", new UniGetUiTestRunner().EnqueueThrow(new AgentException("PROCESS_TIMEOUT", "simulated timeout")), "超时")
        };

        foreach (var item in cases)
        {
            var result = await new UniGetUiService(item.Runner, temp.Path).UpdateManagerAsync("winget", new[] { "Obsidian.Obsidian" });
            Assert.AreEqual(UniGetUiVerificationStatus.Failed, result.Verification, item.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error), item.Name + " must expose an error.");
            StringAssert.Contains(result.Error, item.ExpectedError, item.Name);
            Assert.AreEqual(1, item.Runner.Calls.Count, item.Name + " must not refresh or retry after a failed update command.");
        }
    }

    [TestMethod]
    public async Task Cancellation_IsPropagatedInsteadOfMappedToToolError()
    {
        using var temp = new UniGetUiTestTempDirectory();
        var runner = new UniGetUiTestRunner();
        var service = new UniGetUiService(runner, temp.Path);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => service.GetStatusAsync(cts.Token));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => service.UpdatePackageAsync("winget", "Obsidian.Obsidian", "1.17.0", cts.Token));
        Assert.AreEqual(0, runner.Calls.Count, "A canceled request must not invoke uniget.exe.");
    }
}

[TestClass]
public sealed class UniGetUiSessionManagerTests
{
    [TestMethod]
    public async Task Session_ReusesExistingExternalSession_AndDisposeNeverStopsIt()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
        var service = new UniGetUiService(runner, temp.Path);
        var starterCalls = 0;
        var created = new List<UniGetUiTestProcess>();
        var session = new UniGetUiSessionManager(service, _ =>
        {
            starterCalls++;
            var p = new UniGetUiTestProcess();
            created.Add(p);
            return p;
        }, pollDelay: TimeSpan.Zero);

        Assert.IsTrue(session.IsBundlePresent);
        Assert.AreEqual(service.BundleDirectory, session.BackendDirectory);
        var result = await session.EnsureRunningAsync();

        Assert.IsTrue(result.Ready, result.Error);
        Assert.IsFalse(result.StartedByUs);
        Assert.IsTrue(result.ReusedExternal);
        Assert.AreEqual("2027.1.0", result.Version);
        StringAssert.Contains(result.StatusText, "现有的 UniGetUI 后端会话");
        StringAssert.Contains(result.StatusText, "退出时不会关闭它");
        Assert.AreEqual(0, starterCalls, "An existing external session must be reused without launching another process.");
        Assert.AreEqual(0, created.Count);
        Assert.IsFalse(session.HasOwnedProcess);
        Assert.AreEqual(1, runner.Calls.Count);
        CollectionAssert.AreEqual(new[] { "status" }, runner.Calls[0].Arguments);

        session.Dispose();
        session.Dispose();
        Assert.AreEqual(0, created.Count);
        Assert.AreEqual(1, runner.Calls.Count, "Dispose must not call app quit or any CLI command.");
    }

    [TestMethod]
    public async Task Session_StartsBundledGuiHeadlessWithFixedProcessStartInfo_ThenDisposesOnlyOwnProcess()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"))
            .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
        var service = new UniGetUiService(runner, temp.Path);
        var starterCalls = 0;
        ProcessStartInfo? captured = null;
        var process = new UniGetUiTestProcess();
        var session = new UniGetUiSessionManager(service, psi =>
        {
            starterCalls++;
            captured = psi;
            return process;
        }, startupAttempts: 5, pollDelay: TimeSpan.Zero);

        var result = await session.EnsureRunningAsync();

        Assert.IsTrue(result.Ready, result.Error);
        Assert.IsTrue(result.StartedByUs);
        Assert.IsFalse(result.ReusedExternal);
        Assert.AreEqual("2027.1.0", result.Version);
        StringAssert.Contains(result.StatusText, "已启动内置 UniGetUI 后端");
        Assert.AreEqual(1, starterCalls);
        Assert.IsNotNull(captured);
        Assert.AreEqual(service.GuiExecutablePath, captured!.FileName);
        Assert.AreEqual(service.BundleDirectory, captured.WorkingDirectory);
        Assert.IsFalse(captured.UseShellExecute, "Headless backend must never be launched through a shell.");
        Assert.IsTrue(captured.CreateNoWindow);
        CollectionAssert.AreEqual(new[] { "--headless" }, captured.ArgumentList.ToArray(), "Only the fixed headless argument may be supplied.");
        Assert.AreEqual(0, captured.Arguments.Length);
        Assert.IsTrue(session.HasOwnedProcess);
        Assert.AreEqual(2, runner.Calls.Count, "Status before launch plus polling status after launch.");
        Assert.AreEqual(0, process.StopCalls, "A running owned process must not be stopped early.");
        StringAssert.Contains(runner.Calls[0].Arguments[0], "status");
        CollectionAssert.AreEqual(new[] { "status" }, runner.Calls[1].Arguments);
        Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "app" && c.Arguments[1] == "quit"),
            "Lifecycle must not use app quit, which could close an external user session.");

        var second = await session.EnsureRunningAsync();
        Assert.IsTrue(second.Ready, second.Error);
        Assert.IsTrue(second.StartedByUs, "A still-running self-started process is recognized as ours.");
        Assert.IsFalse(second.ReusedExternal);
        Assert.AreEqual(1, starterCalls, "EnsureRunning must reuse our own running process without starting another.");
        Assert.AreEqual(3, runner.Calls.Count);
        Assert.AreEqual(0, process.StopCalls);

        session.Dispose();
        Assert.AreEqual(1, process.StopCalls, "Dispose must stop the owned UniGetUI process once.");
        Assert.AreEqual(1, process.DisposeCalls, "Dispose must release the owned process handle once.");
        Assert.IsFalse(session.HasOwnedProcess);
        Assert.AreEqual(1, starterCalls);
        Assert.AreEqual(0, createdQuitCalls(runner), "No global app quit or extra CLI command on dispose.");

        session.Dispose();
        Assert.AreEqual(1, process.StopCalls, "Dispose must be idempotent.");
        Assert.AreEqual(1, process.DisposeCalls);
    }

    [TestMethod]
    public async Task Session_MissingBundle_FailsInChineseWithoutStartingOrCallingAnything()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle(includeGui: false);
        var runner = new UniGetUiTestRunner();
        var service = new UniGetUiService(runner, temp.Path);
        var starterCalls = 0;
        using var session = new UniGetUiSessionManager(service, _ =>
        {
            starterCalls++;
            return new UniGetUiTestProcess();
        }, pollDelay: TimeSpan.Zero);

        Assert.IsFalse(session.IsBundlePresent);
        var result = await session.EnsureRunningAsync();

        Assert.IsFalse(result.Ready);
        Assert.IsFalse(result.StartedByUs);
        Assert.IsFalse(result.ReusedExternal);
        Assert.AreEqual(string.Empty, result.Version);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
        StringAssert.Contains(result.Error, "未找到内置 UniGetUI 聚合后端");
        StringAssert.Contains(result.Error, "不会运行 PATH 上的其他程序");
        Assert.IsFalse(result.Error!.Contains("C:\\", StringComparison.Ordinal), "Error must not reveal absolute machine paths.");
        Assert.AreEqual(0, starterCalls, "Missing bundle must never fall back to PATH or any starter.");
        Assert.AreEqual(0, runner.Calls.Count, "Missing bundle must fail before running a CLI command.");
        Assert.IsFalse(session.HasOwnedProcess);
    }

    [TestMethod]
    public async Task Session_StarterFailureOrNullHandle_FailsCleanlyWithoutOwnedProcess()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var service = new UniGetUiService(new UniGetUiTestRunner(), temp.Path);

        var thrownRunner = new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.StatusOutput(false));
        var throwingSession = new UniGetUiSessionManager(new UniGetUiService(thrownRunner, temp.Path),
            _ => throw new Win32Exception("simulated access denied"), pollDelay: TimeSpan.Zero);
        var thrown = await throwingSession.EnsureRunningAsync();
        Assert.IsFalse(thrown.Ready);
        Assert.IsFalse(thrown.StartedByUs);
        Assert.IsFalse(thrown.ReusedExternal);
        StringAssert.Contains(thrown.Error, "启动失败");
        StringAssert.Contains(thrown.Error, "simulated access denied");
        Assert.IsFalse(throwingSession.HasOwnedProcess);
        Assert.AreEqual(1, thrownRunner.Calls.Count, "No polling after the process failed to start.");
        throwingSession.Dispose();

        var nullRunner = new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.StatusOutput(false));
        var nullSession = new UniGetUiSessionManager(new UniGetUiService(nullRunner, temp.Path),
            _ => null!, pollDelay: TimeSpan.Zero);
        var nullResult = await nullSession.EnsureRunningAsync();
        Assert.IsFalse(nullResult.Ready);
        StringAssert.Contains(nullResult.Error, "未获得进程句柄");
        Assert.IsFalse(nullSession.HasOwnedProcess);
        Assert.AreEqual(1, nullRunner.Calls.Count);
        nullSession.Dispose();
        Assert.AreEqual(0, nullRunner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "app"));
    }

    [TestMethod]
    public async Task Session_ProcessExitsEarly_FailsDisposesHandleAndDoesNotPollOrStopAgain()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.StatusOutput(false));
        var service = new UniGetUiService(runner, temp.Path);
        var process = new UniGetUiTestProcess { HasExited = true };
        var starterCalls = 0;
        var session = new UniGetUiSessionManager(service, _ =>
        {
            starterCalls++;
            return process;
        }, startupAttempts: 3, pollDelay: TimeSpan.Zero);

        var result = await session.EnsureRunningAsync();

        Assert.IsFalse(result.Ready);
        StringAssert.Contains(result.Error, "提前退出");
        Assert.IsFalse(session.HasOwnedProcess);
        Assert.AreEqual(1, starterCalls);
        Assert.AreEqual(1, runner.Calls.Count, "An exited process is detected before another status poll.");
        Assert.AreEqual(0, process.StopCalls, "An already-exited process must not be killed again.");
        Assert.AreEqual(1, process.DisposeCalls, "The exited owned handle must still be released.");
        session.Dispose();
        Assert.AreEqual(1, process.DisposeCalls, "Dispose remains idempotent after cleanup.");
        Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "app"));
    }

    [TestMethod]
    public async Task Session_StatusNeverReadyAfterStartupTimeout_StopsAndDisposesOwnedProcessOnly()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue(UniGetUiFixtures.StatusOutput(false));
        var service = new UniGetUiService(runner, temp.Path);
        var process = new UniGetUiTestProcess();
        var starterCalls = 0;
        var session = new UniGetUiSessionManager(service, _ =>
        {
            starterCalls++;
            return process;
        }, startupAttempts: 3, pollDelay: TimeSpan.Zero);

        var result = await session.EnsureRunningAsync();

        Assert.IsFalse(result.Ready);
        StringAssert.Contains(result.Error, "限定时间内没有响应");
        StringAssert.Contains(result.Error, "未执行任何安装或升级");
        Assert.AreEqual(1, starterCalls);
        Assert.AreEqual(4, runner.Calls.Count, "One initial status plus one poll per startup attempt.");
        Assert.AreEqual(1, process.StopCalls);
        Assert.AreEqual(1, process.DisposeCalls);
        Assert.IsFalse(session.HasOwnedProcess);
        session.Dispose();
        Assert.AreEqual(1, process.StopCalls);
        Assert.AreEqual(1, process.DisposeCalls);
        Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "app" && c.Arguments[1] == "quit"));
    }

    [TestMethod]
    public async Task Session_CancellationBeforeOrAfterOwnedStart_PropagatesAndCleansUpOnlyOwnedProcess()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();

        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        var preRunner = new UniGetUiTestRunner();
        var preStarterCalls = 0;
        using (var preSession = new UniGetUiSessionManager(new UniGetUiService(preRunner, temp.Path), _ =>
               {
                   preStarterCalls++;
                   return new UniGetUiTestProcess();
               }, pollDelay: TimeSpan.Zero))
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => preSession.EnsureRunningAsync(preCanceled.Token));
            Assert.AreEqual(0, preRunner.Calls.Count);
            Assert.AreEqual(0, preStarterCalls);
            Assert.IsFalse(preSession.HasOwnedProcess);
        }

        using var during = new CancellationTokenSource();
        var process = new UniGetUiTestProcess();
        var duringRunner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue((_, _) =>
            {
                during.Cancel();
                return Task.FromResult(UniGetUiFixtures.StatusOutput(false));
            });
        var duringStarterCalls = 0;
        var duringSession = new UniGetUiSessionManager(new UniGetUiService(duringRunner, temp.Path), _ =>
        {
            duringStarterCalls++;
            return process;
        }, startupAttempts: 10, pollDelay: TimeSpan.Zero);
        await Assert.ThrowsAsync<OperationCanceledException>(() => duringSession.EnsureRunningAsync(during.Token));
        Assert.AreEqual(1, duringStarterCalls);
        Assert.AreEqual(2, duringRunner.Calls.Count, "Initial status plus one poll; cancellation during that poll prevents the next delay.");
        Assert.AreEqual(1, process.StopCalls, "Cancellation after launching our own process must stop that owned process.");
        Assert.AreEqual(1, process.DisposeCalls);
        Assert.IsFalse(duringSession.HasOwnedProcess);
        duringSession.Dispose();
        Assert.AreEqual(1, process.StopCalls, "Dispose after canceled startup must not stop twice.");
        Assert.AreEqual(1, process.DisposeCalls);
        Assert.AreEqual(0, duringRunner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "app"));
    }

    [TestMethod]
    public async Task Session_DisposeDuringStarter_StopsNewlyStartedProcessAndLeavesNoOwnedHandle()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner().Enqueue(UniGetUiFixtures.StatusOutput(false));
        var process = new UniGetUiTestProcess();
        UniGetUiSessionManager? session = null;
        session = new UniGetUiSessionManager(new UniGetUiService(runner, temp.Path), _ =>
        {
            session!.Dispose();
            return process;
        }, startupAttempts: 2, pollDelay: TimeSpan.Zero);

        var result = await session.EnsureRunningAsync();

        Assert.IsFalse(result.Ready, "A session disposed while starting must not report ready.");
        StringAssert.Contains(result.Error, "启动期间已释放");
        Assert.AreEqual(1, process.StopCalls, "A process returned by the starter after disposal must be stopped immediately.");
        Assert.AreEqual(1, process.DisposeCalls);
        Assert.IsFalse(session.HasOwnedProcess);
        Assert.AreEqual(1, runner.Calls.Count, "No polling after the manager was disposed during start.");
        session.Dispose();
        Assert.AreEqual(1, process.StopCalls);
        Assert.AreEqual(1, process.DisposeCalls);
    }

    [TestMethod]
    public async Task Session_OwnProcessAliveButBackendNotRunning_StopsOldBeforeStartingReplacement()
    {
        using var temp = new UniGetUiTestTempDirectory();
        temp.WriteBundle();
        var runner = new UniGetUiTestRunner()
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"))
            .Enqueue(UniGetUiFixtures.StatusOutput(false))
            .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
        var first = new UniGetUiTestProcess();
        var second = new UniGetUiTestProcess();
        var starterCalls = 0;
        var session = new UniGetUiSessionManager(new UniGetUiService(runner, temp.Path), _ =>
        {
            starterCalls++;
            return starterCalls == 1 ? first : second;
        }, startupAttempts: 3, pollDelay: TimeSpan.Zero);

        var initial = await session.EnsureRunningAsync();
        Assert.IsTrue(initial.Ready, initial.Error);
        Assert.IsTrue(initial.StartedByUs);
        Assert.AreEqual(1, starterCalls);
        Assert.IsFalse(first.HasExited);
        Assert.AreEqual(0, first.StopCalls);

        var restarted = await session.EnsureRunningAsync();

        Assert.IsTrue(restarted.Ready, restarted.Error);
        Assert.IsTrue(restarted.StartedByUs);
        Assert.AreEqual(2, starterCalls);
        Assert.AreEqual(1, first.StopCalls, "A stale live process owned by this session must be stopped before replacing it.");
        Assert.AreEqual(1, first.DisposeCalls, "The replaced handle must be disposed so it cannot leak.");
        Assert.AreEqual(0, second.StopCalls, "The new process remains owned while running.");
        Assert.IsTrue(session.HasOwnedProcess);
        Assert.AreEqual(4, runner.Calls.Count);

        session.Dispose();
        Assert.AreEqual(1, second.StopCalls, "Dispose stops only the current owned replacement.");
        Assert.AreEqual(1, second.DisposeCalls);
        Assert.AreEqual(1, first.StopCalls, "The replaced process is not stopped again.");
        Assert.IsFalse(session.HasOwnedProcess);
    }

    private static int createdQuitCalls(UniGetUiTestRunner runner) =>
        runner.Calls.Count(c => c.Arguments.Length >= 2 && c.Arguments[0] == "app" && c.Arguments[1] == "quit");
}

[TestClass]
public sealed class OriginalUniGetUiDialogTests
{
    private const string OriginalAssemblyName = "BCUninstaller.dll";
    private const string SafeNamespace = "BulkCrapUninstaller.SafeOperations.";
    private static readonly Lazy<Assembly> OriginalAssembly = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, OriginalAssemblyName);
        Assert.IsTrue(File.Exists(path), "Build the original BulkCrapUninstaller project before running these tests: " + path);
        return Assembly.LoadFrom(path);
    });

    [TestMethod]
    public void Dialog_BundleMissing_IsChineseDefaultTabExplainsReasonDisablesBackendActionsAndNeverCallsRunner()
    {
        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            var runner = new UniGetUiTestRunner();
            var service = new UniGetUiService(runner, Path.Combine(temp.Path, "missing-bundle"));
            var runtime = Runtime(temp.Path, runner);
            var starterCalls = 0;
            using var session = new UniGetUiSessionManager(service, _ =>
            {
                starterCalls++;
                return new UniGetUiTestProcess();
            }, startupAttempts: 2, pollDelay: TimeSpan.Zero);
            using var form = CreateDialog(runtime, service, session, (_, _) => true);
            form.CreateControl();
            LayoutEverything(form);

            StringAssert.Contains(form.Text, "安装与升级");
            StringAssert.Contains(form.AccessibleName, "安装与升级");
            var tabs = Field<TabControl>(form, "_tabs");
            Assert.AreEqual(3, tabs.TabPages.Count);
            Assert.AreEqual(0, tabs.SelectedIndex, "UniGetUI must be the default, easily discoverable tab.");
            StringAssert.Contains(tabs.TabPages[0].Text, "UniGetUI");
            StringAssert.Contains(tabs.TabPages[1].Text, "已验证安装包");
            StringAssert.Contains(tabs.TabPages[2].Text, "Winget");

            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "未找到内置 UniGetUI 后端");
            StringAssert.Contains(Field<Label>(form, "_unigetHint").Text, "未找到内置 UniGetUI 后端");
            StringAssert.Contains(Field<Label>(form, "_unigetHint").Text, "不会回退运行 PATH 上的其他程序");
            Assert.IsFalse(Field<Button>(form, "_unigetConnect").Enabled, "Missing bundle cannot be connected or downloaded.");
            Assert.IsFalse(Field<TextBox>(form, "_unigetQuery").Enabled);
            Assert.IsFalse(Field<Button>(form, "_unigetSearch").Enabled);
            Assert.IsFalse(Field<Button>(form, "_unigetCheckUpdates").Enabled);
            Assert.IsFalse(Field<Button>(form, "_unigetInstall").Enabled);
            Assert.IsFalse(Field<Button>(form, "_unigetUpdateSelected").Enabled);
            Assert.IsFalse(Field<ComboBox>(form, "_unigetManager").Enabled);
            Assert.IsFalse(Field<ComboBox>(form, "_unigetPackage").Enabled);
            Assert.IsFalse(Field<ComboBox>(form, "_unigetUpdateTarget").Enabled);
            Assert.AreEqual(0, Field<ComboBox>(form, "_unigetManager").Items.Count);
            Assert.AreEqual(0, Field<ComboBox>(form, "_unigetPackage").Items.Count);
            Assert.AreEqual(0, Field<ComboBox>(form, "_unigetUpdateTarget").Items.Count);

            WaitForTask(InvokeTask(form, "EnsureUniGetuiBackendAsync"));

            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "未找到内置 UniGetUI 后端");
            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "不会从 PATH 运行其他程序");
            StringAssert.Contains(Field<RichTextBox>(form, "_unigetOutput").Text, "未找到内置 UniGetUI 聚合后端");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "内置 UniGetUI 后端缺失");
            Assert.IsTrue(HasChinese(Field<Label>(form, "_unigetStatusLabel").Text));
            Assert.IsTrue(HasChinese(Field<Label>(form, "_unigetHint").Text));
            Assert.AreEqual(0, starterCalls, "Missing bundle must not call any process starter.");
            Assert.AreEqual(0, runner.Calls.Count, "Missing bundle must not fall back to any CLI or PATH command.");
            Assert.IsTrue(Field<Button>(form, "_inspectInstaller").Enabled, "Legacy read-only installer tab must remain usable.");
            Assert.IsTrue(Field<Button>(form, "_refreshWingetSources").Enabled, "Legacy read-only Winget tab must remain usable.");
            Assert.IsFalse(Field<Button>(form, "_unigetInstall").Enabled);
        });
    }

    [TestMethod]
    public void Dialog_ConnectedBackend_SearchesInstallsWithConfirmationAndReadback_RequiresUpdateCheckAndVerifiesRefresh()
    {
        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            temp.WriteBundle();
            var runner = new UniGetUiTestRunner();
            var service = new UniGetUiService(runner, temp.Path);
            var runtime = Runtime(temp.Path, runner);
            var starterCalls = 0;
            using var session = new UniGetUiSessionManager(service, _ =>
            {
                starterCalls++;
                return new UniGetUiTestProcess();
            }, startupAttempts: 5, pollDelay: TimeSpan.Zero);
            var allowAction = false;
            var confirmCalls = 0;
            var confirmMessages = new List<string>();
            var confirmTitles = new List<string>();
            Func<string, string, bool> confirm = (message, title) =>
            {
                confirmCalls++;
                confirmMessages.Add(message);
                confirmTitles.Add(title);
                return allowAction;
            };
            using var form = CreateDialog(runtime, service, session, confirm);
            form.CreateControl();
            LayoutEverything(form);

            runner.Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
            runner.Enqueue(UniGetUiFixtures.UiManagersOutput());
            WaitForTask(InvokeTask(form, "EnsureUniGetuiBackendAsync"));

            Assert.IsTrue(HasChinese(Field<Label>(form, "_unigetStatusLabel").Text));
            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "2027.1.0");
            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "已就绪");
            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "复用已有会话");
            StringAssert.Contains(Field<Label>(form, "_unigetStatusLabel").Text, "不经过 BCU 受保护宿主");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "UniGetUI 聚合后端可用");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "选择管理器后可搜索或检查可用更新");
            Assert.AreEqual(0, starterCalls, "A running official session must be reused, not launched again.");
            var managerBox = Field<ComboBox>(form, "_unigetManager");
            Assert.AreEqual(2, managerBox.Items.Count, "Only enabled and ready supported managers may be selectable.");
            Assert.AreEqual("winget", managerBox.SelectedItem);
            CollectionAssert.Contains(managerBox.Items.Cast<object>().ToList(), "dotnet-tool");
            CollectionAssert.DoesNotContain(managerBox.Items.Cast<object>().ToList(), "scoop");
            CollectionAssert.DoesNotContain(managerBox.Items.Cast<object>().ToList(), "chocolatey");
            var managerOutput = Field<RichTextBox>(form, "_unigetOutput").Text;
            StringAssert.Contains(managerOutput, "WinGet（winget）：已启用 / 就绪");
            StringAssert.Contains(managerOutput, "Scoop（scoop）：未启用");
            StringAssert.Contains(managerOutput, "Chocolatey（chocolatey）：已启用 / 不可用");
            StringAssert.Contains(managerOutput, "Chocolatey is not installed.");
            StringAssert.Contains(managerOutput, "不会由本页自动安装");
            StringAssert.Contains(managerOutput, "不经过 BCU 受保护宿主");
            Assert.IsTrue(Field<Button>(form, "_unigetSearch").Enabled);
            Assert.IsTrue(Field<Button>(form, "_unigetCheckUpdates").Enabled);
            Assert.IsTrue(Field<TextBox>(form, "_unigetQuery").Enabled);
            Assert.IsFalse(Field<ComboBox>(form, "_unigetPackage").Enabled, "No search results yet.");
            Assert.IsFalse(Field<Button>(form, "_unigetInstall").Enabled, "No selected package yet.");
            Assert.IsFalse(Field<ComboBox>(form, "_unigetUpdateTarget").Enabled, "Updates have not been checked yet.");
            Assert.AreEqual(0, Field<ComboBox>(form, "_unigetUpdateTarget").Items.Count);
            Assert.IsFalse(Field<Button>(form, "_unigetUpdateSelected").Enabled, "No selected single-package upgrade target yet.");
            Assert.AreEqual(2, runner.Calls.Count);
            CollectionAssert.AreEqual(new[] { "status" }, runner.Calls[0].Arguments);
            CollectionAssert.AreEqual(new[] { "manager", "list" }, runner.Calls[1].Arguments);

            var queryBox = Field<TextBox>(form, "_unigetQuery");
            queryBox.Text = "Obsidian";
            runner.Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false),
                UniGetUiFixtures.Package("7-Zip", "7zip.7zip", "26.07", "", "WinGet: winget", "winget", false, false)));
            WaitForTask(InvokeTask(form, "SearchUniGetuiPackagesAsync"));

            Assert.AreEqual(3, runner.Calls.Count);
            CollectionAssert.AreEqual(
                new[] { "package", "search", "--manager", "winget", "--query", "Obsidian", "--max-results", "20" },
                runner.Calls[2].Arguments);
            var packageBox = Field<ComboBox>(form, "_unigetPackage");
            Assert.AreEqual(2, packageBox.Items.Count);
            Assert.AreEqual(0, packageBox.SelectedIndex);
            Assert.IsTrue(packageBox.Enabled);
            Assert.IsTrue(Field<Button>(form, "_unigetInstall").Enabled, "Selected package from current manager should be installable after confirmation.");
            StringAssert.Contains(packageBox.SelectedItem!.ToString(), "Obsidian");
            StringAssert.Contains(packageBox.SelectedItem.ToString(), "Obsidian.Obsidian");
            StringAssert.Contains(packageBox.SelectedItem.ToString(), "1.17.0");
            StringAssert.Contains(packageBox.SelectedItem.ToString(), "WinGet: winget");
            var searchOutput = Field<RichTextBox>(form, "_unigetOutput").Text;
            StringAssert.Contains(searchOutput, "只读搜索结果");
            StringAssert.Contains(searchOutput, "共 2 条");
            StringAssert.Contains(searchOutput, "Obsidian.Obsidian");
            StringAssert.Contains(searchOutput, "WinGet: winget");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "没有执行任何更改");
            StringAssert.Contains(Field<Label>(form, "_unigetHint").Text, "将调用 UniGetUI：winget → Obsidian（Obsidian.Obsidian，1.17.0）");

            queryBox.Text = "other";
            Assert.AreEqual(0, packageBox.Items.Count, "Editing the query must clear stale search results.");
            Assert.AreEqual(0, Field<List<UniGetUiPackageInfo>>(form, "_unigetSearchResults").Count);
            Assert.IsFalse(Field<Button>(form, "_unigetInstall").Enabled, "Stale package selection must not remain installable.");

            queryBox.Text = "Obsidian";
            runner.Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false),
                UniGetUiFixtures.Package("7-Zip", "7zip.7zip", "26.07", "", "WinGet: winget", "winget", false, false)));
            WaitForTask(InvokeTask(form, "SearchUniGetuiPackagesAsync"));
            Assert.AreEqual(4, runner.Calls.Count);
            Assert.IsTrue(Field<Button>(form, "_unigetInstall").Enabled);

            allowAction = false;
            WaitForTask(InvokeTask(form, "InstallSelectedUniGetuiPackageAsync"));
            Assert.AreEqual(1, confirmCalls, "Install must always ask for explicit confirmation before calling the backend.");
            Assert.AreEqual("确认通过 UniGetUI 安装", confirmTitles[0]);
            var installConfirm = confirmMessages[0];
            StringAssert.Contains(installConfirm, "管理器：winget");
            StringAssert.Contains(installConfirm, "包名：Obsidian");
            StringAssert.Contains(installConfirm, "包 ID：Obsidian.Obsidian");
            StringAssert.Contains(installConfirm, "请求版本：1.17.0");
            StringAssert.Contains(installConfirm, "来源证据：WinGet: winget");
            StringAssert.Contains(installConfirm, "不经过 BCU 受保护宿主");
            StringAssert.Contains(installConfirm, "UAC");
            StringAssert.Contains(installConfirm, "管理员信任域");
            StringAssert.Contains(installConfirm, "不会自动重试");
            StringAssert.Contains(installConfirm, "是否确认");
            Assert.AreEqual(4, runner.Calls.Count, "Cancelled confirmation must not call install.");
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "install")), "No install command after cancellation.");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "已取消通过 UniGetUI 安装");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "未调用安装命令");

            allowAction = true;
            runner.Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"));
            runner.Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)));
            WaitForTask(InvokeTask(form, "InstallSelectedUniGetuiPackageAsync"));
            Assert.AreEqual(2, confirmCalls);
            Assert.AreEqual("确认通过 UniGetUI 安装", confirmTitles[1]);
            Assert.AreEqual(6, runner.Calls.Count, "Confirmed install must perform one install and one installed read-back.");
            CollectionAssert.AreEqual(
                new[] { "package", "install", "--manager", "winget", "--id", "Obsidian.Obsidian", "--version", "1.17.0", "--wait", "true" },
                runner.Calls[4].Arguments);
            CollectionAssert.AreEqual(
                new[] { "package", "installed", "--manager", "winget" },
                runner.Calls[5].Arguments);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "UniGetUI 安装结果：已验证（Verified）");
            var installOutput = Field<RichTextBox>(form, "_unigetOutput").Text;
            StringAssert.Contains(installOutput, "UniGetUI 安装结果 — 已验证（Verified）");
            StringAssert.Contains(installOutput, "Obsidian.Obsidian");
            StringAssert.Contains(installOutput, "版本 1.17.0");
            StringAssert.Contains(installOutput, "官方后端原始摘要");
            StringAssert.Contains(installOutput, "op-fixture-1");
            Assert.AreEqual(1, runner.Calls.Count(c => IsWriteCommand(c, "install")), "Install must be submitted at most once, without automatic retry.");
            foreach (var call in runner.Calls)
            {
                CollectionAssert.DoesNotContain(call.Arguments, "--skip-hash");
                CollectionAssert.DoesNotContain(call.Arguments, "--force");
                CollectionAssert.DoesNotContain(call.Arguments, "--interactive");
                CollectionAssert.DoesNotContain(call.Arguments, "--elevated");
                CollectionAssert.DoesNotContain(call.Arguments, "uninstall");
                Assert.AreEqual(service.CliExecutablePath, call.FileName);
                Assert.AreEqual(service.BundleDirectory, call.WorkingDirectory);
            }

            WaitForTask(InvokeTask(form, "UpdateSelectedUniGetuiPackageAsync"));
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "尚未检查出可升级项");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "未执行升级");
            Assert.AreEqual(6, runner.Calls.Count, "Single-package update must require a prior updates check instead of silently querying or upgrading.");

            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "1.0.0", "1.1.0", "WinGet: contoso", "winget", true, true)));
            WaitForTask(InvokeTask(form, "CheckUniGetuiUpdatesAsync"));
            Assert.AreEqual(7, runner.Calls.Count);
            CollectionAssert.AreEqual(
                new[] { "package", "updates", "--manager", "winget", "--refresh" },
                runner.Calls[6].Arguments);
            Assert.AreEqual(2, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count);
            var updateTarget = Field<ComboBox>(form, "_unigetUpdateTarget");
            var updateSelected = Field<Button>(form, "_unigetUpdateSelected");
            Assert.AreEqual(2, updateTarget.Items.Count, "Only validated single-package upgrade targets may be listed.");
            Assert.IsTrue(updateTarget.Enabled);
            Assert.AreEqual("UniGetUI 可升级包", updateTarget.AccessibleName);
            Assert.AreEqual(-1, updateTarget.SelectedIndex, "A read-only updates check must not preselect or upgrade anything.");
            Assert.IsFalse(updateSelected.Enabled, "Selecting one explicit upgrade target must be required.");
            Assert.AreEqual("升级所选更新（单包）…", updateSelected.Text);
            StringAssert.Contains(updateTarget.Items[0]!.ToString(), "Obsidian（Obsidian.Obsidian）：1.17.0 → 2.0.0");
            StringAssert.Contains(updateTarget.Items[1]!.ToString(), "Contoso Editor（Contoso.Editor）：1.0.0 → 1.1.0");
            var checkOutput = Field<RichTextBox>(form, "_unigetOutput").Text;
            StringAssert.Contains(checkOutput, "只读更新检查");
            StringAssert.Contains(checkOutput, "可升级项 2 个");
            StringAssert.Contains(checkOutput, "可选择单包升级项 2 个");
            StringAssert.Contains(checkOutput, "1.17.0 → 2.0.0");
            StringAssert.Contains(checkOutput, "1.0.0 → 1.1.0");
            StringAssert.Contains(checkOutput, "需要重启");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "有 2 个可升级项；尚未执行升级");

            updateTarget.SelectedIndex = 0;
            Application.DoEvents();
            Assert.IsTrue(updateSelected.Enabled, "A selected valid upgradable package from the current manager must enable single-package upgrade.");
            StringAssert.Contains(Field<Label>(form, "_unigetHint").Text, "将仅通过 UniGetUI 升级单包：winget → Obsidian（Obsidian.Obsidian）：1.17.0 → 2.0.0");
            StringAssert.Contains(Field<Label>(form, "_unigetHint").Text, "不会升级其他项");

            allowAction = false;
            WaitForTask(InvokeTask(form, "UpdateSelectedUniGetuiPackageAsync"));
            Assert.AreEqual(3, confirmCalls);
            Assert.AreEqual("确认通过 UniGetUI 升级所选单包", confirmTitles[2]);
            var updateConfirm = confirmMessages[2];
            StringAssert.Contains(updateConfirm, "管理器：winget");
            StringAssert.Contains(updateConfirm, "包名：Obsidian");
            StringAssert.Contains(updateConfirm, "包 ID：Obsidian.Obsidian");
            StringAssert.Contains(updateConfirm, "当前版本：1.17.0");
            StringAssert.Contains(updateConfirm, "目标新版本：2.0.0");
            StringAssert.Contains(updateConfirm, "来源证据：WinGet: winget");
            Assert.IsFalse(updateConfirm.Contains("Contoso Editor", StringComparison.Ordinal), "Confirmation must mention only the selected package, never the other available updates.");
            StringAssert.Contains(updateConfirm, "不经过 BCU 受保护宿主");
            StringAssert.Contains(updateConfirm, "UAC");
            StringAssert.Contains(updateConfirm, "只升级所选这一项");
            StringAssert.Contains(updateConfirm, "不会升级该管理器的其他可升级项");
            StringAssert.Contains(updateConfirm, "不会自动重试、自动重启或自动清理");
            StringAssert.Contains(updateConfirm, "安装版本必须等于目标新版本");
            StringAssert.Contains(updateConfirm, "不再出现在可升级列表中");
            StringAssert.Contains(updateConfirm, "是否确认仅升级这一项？");
            Assert.AreEqual(7, runner.Calls.Count, "Cancelled single-package update confirmation must not call the backend.");
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "update") || IsWriteCommand(c, "update-manager")));
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "已取消通过 UniGetUI 升级所选单包");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "未调用升级命令");
            Assert.AreEqual(2, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count);
            Assert.AreEqual(2, updateTarget.Items.Count);
            Assert.AreEqual(0, updateTarget.SelectedIndex);
            Assert.IsTrue(updateSelected.Enabled);

            allowAction = true;
            runner.Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "2.0.0"));
            runner.Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "2.0.0", "", "WinGet: winget", "winget", false, false),
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "1.0.0", "", "WinGet: contoso", "winget", false, true)));
            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "1.0.0", "1.1.0", "WinGet: contoso", "winget", true, true)));
            WaitForTask(InvokeTask(form, "UpdateSelectedUniGetuiPackageAsync"));
            Assert.AreEqual(4, confirmCalls);
            Assert.AreEqual("确认通过 UniGetUI 升级所选单包", confirmTitles[3]);
            Assert.AreEqual(10, runner.Calls.Count, "Confirmed upgrade must perform one single-package update command then exactly two read-backs (installed + refreshed updates).");
            CollectionAssert.AreEqual(
                new[] { "package", "update", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
                runner.Calls[7].Arguments);
            Assert.AreEqual(TimeSpan.FromMinutes(6), runner.Calls[7].Timeout);
            CollectionAssert.AreEqual(
                new[] { "package", "installed", "--manager", "winget" },
                runner.Calls[8].Arguments);
            CollectionAssert.AreEqual(
                new[] { "package", "updates", "--manager", "winget", "--refresh" },
                runner.Calls[9].Arguments);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "UniGetUI 单包升级结果：已验证（Verified）");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "其他 1 个可升级项未动");
            var updateOutput = Field<RichTextBox>(form, "_unigetOutput").Text;
            StringAssert.Contains(updateOutput, "UniGetUI 升级结果 — 已验证（Verified）");
            StringAssert.Contains(updateOutput, "本次仅升级所选单包：Obsidian（Obsidian.Obsidian）：1.17.0 → 2.0.0");
            StringAssert.Contains(updateOutput, "单包升级并已回读核验");
            StringAssert.Contains(updateOutput, "Obsidian（Obsidian.Obsidian）已升级至 2.0.0（目标新版本 2.0.0）");
            StringAssert.Contains(updateOutput, "其他剩余 1 项未动");
            StringAssert.Contains(updateOutput, "Contoso.Editor");
            StringAssert.Contains(updateOutput, "官方后端原始摘要");
            StringAssert.Contains(updateOutput, "op-fixture-update-1");
            Assert.AreEqual(1, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count);
            Assert.AreEqual("Contoso.Editor", Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates")[0].Id);
            Assert.AreEqual(1, updateTarget.Items.Count, "The remaining updates combo must be rebuilt from the verified refresh read-back.");
            StringAssert.Contains(updateTarget.Items[0]!.ToString(), "Contoso Editor（Contoso.Editor）：1.0.0 → 1.1.0");
            Assert.AreEqual(-1, updateTarget.SelectedIndex, "The upgraded package is gone, so its old selection must not persist.");
            Assert.IsFalse(updateSelected.Enabled);
            Assert.AreEqual(1, runner.Calls.Count(c => IsWriteCommand(c, "update")), "Single-package update must be submitted at most once, without retry.");
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "update-manager") || IsWriteCommand(c, "update-all")), "No manager-wide or update-all command may ever be issued.");
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "uninstall")));
            foreach (var call in runner.Calls)
            {
                CollectionAssert.DoesNotContain(call.Arguments, "update-manager");
                CollectionAssert.DoesNotContain(call.Arguments, "update-all");
                CollectionAssert.DoesNotContain(call.Arguments, "--skip-hash");
                CollectionAssert.DoesNotContain(call.Arguments, "--force");
                CollectionAssert.DoesNotContain(call.Arguments, "--interactive");
                CollectionAssert.DoesNotContain(call.Arguments, "--elevated");
                CollectionAssert.DoesNotContain(call.Arguments, "uninstall");
            }
            foreach (var forbiddenUpdateOption in new[] { "--version", "--source", "--scope" })
                CollectionAssert.DoesNotContain(runner.Calls[7].Arguments, forbiddenUpdateOption, "Single-package update must send only the fixed manager/id/wait vector.");
            foreach (var call in runner.Calls.Where(c => c.Arguments.Contains("update") || c.Arguments.Contains("updates") || c.Arguments.Contains("installed")))
                CollectionAssert.Contains(call.Arguments.ToList(), "winget", "Only the selected manager may be updated/read back.");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Contains("scoop") || c.Arguments.Contains("dotnet-tool")), "No other manager may be upgraded implicitly.");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Contains("app") && c.Arguments.Contains("quit")));

            LayoutConnectedDialog(form);
            form.Dispose();
            Assert.AreEqual(0, starterCalls);
            _ = session;
        });
    }

    [TestMethod]
    public void Dialog_InstallUnverifiedOrFailed_ShowsHonestStatusAndRawEvidenceWithoutAutomaticRetry()
    {
        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            temp.WriteBundle();

            var scenarios = new (string Name, UniGetUiTestRunner Runner, bool ExpectReadback, string ExpectedStatus, string ExpectedOutput)[]
            {
                (
                    "unverified",
                    new UniGetUiTestRunner()
                        .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"))
                        .Enqueue(UniGetUiFixtures.UiManagersOutput())
                        .Enqueue(UniGetUiFixtures.PackagesOutput(UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)))
                        .Enqueue(UniGetUiFixtures.InstallOutput("Obsidian.Obsidian", "1.17.0"))
                        .Enqueue(UniGetUiFixtures.PackagesOutput(UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.16.2", "", "WinGet: winget", "winget", false, false))),
                    true,
                    "UniGetUI 安装结果：未验证（Unverified）。",
                    "回读版本为 1.16.2，与目标版本 1.17.0 不一致"
                ),
                (
                    "failed",
                    new UniGetUiTestRunner()
                        .Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"))
                        .Enqueue(UniGetUiFixtures.UiManagersOutput())
                        .Enqueue(UniGetUiFixtures.PackagesOutput(UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)))
                        .Enqueue(UniGetUiFixtures.ErrorOutput(1, "安装失败：fixture-denied", stderr: "installer stderr")),
                    false,
                    "UniGetUI 安装结果：失败（Failed）。",
                    "安装失败：fixture-denied"
                )
            };

            foreach (var scenario in scenarios)
            {
                var runner = scenario.Runner;
                var service = new UniGetUiService(runner, temp.Path);
                var session = new UniGetUiSessionManager(service, _ => throw new AssertFailedException("External session must be reused."), pollDelay: TimeSpan.Zero);
                using var form = CreateDialog(Runtime(temp.Path, runner), service, session, (_, _) => true);
                form.CreateControl();
                LayoutEverything(form);
                WaitForTask(InvokeTask(form, "EnsureUniGetuiBackendAsync"));
                Field<TextBox>(form, "_unigetQuery").Text = "Obsidian";
                WaitForTask(InvokeTask(form, "SearchUniGetuiPackagesAsync"));
                WaitForTask(InvokeTask(form, "InstallSelectedUniGetuiPackageAsync"));

                Assert.AreEqual(scenario.ExpectedStatus, Field<Label>(form, "_statusLabel").Text, scenario.Name);
                Assert.IsFalse(Field<Label>(form, "_statusLabel").Text.Contains("已验证（Verified）", StringComparison.Ordinal), scenario.Name + " must not claim verified success.");
                var output = Field<RichTextBox>(form, "_unigetOutput").Text;
                StringAssert.Contains(output, scenario.Name == "unverified" ? "未验证（Unverified）" : "失败（Failed）");
                StringAssert.Contains(output, scenario.ExpectedOutput);
                StringAssert.Contains(output, "官方后端原始摘要");
                Assert.AreEqual(scenario.ExpectReadback ? 5 : 4, runner.Calls.Count, scenario.Name + " must not retry automatically.");
                Assert.AreEqual(1, runner.Calls.Count(c => IsWriteCommand(c, "install")), scenario.Name + " install submitted exactly once.");
                Assert.AreEqual(scenario.ExpectReadback ? 1 : 0, runner.Calls.Count(c => c.Arguments.Length >= 3 && c.Arguments[0] == "package" && c.Arguments[1] == "installed"));
                form.Dispose();
            }
        });
    }

    [TestMethod]
    public void Dialog_SinglePackageUpdate_FiltersUnverifiableTargetsAndUnverifiedRefreshPreservesRemainingSelection()
    {
        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            temp.WriteBundle();
            var runner = new UniGetUiTestRunner();
            var service = new UniGetUiService(runner, temp.Path);
            var runtime = Runtime(temp.Path, runner);
            using var session = new UniGetUiSessionManager(service, _ => throw new AssertFailedException("External session must be reused."), pollDelay: TimeSpan.Zero);
            var confirmCalls = 0;
            var confirmTitles = new List<string>();
            var confirmMessages = new List<string>();
            Func<string, string, bool> confirm = (message, title) =>
            {
                confirmCalls++;
                confirmTitles.Add(title);
                confirmMessages.Add(message);
                return true;
            };
            using var form = CreateDialog(runtime, service, session, confirm);
            form.CreateControl();
            LayoutEverything(form);
            runner.Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
            runner.Enqueue(UniGetUiFixtures.UiManagersOutput());
            WaitForTask(InvokeTask(form, "EnsureUniGetuiBackendAsync"));

            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Contoso Editor", "Contoso.Editor", "1.0.0", "", "WinGet: contoso", "winget", true, false),
                UniGetUiFixtures.Package("Not Upgradable", "Not.Up", "1.0.0", "9.9.9", "WinGet: winget", "winget", false, false),
                UniGetUiFixtures.Package("Scoop Item", "Scoop.Item", "1.0.0", "2.0.0", "Scoop: main", "scoop", true, false),
                UniGetUiFixtures.Package("Bad Target", "Bad.Target", "1.0.0", "2.0 beta", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Other Valid", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
            WaitForTask(InvokeTask(form, "CheckUniGetuiUpdatesAsync"));

            var allUpdates = Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates");
            var target = Field<ComboBox>(form, "_unigetUpdateTarget");
            var updateButton = Field<Button>(form, "_unigetUpdateSelected");
            var output = Field<RichTextBox>(form, "_unigetOutput");
            var status = Field<Label>(form, "_statusLabel");
            Assert.AreEqual(6, allUpdates.Count, "The raw read-only update result should remain visible as evidence.");
            Assert.AreEqual(2, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpgradeCandidates").Count);
            Assert.AreEqual(2, target.Items.Count, "Only IsUpgradable/current-manager/valid-id/valid-NewVersion entries may be selectable.");
            Assert.AreEqual(-1, target.SelectedIndex);
            Assert.IsFalse(updateButton.Enabled);
            var texts = target.Items.Cast<object>().Select(x => x.ToString()!).ToList();
            StringAssert.Contains(texts[0], "Obsidian（Obsidian.Obsidian）：1.17.0 → 2.0.0");
            StringAssert.Contains(texts[1], "Other Valid（Other.App）：1.0.0 → 2.0.0");
            Assert.IsFalse(texts.Any(t => t.Contains("Contoso.Editor", StringComparison.Ordinal) || t.Contains("Not.Up", StringComparison.Ordinal)
                || t.Contains("Scoop.Item", StringComparison.Ordinal) || t.Contains("Bad.Target", StringComparison.Ordinal)),
                "Missing NewVersion, not-upgradable, wrong-manager or invalid-target entries must never be offered for upgrade.");
            StringAssert.Contains(output.Text, "可选择单包升级项 2 个");
            StringAssert.Contains(Field<Label>(form, "_unigetHint").Text, "发现 2 个可核对目标版本的可升级项");
            Assert.AreEqual(3, runner.Calls.Count);

            WaitForTask(InvokeTask(form, "UpdateSelectedUniGetuiPackageAsync"));
            Assert.AreEqual(0, confirmCalls, "No target selected: must not ask to upgrade or call any write command.");
            StringAssert.Contains(status.Text, "请先在下拉列表中选择一个可升级项");
            StringAssert.Contains(status.Text, "未执行升级");
            Assert.AreEqual(3, runner.Calls.Count);

            target.SelectedIndex = 0;
            Application.DoEvents();
            Assert.IsTrue(updateButton.Enabled);
            runner.Enqueue(UniGetUiFixtures.UpdatePackageOutput("Obsidian.Obsidian", "2.0.0"));
            runner.Enqueue(UniGetUiFixtures.PackagesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "", "WinGet: winget", "winget", false, false)));
            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Other Valid", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
            WaitForTask(InvokeTask(form, "UpdateSelectedUniGetuiPackageAsync"));

            Assert.AreEqual(1, confirmCalls);
            Assert.AreEqual("确认通过 UniGetUI 升级所选单包", confirmTitles[0]);
            StringAssert.Contains(confirmMessages[0], "包 ID：Obsidian.Obsidian");
            StringAssert.Contains(confirmMessages[0], "目标新版本：2.0.0");
            StringAssert.Contains(confirmMessages[0], "是否确认仅升级这一项？");
            Assert.AreEqual(6, runner.Calls.Count);
            CollectionAssert.AreEqual(
                new[] { "package", "update", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
                runner.Calls[3].Arguments);
            CollectionAssert.AreEqual(new[] { "package", "installed", "--manager", "winget" }, runner.Calls[4].Arguments);
            CollectionAssert.AreEqual(new[] { "package", "updates", "--manager", "winget", "--refresh" }, runner.Calls[5].Arguments);
            StringAssert.Contains(status.Text, "UniGetUI 单包升级结果：未验证（Unverified）");
            StringAssert.Contains(status.Text, "不自动重试");
            StringAssert.Contains(output.Text, "未验证（Unverified）");
            StringAssert.Contains(output.Text, "本次仅升级所选单包：Obsidian（Obsidian.Obsidian）：1.17.0 → 2.0.0");
            StringAssert.Contains(output.Text, "回读已安装版本为 1.17.0，与目标新版本 2.0.0 不一致");
            StringAssert.Contains(output.Text, "结果未验证，不自动重试");
            StringAssert.Contains(output.Text, "官方后端原始摘要");
            Assert.AreEqual(2, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count, "Unverified read-back must refresh the remaining list from the backend's real updates response.");
            Assert.AreEqual(2, target.Items.Count);
            Assert.AreEqual(0, target.SelectedIndex, "The same still-listed target should preserve its selection after the refresh.");
            StringAssert.Contains(target.SelectedItem!.ToString(), "Obsidian（Obsidian.Obsidian）：1.17.0 → 2.0.0");
            Assert.IsTrue(updateButton.Enabled, "A still-valid target may be manually retried by the user, but never automatically.");
            Assert.AreEqual(1, runner.Calls.Count(c => IsWriteCommand(c, "update")), "Unverified upgrade must be submitted only once; no automatic retry.");
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "update-manager") || IsWriteCommand(c, "update-all")));
        });
    }

    [TestMethod]
    public void Dialog_SinglePackageUpdate_FailedKeepsPriorUpdateListAndSelectionWithoutReadbackOrRetry()
    {
        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            temp.WriteBundle();
            var runner = new UniGetUiTestRunner();
            var service = new UniGetUiService(runner, temp.Path);
            using var session = new UniGetUiSessionManager(service, _ => throw new AssertFailedException("External session must be reused."), pollDelay: TimeSpan.Zero);
            var confirmCalls = 0;
            var confirmTitle = string.Empty;
            using var form = CreateDialog(Runtime(temp.Path, runner), service, session, (_, title) =>
            {
                confirmCalls++;
                confirmTitle = title;
                return true;
            });
            form.CreateControl();
            LayoutEverything(form);
            runner.Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
            runner.Enqueue(UniGetUiFixtures.UiManagersOutput());
            WaitForTask(InvokeTask(form, "EnsureUniGetuiBackendAsync"));
            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Other Valid", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
            WaitForTask(InvokeTask(form, "CheckUniGetuiUpdatesAsync"));
            var target = Field<ComboBox>(form, "_unigetUpdateTarget");
            var updateButton = Field<Button>(form, "_unigetUpdateSelected");
            var updates = Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates");
            target.SelectedIndex = 0;
            Application.DoEvents();
            Assert.AreEqual(3, runner.Calls.Count);
            Assert.IsTrue(updateButton.Enabled);

            runner.Enqueue(UniGetUiFixtures.ErrorOutput(1, "单包升级失败：fixture-denied", stderr: "updater stderr"));
            WaitForTask(InvokeTask(form, "UpdateSelectedUniGetuiPackageAsync"));

            Assert.AreEqual(1, confirmCalls);
            Assert.AreEqual("确认通过 UniGetUI 升级所选单包", confirmTitle);
            Assert.AreEqual(4, runner.Calls.Count, "Explicit single-package failure must not trigger installed/updates read-backs or any retry.");
            CollectionAssert.AreEqual(
                new[] { "package", "update", "--manager", "winget", "--id", "Obsidian.Obsidian", "--wait", "true" },
                runner.Calls[3].Arguments);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "UniGetUI 单包升级结果：失败（Failed）");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "不自动重试");
            var output = Field<RichTextBox>(form, "_unigetOutput").Text;
            StringAssert.Contains(output, "失败（Failed）");
            StringAssert.Contains(output, "单包升级失败：fixture-denied");
            StringAssert.Contains(output, "官方后端原始摘要");
            Assert.AreEqual(2, updates.Count, "Failed command must preserve the prior checked update list.");
            Assert.AreEqual("Obsidian.Obsidian", updates[0].Id);
            Assert.AreEqual(2, target.Items.Count);
            Assert.AreEqual(0, target.SelectedIndex, "Failed command must preserve the user's selection for an explicit retry.");
            Assert.IsTrue(updateButton.Enabled);
            Assert.AreEqual(1, runner.Calls.Count(c => IsWriteCommand(c, "update")), "Failed upgrade must not auto-retry.");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Arguments.Length >= 3 && c.Arguments[0] == "package" && c.Arguments[1] == "installed"));
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "update-manager") || IsWriteCommand(c, "update-all")));
        });
    }

    [TestMethod]
    public void Dialog_ChangingManagerQueryOrRecheckingClearsOrRebuildsSinglePackageChoicesWithoutWrites()
    {
        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            temp.WriteBundle();
            var runner = new UniGetUiTestRunner();
            var service = new UniGetUiService(runner, temp.Path);
            using var session = new UniGetUiSessionManager(service, _ => throw new AssertFailedException("External session must be reused."), pollDelay: TimeSpan.Zero);
            var confirmCalls = 0;
            using var form = CreateDialog(Runtime(temp.Path, runner), service, session, (_, _) => { confirmCalls++; return true; });
            form.CreateControl();
            LayoutEverything(form);
            runner.Enqueue(UniGetUiFixtures.StatusOutput(true, "2027.1.0"));
            runner.Enqueue(UniGetUiFixtures.UiManagersOutput());
            WaitForTask(InvokeTask(form, "EnsureUniGetuiBackendAsync"));
            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Other Valid", "Other.App", "1.0.0", "2.0.0", "WinGet: winget", "winget", true, false)));
            WaitForTask(InvokeTask(form, "CheckUniGetuiUpdatesAsync"));
            var query = Field<TextBox>(form, "_unigetQuery");
            var manager = Field<ComboBox>(form, "_unigetManager");
            var target = Field<ComboBox>(form, "_unigetUpdateTarget");
            var updateButton = Field<Button>(form, "_unigetUpdateSelected");
            Assert.AreEqual(2, target.Items.Count);
            target.SelectedIndex = 0;
            Application.DoEvents();
            Assert.IsTrue(updateButton.Enabled);

            query.Text = "changed";
            Assert.AreEqual(0, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count, "Editing the search keyword must clear stale update targets.");
            Assert.AreEqual(0, target.Items.Count);
            Assert.AreEqual(-1, target.SelectedIndex);
            Assert.IsFalse(updateButton.Enabled);
            Assert.AreEqual(3, runner.Calls.Count, "Keyword edits must stay local and issue no backend command.");

            query.Text = "Obsidian";
            runner.Enqueue(UniGetUiFixtures.UpdatesOutput(
                UniGetUiFixtures.Package("Obsidian", "Obsidian.Obsidian", "1.17.0", "2.0.0", "WinGet: winget", "winget", true, false),
                UniGetUiFixtures.Package("Bad Target", "Bad.Target", "1.0.0", "", "WinGet: winget", "winget", true, false)));
            WaitForTask(InvokeTask(form, "CheckUniGetuiUpdatesAsync"));
            Assert.AreEqual(4, runner.Calls.Count);
            Assert.AreEqual(2, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count);
            Assert.AreEqual(1, target.Items.Count, "Rechecking must rebuild only selectable validated targets.");
            Assert.AreEqual(-1, target.SelectedIndex, "A fresh update check must not auto-select or auto-upgrade a target.");
            Assert.IsFalse(updateButton.Enabled);
            target.SelectedIndex = 0;
            Application.DoEvents();
            Assert.IsTrue(updateButton.Enabled);

            manager.SelectedItem = "dotnet-tool";
            Application.DoEvents();
            Assert.AreEqual("dotnet-tool", manager.SelectedItem);
            Assert.AreEqual(0, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count, "Switching manager must clear update targets from the previous manager.");
            Assert.AreEqual(0, target.Items.Count);
            Assert.AreEqual(-1, target.SelectedIndex);
            Assert.IsFalse(updateButton.Enabled);
            Assert.AreEqual(4, runner.Calls.Count, "Switching manager must not issue any write or implicit backend query.");
            Assert.AreEqual(0, confirmCalls);
            Assert.AreEqual(0, runner.Calls.Count(c => IsWriteCommand(c, "update") || IsWriteCommand(c, "update-manager") || IsWriteCommand(c, "update-all")));
            form.Dispose();
            Assert.AreEqual(0, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpdates").Count, "Closing/disposing must clear update target state.");
            Assert.AreEqual(0, Field<List<UniGetUiPackageInfo>>(form, "_unigetUpgradeCandidates").Count);
        });
    }

    [TestMethod]
    public void Dialog_SourceAndControls_ExposeOnlySinglePackageUpgradeWithoutBulkEntryPoint()
    {
        var root = FindRepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "source", "BulkCrapUninstaller", "SafeOperations", "InstallUpgradeDialog.cs"));
        foreach (var forbidden in new[]
        {
            "_unigetUpdateAll", "UpdateSelectedUniGetuiManagerAsync", ".UpdateManagerAsync(", "update-manager", "update-all",
            "升级该管理器的全部更新", "全部更新", "批量升级", "一键批量升级", "确认通过 UniGetUI 升级全部更新", "是否确认继续升级这"
        })
            Assert.IsFalse(source.Contains(forbidden, StringComparison.Ordinal), "Bulk upgrade entrypoint/text must be removed from the original dialog: " + forbidden);
        foreach (var required in new[]
        {
            "_unigetUpdateTarget", "UniGetUI 可升级包", "_unigetUpdateSelected", "升级所选更新（单包）…",
            "UpdateSelectedUniGetuiPackageAsync", "_unigetUi.UpdatePackageAsync(manager, package.Id, package.NewVersion, _lifetimeCts.Token)",
            "不会升级该管理器的其他可升级项", "是否确认仅升级这一项？", "不会自动重试、自动重启或自动清理"
        })
            Assert.IsTrue(source.Contains(required, StringComparison.Ordinal), "Single-package upgrade safety text/wiring missing: " + required);

        RunOnSta(() =>
        {
            using var temp = new UniGetUiTestTempDirectory();
            var runner = new UniGetUiTestRunner();
            var service = new UniGetUiService(runner, Path.Combine(temp.Path, "missing-bundle"));
            using var session = new UniGetUiSessionManager(service, _ => throw new AssertFailedException("Missing bundle must not start."), pollDelay: TimeSpan.Zero);
            using var form = CreateDialog(Runtime(temp.Path, runner), service, session, (_, _) => false);
            form.CreateControl();
            LayoutEverything(form);
            Assert.IsNull(form.GetType().GetField("_unigetUpdateAll", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
                "The old manager-wide upgrade button field must not exist.");
            Assert.IsNull(form.GetType().GetMethod("UpdateSelectedUniGetuiManagerAsync", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
                "The old manager-wide upgrade handler must not exist.");
            var target = Field<ComboBox>(form, "_unigetUpdateTarget");
            var button = Field<Button>(form, "_unigetUpdateSelected");
            Assert.AreEqual("UniGetUI 可升级包", target.AccessibleName);
            StringAssert.Contains(button.Text, "单包");
            StringAssert.Contains(button.Text, "升级所选");
            foreach (var control in AllControls(form))
            {
                if (control is Button visibleButton && !string.IsNullOrWhiteSpace(visibleButton.Text))
                {
                    Assert.IsFalse(visibleButton.Text.Contains("全部更新", StringComparison.Ordinal)
                        || visibleButton.Text.Contains("批量升级", StringComparison.Ordinal)
                        || visibleButton.Text.Contains("升级该管理器的全部", StringComparison.Ordinal),
                        "Visible bulk-upgrade button text must not exist: " + visibleButton.Text);
                }
                if (control is Label label && !string.IsNullOrWhiteSpace(label.Text))
                    Assert.IsFalse(label.Text.Contains("全部更新", StringComparison.Ordinal) || label.Text.Contains("批量升级", StringComparison.Ordinal),
                        "Visible bulk-upgrade text must not exist: " + label.Text);
            }
        });
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "source", "BulkCrapUninstaller", "SafeOperations", "InstallUpgradeDialog.cs")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root from " + AppContext.BaseDirectory);
    }

    private static AgentRuntime Runtime(string dir, IProcessRunner runner) =>
        AgentRuntime.Create(
            dataDir: dir,
            runner: runner,
            wingetLocator: new UniGetUiTestWingetLocator(),
            scoopRoot: Path.Combine(dir, "missing-scoop"));

    private static Form CreateDialog(AgentRuntime runtime, UniGetUiService service, UniGetUiSessionManager session, Func<string, string, bool> confirm)
    {
        var ctor = TypeOf("InstallUpgradeDialog").GetConstructor(new[]
        {
            typeof(AgentRuntime), typeof(Func<HostReadiness>), typeof(Func<string, ProcessStartInfo>), typeof(Func<ProcessStartInfo, bool>),
            typeof(UniGetUiService), typeof(UniGetUiSessionManager), typeof(Func<string, string, bool>)
        }) ?? throw new MissingMethodException("InstallUpgradeDialog UniGetUI dependency-injected constructor not found.");
        return (Form)ctor.Invoke(new object?[]
        {
            runtime,
            (Func<HostReadiness>)(() => new HostReadiness(false, "受保护宿主未就绪（测试 fixture）。", null)),
            (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo,
            (Func<ProcessStartInfo, bool>)(_ => throw new AssertFailedException("No real protected host process may start in UniGetUI dialog tests.")),
            service,
            session,
            confirm
        });
    }

    private static Type TypeOf(string shortName) =>
        OriginalAssembly.Value.GetType(SafeNamespace + shortName, throwOnError: true)!;

    private static Task InvokeTask(object target, string method, params object?[] args)
    {
        var mi = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(target.GetType().FullName, method);
        try
        {
            return (Task)mi.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static T Field<T>(object target, string fieldName)
    {
        var fi = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(target.GetType().FullName, fieldName);
        return (T)fi.GetValue(target)!;
    }

    private static bool HasChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');

    private static void LayoutEverything(Form form)
    {
        foreach (var control in AllControls(form)) _ = control.Handle;
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
    }

    private static void LayoutConnectedDialog(Form form)
    {
        LayoutEverything(form);
        var scale = form.MinimumSize.Width / 900f;
        Assert.IsTrue(scale >= 1f && scale <= 3f, "Unexpected dialog scale: " + scale);
        var originalSize = form.ClientSize;
        var sizes = new[]
        {
            new Size((int)Math.Round(980 * scale), (int)Math.Round(720 * scale)),
            new Size((int)Math.Round(900 * scale), (int)Math.Round(650 * scale))
        };
        var buttons = new[] { "_unigetConnect", "_unigetSearch", "_unigetCheckUpdates", "_unigetInstall", "_unigetUpdateSelected" };
        var combos = new[] { "_unigetManager", "_unigetPackage", "_unigetUpdateTarget" };
        try
        {
            foreach (var size in sizes)
            {
                form.ClientSize = size;
                LayoutEverything(form);
                var output = Field<RichTextBox>(form, "_unigetOutput");
                Assert.IsTrue(output.Width >= (int)Math.Round(600 * scale), "UniGetUI evidence box collapsed horizontally at " + size + ": " + output.Bounds);
                Assert.IsTrue(output.Height >= (int)Math.Round(60 * scale), "UniGetUI evidence box collapsed vertically at " + size + ": " + output.Bounds);
                var query = Field<TextBox>(form, "_unigetQuery");
                Assert.IsTrue(query.Width >= (int)Math.Round(200 * scale), "UniGetUI query input collapsed at " + size + ": " + query.Bounds);
                Assert.IsTrue(query.Height >= (int)Math.Round(20 * scale), "UniGetUI query input height collapsed at " + size + ": " + query.Bounds);
                var manager = Field<ComboBox>(form, "_unigetManager");
                Assert.IsTrue(manager.Width >= (int)Math.Round(160 * scale), "UniGetUI manager combo collapsed at " + size + ": " + manager.Bounds);
                var package = Field<ComboBox>(form, "_unigetPackage");
                Assert.IsTrue(package.Width >= (int)Math.Round(300 * scale), "UniGetUI package combo collapsed at " + size + ": " + package.Bounds);
                foreach (var name in buttons)
                {
                    var button = Field<Button>(form, name);
                    Assert.IsTrue(button.Width >= (int)Math.Round(90 * scale), name + " collapsed horizontally at " + size + ": " + button.Bounds);
                    Assert.IsTrue(button.Height >= (int)Math.Round(28 * scale), name + " collapsed vertically at " + size + ": " + button.Bounds);
                }
                foreach (var name in combos)
                {
                    var combo = Field<ComboBox>(form, name);
                    Assert.IsTrue(combo.Height >= (int)Math.Round(18 * scale), name + " height collapsed at " + size + ": " + combo.Bounds);
                }
                var updateTarget = Field<ComboBox>(form, "_unigetUpdateTarget");
                var updateSelected = Field<Button>(form, "_unigetUpdateSelected");
                Assert.IsTrue(updateTarget.Width >= (int)Math.Round(300 * scale), "UniGetUI upgrade-target combo collapsed at " + size + ": " + updateTarget.Bounds);
                Assert.AreSame(updateTarget.Parent, updateSelected.Parent, "Upgrade target combo and single-package action must share a layout row.");
                Assert.IsTrue(updateSelected.Left >= updateTarget.Right, "Single-package upgrade button overlaps the upgrade-target combo at " + size + ".");
                Assert.IsTrue(updateSelected.Width > 0 && updateTarget.Width > 0 && updateSelected.Height > 0 && updateTarget.Height > 0,
                    "Single-package upgrade controls must not collapse.");
                var statusLabel = Field<Label>(form, "_unigetStatusLabel");
                Assert.IsTrue(statusLabel.Width >= (int)Math.Round(280 * scale), "UniGetUI status label collapsed at " + size + ": " + statusLabel.Bounds);
                Assert.IsTrue(statusLabel.Height >= (int)Math.Round(16 * scale), "UniGetUI status label height collapsed at " + size + ": " + statusLabel.Bounds);
                var hintLabel = Field<Label>(form, "_unigetHint");
                Assert.IsTrue(hintLabel.Width >= (int)Math.Round(200 * scale), "UniGetUI hint label collapsed at " + size + ": " + hintLabel.Bounds);
                Assert.IsTrue(hintLabel.Height >= (int)Math.Round(16 * scale), "UniGetUI hint label height collapsed at " + size + ": " + hintLabel.Bounds);
                var firstPage = Field<TabControl>(form, "_tabs").TabPages[0];
                Assert.IsTrue(output.Right <= firstPage.Right + 2, "UniGetUI evidence box overflowed its tab page.");
            }
        }
        finally { form.ClientSize = originalSize; }
    }

    private static bool IsWriteCommand(UniGetUiTestCall call, string verb) =>
        call.Arguments.Length >= 2 && call.Arguments[0] == "package" && call.Arguments[1] == verb;

    private static IEnumerable<Control> AllControls(Control root)
    {
        var children = root is TabControl tab ? tab.TabPages.Cast<Control>() : root.Controls.Cast<Control>();
        foreach (var child in children.ToList())
        {
            yield return child;
            foreach (var descendant in AllControls(child)) yield return descendant;
        }
    }

    private static void WaitForTask(Task task, int timeoutMilliseconds = 15_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!task.IsCompleted)
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Timed out waiting for fake UniGetUI dialog task.");
            Application.DoEvents();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(120)))
            throw new TimeoutException("STA UniGetUI dialog test did not finish within 120 seconds.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

internal sealed record UniGetUiTestCall(
    string FileName,
    string[] Arguments,
    string? WorkingDirectory,
    TimeSpan? Timeout,
    CancellationToken CancellationToken);

internal sealed class UniGetUiTestRunner : IProcessRunner
{
    private readonly object _gate = new();
    private readonly Queue<Func<IReadOnlyList<string>, CancellationToken, Task<ProcessOutput>>> _steps = new();

    public List<UniGetUiTestCall> Calls { get; } = new();

    public UniGetUiTestRunner Enqueue(ProcessOutput output) => Enqueue((_, _) => Task.FromResult(output));

    public UniGetUiTestRunner Enqueue(Func<ProcessOutput> next) => Enqueue((_, _) => Task.FromResult(next()));

    public UniGetUiTestRunner Enqueue(Func<IReadOnlyList<string>, CancellationToken, Task<ProcessOutput>> next)
    {
        lock (_gate) _steps.Enqueue(next);
        return this;
    }

    public UniGetUiTestRunner EnqueueThrow(Exception exception) =>
        Enqueue((_, _) => Task.FromException<ProcessOutput>(exception));

    public Task<ProcessOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        string? outputLog = null,
        CancellationToken cancellationToken = default)
    {
        Func<IReadOnlyList<string>, CancellationToken, Task<ProcessOutput>> step;
        lock (_gate)
        {
            Calls.Add(new UniGetUiTestCall(fileName, arguments.ToArray(), workingDirectory, timeout, cancellationToken));
            if (_steps.Count == 0)
                throw new AssertFailedException("Unexpected UniGetUI command: " + string.Join(" ", arguments));
            step = _steps.Dequeue();
        }
        return step(arguments.ToArray(), cancellationToken);
    }
}

internal sealed class UniGetUiTestProcess : IUniGetUiProcessHandle
{
    public int Id { get; init; } = 4242;
    public bool HasExited { get; set; }
    public int StopCalls { get; private set; }
    public int DisposeCalls { get; private set; }

    public void StopOwnedProcess()
    {
        StopCalls++;
        HasExited = true;
    }

    public void Dispose() => DisposeCalls++;
}

internal sealed class UniGetUiTestTempDirectory : IDisposable
{
    public UniGetUiTestTempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BCU-agent-unigetui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void WriteBundle(bool includeCli = true, bool includeGui = true)
    {
        if (includeCli) File.WriteAllText(System.IO.Path.Combine(Path, "uniget.exe"), "fixture-cli");
        if (includeGui) File.WriteAllText(System.IO.Path.Combine(Path, "UniGetUI.exe"), "fixture-gui");
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed class UniGetUiTestWingetLocator : IWingetLocator
{
    public string ResolveExecutable() => @"C:\Fake\WindowsApps\winget.exe";
}

internal static class UniGetUiFixtures
{
    private static string Json(object value) => JsonSerializer.Serialize(value);

    public static ProcessOutput StatusOutput(bool running, string version = "2027.1.0") =>
        new(0, Json(new
        {
            running,
            transport = "named-pipe",
            tcpPort = 7058,
            namedPipeName = "UniGetUI.IPC",
            baseAddress = "http://localhost",
            version,
            buildNumber = 107
        }), string.Empty);

    public static object Manager(string name, string displayName, bool enabled, bool ready, string healthState, string? healthReason) =>
        new
        {
            name,
            displayName,
            enabled,
            ready,
            notificationsSuppressed = false,
            health = new { state = healthState, needsAttention = !ready, reason = healthReason }
        };

    public static ProcessOutput ManagersOutput(params object[] managers) =>
        new(0, Json(new { status = "success", managers }), string.Empty);

    public static ProcessOutput UiManagersOutput() => ManagersOutput(
        Manager("winget", "WinGet", enabled: true, ready: true, healthState: "healthy", healthReason: null),
        Manager("dotnet-tool", ".NET Tool", enabled: true, ready: true, healthState: "healthy", healthReason: null),
        Manager("scoop", "Scoop", enabled: false, ready: false, healthState: "needs-attention", healthReason: "Scoop is not installed."),
        Manager("chocolatey", "Chocolatey", enabled: true, ready: false, healthState: "unhealthy", healthReason: "Chocolatey is not installed."));

    public static object Package(
        string name,
        string id,
        string version,
        string newVersion,
        string source,
        string manager,
        bool isUpgradable,
        bool systemRestartPending = false,
        string? reportedScope = null) =>
        new
        {
            name,
            id,
            version,
            newVersion,
            source,
            manager,
            reportedScope,
            isUpgradable,
            systemRestartPending
        };

    public static object MinimalPackage(string name, string id) => new { name, id };

    public static ProcessOutput PackagesOutput(params object[] packages) =>
        new(0, Json(new { status = "success", packages }), string.Empty);

    public static ProcessOutput UpdatesOutput(params object[] updates) =>
        new(0, Json(new { status = "success", updates }), string.Empty);

    public static ProcessOutput InstallOutput(string id, string? version, string manager = "winget")
    {
        var package = new Dictionary<string, object?> { ["name"] = "Obsidian", ["id"] = id, ["manager"] = manager };
        if (!string.IsNullOrEmpty(version)) package["version"] = version;
        return new ProcessOutput(0, Json(new Dictionary<string, object?>
        {
            ["status"] = "success",
            ["command"] = "install-package",
            ["operationId"] = "op-fixture-1",
            ["operationStatus"] = "Completed",
            ["completed"] = true,
            ["message"] = null,
            ["package"] = package,
            ["output"] = new[] { "fixture installer output" }
        }), string.Empty);
    }

    public static ProcessOutput UpdatePackageOutput(string id, string? version, string manager = "winget")
    {
        var package = new Dictionary<string, object?> { ["name"] = "Obsidian", ["id"] = id, ["manager"] = manager };
        if (!string.IsNullOrEmpty(version)) package["version"] = version;
        return new ProcessOutput(0, Json(new Dictionary<string, object?>
        {
            ["status"] = "success",
            ["command"] = "update-package",
            ["operationId"] = "op-fixture-update-1",
            ["operationStatus"] = "Completed",
            ["completed"] = true,
            ["message"] = null,
            ["package"] = package,
            ["output"] = new[] { "fixture updater output" }
        }), string.Empty);
    }

    public static ProcessOutput UpdateManagerOutput(int queued = 1, int succeeded = 1) =>
        new(0, Json(new
        {
            status = "success",
            command = "update-manager",
            completed = true,
            queuedCount = queued,
            succeededCount = succeeded,
            failedCount = Math.Max(0, queued - succeeded),
            message = (string?)null,
            results = Array.Empty<object>()
        }), string.Empty);

    public static ProcessOutput ErrorOutput(int exitCode, string message, string stderr = "") =>
        new(exitCode, Json(new { status = "error", message }), stderr);
}
