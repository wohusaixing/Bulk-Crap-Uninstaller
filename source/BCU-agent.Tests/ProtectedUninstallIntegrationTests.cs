/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class ProtectedUninstallIntegrationTests
{
    private static readonly Regex FixedUninstallIntent = new("^uninstall --app-id app-[0-9a-f]{16}$", RegexOptions.CultureInvariant);

    [TestMethod]
    public void Eligibility_AcceptsValidSingleEntryAndDerivesOnlySharedHostIdentity()
    {
        var entry = ValidEntry("Fixture Editor");
        entry.UninstallString = "cmd.exe /c calc --force https://evil.invalid/payload";

        var evaluated = ProtectedUninstallSelection.Evaluate(new[] { entry });

        Assert.IsTrue(evaluated.Eligible, evaluated.Reason);
        Assert.IsNotNull(evaluated.Intent);
        var expectedId = AppRecord.FromEntry(entry).Id;
        Assert.IsTrue(Regex.IsMatch(expectedId, "^app-[0-9a-f]{16}$"));
        Assert.AreEqual(expectedId, evaluated.Intent!.AppId);
        Assert.AreEqual("uninstall --app-id " + expectedId, evaluated.Intent.Arguments);
        Assert.AreEqual("Fixture Editor", evaluated.Intent.DisplayName);
        StringAssert.Contains(evaluated.Reason, "受保护卸载条件");
        StringAssert.Contains(evaluated.Reason, "宿主重新核验");
        Assert.IsTrue(HasChinese(evaluated.Reason));

        // Raw upstream uninstall text/paths never leak into the fixed host argument vector.
        Assert.IsTrue(FixedUninstallIntent.IsMatch(evaluated.Intent.Arguments));
        Assert.IsFalse(evaluated.Intent.Arguments.Contains("calc", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(evaluated.Intent.Arguments.Contains("evil.invalid", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(evaluated.Intent.Arguments.Contains("--force", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Eligibility_RejectsEmptyMultipleAndEveryIneligibleEntryKind()
    {
        var noSelection = ProtectedUninstallSelection.Evaluate(Array.Empty<ApplicationUninstallerEntry?>());
        Assert.IsFalse(noSelection.Eligible);
        Assert.IsNull(noSelection.Intent);
        Assert.AreEqual(ProtectedUninstallSelection.NoSelectionReason, noSelection.Reason);

        var nullSelection = ProtectedUninstallSelection.Evaluate(null);
        Assert.IsFalse(nullSelection.Eligible);
        Assert.AreEqual(ProtectedUninstallSelection.NoSelectionReason, nullSelection.Reason);

        var multiple = ProtectedUninstallSelection.Evaluate(new[] { ValidEntry("One"), ValidEntry("Two") });
        Assert.IsFalse(multiple.Eligible);
        Assert.IsNull(multiple.Intent);
        Assert.AreEqual(ProtectedUninstallSelection.MultipleSelectionReason, multiple.Reason);

        var nullEntry = ProtectedUninstallSelection.Evaluate(new ApplicationUninstallerEntry?[] { null });
        Assert.IsFalse(nullEntry.Eligible);
        Assert.IsNull(nullEntry.Intent);
        Assert.AreEqual(ProtectedUninstallSelection.NullEntryReason, nullEntry.Reason);

        var protectedEntry = ValidEntry("Protected");
        protectedEntry.IsProtected = true;
        var protectedResult = ProtectedUninstallSelection.Evaluate(new[] { protectedEntry });
        Assert.IsFalse(protectedResult.Eligible);
        Assert.IsNull(protectedResult.Intent);
        StringAssert.Contains(protectedResult.Reason, "IsProtected");

        var systemEntry = ValidEntry("System");
        systemEntry.SystemComponent = true;
        var systemResult = ProtectedUninstallSelection.Evaluate(new[] { systemEntry });
        Assert.IsFalse(systemResult.Eligible);
        Assert.IsNull(systemResult.Intent);
        StringAssert.Contains(systemResult.Reason, "SystemComponent");

        var updateEntry = ValidEntry("Update");
        updateEntry.IsUpdate = true;
        var updateResult = ProtectedUninstallSelection.Evaluate(new[] { updateEntry });
        Assert.IsFalse(updateResult.Eligible);
        Assert.IsNull(updateResult.Intent);
        StringAssert.Contains(updateResult.Reason, "IsUpdate");

        var invalidEntry = ValidEntry("Invalid");
        invalidEntry.IsValid = false;
        var invalidResult = ProtectedUninstallSelection.Evaluate(new[] { invalidEntry });
        Assert.IsFalse(invalidResult.Eligible);
        Assert.IsNull(invalidResult.Intent);
        StringAssert.Contains(invalidResult.Reason, "IsValid=false");

        var noUninstallerEntry = ValidEntry("NoUninstaller");
        noUninstallerEntry.UninstallString = string.Empty;
        var noUninstallerResult = ProtectedUninstallSelection.Evaluate(new[] { noUninstallerEntry });
        Assert.IsFalse(noUninstallerResult.Eligible);
        Assert.IsNull(noUninstallerResult.Intent);
        StringAssert.Contains(noUninstallerResult.Reason, "UninstallPossible=false");
    }

    [TestMethod]
    public void Submit_InvalidOrProtectedOrMultipleSelection_NeverInspectsOrStartsHost()
    {
        var protectedEntry = ValidEntry("Protected");
        protectedEntry.IsProtected = true;
        var invalidEntry = ValidEntry("Invalid");
        invalidEntry.IsValid = false;
        var systemEntry = ValidEntry("System");
        systemEntry.SystemComponent = true;
        var updateEntry = ValidEntry("Update");
        updateEntry.IsUpdate = true;
        var impossibleEntry = ValidEntry("Impossible");
        impossibleEntry.UninstallString = string.Empty;

        var cases = new (IEnumerable<ApplicationUninstallerEntry?>? Selection, string ExpectedReason)[]
        {
            (null, ProtectedUninstallSelection.NoSelectionReason),
            (Array.Empty<ApplicationUninstallerEntry?>(), ProtectedUninstallSelection.NoSelectionReason),
            (new[] { ValidEntry("One"), ValidEntry("Two") }, ProtectedUninstallSelection.MultipleSelectionReason),
            (new ApplicationUninstallerEntry?[] { null }, ProtectedUninstallSelection.NullEntryReason),
            (new[] { protectedEntry }, ProtectedUninstallSelection.ProtectedEntryReason),
            (new[] { invalidEntry }, ProtectedUninstallSelection.InvalidEntryReason),
            (new[] { systemEntry }, ProtectedUninstallSelection.SystemComponentReason),
            (new[] { updateEntry }, ProtectedUninstallSelection.UpdateEntryReason),
            (new[] { impossibleEntry }, ProtectedUninstallSelection.NoUninstallerReason)
        };

        foreach (var (selection, expectedReason) in cases)
        {
            var inspectCalls = 0;
            var starterCalls = 0;
            var result = ProtectedUninstallLauncher.Submit(
                selection,
                () => { inspectCalls++; return ReadyHost(); },
                _ => { starterCalls++; return true; });

            Assert.AreEqual(ProtectedUninstallSubmitStatus.SelectionRejected, result.Status, expectedReason);
            Assert.IsFalse(result.Submitted);
            Assert.IsFalse(result.Cancelled);
            Assert.IsNull(result.Intent);
            Assert.AreEqual(0, inspectCalls, "Ineligible selection must not inspect/launch the host: " + expectedReason);
            Assert.AreEqual(0, starterCalls, "Ineligible selection must not invoke a starter: " + expectedReason);
            StringAssert.Contains(result.Message, expectedReason);
            StringAssert.Contains(result.Message, "未启动受保护宿主");
        }
    }

    [TestMethod]
    public void Submit_NotReadyOrFailedInspection_NeverStartsHost()
    {
        var entry = ValidEntry("Fixture Editor");
        var starterCalls = 0;

        var notReady = ProtectedUninstallLauncher.Submit(
            new[] { entry },
            () => new HostReadiness(false, "受保护宿主尚未安装。", null),
            _ => { starterCalls++; return true; });
        Assert.AreEqual(ProtectedUninstallSubmitStatus.HostNotReady, notReady.Status);
        Assert.IsFalse(notReady.Submitted);
        Assert.AreEqual(0, starterCalls);
        Assert.IsNotNull(notReady.Intent);
        StringAssert.Contains(notReady.Message, "受保护宿主未就绪");
        StringAssert.Contains(notReady.Message, "尚未安装");
        StringAssert.Contains(notReady.Message, "未提交卸载请求");

        var unsignedInspect = ProtectedUninstallLauncher.Submit(
            new[] { entry },
            () => throw new IOException("simulated inspection failure"),
            _ => { starterCalls++; return true; });
        Assert.AreEqual(ProtectedUninstallSubmitStatus.HostNotReady, unsignedInspect.Status);
        Assert.AreEqual(0, starterCalls);
        Assert.AreEqual(ProtectedUninstallLauncher.HostInspectionFailedMessage, unsignedInspect.Message);
    }

    [TestMethod]
    public void Submit_ValidSingle_CapturesOnlyFixedRunasHostLaunchAndNeverClaimsUninstallSuccess()
    {
        var entry = ValidEntry("Fixture Editor");
        entry.UninstallString = "cmd.exe /c calc & whoami --force";
        var expectedId = AppRecord.FromEntry(entry).Id;
        var inspectCalls = 0;
        var started = new List<ProcessStartInfo>();

        var result = ProtectedUninstallLauncher.Submit(
            new[] { entry },
            () => { inspectCalls++; return ReadyHost(); },
            info => { started.Add(info); return true; });

        Assert.AreEqual(ProtectedUninstallSubmitStatus.Submitted, result.Status);
        Assert.IsTrue(result.Submitted);
        Assert.IsFalse(result.Cancelled);
        Assert.AreEqual(1, inspectCalls);
        Assert.AreEqual(1, started.Count, "A valid submission must attempt exactly one host launch.");
        Assert.AreEqual(ProtectedUninstallLauncher.SubmittedMessage, result.Message);
        Assert.AreEqual("已向受保护宿主提交请求，请完成 UAC 与宿主自己的确认，结果由宿主核验。", result.Message);
        StringAssert.Contains(result.Message, "请完成 UAC 与宿主自己的确认");
        StringAssert.Contains(result.Message, "结果由宿主核验");
        Assert.IsFalse(result.Message.Contains("卸载成功", StringComparison.Ordinal));
        Assert.IsFalse(result.Message.Contains("已卸载", StringComparison.Ordinal));

        var psi = started[0];
        Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);
        Assert.IsTrue(psi.FileName.EndsWith(Path.Combine("BCU Agent", "host", "bcu-agent-host.exe"), StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("runas", psi.Verb);
        Assert.IsTrue(psi.UseShellExecute);
        Assert.AreEqual(Path.GetDirectoryName(HostLaunchPolicy.ProtectedHostExecutable), psi.WorkingDirectory);
        Assert.AreEqual("uninstall --app-id " + expectedId, psi.Arguments);
        Assert.IsTrue(FixedUninstallIntent.IsMatch(psi.Arguments));
        Assert.IsFalse(psi.Arguments.Contains("cmd", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(psi.Arguments.Contains("calc", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(psi.Arguments.Contains("whoami", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(psi.Arguments.Contains("--force", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(expectedId, result.Intent!.AppId);
    }

    [TestMethod]
    public void Submit_UacCancelledOrLaunchError_ReturnsHonestResultAndNeverRetriesOrFallsBack()
    {
        var entry = ValidEntry("Fixture Editor");
        var cancelledStarts = new List<ProcessStartInfo>();

        var cancelled = ProtectedUninstallLauncher.Submit(
            new[] { entry },
            ReadyHost,
            info =>
            {
                cancelledStarts.Add(info);
                throw new Win32Exception(1223); // ERROR_CANCELLED from ShellExecute runas.
            });

        Assert.AreEqual(ProtectedUninstallSubmitStatus.LaunchCancelled, cancelled.Status);
        Assert.IsTrue(cancelled.Cancelled);
        Assert.IsFalse(cancelled.Submitted);
        Assert.AreEqual(ProtectedUninstallLauncher.UacCancelledMessage, cancelled.Message);
        StringAssert.Contains(cancelled.Message, "已取消 UAC");
        StringAssert.Contains(cancelled.Message, "未执行卸载");
        StringAssert.Contains(cancelled.Message, "未重试");
        Assert.AreEqual(1, cancelledStarts.Count, "Cancelling UAC must not trigger a retry or another process.");
        Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, cancelledStarts[0].FileName);
        Assert.AreEqual("runas", cancelledStarts[0].Verb);
        Assert.IsNotNull(cancelled.Intent);

        var failedStartCalls = 0;
        var failedWin32 = ProtectedUninstallLauncher.Submit(
            new[] { entry },
            ReadyHost,
            _ => { failedStartCalls++; throw new Win32Exception(5); });
        Assert.AreEqual(ProtectedUninstallSubmitStatus.LaunchFailed, failedWin32.Status);
        Assert.IsFalse(failedWin32.Submitted);
        Assert.AreEqual(1, failedStartCalls);
        StringAssert.Contains(failedWin32.Message, "系统错误 5");
        StringAssert.Contains(failedWin32.Message, "不会自动重试");
        StringAssert.Contains(failedWin32.Message, "未执行卸载");

        var notStartedCalls = 0;
        var notStarted = ProtectedUninstallLauncher.Submit(
            new[] { entry },
            ReadyHost,
            _ => { notStartedCalls++; return false; });
        Assert.AreEqual(ProtectedUninstallSubmitStatus.LaunchFailed, notStarted.Status);
        Assert.AreEqual(1, notStartedCalls);
        StringAssert.Contains(notStarted.Message, "未确认请求已发出");
        Assert.IsFalse(notStarted.Submitted);
    }

    [TestMethod]
    public void MenuCopyAndState_AreChineseAndGateCommandOnSelectionAndHostReadiness()
    {
        var ready = ReadyHost();
        var notReady = new HostReadiness(false, "受保护宿主尚未安装。", null);
        var entry = ValidEntry("Fixture Editor");

        foreach (var text in new[]
                 {
                     ProtectedUninstallCopy.TopLevelMenuText, ProtectedUninstallCopy.TopLevelCommandText,
                     ProtectedUninstallCopy.ContextCommandText, ProtectedUninstallCopy.SafetyNote,
                     ProtectedUninstallCopy.HostReadyStatus, ProtectedUninstallCopy.HostNotReadyStatus,
                     ProtectedUninstallCopy.CommandReadyTooltip, ProtectedUninstallLauncher.SubmittedMessage,
                     ProtectedUninstallLauncher.UacCancelledMessage, ProtectedUninstallSelection.NoSelectionReason,
                     ProtectedUninstallSelection.MultipleSelectionReason, ProtectedUninstallSelection.ProtectedEntryReason
                 })
        {
            Assert.IsTrue(HasChinese(text), "Expected Chinese user-facing copy: " + text);
        }

        StringAssert.Contains(ProtectedUninstallCopy.TopLevelMenuText, "安全工具");
        StringAssert.Contains(ProtectedUninstallCopy.TopLevelCommandText, "受保护卸载所选软件");
        StringAssert.Contains(ProtectedUninstallCopy.ContextCommandText, "受保护卸载（安全模式）");
        StringAssert.Contains(ProtectedUninstallCopy.SafetyNote, "不会直接卸载或删除软件");
        StringAssert.Contains(ProtectedUninstallCopy.HostReadyStatus, "已就绪（签名有效）");
        StringAssert.Contains(ProtectedUninstallCopy.HostNotReadyStatus, "未就绪");

        var readyState = ProtectedUninstallMenuPolicy.Build(new[] { entry }, ready);
        Assert.IsTrue(readyState.CommandEnabled);
        Assert.AreEqual(ProtectedUninstallCopy.CommandReadyTooltip, readyState.CommandTooltip);
        Assert.AreEqual(ProtectedUninstallCopy.HostReadyStatus, readyState.HostStatusText);
        StringAssert.StartsWith(readyState.SelectionStatusText, ProtectedUninstallCopy.SelectionPrefix);
        StringAssert.Contains(readyState.SelectionStatusText, "Fixture Editor");
        StringAssert.Contains(readyState.SelectionStatusText, "可提交");

        var notReadyState = ProtectedUninstallMenuPolicy.Build(new[] { entry }, notReady);
        Assert.IsFalse(notReadyState.CommandEnabled);
        Assert.AreEqual(ProtectedUninstallCopy.HostNotReadyStatus, notReadyState.HostStatusText);
        StringAssert.Contains(notReadyState.CommandTooltip, "受保护宿主未就绪");
        StringAssert.Contains(notReadyState.CommandTooltip, "尚未安装");
        StringAssert.Contains(notReadyState.SelectionStatusText, "Fixture Editor");
        StringAssert.Contains(notReadyState.SelectionStatusText, "宿主未就绪，暂不可提交");

        var noneState = ProtectedUninstallMenuPolicy.Build(Array.Empty<ApplicationUninstallerEntry>(), ready);
        Assert.IsFalse(noneState.CommandEnabled);
        Assert.AreEqual(ProtectedUninstallCopy.HostReadyStatus, noneState.HostStatusText);
        StringAssert.Contains(noneState.CommandTooltip, "未选择软件");
        StringAssert.Contains(noneState.SelectionStatusText, "未选择软件");

        var multipleState = ProtectedUninstallMenuPolicy.Build(new[] { ValidEntry("One"), ValidEntry("Two") }, ready);
        Assert.IsFalse(multipleState.CommandEnabled);
        StringAssert.Contains(multipleState.CommandTooltip, "只接受恰好一个软件");
        StringAssert.Contains(multipleState.SelectionStatusText, "只接受恰好一个软件");

        var protectedEntry = ValidEntry("Protected");
        protectedEntry.IsProtected = true;
        var protectedState = ProtectedUninstallMenuPolicy.Build(new[] { protectedEntry }, ready);
        Assert.IsFalse(protectedState.CommandEnabled);
        StringAssert.Contains(protectedState.CommandTooltip, "受保护（IsProtected）");
        StringAssert.Contains(protectedState.SelectionStatusText, "受保护（IsProtected）");

        var longName = ValidEntry(new string('名', 80));
        var longNameState = ProtectedUninstallMenuPolicy.Build(new[] { longName }, ready);
        Assert.IsTrue(longNameState.CommandEnabled);
        StringAssert.Contains(longNameState.SelectionStatusText, "…");
        Assert.IsFalse(longNameState.SelectionStatusText.Contains(new string('名', 80), StringComparison.Ordinal));
    }

    [TestMethod]
    public void Eligibility_AndSubmit_RejectOriginalTweakScriptEntriesWithoutStartingHost()
    {
        var tweak = ValidEntry("Disable telemetry tweak");
        tweak.RatingId = "Tweak-DisableTelemetry";
        Assert.IsTrue(tweak.IsScriptTweak, "Fixture must be recognized by upstream as a Tweak script.");

        var evaluated = ProtectedUninstallSelection.Evaluate(new[] { tweak });
        Assert.IsFalse(evaluated.Eligible);
        Assert.IsNull(evaluated.Intent);
        Assert.AreEqual(ProtectedUninstallSelection.TweakEntryReason, evaluated.Reason);
        StringAssert.Contains(evaluated.Reason, "IsScriptTweak");
        StringAssert.Contains(evaluated.Reason, "旧版脚本执行已禁用");

        var inspectCalls = 0;
        var starterCalls = 0;
        var result = ProtectedUninstallLauncher.Submit(
            new[] { tweak },
            () => { inspectCalls++; return ReadyHost(); },
            _ => { starterCalls++; return true; });
        Assert.AreEqual(ProtectedUninstallSubmitStatus.SelectionRejected, result.Status);
        Assert.IsFalse(result.Submitted);
        Assert.IsNull(result.Intent);
        Assert.AreEqual(0, inspectCalls);
        Assert.AreEqual(0, starterCalls);
        StringAssert.Contains(result.Message, "旧版脚本执行已禁用");
    }

    private static HostReadiness ReadyHost() =>
        new(true, "受保护宿主已位于管理员保护路径，且 Authenticode 签名证据有效。", "CN=Protected Host Publisher");

    private static ApplicationUninstallerEntry ValidEntry(string name)
    {
        var key = Guid.NewGuid().ToString("N");
        return new ApplicationUninstallerEntry
        {
            DisplayName = name,
            DisplayVersion = "1.2.3",
            Publisher = "Fixture Publisher",
            InstallLocation = @"C:\Fixture\" + key,
            RegistryKeyName = "Fixture-" + key,
            RegistryPath = @"HKLM\Software\Fixture\" + key,
            UninstallerKind = UninstallerType.Msiexec,
            BundleProviderKey = Guid.NewGuid(),
            UninstallString = "MsiExec.exe /X{11111111-1111-1111-1111-111111111111}",
            IsValid = true,
            IsProtected = false,
            SystemComponent = false,
            IsUpdate = false
        };
    }

    private static bool HasChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var ch in text)
            if (ch >= '\u4e00' && ch <= '\u9fff') return true;
        return false;
    }
}
