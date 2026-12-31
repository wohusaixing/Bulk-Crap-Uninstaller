/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

/// <summary>
/// Tests for the original-BCU host-center and read-only update dialogs. They load the built original
/// assembly through reflection so BCU-agent.Tests does not need a new project reference. Every
/// production socket/process/host check is injected with a fake; no real UAC or network is used.
/// </summary>
[TestClass]
public sealed class OriginalResultUpdateUiTests
{
    private const string OriginalAssemblyName = "BCUninstaller.dll";
    private const string SafeNamespace = "BulkCrapUninstaller.SafeOperations.";
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 31, 2, 0, 0, TimeSpan.Zero);
    private static readonly Lazy<Assembly> OriginalAssembly = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, OriginalAssemblyName);
        Assert.IsTrue(File.Exists(path), "Build the original BulkCrapUninstaller project before running these tests: " + path);
        return Assembly.LoadFrom(path);
    });

    [TestMethod]
    public void HostCenterTextAndPolicy_AreChineseAndGateEveryHostActionOnReadiness()
    {
        var notReady = new HostReadiness(false, "受保护宿主尚未安装。", "Unsigned Test Signer");
        var ready = new HostReadiness(true, "受保护宿主位于受保护路径且签名有效。", "BCU Test Publisher");

        var details = Static<string>("OriginalHostCenterPolicy", "DescribeHostDetails", notReady, @"C:\Program Files\BCU Agent\host\bcu-agent-host.exe");
        StringAssert.Contains(details, "受保护执行宿主");
        StringAssert.Contains(details, @"C:\Program Files\BCU Agent\host\bcu-agent-host.exe");
        StringAssert.Contains(details, "签名主体：Unsigned Test Signer");
        StringAssert.Contains(details, "是否就绪：否");
        StringAssert.Contains(details, "受保护宿主尚未安装");
        StringAssert.Contains(details, "按钮保持禁用");

        var auditReason = Out("OriginalHostCenterPolicy", "CanLaunchReview", notReady, null);
        StringAssert.Contains(auditReason, "未就绪");
        Assert.IsTrue((bool)InvokeStatic("OriginalHostCenterPolicy", "CanLaunchReview", notReady, null)! == false);
        Assert.IsTrue((bool)InvokeStatic("OriginalHostCenterPolicy", "CanLaunchReview", ready, null)!);

        var invalidChoiceReason = Out("OriginalHostCenterPolicy", "CanRestore", ready, null, null);
        StringAssert.Contains(invalidChoiceReason, "选择");
        Assert.IsFalse((bool)InvokeStatic("OriginalHostCenterPolicy", "CanRestore", ready, null, null)!);

        StringAssert.Contains(Static<string>("OriginalHostText", "DescribeHostStatus", "Verified"), "已验证");
        StringAssert.Contains(Static<string>("OriginalHostText", "DescribeHostAction", "RestoreBackup"), "恢复备份");
        StringAssert.Contains(Static<string>("OriginalHostText", "DescribeHostUnavailable", "The result projection JSON is malformed and was ignored."), "格式损坏");
        StringAssert.Contains(Static<string>("OriginalHostText", "DescribeReviewUnavailable", "No display copy is available yet."), "尚无显示副本");
        StringAssert.Contains(Static<string>("OriginalHostText", "DescribeHostUnavailable", "No host result projection is available yet."), "尚无宿主结果投影");
    }

    [TestMethod]
    public void HostResultProjection_UsesChineseFormattingAndNeverTreatsAnOldResultAsTheCurrentRequest()
    {
        var oldEnvelope = Envelope(BaseTime.AddMinutes(-10), BaseTime.AddMinutes(-9), "Verified", "RestoreBackup", "恢复测试");
        var latestOld = new HostResultLoad(true, null, oldEnvelope);
        var history = new[] { oldEnvelope };

        var requestedAt = BaseTime;
        var waiting = InvokeStatic("OriginalHostResultPresenter", "Build", latestOld, history, true, (DateTimeOffset?)requestedAt, requestedAt.AddMinutes(1))!;
        Assert.AreEqual(false, Prop<bool>(waiting, "HasNewResult"));
        var waitingText = Prop<string>(waiting, "Text");
        StringAssert.Contains(waitingText, "正在等待新的受保护宿主结果");
        StringAssert.Contains(waitingText, "注意：这是先前结果");
        StringAssert.Contains(waitingText, "结果投影仅用于展示");
        StringAssert.Contains(waitingText, "不是批准");
        StringAssert.Contains(waitingText, "恢复备份（RestoreBackup）");
        StringAssert.Contains(waitingText, "已验证（Verified）");

        var timedOut = InvokeStatic("OriginalHostResultPresenter", "Build", latestOld, history, true, (DateTimeOffset?)requestedAt, requestedAt.AddMinutes(6))!;
        Assert.AreEqual(false, Prop<bool>(timedOut, "HasNewResult"));
        StringAssert.Contains(Prop<string>(timedOut, "Text"), "5 分钟内未收到新结果，结果未知");
        StringAssert.Contains(Prop<string>(timedOut, "State"), "旧结果不会被当作本次请求的完成");

        var newEnvelope = Envelope(BaseTime.AddSeconds(-1), BaseTime.AddSeconds(2), "Verified", "RestoreBackup", "恢复完成");
        var latestNew = new HostResultLoad(true, null, newEnvelope);
        var arrived = InvokeStatic("OriginalHostResultPresenter", "Build", latestNew, new[] { newEnvelope, oldEnvelope }, true, (DateTimeOffset?)requestedAt, BaseTime.AddSeconds(3))!;
        Assert.AreEqual(true, Prop<bool>(arrived, "HasNewResult"));
        StringAssert.Contains(Prop<string>(arrived, "State"), "最新宿主结果：已验证");
        StringAssert.Contains(Prop<string>(arrived, "Text"), "恢复完成");

        var malformed = InvokeStatic("OriginalHostResultPresenter", "Build",
            new HostResultLoad(false, "The result projection JSON is malformed and was ignored.", null),
            Array.Empty<HostResultEnvelope>(), false, null, BaseTime)!;
        Assert.AreEqual(false, Prop<bool>(malformed, "HasNewResult"));
        StringAssert.Contains(Prop<string>(malformed, "Text"), "格式损坏");
        StringAssert.Contains(Prop<string>(malformed, "Text"), "尚无结果");
    }

    [TestMethod]
    public void BackupChoices_ListOnlyRestorableValidIdsAndDisplayCategoryStatusTargetAndFullId()
    {
        const string restorableId = "0123456789abcdef0123456789abcdef";
        const string secondId = "fedcba9876543210fedcba9876543210";
        var view = new HostBackupListView
        {
            GeneratedAtUtc = BaseTime,
            Backups = new[]
            {
                new HostBackupEntryView { Id = restorableId, Category = "RegistryValue", DisplayTarget = @"HKEY_CURRENT_USER\Software\Demo\Value", Status = "quarantined", RecordedAtUtc = BaseTime, Restorable = true },
                new HostBackupEntryView { Id = secondId, Category = "File", DisplayTarget = @"C:\Users\Example\demo.txt", Status = "quarantined", Restorable = false },
                new HostBackupEntryView { Id = "not-a-valid-backup-id", Category = "File", DisplayTarget = "invalid id record", Status = "quarantined", Restorable = true }
            }
        };
        var choices = ((System.Collections.IEnumerable)InvokeStatic("OriginalHostCenterPolicy", "BuildBackupChoices", (HostBackupListView?)view)!).Cast<object>().ToList();
        Assert.AreEqual(1, choices.Count, "Only Restorable entries with a valid 32-hex ID may be offered.");
        var text = choices[0].ToString()!;
        StringAssert.Contains(text, "注册表值");
        StringAssert.Contains(text, "已隔离");
        StringAssert.Contains(text, @"HKEY_CURRENT_USER\Software\Demo\Value");
        StringAssert.Contains(text, restorableId);
        Assert.IsTrue(HasChinese(text));

        var review = Static<string>("OriginalReviewPresenter", "Build", null, "No display copy is available yet.", view, null);
        StringAssert.Contains(review, "用户可写的显示副本");
        StringAssert.Contains(review, "不是权威记录");
        StringAssert.Contains(review, "尚无显示副本");
        StringAssert.Contains(review, @"HKEY_CURRENT_USER\Software\Demo\Value");
        StringAssert.Contains(review, "可恢复：否");
        StringAssert.Contains(review, restorableId);
        StringAssert.Contains(review, "not-a-valid-backup-id");
    }

    [TestMethod]
    public void HostActionLauncher_SubmitsOnlyStrictRunasIntentsOnceAndReportsCancelOrHostNotReadyWithoutRetry()
    {
        var ready = new HostReadiness(true, "受保护宿主已就绪。", "Test Signer");
        var notReady = new HostReadiness(false, "受保护宿主尚未部署。", null);
        const string auditArgs = "host-audit --limit 100";
        const string backupListArgs = "list-backups";
        const string restoreArgs = "restore-backup --id 0123456789abcdef0123456789abcdef";

        var notReadyStarts = 0;
        var notReadyResult = InvokeStatic("OriginalHostActionLauncher", "Submit", auditArgs, "审计导出", notReady,
            (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo, (Func<ProcessStartInfo, bool>)(_ => { notReadyStarts++; return true; }))!;
        Assert.AreEqual("HostNotReady", Prop<object>(notReadyResult, "Status").ToString());
        Assert.AreEqual(0, notReadyStarts);
        StringAssert.Contains(Prop<string>(notReadyResult, "Message"), "未就绪");
        StringAssert.Contains(Prop<string>(notReadyResult, "Message"), "未启动任何宿主操作");

        foreach (var invalid in new[] { "uninstall --app-id invalid", "restore-backup --id not-hex", "install --url https://example.test/a.exe --source vendor --force", "" })
        {
            var badStarts = 0;
            var bad = InvokeStatic("OriginalHostActionLauncher", "Submit", invalid, "审计导出", ready,
                (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo, (Func<ProcessStartInfo, bool>)(_ => { badStarts++; return true; }))!;
            Assert.AreEqual("StrategyRejected", Prop<object>(bad, "Status").ToString(), invalid);
            Assert.AreEqual(0, badStarts, invalid);
            StringAssert.Contains(Prop<string>(bad, "Message"), "启动策略拒绝");
        }

        foreach (var (arguments, kind) in new[] { (auditArgs, "审计导出"), (backupListArgs, "备份列表"), (restoreArgs, "恢复所选备份") })
        {
            var starts = new List<ProcessStartInfo>();
            var submitted = InvokeStatic("OriginalHostActionLauncher", "Submit", arguments, kind, ready,
                (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo,
                (Func<ProcessStartInfo, bool>)(psi => { starts.Add(psi); return true; }))!;
            Assert.AreEqual("Submitted", Prop<object>(submitted, "Status").ToString(), kind);
            Assert.AreEqual(1, starts.Count, kind);
            Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, starts[0].FileName);
            Assert.AreEqual("runas", starts[0].Verb);
            Assert.IsTrue(starts[0].UseShellExecute);
            Assert.AreEqual(arguments, starts[0].Arguments);
            StringAssert.Contains(Prop<string>(submitted, "Message"), "已请求受保护宿主");
            StringAssert.Contains(Prop<string>(submitted, "Message"), "请完成 UAC");
            StringAssert.Contains(Prop<string>(submitted, "Message"), "界面只读取显示副本");
        }

        var cancelCalls = 0;
        var cancelled = InvokeStatic("OriginalHostActionLauncher", "Submit", restoreArgs, "恢复所选备份", ready,
            (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo,
            (Func<ProcessStartInfo, bool>)(_ => { cancelCalls++; throw new Win32Exception(1223); }))!;
        Assert.AreEqual("LaunchCancelled", Prop<object>(cancelled, "Status").ToString());
        Assert.AreEqual(1, cancelCalls, "A cancelled UAC prompt must not be retried.");
        Assert.IsTrue(Prop<bool>(cancelled, "Cancelled"));
        StringAssert.Contains(Prop<string>(cancelled, "Message"), "已取消 UAC，未执行，不重试");

        var failCalls = 0;
        var failed = InvokeStatic("OriginalHostActionLauncher", "Submit", auditArgs, "审计导出", ready,
            (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo,
            (Func<ProcessStartInfo, bool>)(_ => { failCalls++; throw new Win32Exception(5); }))!;
        Assert.AreEqual("LaunchFailed", Prop<object>(failed, "Status").ToString());
        Assert.AreEqual(1, failCalls);
        StringAssert.Contains(Prop<string>(failed, "Message"), "系统错误 5");
        StringAssert.Contains(Prop<string>(failed, "Message"), "不会自动重试");
    }

    [TestMethod]
    public void GitHubPolicy_RequiresMappedAppValidHigherVersionUniqueInstallerAssetAndStrictLaunchIntent()
    {
        var app = App();
        var notMapped = App(about: "https://example.test/demo", installSource: "github");
        var gitHub = new GitHubUpdateService(() => new HttpClient(new NeverRequestHandler(), false));

        Assert.IsFalse((bool)InvokeStatic("OriginalGitHubUpdatePolicy", "CanCheck", null, null, false, null)!);
        Assert.IsFalse((bool)InvokeStatic("OriginalGitHubUpdatePolicy", "CanCheck", gitHub, notMapped, false, null)!);
        Assert.IsFalse((bool)InvokeStatic("OriginalGitHubUpdatePolicy", "CanCheck", gitHub, app, true, null)!, "Busy state must block checking.");

        var assets = new[]
        {
            new GitHubReleaseAsset("docs.zip", 10, "https://github.com/acme/demo/releases/download/v2.0.0/docs.zip"),
            new GitHubReleaseAsset("setup.exe", 12345, "https://github.com/acme/demo/releases/download/v2.0.0/setup.exe"),
            new GitHubReleaseAsset("setup.msi", 67890, "https://github.com/acme/demo/releases/download/v2.0.0/setup.msi", new string('a', 64))
        };
        Assert.AreEqual("setup.exe", Static<string>("OriginalGitHubUpdatePolicy", "PreferredAssetName", new object?[] { assets }));
        Assert.AreEqual("docs.zip", Static<string>("OriginalGitHubUpdatePolicy", "PreferredAssetName", new object?[] { new[] { assets[0] } }));
        var update = Result(GitHubUpdateStatus.UpdateAvailable, "v2.0.0", app.DisplayVersion, new GitHubRepositoryMapping("acme", "demo"), assets);

        Assert.IsTrue(TryBuild(app, app.Id, update, "setup.exe", out var args, out var reason), reason);
        Assert.AreEqual("upgrade-github --app-id " + app.Id + " --repo acme/demo --tag v2.0.0 --asset setup.exe", args);
        StringAssert.Contains(reason, "未提供发布者摘要");
        StringAssert.Contains(reason, "有效签名");
        StringAssert.Contains(reason, "确认");

        Assert.IsTrue(TryBuild(app, app.Id, update, "setup.msi", out var msiArgs, out var msiReason), msiReason);
        StringAssert.Contains(msiArgs, "--asset setup.msi");
        StringAssert.Contains(msiReason, "比对 GitHub 摘要");
        StringAssert.Contains(msiReason, "实际 SHA256");

        foreach (var invalidAsset in new[] { "docs.zip", "setup.exe --force", "missing.exe", "" })
        {
            Assert.IsFalse(TryBuild(app, app.Id, update, invalidAsset, out var rejectedArgs, out var rejectedReason), invalidAsset);
            Assert.AreEqual(string.Empty, rejectedArgs);
            Assert.IsTrue(HasChinese(rejectedReason), invalidAsset);
        }
        Assert.IsFalse(TryBuild(app, "app-ffffffffffffffff", update, "setup.exe", out _, out var staleReason));
        StringAssert.Contains(staleReason, "当前应用");
        Assert.IsFalse(TryBuild(app, app.Id, Result(GitHubUpdateStatus.UpdateAvailable, "v2.0.0", "1.2.3", new GitHubRepositoryMapping("other", "demo"), assets), "setup.exe", out _, out var repoReason));
        StringAssert.Contains(repoReason, "仓库不一致");
        Assert.IsFalse(TryBuild(app, app.Id, Result(GitHubUpdateStatus.UpdateAvailable, "v1.2.3", "1.2.3", new GitHubRepositoryMapping("acme", "demo"), assets), "setup.exe", out _, out var equalReason));
        StringAssert.Contains(equalReason, "高于已安装版本");
        Assert.IsFalse(TryBuild(app, app.Id, Result(GitHubUpdateStatus.UpToDate, "v1.2.3", "1.2.3", new GitHubRepositoryMapping("acme", "demo"), assets), "setup.exe", out _, out var oldReason));
        StringAssert.Contains(oldReason, "最新版本");
        Assert.IsFalse(TryBuild(app, app.Id, Result(GitHubUpdateStatus.Unknown, "v2.0.0", "1.2.3", new GitHubRepositoryMapping("acme", "demo"), assets), "setup.exe", out _, out var unknownReason));
        StringAssert.Contains(unknownReason, "未知");

        // A publisher-supplied asset name containing whitespace must still be rejected by HostLaunchPolicy.
        var malicious = new[] { new GitHubReleaseAsset("setup --force.exe", 10, "https://github.com/acme/demo/releases/download/v2.0.0/setup.exe") };
        Assert.IsFalse(TryBuild(app, app.Id, Result(GitHubUpdateStatus.UpdateAvailable, "v2.0.0", "1.2.3", new GitHubRepositoryMapping("acme", "demo"), malicious), "setup --force.exe", out _, out var injectReason));
        StringAssert.Contains(injectReason, "宿主启动策略");
        Assert.IsFalse(TryBuild(app, app.Id, Result(GitHubUpdateStatus.UpdateAvailable, "v2.0.0", "1.2.3", new GitHubRepositoryMapping("acme", "demo"), new[] { assets[1], assets[1] }), "setup.exe", out _, out var duplicateReason));
        StringAssert.Contains(duplicateReason, "多个同名资产");
        Assert.IsFalse(TryBuild(notMapped, notMapped.Id, update, "setup.exe", out _, out var unmappedReason));
        StringAssert.Contains(unmappedReason, "仓库");
        Assert.IsFalse(TryBuild(null, "app-0000000000000000", update, "setup.exe", out _, out _));
    }

    [TestMethod]
    public void UpdateTextAndScoopPolicy_TranslateReadOnlyEvidenceAndDisallowUnsafeMappings()
    {
        var app = App();
        var assets = new[]
        {
            new GitHubReleaseAsset("setup.exe", 12345, "https://github.com/acme/demo/releases/download/v2.0.0/setup.exe")
        };
        var update = Result(GitHubUpdateStatus.UpdateAvailable, "v2.0.0", "1.0.0", new GitHubRepositoryMapping("acme", "demo"), assets, BaseTime.AddHours(1));
        var gitHubText = Static<string>("OriginalUpdateText", "DescribeGitHubUpdate", app, update);
        StringAssert.Contains(gitHubText, "发现可用更新（UpdateAvailable）");
        StringAssert.Contains(gitHubText, "版本：当前 1.0.0 → 最新发布 v2.0.0");
        StringAssert.Contains(gitHubText, "仓库：acme/demo");
        StringAssert.Contains(gitHubText, "发布时间：");
        StringAssert.Contains(gitHubText, "setup.exe");
        StringAssert.Contains(gitHubText, "12,345 字节");
        StringAssert.Contains(gitHubText, "未提供发布者 SHA256 摘要（缺失风险）");
        StringAssert.Contains(gitHubText, "没有下载");
        var upToDate = Static<string>("OriginalUpdateText", "DescribeGitHubUpdate", app, Result(GitHubUpdateStatus.UpToDate, "v1.0.0", "1.0.0", new GitHubRepositoryMapping("acme", "demo"), assets));
        StringAssert.Contains(upToDate, "已是最新（UpToDate）");
        var unknown = Static<string>("OriginalUpdateText", "DescribeGitHubUpdate", app, Result(GitHubUpdateStatus.Unknown, null, "1.0.0", new GitHubRepositoryMapping("acme", "demo"), Array.Empty<GitHubReleaseAsset>(), reason: "GitHub API returned 403 (rate limit or access forbidden)."));
        StringAssert.Contains(unknown, "未知（Unknown）");
        StringAssert.Contains(unknown, "403");
        StringAssert.Contains(unknown, "限流");
        var unmapped = Static<string>("OriginalUpdateText", "DescribeGitHubUpdate", App(about: "https://example.test/demo"), null);
        StringAssert.Contains(unmapped, "不会猜测仓库");
        StringAssert.Contains(unmapped, "不会请求网络");
        Assert.IsTrue(HasChinese(Static<string>("OriginalUpdateText", "DescribeAppSummary", app)));
        StringAssert.Contains(Static<string>("OriginalUpdateText", "DescribeAppSummary", new object?[] { null }), "未提供有效应用");

        using var temp = new TempDirectory();
        var scoopRoot = Path.Combine(temp.Path, "scoop");
        var scoopApp = Path.Combine(scoopRoot, "apps", "demo", "current");
        Directory.CreateDirectory(scoopApp);
        var scoop = new ScoopUpdateService(scoopRoot);
        var mapped = new AppRecord
        {
            Id = app.Id, DisplayName = "Demo App", DisplayVersion = "1.0.0",
            InstallLocation = scoopApp
        };
        var outside = new AppRecord { Id = app.Id, DisplayName = "Demo App", DisplayVersion = "1.0.0", InstallLocation = temp.Path };
        Assert.IsTrue((bool)InvokeStatic("OriginalScoopUpdatePolicy", "CanCheck", scoop, mapped, false, null)!);
        Assert.IsFalse((bool)InvokeStatic("OriginalScoopUpdatePolicy", "CanCheck", scoop, outside, false, null)!);
        Assert.IsFalse((bool)InvokeStatic("OriginalScoopUpdatePolicy", "CanCheck", null, mapped, false, null)!);
        Assert.IsFalse((bool)InvokeStatic("OriginalScoopUpdatePolicy", "CanCheck", scoop, mapped, true, null)!);
        var scoopAvailabilityReason = Out("OriginalScoopUpdatePolicy", "CanCheck", scoop, outside, false, null);
        StringAssert.Contains(scoopAvailabilityReason, "不能从名称猜测");

        var scoopResult = new ScoopUpdateResult
        {
            Status = ScoopUpdateStatus.UpdateAvailable,
            AppName = "demo",
            ScoopRoot = scoopRoot,
            Bucket = "main",
            InstalledVersion = "1.0.0",
            AvailableVersion = "2.0.0",
            InstalledManifestPath = Path.Combine(scoopApp, "manifest.json"),
            AvailableManifestPath = Path.Combine(scoopRoot, "buckets", "main", "bucket", "demo.json"),
            Reason = "Bucket 'main' reports version 2.0.0, newer than installed version 1.0.0."
        };
        var scoopText = Static<string>("OriginalUpdateText", "DescribeScoopUpdate", mapped, scoopResult);
        StringAssert.Contains(scoopText, "发现可用更新（UpdateAvailable）");
        StringAssert.Contains(scoopText, "已安装版本 1.0.0");
        StringAssert.Contains(scoopText, "2.0.0");
        StringAssert.Contains(scoopText, "Scoop 应用名：demo");
        StringAssert.Contains(scoopText, "Scoop 根目录：" + scoopRoot);
        StringAssert.Contains(scoopText, "桶（bucket）：main");
        StringAssert.Contains(scoopText, "manifest.json");
        StringAssert.Contains(scoopText, "未调用 Scoop 或 PowerShell");
        StringAssert.Contains(scoopText, "Scoop 实际升级尚未实现");
    }

    [TestMethod]
    public void HostCenterDialog_NotReadyDisablesAllLaunchButtonsButKeepsLocalRefreshAvailable()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var results = new HostResultStore(Path.Combine(temp.Path, "results"));
            var review = new HostReviewStore(Path.Combine(temp.Path, "review"));
            const string backupId = "0123456789abcdef0123456789abcdef";
            review.SaveAudit(AuditView());
            review.SaveBackups(BackupView(backupId));
            results.Save(Envelope(BaseTime.AddMinutes(-2), BaseTime.AddMinutes(-1), "Failed", "RestoreBackup", "旧结果"));

            var hostReady = false;
            var inspectCalls = 0;
            Func<HostReadiness> inspect = () => { inspectCalls++; return hostReady ? Ready() : new HostReadiness(false, "受保护宿主尚未安装。", null); };
            var starts = new List<ProcessStartInfo>();
            var form = CreateHostCenterDialog(inspect, results, review, psi => { starts.Add(psi); return true; }, () => BaseTime);
            using (form)
            {
                form.CreateControl();
                form.PerformLayout();
                Assert.IsTrue(inspectCalls >= 1);
                var hostText = Field<RichTextBox>(form, "_hostStatus").Text;
                StringAssert.Contains(hostText, "是否就绪：否");
                StringAssert.Contains(hostText, "受保护宿主尚未安装");
                var status = Field<Label>(form, "_statusLabel").Text;
                StringAssert.Contains(status, "未就绪");
                StringAssert.Contains(status, "按钮保持禁用");

                Assert.IsFalse(Field<Button>(form, "_exportAudit").Enabled);
                Assert.IsFalse(Field<Button>(form, "_listBackups").Enabled);
                Assert.IsFalse(Field<Button>(form, "_restoreBackup").Enabled);
                Assert.IsTrue(Field<Button>(form, "_refreshHost").Enabled);
                Assert.IsTrue(Field<Button>(form, "_refreshResult").Enabled);
                Assert.IsTrue(Field<Button>(form, "_refreshReview").Enabled);

                var combo = Field<ComboBox>(form, "_backupChoices");
                Assert.AreEqual(1, combo.Items.Count, "Only the restorable backup may be offered even before host readiness.");
                Assert.IsTrue(combo.Enabled);
                combo.SelectedIndex = 0;
                InvokePrivate(form, "UpdateButtons");
                Assert.IsFalse(Field<Button>(form, "_restoreBackup").Enabled, "Selecting a restorable backup cannot bypass host readiness.");
                InvokePrivate(form, "LaunchRestoreBackup");
                Assert.AreEqual(0, starts.Count);
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "未就绪");

                var reviewText = Field<RichTextBox>(form, "_reviewOutput").Text;
                StringAssert.Contains(reviewText, "用户可写的显示副本");
                StringAssert.Contains(reviewText, "不是权威记录");
                StringAssert.Contains(reviewText, "受保护审计显示副本");
                StringAssert.Contains(reviewText, "生成时间：");
                StringAssert.Contains(reviewText, "受保护备份显示副本");
                StringAssert.Contains(reviewText, @"C:\Users\Example\demo.txt");
                StringAssert.Contains(reviewText, "可恢复：是");
                StringAssert.Contains(reviewText, backupId);
                string? resultText = Field<RichTextBox>(form, "_resultOutput").Text;
                StringAssert.Contains(resultText, "结果投影（仅用于展示");
                StringAssert.Contains(resultText, "旧结果");
            }
        });
    }

    [TestMethod]
    public void HostCenterDialog_ReadyRestoreSubmitsOnceWaitsForNewResultAndCancelDoesNotRetry()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var results = new HostResultStore(Path.Combine(temp.Path, "results"));
            var review = new HostReviewStore(Path.Combine(temp.Path, "review"));
            const string backupId = "0123456789abcdef0123456789abcdef";
            review.SaveAudit(AuditView());
            review.SaveBackups(BackupView(backupId));
            var oldEnvelope = Envelope(BaseTime.AddMinutes(-5), BaseTime.AddMinutes(-4), "Verified", "AuditExport", "旧结果");
            results.Save(oldEnvelope);

            var now = BaseTime;
            var starts = new List<ProcessStartInfo>();
            var starterMode = "ok";
            Func<ProcessStartInfo, bool> starter = psi =>
            {
                starts.Add(psi);
                if (starterMode == "cancel") throw new Win32Exception(1223);
                return true;
            };
            var form = CreateHostCenterDialog(Ready, results, review, starter, () => now);
            using (form)
            {
                form.CreateControl();
                form.PerformLayout();
                Assert.IsTrue(Field<Button>(form, "_exportAudit").Enabled);
                Assert.IsTrue(Field<Button>(form, "_listBackups").Enabled);
                var combo = Field<ComboBox>(form, "_backupChoices");
                Assert.AreEqual(1, combo.Items.Count);
                Assert.IsFalse(Field<Button>(form, "_restoreBackup").Enabled, "No backup is selected yet.");
                combo.SelectedIndex = 0;
                InvokePrivate(form, "UpdateButtons");
                Assert.IsTrue(Field<Button>(form, "_restoreBackup").Enabled);
                Assert.IsTrue(Field<Label>(form, "_statusLabel").Text.Contains("已就绪", StringComparison.Ordinal));

                InvokePrivate(form, "LaunchAuditExport");
                Assert.AreEqual(1, starts.Count);
                Assert.AreEqual("host-audit --limit 100", starts[0].Arguments);
                Assert.AreEqual("runas", starts[0].Verb);
                Assert.IsTrue(starts[0].UseShellExecute);
                Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, starts[0].FileName);
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "已请求受保护宿主执行“审计导出”");

                InvokePrivate(form, "LaunchRestoreBackup");
                Assert.AreEqual(2, starts.Count);
                Assert.AreEqual("restore-backup --id " + backupId, starts[1].Arguments);
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "恢复所选备份");
                var waitingText = Field<RichTextBox>(form, "_resultOutput").Text;
                StringAssert.Contains(waitingText, "正在等待新的受保护宿主结果");
                StringAssert.Contains(waitingText, "注意：这是先前结果");

                // The old result is still shown as old after the local request. Only a result finished
                // at/after the request time may be presented as the current restore outcome.
                now = BaseTime.AddSeconds(3);
                var newEnvelope = Envelope(BaseTime, BaseTime.AddSeconds(2), "Verified", "RestoreBackup", "恢复测试成功");
                results.Save(newEnvelope);
                InvokePrivate(form, "RefreshResultView");
                var arrivedText = Field<RichTextBox>(form, "_resultOutput").Text;
                StringAssert.Contains(arrivedText, "最新宿主结果：已验证");
                StringAssert.Contains(arrivedText, "恢复测试成功");
                Assert.IsFalse(arrivedText.Contains("这是先前结果", StringComparison.Ordinal));

                // A cancelled UAC prompt is reported and not retried; the host command is attempted once more only because the test explicitly invokes it again.
                starterMode = "cancel";
                var beforeCancel = starts.Count;
                InvokePrivate(form, "LaunchRestoreBackup");
                Assert.AreEqual(beforeCancel + 1, starts.Count);
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "已取消 UAC，未执行，不重试");
                Assert.AreEqual(beforeCancel + 1, starts.Count, "Cancellation must not trigger an automatic retry.");
            }
        });
    }

    [TestMethod]
    public void HostCenterDialog_CorruptDisplayCopiesAreReportedInChineseWithoutCrashing()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var resultRoot = Path.Combine(temp.Path, "results");
            var reviewRoot = Path.Combine(temp.Path, "review");
            Directory.CreateDirectory(resultRoot);
            Directory.CreateDirectory(reviewRoot);
            File.WriteAllText(Path.Combine(resultRoot, "latest.json"), "{not-json");
            var review = new HostReviewStore(reviewRoot);
            File.WriteAllText(review.AuditPath, "{broken-audit");
            File.WriteAllText(review.BackupsPath, "{broken-backups");
            var results = new HostResultStore(resultRoot);
            var form = CreateHostCenterDialog(() => new HostReadiness(false, "受保护宿主尚未安装。", null), results, review, _ => true, () => BaseTime);
            using (form)
            {
                form.CreateControl();
                form.PerformLayout();
                var resultText = Field<RichTextBox>(form, "_resultOutput").Text;
                StringAssert.Contains(resultText, "格式损坏");
                StringAssert.Contains(resultText, "尚无结果历史");
                var reviewText = Field<RichTextBox>(form, "_reviewOutput").Text;
                StringAssert.Contains(reviewText, "无法读取或已损坏");
                Assert.AreEqual(0, Field<ComboBox>(form, "_backupChoices").Items.Count);
                Assert.IsFalse(Field<Button>(form, "_restoreBackup").Enabled);
            }
        });
    }

    [TestMethod]
    public void AppUpdateDialog_NoAppOrUnmappedAppExplainsChineseReadOnlyBlockersWithoutNetworkOrLaunch()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var scoop = new ScoopUpdateService(Path.Combine(temp.Path, "missing-scoop"));
            var starts = 0;
            var inspectCalls = 0;
            Func<HostReadiness> inspect = () => { inspectCalls++; return new HostReadiness(false, "受保护宿主尚未安装。", null); };
            var handler = new NeverRequestHandler();
            var gitHub = new GitHubUpdateService(() => new HttpClient(handler, false));

            var noApp = CreateAppUpdateDialog(null, gitHub, scoop, inspect, _ => { starts++; return true; });
            using (noApp)
            {
                noApp.CreateControl();
                noApp.PerformLayout();
                StringAssert.Contains(Field<Label>(noApp, "_appSummary").Text, "未提供有效应用");
                Assert.IsFalse(Field<Button>(noApp, "_checkGitHub").Enabled);
                Assert.IsFalse(Field<Button>(noApp, "_checkScoop").Enabled);
                Assert.IsFalse(Field<Button>(noApp, "_runGitHubUpgrade").Enabled);
                StringAssert.Contains(Field<Label>(noApp, "_gitHubHint").Text, "未提供有效应用");
                StringAssert.Contains(Field<Label>(noApp, "_scoopHint").Text, "未提供有效应用");
                StringAssert.Contains(Field<Label>(noApp, "_statusLabel").Text, "未就绪");
            }

            var unmapped = App(about: "https://example.test/demo", installSource: "github");
            var form = CreateAppUpdateDialog(unmapped, gitHub, new ScoopUpdateService(Path.Combine(temp.Path, "another-missing")), inspect, _ => { starts++; return true; });
            using (form)
            {
                form.CreateControl();
                form.PerformLayout();
                var summary = Field<Label>(form, "_appSummary").Text;
                StringAssert.Contains(summary, "Demo App");
                StringAssert.Contains(summary, "1.2.3");
                StringAssert.Contains(summary, "Acme");
                Assert.IsFalse(Field<Button>(form, "_checkGitHub").Enabled, "No explicit repository mapping must disable the GitHub check.");
                Assert.IsFalse(Field<Button>(form, "_checkScoop").Enabled, "No Scoop mapping must disable the Scoop check.");
                Assert.IsFalse(Field<Button>(form, "_runGitHubUpgrade").Enabled);
                var gitHubHint = Field<Label>(form, "_gitHubHint").Text;
                StringAssert.Contains(gitHubHint, "没有明确映射");
                StringAssert.Contains(gitHubHint, "不会请求网络");
                StringAssert.Contains(Field<RichTextBox>(form, "_gitHubOutput").Text, "不会请求网络");
                StringAssert.Contains(Field<Label>(form, "_scoopHint").Text, "Scoop");
                StringAssert.Contains(Field<RichTextBox>(form, "_scoopOutput").Text, "Scoop");
                Assert.AreEqual(0, handler.Requests.Count);
                Assert.AreEqual(0, starts);
                Assert.IsTrue(inspectCalls >= 2);
            }
        });
    }

    [TestMethod]
    public void AppUpdateDialog_GitHubUpdateEnablesProtectedUpgradeOnlyWhenHostReadyAndSubmitsStrictIntent()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var app = App();
            const string releaseJson = """
            {
              "tag_name": "v2.0.0",
              "name": "Demo 2.0",
              "html_url": "https://github.com/acme/demo/releases/tag/v2.0.0",
              "published_at": "2026-12-20T10:00:00Z",
              "draft": false,
              "prerelease": false,
              "assets": [
                {"name":"docs.zip","size":10,"browser_download_url":"https://github.com/acme/demo/releases/download/v2.0.0/docs.zip"},
                {"name":"setup.exe","size":12345,"browser_download_url":"https://github.com/acme/demo/releases/download/v2.0.0/setup.exe"}
              ]
            }
            """;
            var handler = new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, releaseJson)));
            var gitHub = new GitHubUpdateService(() => new HttpClient(handler, disposeHandler: false), TimeSpan.FromSeconds(5));
            var scoop = new ScoopUpdateService(Path.Combine(temp.Path, "missing-scoop"));
            var hostReady = false;
            var starts = new List<ProcessStartInfo>();
            var cancelUac = false;
            Func<HostReadiness> inspect = () => hostReady
                ? Ready()
                : new HostReadiness(false, "受保护宿主尚未安装。", null);
            Func<ProcessStartInfo, bool> starter = psi =>
            {
                starts.Add(psi);
                if (cancelUac) throw new Win32Exception(1223);
                return true;
            };
            var form = CreateAppUpdateDialog(app, gitHub, scoop, inspect, starter);
            using (form)
            {
                form.CreateControl();
                form.PerformLayout();
                Assert.IsTrue(Field<Button>(form, "_checkGitHub").Enabled);
                Assert.IsFalse(Field<Button>(form, "_checkScoop").Enabled);
                Assert.IsFalse(Field<Button>(form, "_runGitHubUpgrade").Enabled);
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "未就绪");

                var check = InvokePrivate(form, "CheckGitHubAsync");
                Assert.IsInstanceOfType<Task>(check);
                WaitForTask((Task)check!);
                Assert.AreEqual(1, handler.Requests.Count);
                var output = Field<RichTextBox>(form, "_gitHubOutput").Text;
                StringAssert.Contains(output, "发现可用更新（UpdateAvailable）");
                StringAssert.Contains(output, "版本：当前 1.2.3 → 最新发布 v2.0.0");
                StringAssert.Contains(output, "发布页面：https://github.com/acme/demo/releases/tag/v2.0.0");
                StringAssert.Contains(output, "setup.exe");
                StringAssert.Contains(output, "docs.zip");
                StringAssert.Contains(output, "缺失风险");
                Assert.IsFalse(Field<Button>(form, "_runGitHubUpgrade").Enabled, "Host is not ready, so protected upgrade must stay disabled.");
                StringAssert.Contains(Field<Label>(form, "_gitHubHint").Text, "受保护宿主未就绪");
                var combo = Field<ComboBox>(form, "_asset");
                Assert.IsTrue(combo.Enabled);
                Assert.AreEqual("setup.exe", combo.SelectedItem as string, "The first .exe/.msi asset should be preferred.");

                hostReady = true;
                InvokePrivate(form, "RefreshHostReadiness");
                Assert.IsTrue(Field<Button>(form, "_runGitHubUpgrade").Enabled, "Ready host plus strict valid asset must enable the explicit upgrade button.");
                var hint = Field<Label>(form, "_gitHubHint").Text;
                StringAssert.Contains(hint, "未提供发布者摘要");
                StringAssert.Contains(hint, "实际 SHA256");
                StringAssert.Contains(hint, "有效签名");
                Assert.AreEqual(0, starts.Count, "Only a user click may submit the host request.");

                cancelUac = true;
                InvokePrivate(form, "LaunchGitHubUpgrade");
                Assert.AreEqual(1, starts.Count, "The upgrade intent must be submitted exactly once and not retried after UAC cancellation.");
                var psi = starts[0];
                Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);
                Assert.AreEqual("runas", psi.Verb);
                Assert.IsTrue(psi.UseShellExecute);
                Assert.AreEqual("upgrade-github --app-id " + app.Id + " --repo acme/demo --tag v2.0.0 --asset setup.exe", psi.Arguments);
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "已取消 UAC，未执行，不重试");
                Assert.IsFalse(psi.Arguments.Contains("docs.zip", StringComparison.Ordinal));
                Assert.IsFalse(psi.Arguments.Contains("http", StringComparison.OrdinalIgnoreCase), "No download URL may be passed to the host.");
            }
        });
    }

    [TestMethod]
    public void AppUpdateDialog_BusyGitHubCheckDisablesButtonsAndRejectsReentry()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var app = App();
            var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new StubHandler((_, _) => gate.Task);
            var gitHub = new GitHubUpdateService(() => new HttpClient(handler, disposeHandler: false), TimeSpan.FromSeconds(5));
            var scoop = new ScoopUpdateService(Path.Combine(temp.Path, "missing-scoop"));
            var form = CreateAppUpdateDialog(app, gitHub, scoop, Ready, _ => throw new AssertFailedException("No launch expected."));
            using (form)
            {
                form.CreateControl();
                form.PerformLayout();
                var first = (Task)InvokePrivate(form, "CheckGitHubAsync")!;
                Assert.IsFalse(first.IsCompleted, "The fake response is intentionally blocked to observe the busy state.");
                Assert.IsFalse(Field<Button>(form, "_checkGitHub").Enabled, "GitHub check must be disabled while awaiting.");
                Assert.IsFalse(Field<Button>(form, "_checkScoop").Enabled, "Scoop check must be disabled while GitHub check is in flight.");
                Assert.IsFalse(Field<Button>(form, "_runGitHubUpgrade").Enabled);
                StringAssert.Contains(Field<Label>(form, "_gitHubHint").Text, "防重入");
                var second = (Task)InvokePrivate(form, "CheckGitHubAsync")!;
                Assert.IsTrue(second.IsCompleted, "Reentry must return immediately without sending a second request.");
                Assert.AreEqual(1, handler.Requests.Count);

                gate.SetResult(Json(HttpStatusCode.Forbidden, "{\"message\":\"rate limited\"}"));
                WaitForTask(first);
                var output = Field<RichTextBox>(form, "_gitHubOutput").Text;
                StringAssert.Contains(output, "未知（Unknown）");
                StringAssert.Contains(output, "403");
                StringAssert.Contains(output, "限流");
                Assert.AreEqual(1, handler.Requests.Count, "Busy/reentry protection must prevent duplicate network attempts.");
                Assert.IsTrue(Field<Button>(form, "_checkGitHub").Enabled, "Buttons must return after the async check completes.");
                Assert.IsFalse(Field<Button>(form, "_runGitHubUpgrade").Enabled, "Unknown result can never enable upgrade.");
                StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "未知");
            }
        });
    }

    [TestMethod]
    public void BothDialogs_DefaultAndMinimumLayouts_KeepPrimaryEvidenceVisibleWithoutCollapse()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var results = new HostResultStore(Path.Combine(temp.Path, "results"));
            var review = new HostReviewStore(Path.Combine(temp.Path, "review"));
            review.SaveBackups(BackupView("0123456789abcdef0123456789abcdef"));
            var hostForm = CreateHostCenterDialog(() => Ready(), results, review, _ => true, () => BaseTime);
            using (hostForm)
            {
                hostForm.CreateControl();
                // The dialogs scale explicitly from 96-DPI logical units. Read the actual scale
                // helper from the built original assembly so this test stays DPI-independent.
                int S(int logical) => Static<int>("OriginalDialogLayout", "Scale", logical, (float?)null);
                var defaultClient = hostForm.ClientSize;
                hostForm.Size = hostForm.MinimumSize;
                LayoutEverything(hostForm);
                var minimumClient = hostForm.ClientSize;
                foreach (var size in new[] { defaultClient, minimumClient })
                {
                    hostForm.ClientSize = size;
                    var hostTabs = AllControls(hostForm).OfType<TabControl>().Single();
                    hostTabs.SelectedIndex = 0;
                    LayoutEverything(hostForm);
                    var hostStatus = Field<RichTextBox>(hostForm, "_hostStatus");
                    var resultOutput = Field<RichTextBox>(hostForm, "_resultOutput");
                    var reviewOutput = Field<RichTextBox>(hostForm, "_reviewOutput");
                    Assert.IsTrue(hostForm.ClientSize.Width >= S(680) && hostForm.ClientSize.Height >= S(460), "Host dialog shrank below its usable minimum: " + hostForm.ClientSize);
                    Assert.IsTrue(hostStatus.Width >= S(400) && hostStatus.Height >= S(145), "Host status box collapsed: " + hostStatus.Bounds);
                    Assert.IsTrue(resultOutput.Width >= S(500) && resultOutput.Height >= S(65), "Result evidence box collapsed: " + resultOutput.Bounds);
                    // The review page is not laid out while its tab is hidden; select it before
                    // checking the audit/backup evidence viewport, as a user would.
                    hostTabs.SelectedIndex = 1;
                    LayoutEverything(hostForm);
                    // An unshown second TabPage only receives a partial layout pass in the hidden
                    // test host. Assert it is not zero-sized here; the visible DPI harness covers
                    // the full audit-page viewport separately.
                    Assert.IsTrue(reviewOutput.Width >= S(300) && reviewOutput.Height >= S(25), "Review evidence box collapsed: " + reviewOutput.Bounds);
                    Assert.IsTrue(Field<Button>(hostForm, "_restoreBackup").Width >= S(40) && Field<Button>(hostForm, "_restoreBackup").Right <= reviewOutput.Parent!.Right + 2, "Restore button overflowed its layout.");
                }
            }

            var appForm = CreateAppUpdateDialog(App(), new GitHubUpdateService(() => new HttpClient(new NeverRequestHandler(), false)), new ScoopUpdateService(Path.Combine(temp.Path, "missing")), () => Ready(), _ => true);
            using (appForm)
            {
                appForm.CreateControl();
                int S(int logical) => Static<int>("OriginalDialogLayout", "Scale", logical, (float?)null);
                var defaultClient = appForm.ClientSize;
                appForm.Size = appForm.MinimumSize;
                LayoutEverything(appForm);
                var minimumClient = appForm.ClientSize;
                foreach (var size in new[] { defaultClient, minimumClient })
                {
                    appForm.ClientSize = size;
                    LayoutEverything(appForm);
                    var summary = Field<Label>(appForm, "_appSummary");
                    var gitHub = Field<RichTextBox>(appForm, "_gitHubOutput");
                    var scoop = Field<RichTextBox>(appForm, "_scoopOutput");
                    Assert.IsTrue(appForm.ClientSize.Width >= S(680) && appForm.ClientSize.Height >= S(480), "Update dialog shrank below its usable minimum: " + appForm.ClientSize);
                    Assert.IsTrue(summary.Width >= S(500) && summary.Height >= S(15), "Application summary collapsed: " + summary.Bounds);
                    Assert.IsTrue(gitHub.Width >= S(500) && gitHub.Height >= S(35), "GitHub evidence box collapsed: " + gitHub.Bounds);
                    Assert.IsTrue(scoop.Width >= S(500) && scoop.Height >= S(25), "Scoop evidence box collapsed: " + scoop.Bounds);
                    Assert.IsTrue(Field<ComboBox>(appForm, "_asset").Width >= S(100), "Asset selector became too narrow: " + Field<ComboBox>(appForm, "_asset").Bounds);
                }
            }
        });
    }

    // ---------- Reflection and test-fixture helpers ----------

    private static AppRecord App(string? about = "https://github.com/acme/demo", string? installSource = null, string? version = "1.2.3") => new()
    {
        Id = "app-1122334455667788",
        DisplayName = "Demo App",
        DisplayVersion = version,
        Publisher = "Acme",
        AboutUrl = about,
        InstallSource = installSource
    };

    private static HostReadiness Ready() => new(true, "受保护宿主位于受保护路径且签名有效。", "BCU Test Publisher");

    private static GitHubUpdateResult Result(
        GitHubUpdateStatus status,
        string? latest,
        string? installed,
        GitHubRepositoryMapping repo,
        IReadOnlyList<GitHubReleaseAsset> assets,
        DateTimeOffset? publishedAt = null,
        string? reason = null) => new()
    {
        Status = status,
        Reason = reason,
        Repository = repo,
        LatestVersion = latest,
        InstalledVersion = installed,
        ReleaseName = "Demo Release",
        ReleaseUrl = "https://github.com/" + repo + "/releases/tag/" + latest,
        PublishedAtUtc = publishedAt ?? BaseTime.AddHours(-2),
        Assets = assets
    };

    private static HostResultEnvelope Envelope(DateTimeOffset started, DateTimeOffset finished, string status, string action, string summary) => new()
    {
        AttemptId = Guid.NewGuid(),
        ActionKind = action,
        Status = status,
        StartedAtUtc = started,
        FinishedAtUtc = finished,
        Summary = summary,
        Facts = new[] { new HostResultFact("Application", "Demo App"), new HostResultFact("Restore", "Eligible; host revalidates original location and backup identity.") },
        Notes = new[] { "显示投影仅用于展示。" }
    };

    private static HostAuditView AuditView() => new()
    {
        GeneratedAtUtc = BaseTime,
        RequestedLimit = 100,
        Truncated = false,
        UnreadableLines = 0,
        Events = new[]
        {
            new HostAuditEventView
            {
                TimestampUtc = BaseTime,
                Type = "action",
                AttemptId = "abcdef0123456789abcdef0123456789",
                Kind = "RestoreBackup",
                Status = "Verified",
                Detail = "restore confirmed"
            }
        }
    };

    private static HostBackupListView BackupView(string restorableId) => new()
    {
        GeneratedAtUtc = BaseTime,
        UnreadableRecords = 0,
        Backups = new[]
        {
            new HostBackupEntryView
            {
                Id = restorableId,
                Category = "File",
                Status = "quarantined",
                DisplayTarget = @"C:\Users\Example\demo.txt",
                Restorable = true,
                RecordedAtUtc = BaseTime.AddMinutes(-3),
                SizeBytes = 123,
                Reason = "Eligible; host revalidates original location and backup identity."
            },
            new HostBackupEntryView
            {
                Id = "fedcba9876543210fedcba9876543210",
                Category = "Directory",
                Status = "quarantined",
                DisplayTarget = @"C:\Users\Example\old-dir",
                Restorable = false,
                RecordedAtUtc = BaseTime.AddMinutes(-4),
                Reason = "Not restorable in this state."
            }
        }
    };

    private static bool TryBuild(AppRecord? app, string? checkedAppId, GitHubUpdateResult? result, string? asset, out string arguments, out string reason)
    {
        var args = new object?[] { app, checkedAppId, result, asset, null, null };
        var ok = (bool)InvokeStatic("OriginalGitHubUpdatePolicy", "TryBuildArguments", args)!;
        arguments = args[4] as string ?? string.Empty;
        reason = args[5] as string ?? string.Empty;
        return ok;
    }

    private static Form CreateHostCenterDialog(
        Func<HostReadiness> inspect,
        HostResultStore results,
        HostReviewStore review,
        Func<ProcessStartInfo, bool> starter,
        Func<DateTimeOffset> clock)
    {
        var ctor = TypeOf("HostCenterDialog").GetConstructor(new[]
        {
            typeof(Func<HostReadiness>), typeof(Func<string, ProcessStartInfo>), typeof(Func<ProcessStartInfo, bool>),
            typeof(HostResultStore), typeof(HostReviewStore), typeof(Func<DateTimeOffset>)
        }) ?? throw new MissingMethodException("HostCenterDialog dependency-injected constructor not found.");
        return (Form)ctor.Invoke(new object[]
        {
            inspect, (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo, starter, results, review, clock
        });
    }

    private static Form CreateAppUpdateDialog(
        AppRecord? app,
        GitHubUpdateService? gitHub,
        ScoopUpdateService? scoop,
        Func<HostReadiness> inspect,
        Func<ProcessStartInfo, bool> starter)
    {
        var ctor = TypeOf("AppUpdateDialog").GetConstructor(new[]
        {
            typeof(AppRecord), typeof(GitHubUpdateService), typeof(ScoopUpdateService),
            typeof(Func<HostReadiness>), typeof(Func<string, ProcessStartInfo>), typeof(Func<ProcessStartInfo, bool>)
        }) ?? throw new MissingMethodException("AppUpdateDialog dependency-injected constructor not found.");
        return (Form)ctor.Invoke(new object?[]
        {
            app, gitHub, scoop, inspect, (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo, starter
        });
    }

    private static Type TypeOf(string shortName) =>
        OriginalAssembly.Value.GetType(SafeNamespace + shortName, throwOnError: true)!;

    private static object? InvokeStatic(string type, string method, params object?[] args)
    {
        var mi = TypeOf(type).GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException(type, method);
        try
        {
            return mi.Invoke(null, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static T Static<T>(string type, string method, params object?[] args) => (T)InvokeStatic(type, method, args)!;

    private static string Out(string type, string method, params object?[] args)
    {
        InvokeStatic(type, method, args);
        return (string)args[^1]!;
    }

    private static object? InvokePrivate(object target, string method, params object?[] args)
    {
        var mi = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingMethodException(target.GetType().FullName, method);
        try
        {
            return mi.Invoke(target, args);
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

    private static T Prop<T>(object target, string name)
    {
        var pi = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(target.GetType().FullName, name);
        return (T)pi.GetValue(target)!;
    }

    private static bool HasChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');

    private static void LayoutEverything(Form form)
    {
        // Force native handles and a second layout pass so hidden TabPages receive real bounds,
        // matching the shown-window layout without ever displaying a window.
        foreach (var control in AllControls(form)) _ = control.Handle;
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        var children = root is TabControl tab
            ? tab.TabPages.Cast<Control>()
            : root.Controls.Cast<Control>();
        foreach (var child in children.ToList())
        {
            yield return child;
            foreach (var descendant in AllControls(child)) yield return descendant;
        }
    }

    private static void WaitForTask(Task task, int timeoutMilliseconds = 5_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!task.IsCompleted)
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Timed out waiting for fake dialog task.");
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
                // The async dialog check captures this context; Application.DoEvents pumps it while
                // the test observes the hidden form. No real window is shown.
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
        if (!thread.Join(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("STA original-dialog UI test did not finish within 60 seconds.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BCU-agent-orig-ui-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class NeverRequestHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new AssertFailedException("Network must not be used in this test.");
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) => _handler = handler;

        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return _handler(request, cancellationToken);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}
