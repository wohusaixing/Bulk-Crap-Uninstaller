/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Host;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostCoreTests
{
    [TestMethod]
    public async Task Uninstall_VerifiedOnlyAfterFreshDiscoveryAndUsesTrustedMsiArguments()
    {
        var target = MsiApp("Alpha", "1.0");
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(mechanism =>
        {
            CollectionAssert.AreEqual(new[] { "/x" + target.BundleProviderKey.ToString("B"), "/norestart" }, mechanism.Arguments.ToList());
            Assert.AreEqual(UninstallMechanismKind.WindowsInstaller, mechanism.Kind);
            scanner.Set(); // launcher removed only the target after UI would have been used
            return new ChildProcessResult(0, false, "simulated removal");
        });
        var audit = new MemoryAudit();
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), audit);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.IsTrue(report.CleanupEligible);
        Assert.AreEqual(1, launcher.CallCount);
        CollectionAssert.AreEqual(new[] { "begin:Uninstall", "phase:launching", "phase:revalidating", "finish:Verified" }, audit.Events);
        StringAssert.Contains(report.Summary, "Fresh discovery confirms");
    }

    [TestMethod]
    public async Task Uninstall_ExitZeroWithTargetStillPresentIsNotVerifiedAndNeverOffersCleanup()
    {
        var target = MsiApp("Alpha", "1.0");
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(_ => new ChildProcessResult(0, false, "uninstaller claimed success"));
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
        Assert.IsFalse(report.CleanupEligible);
        Assert.AreEqual(1, launcher.CallCount);
    }

    [TestMethod]
    public async Task Uninstall_NonzeroExitAfterConfirmedRemovalIsStillVerifiedByObservation()
    {
        var target = MsiApp("Alpha", "1.0");
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(_ => { scanner.Set(); return new ChildProcessResult(1603, false, "vendor returned nonzero after removing"); });
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Verified, report.Status);
        Assert.AreEqual(1603, report.ProcessExitCode);
    }

    [TestMethod]
    public async Task Uninstall_UserCancellationConsumesNoApprovalAndStartsNoProcess()
    {
        var target = MsiApp("Alpha", "1.0");
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(_ => throw new AssertFailedException("must not launch"));
        var audit = new MemoryAudit();
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(false), audit);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Cancelled, report.Status);
        Assert.AreEqual(0, launcher.CallCount);
        Assert.AreEqual(0, audit.Events.Count);
    }

    [TestMethod]
    public async Task Uninstall_ChangedTargetAfterApprovalIsRejectedBeforeLaunch()
    {
        var target = MsiApp("Alpha", "1.0");
        var changed = MsiApp("Alpha", "2.0");
        // Same registry identity, different version: first scan proposes 1.0, second finds 2.0.
        changed.RegistryPath = target.RegistryPath;
        changed.RegistryKeyName = target.RegistryKeyName;
        changed.BundleProviderKey = target.BundleProviderKey;
        var scanner = new QueuedScanner(new[] { target }, new[] { changed });
        var launcher = new ScriptedLauncher(_ => throw new AssertFailedException("must not launch stale target"));
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
        StringAssert.Contains(report.Summary, "changed after confirmation");
        Assert.AreEqual(0, launcher.CallCount);
    }

    [TestMethod]
    public async Task Uninstall_ConcurrentAddedAppMakesAttributionUnverifiedAndNoCleanup()
    {
        var target = MsiApp("Alpha", "1.0");
        var unrelated = MsiApp("Beta", "1.0");
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(_ => { scanner.Set(unrelated); return new ChildProcessResult(0, false, "target gone"); });
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
        Assert.IsFalse(report.CleanupEligible);
    }

    [TestMethod]
    public async Task Uninstall_ConcurrentReinstallIsConfoundedAndNoCleanup()
    {
        var target = MsiApp("Alpha", "1.0");
        var reinstalled = MsiApp("Alpha", "1.0");
        reinstalled.RegistryKeyName = "Reinstalled";
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(_ => { scanner.Set(reinstalled); return new ChildProcessResult(0, false, "old record gone, new instance exists"); });
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
        Assert.IsFalse(report.CleanupEligible);
    }

    [TestMethod]
    public async Task Uninstall_TimedOutOrUnverifiableProcessIsNeverSuccess()
    {
        var target = MsiApp("Alpha", "1.0");
        var scanner = new ScriptedScanner(target);
        var launcher = new ScriptedLauncher(_ => new ChildProcessResult(null, true, "still running"));
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
        Assert.IsFalse(report.CleanupEligible);
        Assert.IsTrue(report.Notes.Single().Contains("simulated") || report.Notes.Single().Contains("still running"));
    }

    [TestMethod]
    public async Task Uninstall_ProtectedAndUnsupportedTargetsNeverLaunch()
    {
        var protectedApp = MsiApp("Protected", "1.0");
        protectedApp.IsProtected = true;
        var unsupported = new ApplicationUninstallerEntry
        {
            DisplayName = "Scripted",
            DisplayVersion = "1.0",
            RegistryKeyName = "ScriptedKey",
            RegistryPath = @"HKLM\Software\Scripted",
            UninstallerKind = UninstallerType.PowerShell,
            UninstallString = "powershell -EncodedCommand ..."
        };
        var launcher = new ScriptedLauncher(_ => throw new AssertFailedException("must not launch"));
        var approval = new ScriptedApproval(true);
        var host = new ProtectedHost(new ScriptedScanner(protectedApp, unsupported), launcher, approval, new MemoryAudit());

        Assert.AreEqual(HostFinalStatus.Unsupported, (await host.UninstallAsync(AppIdentity.Create(protectedApp))).Status);

        var host2 = new ProtectedHost(new ScriptedScanner(unsupported), launcher, approval, new MemoryAudit());
        var report = await host2.UninstallAsync(AppIdentity.Create(unsupported));
        Assert.AreEqual(HostFinalStatus.Unsupported, report.Status);
        Assert.AreEqual(0, launcher.CallCount);
    }

    [TestMethod]
    public async Task Host_IsSingleUseAndUnknownIdIsRejectedWithoutApproval()
    {
        var target = MsiApp("Alpha", "1.0");
        var approval = new ScriptedApproval(true);
        var host = new ProtectedHost(new ScriptedScanner(target), new ScriptedLauncher(_ => new ChildProcessResult(0, false, "")), approval, new MemoryAudit());
        var first = await host.UninstallAsync("app-0000000000000000");
        Assert.AreEqual(HostFinalStatus.Rejected, first.Status);
        Assert.AreEqual(0, approval.CallCount);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.UninstallAsync(AppIdentity.Create(target)));
    }

    [TestMethod]
    public void MechanismSelector_DoesNotInterpretShellOrArbitraryCommands()
    {
        Guid product = Guid.NewGuid();
        var msi = new ApplicationUninstallerEntry
        {
            DisplayName = "Fixture", RegistryKeyName = "Fixture", RegistryPath = @"HKLM\Software\Fixture",
            UninstallerKind = UninstallerType.Msiexec, BundleProviderKey = product,
            UninstallString = "cmd /c powershell -EncodedCommand danger"
        };
        Assert.IsTrue(UninstallMechanismSelector.TrySelect(msi, out var mechanism, out _));
        Assert.AreEqual("msiexec.exe", mechanism!.ExecutablePath);
        CollectionAssert.AreEqual(new[] { "/x" + product.ToString("B"), "/norestart" }, mechanism.Arguments.ToList());
        Assert.IsFalse(mechanism.Arguments.Any(x => x.Contains("cmd", StringComparison.OrdinalIgnoreCase) || x.Contains("powershell", StringComparison.OrdinalIgnoreCase)));

        msi.UninstallerKind = UninstallerType.Chocolatey;
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(msi, out _, out var reason));
        StringAssert.Contains(reason, "not enabled");
    }

    [TestMethod]
    public async Task Install_VerifiedOnlyForSingleMatchedNewApplication()
    {
        var baseline = MsiApp("Existing Base", "1.0");
        var installed = new ApplicationUninstallerEntry
        {
            DisplayName = "Contoso Editor",
            DisplayVersion = "3.0",
            Publisher = "Contoso Ltd",
            RegistryKeyName = "ContosoEditor",
            RegistryPath = @"HKLM\Software\Contoso",
            UninstallerKind = UninstallerType.Msiexec,
            BundleProviderKey = Guid.NewGuid(),
            UninstallString = "MsiExec.exe /X{GUID}"
        };
        var scanner = new QueuedScanner(new[] { baseline }, new[] { baseline }, new[] { baseline, installed });
        var acquirer = new FakeAcquirer();
        var launcher = new FakeInstallLauncher(_ => new ChildProcessResult(0, false, "simulated install"));
        var audit = new MemoryAudit();
        var host = new ProtectedHost(scanner, new ScriptedLauncher(_ => throw new AssertFailedException()), acquirer, launcher, new ScriptedApproval(true), audit, new AlwaysUnchanged());

        var report = await host.InstallFileAsync("https://example.test/setup.msi", "vendor");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status);
        Assert.AreEqual(1, acquirer.CallCount);
        Assert.AreEqual(1, launcher.CallCount);
        CollectionAssert.AreEqual(new[] { "begin:InstallFile", "phase:launching", "phase:revalidating", "finish:Verified" }, audit.Events);
    }

    [TestMethod]
    public async Task Install_ExitZeroWithoutTargetOrWithUnrelatedAppsIsUnverified()
    {
        var baseline = MsiApp("Existing Base", "1.0");
        var unrelated = MsiApp("Unrelated Tool", "1.0");
        var scanner = new QueuedScanner(
            new[] { baseline }, new[] { baseline }, new[] { baseline },
            new[] { baseline }, new[] { baseline }, new[] { baseline, unrelated });
        var host1 = new ProtectedHost(scanner, new ScriptedLauncher(_ => throw new AssertFailedException()), new FakeAcquirer(), new FakeInstallLauncher(_ => new ChildProcessResult(0, false, "pretended to install")), new ScriptedApproval(true), new MemoryAudit(), new AlwaysUnchanged());
        var noTarget = await host1.InstallFileAsync("https://example.test/setup.exe", "vendor", new string('a', 64));
        Assert.AreEqual(HostFinalStatus.Unverified, noTarget.Status);

        var second = new QueuedScanner(new[] { baseline }, new[] { baseline }, new[] { baseline, unrelated });
        var host2 = new ProtectedHost(second, new ScriptedLauncher(_ => throw new AssertFailedException()), new FakeAcquirer(), new FakeInstallLauncher(_ => new ChildProcessResult(0, false, "unrelated app appeared")), new ScriptedApproval(true), new MemoryAudit(), new AlwaysUnchanged());
        var unrelatedOnly = await host2.InstallFileAsync("https://example.test/setup.exe", "vendor", new string('a', 64));
        Assert.AreEqual(HostFinalStatus.Unverified, unrelatedOnly.Status);
    }

    [TestMethod]
    public async Task Install_CancelledOrChangedBaselineNeverLaunches()
    {
        var baseline = MsiApp("Existing Base", "1.0");
        var launcher = new FakeInstallLauncher(_ => throw new AssertFailedException("must not launch"));
        var cancelledHost = new ProtectedHost(new QueuedScanner(new[] { baseline }), new ScriptedLauncher(_ => throw new AssertFailedException()), new FakeAcquirer(), launcher, new ScriptedApproval(false), new MemoryAudit(), new AlwaysUnchanged());
        Assert.AreEqual(HostFinalStatus.Cancelled, (await cancelledHost.InstallFileAsync("https://example.test/setup.exe", "vendor")).Status);

        var changed = MsiApp("Different Baseline", "1.0");
        var scanner = new QueuedScanner(new[] { baseline }, new[] { changed });
        var host = new ProtectedHost(scanner, new ScriptedLauncher(_ => throw new AssertFailedException()), new FakeAcquirer(), launcher, new ScriptedApproval(true), new MemoryAudit(), new AlwaysUnchanged());
        var stale = await host.InstallFileAsync("https://example.test/setup.exe", "vendor");
        Assert.AreEqual(HostFinalStatus.Rejected, stale.Status, stale.Summary);
        Assert.AreEqual(0, launcher.CallCount);
    }

    [TestMethod]
    public void ResidualScanner_WithNoTargets_ReturnsEmptyWithoutInvokingInteractiveErrors()
    {
        var result = new UpstreamResidualScanner().Scan(Array.Empty<ApplicationUninstallerEntry>(), Array.Empty<ApplicationUninstallerEntry>());
        Assert.AreEqual(0, result.Candidates.Count);
        Assert.AreEqual(0, result.ScanErrors.Count);
    }

    [TestMethod]
    public void CleanupCandidatePolicy_MatchesUpstreamGoodThresholdButRequiresSupportedType()
    {
        Assert.IsTrue(CleanupCandidatePolicy.DefaultSelected("VeryGood", true));
        Assert.IsTrue(CleanupCandidatePolicy.DefaultSelected("Good", true));
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("Questionable", true));
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("Unknown", true));
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("Bad", true));
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("VeryGood", false));
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("Good", false));
        var negative = new[] { new CleanupEvidence(4, "Explicit connection"), new CleanupEvidence(-2, "weak name match") };
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("Good", true, negative));
        Assert.AreEqual(CleanupReviewState.ReviewRequired, CleanupCandidatePolicy.ReviewState("Good", true, negative));
        Assert.IsTrue(CleanupCandidatePolicy.CanUserSelect(CleanupReviewState.ReviewRequired));
        var hard = new[] { new CleanupEvidence(20, "connection", false), new CleanupEvidence(-7, "directory still used", true, "DIRECTORY_STILL_USED") };
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("VeryGood", true, hard));
        Assert.AreEqual(CleanupReviewState.Blocked, CleanupCandidatePolicy.ReviewState("VeryGood", true, hard));
        Assert.IsFalse(CleanupCandidatePolicy.CanUserSelect(CleanupReviewState.Blocked));
        Assert.IsFalse(CleanupCandidatePolicy.CanUserSelect(CleanupReviewState.Unsupported));
        Assert.AreEqual(CleanupReviewState.Unsupported, CleanupCandidatePolicy.ReviewState("VeryGood", false, Array.Empty<CleanupEvidence>()));
        Assert.AreEqual(CleanupReviewState.DefaultSelected, CleanupCandidatePolicy.ReviewState("Good", true, Array.Empty<CleanupEvidence>()));
    }

    private static ApplicationUninstallerEntry MsiApp(string name, string version)
    {
        return new ApplicationUninstallerEntry
        {
            DisplayName = name,
            DisplayVersion = version,
            Publisher = "Fixture Publisher",
            InstallLocation = @"C:\Fixture\" + name,
            RegistryKeyName = name + "-" + version,
            RegistryPath = @"HKLM\Software\Fixture\" + name,
            UninstallerKind = UninstallerType.Msiexec,
            BundleProviderKey = Guid.NewGuid(),
            UninstallString = "MsiExec.exe /X{GUID}"
        };
    }

    private sealed class ScriptedScanner : IHostScanner
    {
        private ApplicationUninstallerEntry[] _entries;
        public ScriptedScanner(params ApplicationUninstallerEntry[] entries) => _entries = entries;
        public void Set(params ApplicationUninstallerEntry[] entries) => _entries = entries;
        public FreshScanResult ScanFresh() => new(_entries.ToList(), true);
    }

    private sealed class QueuedScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueuedScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new Queue<ApplicationUninstallerEntry[]>(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue().ToList(), true);
    }

    private sealed class ScriptedLauncher : IUninstallLauncher
    {
        private readonly Func<UninstallMechanism, ChildProcessResult> _callback;
        public ScriptedLauncher(Func<UninstallMechanism, ChildProcessResult> callback) => _callback = callback;
        public int CallCount { get; private set; }
        public Task<ChildProcessResult> LaunchAsync(UninstallMechanism mechanism, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_callback(mechanism));
        }
    }

    private sealed class ScriptedApproval : IHostApprovalUi
    {
        private readonly bool _result;
        public ScriptedApproval(bool result) => _result = result;
        public int CallCount { get; private set; }
        public bool Confirm(ActionProposal proposal) { CallCount++; return _result; }
    }

    private sealed class MemoryAudit : IHostAudit
    {
        public List<string> Events { get; } = new();
        public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) => Events.Add("begin:" + kind);
        public void Phase(Guid attemptId, string phase) => Events.Add("phase:" + phase);
        public void Finish(Guid attemptId, HostFinalStatus status, string detail) => Events.Add("finish:" + status);
    }

    private sealed class FakeAcquirer : IHostInstallerAcquirer
    {
        public int CallCount { get; private set; }
        public Task<AcquiredInstaller> AcquireAsync(string url, string sourceKind, string? expectedSha256, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new AcquiredInstaller(@"C:\ProgramData\BCU Agent\staging\fixture\setup.msi", "setup.msi", new string('a', 64),
                url, url, "valid", "CN=Contoso Test Signer", "Contoso Editor", "Contoso Ltd", 12345));
        }
    }

    private sealed class FakeInstallLauncher : IInstallLauncher
    {
        private readonly Func<AcquiredInstaller, ChildProcessResult> _callback;
        public FakeInstallLauncher(Func<AcquiredInstaller, ChildProcessResult> callback) => _callback = callback;
        public int CallCount { get; private set; }
        public Task<ChildProcessResult> LaunchAsync(AcquiredInstaller installer, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_callback(installer));
        }
    }

    private sealed class AlwaysUnchanged : IInstallerRevalidator
    {
        public Task<bool> UnchangedAsync(AcquiredInstaller installer, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
