/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Gui;
using BCU_agent.Host;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostWingetUpgradeTests
{
    private static readonly string Hash = new('a', 64);
    private static readonly WingetSourceInfo Official = new("winget", "Microsoft.PreIndexed.Package", "https://cdn.winget.microsoft.com/cache",
        "Microsoft.Winget.Source_8wekyb3d8bbwe", "Microsoft.Winget.Source_8wekyb3d8bbwe", "Trusted|StoreOrigin", true);
    private static readonly WingetSourceInfo Custom = new("contoso", "Microsoft.Rest", "https://packages.contoso.example/api", "contoso-data", "contoso-id", "None", false);

    private static WingetInstallerEvidence Installer(string? hash = null, string type = "msi") =>
        new(type, "https://example.test/setup.msi", hash, "x64", "machine", "en-US");

    private static WingetPackageEvidence Evidence(string version, string? hash = null, int installers = 1)
    {
        var list = Enumerable.Range(0, installers).Select(i => Installer(i == 0 ? hash ?? Hash : null)).ToList();
        return new("Contoso.Editor", "Contoso Editor", version, "Contoso Publisher", list);
    }

    private static ApplicationUninstallerEntry App(string name, string version, string publisher) => new()
    {
        DisplayName = name, DisplayVersion = version, Publisher = publisher,
        InstallLocation = @"C:\Fixture\" + name, RegistryKeyName = name, RegistryPath = @"HKLM\Software\Fixture\" + name,
        UninstallString = "MsiExec.exe /X{GUID}"
    };

    [TestMethod]
    public async Task Upgrade_ExplicitTargetVerifiedOnlyWhenWingetAndFreshInventoryAtTarget()
    {
        var old = App("Contoso Editor", "1.0.0", "Contoso Publisher");
        var upgraded = App("Contoso Editor", "2.0.0", "Contoso Publisher");
        var baseline = App("Existing Base", "1.0.0", "Other");
        var gateway = new FakeGateway(new[] { "1.0.0", "1.0.0", "2.0.0" }, new[] { Evidence("2.0.0"), Evidence("2.0.0") });
        var approval = new FakeApproval(true);
        var audit = new MemoryAudit();
        var host = new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }, new[] { baseline, upgraded }), gateway, approval, audit);

        var report = await host.UpgradeAsync("Contoso.Editor", "winget", "2.0.0");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual(HostActionKind.UpgradeWinget, report.Kind);
        Assert.AreEqual(1, gateway.UpgradeCalls);
        Assert.AreEqual("2.0.0", gateway.LastVersion);
        Assert.AreEqual("winget", gateway.LastSource);
        var p = approval.Proposals.Single();
        Assert.AreEqual(HostActionKind.UpgradeWinget, p.Kind);
        Assert.IsTrue(p.Facts.Any(x => x.Label == "Installed version" && x.Value == "1.0.0"));
        Assert.IsTrue(p.Facts.Any(x => x.Label == "Target version" && x.Value == "2.0.0"));
        CollectionAssert.AreEqual(new[] { "begin:UpgradeWinget", "phase:revalidating", "phase:launching", "phase:revalidating", "finish:Verified" }, audit.Events);
        Assert.IsNull(report.Cleanup);
        Assert.IsTrue(report.Notes.Any(x => x.Contains("No automatic cleanup", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Upgrade_TargetNotNewerOrNotInstalledRejectedBeforeApproval()
    {
        foreach (var target in new[] { "1.0.0", "0.9.9" })
        {
            var g = new FakeGateway(new[] { "1.0.0" });
            var a = new FakeApproval(true);
            var h = new WingetUpgradeHost(new QueueScanner(), g, a, new MemoryAudit());
            var r = await h.UpgradeAsync("Contoso.Editor", "winget", target);
            Assert.AreEqual(HostFinalStatus.Rejected, r.Status);
            StringAssert.Contains(r.Summary, "not newer");
            Assert.AreEqual(0, a.Proposals.Count);
            Assert.AreEqual(0, g.UpgradeCalls);
        }
        var notInstalled = new FakeGateway(new string?[] { null });
        var approval = new FakeApproval(true);
        var r2 = await new WingetUpgradeHost(new QueueScanner(), notInstalled, approval, new MemoryAudit()).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Rejected, r2.Status);
        Assert.AreEqual(0, approval.Proposals.Count);
        Assert.AreEqual(0, notInstalled.UpgradeCalls);
    }

    [TestMethod]
    public async Task Upgrade_CancelAndRevalidationChangesNeverLaunch()
    {
        var old = App("Contoso Editor", "1.0.0", "Contoso Publisher");
        var baseline = App("Existing Base", "1.0.0", "Other");
        var cancelGateway = new FakeGateway(new[] { "1.0.0" }, new[] { Evidence("2.0.0") });
        var audit = new MemoryAudit();
        var cancel = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }), cancelGateway, new FakeApproval(false), audit).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Cancelled, cancel.Status);
        Assert.AreEqual(0, cancelGateway.UpgradeCalls);
        Assert.AreEqual(0, audit.Events.Count);

        var changedInstalled = new FakeGateway(new[] { "1.0.0", "1.5.0" }, new[] { Evidence("2.0.0") });
        var stale1 = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }), changedInstalled, new FakeApproval(true), new MemoryAudit()).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Rejected, stale1.Status);
        StringAssert.Contains(stale1.Summary, "PLAN_STALE");
        Assert.AreEqual(0, changedInstalled.UpgradeCalls);

        var changedManifest = new FakeGateway(new[] { "1.0.0", "1.0.0" }, new[] { Evidence("2.0.0", new string('a', 64)), Evidence("2.0.0", new string('b', 64)) });
        var stale2 = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }), changedManifest, new FakeApproval(true), new MemoryAudit()).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Rejected, stale2.Status);
        StringAssert.Contains(stale2.Summary, "PLAN_STALE");
        Assert.AreEqual(0, changedManifest.UpgradeCalls);
    }

    [TestMethod]
    public async Task Upgrade_CustomSourceMultiMissingHashAcceptedWithRiskEvidence()
    {
        var old = App("Contoso Editor", "1.0.0", "Contoso Publisher");
        var baseline = App("Existing Base", "1.0.0", "Other");
        var upgraded = App("Contoso Editor", "2.0.0", "Contoso Publisher");
        var evidence = Evidence("2.0.0", null, 2);
        var gateway = new FakeGateway(new[] { "1.0.0", "1.0.0", "2.0.0" }, new[] { evidence, evidence }) { Source = Custom };
        var approval = new FakeApproval(true);
        var report = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }, new[] { baseline, upgraded }), gateway, approval, new MemoryAudit()).UpgradeAsync("Contoso.Editor", "contoso", "2.0.0");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual("contoso", gateway.LastSource);
        var p = approval.Proposals.Single();
        Assert.IsTrue(p.Warnings.Any(x => x.Contains("custom/registered source")));
        Assert.IsTrue(p.Warnings.Any(x => x.Contains("2 installer entries")));
        Assert.IsTrue(p.Warnings.Any(x => x.Contains("no manifest SHA256", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Upgrade_ExitZeroStillOldVersionOrInventoryMismatchIsNeverVerified()
    {
        var old = App("Contoso Editor", "1.0.0", "Contoso Publisher");
        var baseline = App("Existing Base", "1.0.0", "Other");
        var same = new FakeGateway(new[] { "1.0.0", "1.0.0", "1.0.0" }, new[] { Evidence("2.0.0"), Evidence("2.0.0") });
        var r1 = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }, new[] { baseline, old }), same, new FakeApproval(true), new MemoryAudit()).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Unverified, r1.Status);
        StringAssert.Contains(r1.Summary, "still reports installed version");

        var upgraded = App("Contoso Editor", "2.0.0", "Contoso Publisher");
        var wingetAhead = new FakeGateway(new[] { "1.0.0", "1.0.0", "2.0.0" }, new[] { Evidence("2.0.0"), Evidence("2.0.0") });
        var r2 = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }, new[] { baseline, old }), wingetAhead, new FakeApproval(true), new MemoryAudit()).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Unverified, r2.Status);
        Assert.IsNull(r2.Cleanup);

        var timeout = new FakeGateway(new[] { "1.0.0", "1.0.0" }, new[] { Evidence("2.0.0"), Evidence("2.0.0") }, new ChildProcessResult(null, true, "timed out"));
        var r3 = await new WingetUpgradeHost(new QueueScanner(new[] { baseline, old }), timeout, new FakeApproval(true), new MemoryAudit()).UpgradeAsync("Contoso.Editor", "winget", "2.0.0");
        Assert.AreEqual(HostFinalStatus.Unverified, r3.Status);
    }

    [TestMethod]
    public void VersionComparer_HandlesNumericAndPrereleaseWithoutGuessing()
    {
        Assert.IsTrue(WingetVersionComparer.TryCompare("2.0.0", "1.9.9", out var result) && result > 0);
        Assert.IsTrue(WingetVersionComparer.TryCompare("1.0", "1.0.0", out result) && result == 0);
        Assert.IsTrue(WingetVersionComparer.TryCompare("1.0.0", "1.0.0-beta.2", out result) && result > 0);
        Assert.IsTrue(WingetVersionComparer.TryCompare("1.0.0-beta.10", "1.0.0-beta.2", out result) && result > 0);
        Assert.IsTrue(WingetVersionComparer.TryCompare("2.0.0+build.5", "2.0.0", out result) && result == 0);
        Assert.IsFalse(WingetVersionComparer.TryCompare("vendor-latest", "1.0", out _));
    }

    [TestMethod]
    public void GuiUpgradeIntentIsStrictAndRejectsInjectedOptions()
    {
        Assert.IsTrue(HostLaunchPolicy.TryBuildWingetUpgradeArguments("Contoso.Editor", "contoso", "2.0.0-beta.1", out var args));
        Assert.AreEqual("upgrade-winget --id Contoso.Editor --source contoso --version 2.0.0-beta.1", args);
        var start = HostLaunchPolicy.CreateStartInfo(args);
        Assert.AreEqual("runas", start.Verb);
        foreach (var bad in new[] { (id: "bad id", source: "winget", version: "2.0.0"), (id: "Good.Id", source: "bad source", version: "2.0.0"), (id: "Good.Id", source: "winget", version: "2.0.0 --force"), (id: "Good.Id", source: "winget", version: "") })
            Assert.IsFalse(HostLaunchPolicy.TryBuildWingetUpgradeArguments(bad.id, bad.source, bad.version, out _));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("upgrade-winget --id Good.Id --source winget --version 2.0.0 --force"));
    }

    [TestMethod]
    public void GatewayUpgradeArguments_AreExactFixedAndNeverContainForbiddenSwitches()
    {
        var args = WingetCliGateway.BuildUpgradeArguments("Contoso.Editor", "contoso", "2.0.0");
        CollectionAssert.AreEqual(new[] { "upgrade", "--id", "Contoso.Editor", "--exact", "--source", "contoso", "--version", "2.0.0",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" }, args);
        foreach (var forbidden in new[] { "--force", "--ignore-security-hash", "--allow-reboot", "--silent", "--scope", "--architecture", "--installer-index", "--include-unknown", "--nowarn", "--source-agreements" })
            Assert.IsFalse(args.Contains(forbidden));
        Assert.ThrowsExactly<AgentException>(() => WingetCliGateway.BuildUpgradeArguments("bad id", "winget", "2.0.0"));
        Assert.ThrowsExactly<AgentException>(() => WingetCliGateway.BuildUpgradeArguments("Good.Id", "bad source", "2.0.0"));
    }

    private sealed class QueueScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueueScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new Queue<ApplicationUninstallerEntry[]>(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue().ToList(), true);
    }

    private sealed class FakeGateway : IWingetUpgradeGateway
    {
        private readonly Queue<string?> _versions;
        private readonly Queue<WingetPackageEvidence> _shows;
        private readonly ChildProcessResult _upgradeResult;

        public FakeGateway(IEnumerable<string?> versions, IEnumerable<WingetPackageEvidence>? shows = null, ChildProcessResult? upgradeResult = null)
        {
            _versions = new Queue<string?>(versions);
            _shows = new Queue<WingetPackageEvidence>(shows ?? Array.Empty<WingetPackageEvidence>());
            _upgradeResult = upgradeResult ?? new ChildProcessResult(0, false, "simulated Winget upgrade");
        }

        public WingetSourceInfo Source { get; init; } = Official;
        public int UpgradeCalls { get; private set; }
        public string? LastSource { get; private set; }
        public string? LastVersion { get; private set; }

        public Task<WingetSourceInfo> GetSourceAsync(string source, CancellationToken cancellationToken) { LastSource = source; return Task.FromResult(Source); }

        public Task<WingetPackageEvidence> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken)
        {
            LastSource = source; LastVersion = version;
            return Task.FromResult(_shows.Dequeue());
        }

        public Task<bool> IsInstalledAsync(string packageId, string source, CancellationToken cancellationToken) => Task.FromResult(_versions.Peek() != null);
        public Task<ChildProcessResult> InstallAsync(string packageId, string source, string version, CancellationToken cancellationToken) => throw new AssertFailedException("Upgrade host must not call InstallAsync.");
        public Task<string?> GetInstalledVersionAsync(string packageId, string source, CancellationToken cancellationToken) { LastSource = source; return Task.FromResult(_versions.Dequeue()); }
        public Task<ChildProcessResult> UninstallAsync(string packageId, string source, string installedVersion, CancellationToken cancellationToken) => throw new AssertFailedException("Upgrade host must not call UninstallAsync.");

        public Task<ChildProcessResult> UpgradeAsync(string packageId, string source, string targetVersion, CancellationToken cancellationToken)
        {
            UpgradeCalls++; LastSource = source; LastVersion = targetVersion;
            return Task.FromResult(_upgradeResult);
        }
    }

    private sealed class FakeApproval : IHostApprovalUi
    {
        private readonly bool _result;
        public FakeApproval(bool result) => _result = result;
        public List<ActionProposal> Proposals { get; } = new();
        public bool Confirm(ActionProposal proposal) { Proposals.Add(proposal); return _result; }
    }

    private sealed class MemoryAudit : IHostAudit
    {
        public List<string> Events { get; } = new();
        public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) => Events.Add("begin:" + kind);
        public void Phase(Guid attemptId, string phase) => Events.Add("phase:" + phase);
        public void Finish(Guid attemptId, HostFinalStatus status, string detail) => Events.Add("finish:" + status);
    }
}
