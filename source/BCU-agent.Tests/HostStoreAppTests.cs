/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Host;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostStoreAppTests
{
    private const string ValidFullName = "Contoso.Notes_1.2.3.4_x64__8wekyb3d8bbwe";
    private const string WindowsRoot = @"C:\Windows";

    [TestMethod]
    public void StoreApp_StrictPackageCommentCreatesFixedInProcessApiMechanism()
    {
        var entry = StoreEntry();
        entry.UninstallString = "\"C:\\ProgramData\\StoreAppHelper.exe\" /uninstall \"" + ValidFullName + "\"";
        entry.QuietUninstallString = "powershell.exe -NoProfile -Command Remove-AppxPackage " + ValidFullName;
        entry.Comment = ValidFullName;

        Assert.IsTrue(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason, WindowsRoot), reason);
        Assert.IsNotNull(mechanism);
        Assert.AreEqual(UninstallMechanismKind.StoreApp, mechanism!.Kind);
        Assert.AreEqual(UninstallMechanismSelector.StoreAppApiMarker, mechanism.ExecutablePath);
        Assert.AreEqual(0, mechanism.Arguments.Count);
        Assert.IsNull(mechanism.ProductCode);
        Assert.AreEqual(ValidFullName, mechanism.TargetIdentifier);
        Assert.AreEqual("windows-api-in-process", mechanism.SignatureStatus);
        Assert.IsFalse(mechanism.MayRequireRestart);
        Assert.IsFalse(mechanism.Arguments.Any(x => x.Contains("powershell", StringComparison.OrdinalIgnoreCase)
                                                   || x.Contains("StoreAppHelper", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void StoreApp_RejectsMalformedPackageIdentitiesAndMismatchedName()
    {
        var malformed = new[]
        {
            null, "", "NoUnderscores", "Contoso.Notes_1.2.3_x64__8wekyb3d8bbwe",
            "Contoso.Notes_1.2.3.4_amd64__8wekyb3d8bbwe", "Contoso.Notes_1.2.3.4_X64__8wekyb3d8bbwe",
            "Contoso.Notes_1.2.3.4_x64__8WEKYB3D8BBWE", "Contoso.Notes_1.2.3.4_x64__short",
            "Contoso.Notes_1.2.3.4_x64_8wekyb3d8bbwe", "Contoso.Notes_1.2.3.4_x64__8wekyb3d8bbwe & calc",
            "Contoso.Notes_1.2.3.4_x64__8wekyb3d8bbwe\nRemove-AppxPackage", "Contoso.Notes_BadVersion_x64__8wekyb3d8bbwe",
            "Contoso_Notes_1.2.3.4_x64__8wekyb3d8bbwe"
        };
        foreach (var fullName in malformed)
        {
            var entry = StoreEntry();
            entry.Comment = fullName!;
            Assert.IsFalse(UninstallMechanismSelector.TryParseStoreAppFullName(fullName, out _, out var reason), fullName ?? "<null>");
            Assert.IsFalse(string.IsNullOrWhiteSpace(reason));
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out _), fullName ?? "<null>");
            Assert.IsNull(mechanism);
        }

        var mismatch = StoreEntry();
        mismatch.RatingId = "Different.Package";
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(mismatch, out var mismatchMechanism, out var mismatchReason, WindowsRoot));
        Assert.IsNull(mismatchMechanism);
        StringAssert.Contains(mismatchReason, "rating id");
    }

    [TestMethod]
    public void StoreApp_RejectsProtectedSystemUpdateWindowsTreeAndMissingLocationAndDoesNotUseOtherMechanisms()
    {
        foreach (var change in new Action<ApplicationUninstallerEntry>[]
                 {
                     x => x.IsProtected = true,
                     x => x.SystemComponent = true,
                     x => x.IsUpdate = true,
                     x => x.InstallLocation = @"C:\Windows\SystemApps\Contoso.Notes",
                     x => x.InstallLocation = "",
                     x => x.RatingId = "Other"
                 })
        {
            var entry = StoreEntry();
            change(entry);
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason, WindowsRoot));
            Assert.IsNull(mechanism);
            Assert.IsFalse(string.IsNullOrWhiteSpace(reason));
        }

        var nonStore = StoreEntry();
        nonStore.UninstallerKind = UninstallerType.PowerShell;
        nonStore.UninstallString = "powershell Remove-AppxPackage " + ValidFullName;
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(nonStore, out var otherMechanism, out _));
        Assert.IsNull(otherMechanism);
    }

    [TestMethod]
    public async Task StoreApp_UserCancelDoesNotCallLauncher()
    {
        var entry = StoreEntry();
        var scanner = new QueuedScanner(new[] { entry });
        var launcher = new RecordingLauncher(_ => throw new AssertFailedException("Launcher must not run after cancellation."));
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(false), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(entry));

        Assert.AreEqual(HostFinalStatus.Cancelled, report.Status);
        Assert.AreEqual(0, launcher.Calls);
    }

    [TestMethod]
    public async Task StoreApp_HostUsesOnlyParsedPackageIdentityAndVerifiesFreshDisappearance()
    {
        var before = StoreEntry();
        var justBefore = StoreEntry();
        before.Comment = justBefore.Comment = ValidFullName;
        before.UninstallString = justBefore.UninstallString = "powershell.exe -Command Remove-AppxPackage " + ValidFullName;
        var scanner = new QueuedScanner(new[] { before }, new[] { justBefore }, Array.Empty<ApplicationUninstallerEntry>());
        var launcher = new RecordingLauncher(m =>
        {
            Assert.AreEqual(UninstallMechanismKind.StoreApp, m.Kind);
            Assert.AreEqual(ValidFullName, m.TargetIdentifier);
            Assert.AreEqual(UninstallMechanismSelector.StoreAppApiMarker, m.ExecutablePath);
            Assert.AreEqual(0, m.Arguments.Count);
            return new ChildProcessResult(0, false, "simulated in-process PackageManager completed");
        });
        var approval = new ScriptedApproval(true);
        var host = new ProtectedHost(scanner, launcher, approval, new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(before));

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.IsFalse(report.CleanupEligible);
        Assert.AreEqual(1, launcher.Calls);
        Assert.IsTrue(report.Facts.Any(x => x.Label == "Mechanism" && x.Value.Contains("PackageManager.RemovePackageAsync", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task StoreApp_ApiReportsSuccessButPackageStillInFreshInventoryIsUnverified()
    {
        var entry = StoreEntry();
        entry.Comment = ValidFullName;
        var scanner = new QueuedScanner(new[] { entry }, new[] { StoreEntry() }, new[] { StoreEntry() });
        var launcher = new RecordingLauncher(_ => new ChildProcessResult(0, false, "PackageManager reported completed"));
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(entry));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status, report.Summary);
        Assert.IsFalse(report.CleanupEligible);
        Assert.AreEqual(1, launcher.Calls);
    }

    [TestMethod]
    public async Task StoreApp_WindowsApiFailureWhilePackageRemainsIsFailedNotSuccess()
    {
        var entry = StoreEntry();
        entry.Comment = ValidFullName;
        var scanner = new QueuedScanner(new[] { entry }, new[] { StoreEntry() }, new[] { StoreEntry() });
        var launcher = new RecordingLauncher(_ => new ChildProcessResult(unchecked((int)0x80070005), false, "PackageManager reported Error"));
        var host = new ProtectedHost(scanner, launcher, new ScriptedApproval(true), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(entry));

        Assert.AreEqual(HostFinalStatus.Failed, report.Status, report.Summary);
        Assert.IsFalse(report.CleanupEligible);
    }

    [TestMethod]
    public async Task StoreApp_LauncherRejectsForgedMechanismBeforeCallingWindowsApi()
    {
        var launcher = new WindowsUninstallLauncher(TimeSpan.FromSeconds(1));
        var valid = StoreEntry();
        Assert.IsTrue(UninstallMechanismSelector.TrySelect(valid, out var mechanism, out var reason, WindowsRoot), reason);
        var forgedArguments = mechanism! with { Arguments = new[] { "powershell", "Remove-AppxPackage", ValidFullName } };
        await Assert.ThrowsExactlyAsync<HostSecurityException>(() => launcher.LaunchAsync(forgedArguments, CancellationToken.None));
        var forgedPath = mechanism with { ExecutablePath = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe" };
        await Assert.ThrowsExactlyAsync<HostSecurityException>(() => launcher.LaunchAsync(forgedPath, CancellationToken.None));
        var forgedName = mechanism with { TargetIdentifier = "Contoso.Notes_1.2.3.4_x64__8wekyb3d8bbwe & calc" };
        await Assert.ThrowsExactlyAsync<HostSecurityException>(() => launcher.LaunchAsync(forgedName, CancellationToken.None));
    }

    private static ApplicationUninstallerEntry StoreEntry()
    {
        return new ApplicationUninstallerEntry
        {
            DisplayName = "Contoso Notes",
            DisplayVersion = "1.2.3.4",
            Publisher = "Contoso",
            InstallLocation = @"C:\Users\Test\AppData\Local\Packages\Contoso.Notes_8wekyb3d8bbwe",
            RegistryKeyName = "Contoso.Notes",
            Comment = ValidFullName,
            RatingId = "Contoso.Notes",
            UninstallerKind = UninstallerType.StoreApp,
            UninstallString = "\"C:\\ProgramData\\StoreAppHelper.exe\" /uninstall \"" + ValidFullName + "\"",
            QuietUninstallString = "\"C:\\ProgramData\\StoreAppHelper.exe\" /uninstall \"" + ValidFullName + "\""
        };
    }

    private sealed class QueuedScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueuedScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new Queue<ApplicationUninstallerEntry[]>(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue().ToList(), true);
    }

    private sealed class RecordingLauncher : IUninstallLauncher
    {
        private readonly Func<UninstallMechanism, ChildProcessResult> _callback;
        public RecordingLauncher(Func<UninstallMechanism, ChildProcessResult> callback) => _callback = callback;
        public int Calls { get; private set; }
        public Task<ChildProcessResult> LaunchAsync(UninstallMechanism mechanism, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_callback(mechanism));
        }
    }

    private sealed class ScriptedApproval : IHostApprovalUi
    {
        private readonly bool _result;
        public ScriptedApproval(bool result) => _result = result;
        public bool Confirm(ActionProposal proposal) => _result;
    }

    private sealed class MemoryAudit : IHostAudit
    {
        public List<string> Events { get; } = new();
        public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) => Events.Add("begin:" + kind);
        public void Phase(Guid attemptId, string phase) => Events.Add("phase:" + phase);
        public void Finish(Guid attemptId, HostFinalStatus status, string detail) => Events.Add("finish:" + status);
    }
}
