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
public sealed class HostWingetTests
{
    private static readonly string Hash = new('a', 64);
    private static readonly WingetSourceInfo Official = new("winget", "Microsoft.PreIndexed.Package", "https://cdn.winget.microsoft.com/cache",
        "Microsoft.Winget.Source_8wekyb3d8bbwe", "Microsoft.Winget.Source_8wekyb3d8bbwe", "Trusted|StoreOrigin", true);
    private static readonly WingetSourceInfo Custom = new("contoso", "Microsoft.Rest", "https://packages.contoso.example/api", "contoso-data", "contoso-id", "None", false);

    private static WingetInstallerEvidence Installer(string? hash, string arch = "x64", string type = "msi", string url = "https://example.test/setup.msi") =>
        new(type, url, hash, arch, "machine", "en-US");
    private static WingetPackageEvidence Evidence(string version = "1.2.3", IReadOnlyList<WingetInstallerEvidence>? installers = null) =>
        new("Contoso.Editor", "Contoso Editor", version, "Contoso Publisher", installers ?? new[] { Installer(Hash) });
    private static WingetPackageEvidence TwoInstallers(string version = "1.2.3") =>
        Evidence(version, new[] { Installer(Hash, "x64", "msi"), Installer(null, "arm64", "exe", "https://example.test/setup-arm64.exe") });

    [TestMethod]
    public async Task WingetInstall_VerifiedOnlyAfterWingetAndMatchingFreshInventory()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var installed = App("Contoso Editor", "1.2.3", "Contoso Publisher");
        var gateway = new FakeGateway(new[] { false, false, true }, new[] { Evidence(), Evidence() });
        var approval = new FakeApproval(true);
        var audit = new MemoryAudit();
        var host = new WingetInstallHost(new QueueScanner(new[] { baseline }, new[] { baseline, installed }), gateway, approval, audit);

        var report = await host.InstallAsync("Contoso.Editor", "1.2.3");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual(1, gateway.InstallCalls);
        Assert.AreEqual("winget", gateway.LastSource);
        Assert.AreEqual(1, approval.Proposals.Count);
        Assert.IsTrue(approval.Proposals[0].Facts.Any(x => x.Label == "Installer #1 SHA256" && x.Value == Hash));
        CollectionAssert.AreEqual(new[] { "begin:InstallWinget", "phase:revalidating", "phase:launching", "phase:revalidating", "finish:Verified" }, audit.Events);
        Assert.IsNull(report.Cleanup);
    }

    [TestMethod]
    public async Task WingetInstall_CustomSourceWithMultipleInstallersAndMissingHashIsAcceptedWithExplicitRisks()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var installed = App("Contoso Editor", "1.2.3", "Contoso Publisher");
        var gateway = new FakeGateway(new[] { false, false, true }, new[] { TwoInstallers(), TwoInstallers() }) { Source = Custom };
        var approval = new FakeApproval(true);
        var audit = new MemoryAudit();
        var host = new WingetInstallHost(new QueueScanner(new[] { baseline }, new[] { baseline, installed }), gateway, approval, audit);

        var report = await host.InstallAsync("Contoso.Editor", "1.2.3", "contoso");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual(1, gateway.InstallCalls);
        Assert.AreEqual("contoso", gateway.LastSource);
        Assert.AreEqual(1, approval.Proposals.Count);
        var proposal = approval.Proposals[0];
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Source name" && x.Value == "contoso"));
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Source type" && x.Value == "Microsoft.Rest"));
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Source argument" && x.Value == "https://packages.contoso.example/api"));
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Source trust metadata" && x.Value.Contains("NOT independently verified")));
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Installer count" && x.Value == "2"));
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Installer #2 SHA256" && x.Value.Contains("NONE")));
        Assert.IsTrue(proposal.Warnings.Any(x => x.Contains("non-official/custom")));
        Assert.IsTrue(proposal.Warnings.Any(x => x.Contains("2 installers") && x.Contains("default")));
        Assert.IsTrue(proposal.Warnings.Any(x => x.Contains("NO SHA256")));
        Assert.IsTrue(proposal.Consequences.Any(x => x.Contains("does not pass installer-index")));
        Assert.IsFalse(proposal.Facts.Any(x => x.Value.Contains("verify-blocker")));
    }

    [TestMethod]
    public async Task WingetInstall_AlreadyInstalledOrInvalidInputNeverApprovesOrLaunches()
    {
        var gateway = new FakeGateway(new[] { true });
        var approval = new FakeApproval(true);
        var host = new WingetInstallHost(new QueueScanner(), gateway, approval, new MemoryAudit());
        Assert.AreEqual(HostFinalStatus.Rejected, (await host.InstallAsync("Contoso.Editor", "1.2.3")).Status);
        Assert.AreEqual(0, approval.Proposals.Count);
        Assert.AreEqual(0, gateway.InstallCalls);
        Assert.AreEqual(0, gateway.ShowCalls);

        var gateway2 = new FakeGateway(Array.Empty<bool>());
        var host2 = new WingetInstallHost(new QueueScanner(), gateway2, approval, new MemoryAudit());
        Assert.AreEqual(HostFinalStatus.Rejected, (await host2.InstallAsync("bad id\n", "1.2.3")).Status);
        Assert.AreEqual(0, approval.Proposals.Count);
        Assert.AreEqual(0, gateway2.InstallCalls);
        Assert.AreEqual(0, gateway2.GetSourceCalls);
    }

    [TestMethod]
    public async Task WingetInstall_ManifestOrSourceChangeAfterApprovalIsStaleAndNeverLaunches()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var changed = Evidence(installers: new[] { Installer(new string('b', 64)) });
        var g1 = new FakeGateway(new[] { false, false }, new[] { Evidence(), changed });
        var h1 = new WingetInstallHost(new QueueScanner(new[] { baseline }), g1, new FakeApproval(true), new MemoryAudit());
        var r1 = await h1.InstallAsync("Contoso.Editor", "1.2.3");
        Assert.AreEqual(HostFinalStatus.Rejected, r1.Status);
        StringAssert.Contains(r1.Summary, "PLAN_STALE");
        Assert.AreEqual(0, g1.InstallCalls);

        var audit = new MemoryAudit();
        var g2 = new FakeGateway(new[] { false, false }, new[] { TwoInstallers(), TwoInstallers() }) { Source = Custom, SourceChangesOnSecondRead = true };
        var h2 = new WingetInstallHost(new QueueScanner(new[] { baseline }), g2, new FakeApproval(true), audit);
        var r2 = await h2.InstallAsync("Contoso.Editor", "1.2.3", "contoso");
        Assert.AreEqual(HostFinalStatus.Rejected, r2.Status);
        StringAssert.Contains(r2.Summary, "PLAN_STALE");
        Assert.AreEqual(0, g2.InstallCalls);
        Assert.AreEqual("finish:Rejected", audit.Events.Last());
    }

    [TestMethod]
    public async Task WingetInstall_AttributionMismatchAfterExecutedInstallIsUnverifiedNotRefusal()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var unrelated = App("Unrelated Tool", "1.0", "Other");
        var wrongVersion = App("Contoso Editor", "9.9.9", "Contoso Publisher");
        foreach (var after in new[] { new[] { baseline }, new[] { baseline, unrelated }, new[] { baseline, wrongVersion } })
        {
            var gateway = new FakeGateway(new[] { false, false, true }, new[] { TwoInstallers(), TwoInstallers() }) { Source = Custom };
            var host = new WingetInstallHost(new QueueScanner(new[] { baseline }, after), gateway, new FakeApproval(true), new MemoryAudit());
            var report = await host.InstallAsync("Contoso.Editor", "1.2.3", "contoso");
            Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
            Assert.AreEqual(1, gateway.InstallCalls, "Attribution mismatch is observed only after Winget actually ran.");
            Assert.AreEqual(0, report.ProcessExitCode);
        }
    }

    [TestMethod]
    public async Task WingetInstall_UserCancelTimeoutAndInitialQueryFailureNeverReportSuccess()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var gCancel = new FakeGateway(new[] { false }, new[] { Evidence() });
        var audit = new MemoryAudit();
        var hCancel = new WingetInstallHost(new QueueScanner(new[] { baseline }), gCancel, new FakeApproval(false), audit);
        Assert.AreEqual(HostFinalStatus.Cancelled, (await hCancel.InstallAsync("Contoso.Editor", "1.2.3")).Status);
        Assert.AreEqual(0, gCancel.InstallCalls);
        Assert.AreEqual(0, audit.Events.Count);

        var gTimeout = new FakeGateway(new[] { false, false }, new[] { Evidence(), Evidence() }, new ChildProcessResult(null, true, "still running"));
        var hTimeout = new WingetInstallHost(new QueueScanner(new[] { baseline }), gTimeout, new FakeApproval(true), new MemoryAudit());
        Assert.AreEqual(HostFinalStatus.Unverified, (await hTimeout.InstallAsync("Contoso.Editor", "1.2.3")).Status);

        var gBroken = new FakeGateway(Array.Empty<bool>()) { InstalledThrows = true };
        var hBroken = new WingetInstallHost(new QueueScanner(), gBroken, new FakeApproval(true), new MemoryAudit());
        Assert.AreEqual(HostFinalStatus.Rejected, (await hBroken.InstallAsync("Contoso.Editor", "1.2.3")).Status);
        Assert.AreEqual(0, gBroken.InstallCalls);
    }

    [TestMethod]
    public void WingetShowParser_AcceptsMultipleInstallersAndMissingHashesButRejectsMalformedEvidence()
    {
        var one = "Found Contoso Editor [Contoso.Editor]\nVersion: 1.2.3\nPublisher: Contoso Publisher\nInstaller:\n  Installer Type: msi\n  Installer Url: https://example.test/setup.msi\n  Installer SHA256: " + Hash + "\n";
        Assert.IsTrue(WingetShowParser.TryParse(one, "Contoso.Editor", "1.2.3", out var single, out var reason), reason);
        Assert.AreEqual(Hash, single!.Installers.Single().Sha256);

        var missing = one.Replace("  Installer SHA256: " + Hash + "\n", "");
        Assert.IsTrue(WingetShowParser.TryParse(missing, "Contoso.Editor", "1.2.3", out var noHash, out reason), reason);
        Assert.IsNull(noHash!.Installers.Single().Sha256);

        var two = one + "Installer:\n  Installer Type: exe\n  Installer Architecture: arm64\n  Installer Url: https://example.test/other.exe\n";
        Assert.IsTrue(WingetShowParser.TryParse(two, "Contoso.Editor", "1.2.3", out var multi, out reason), reason);
        Assert.AreEqual(2, multi!.Installers.Count);
        Assert.IsNull(multi.Installers[0].Architecture); // manifest did not state architecture for entry 1
        Assert.IsNull(multi.Installers[1].Sha256);
        Assert.AreEqual("arm64", multi.Installers[1].Architecture);

        Assert.IsFalse(WingetShowParser.TryParse(one, "Other.Package", "1.2.3", out _, out _));
        Assert.IsFalse(WingetShowParser.TryParse(one, "Contoso.Editor", "1.2.4", out _, out _));
        Assert.IsFalse(WingetShowParser.TryParse(one.Replace(Hash, "not-a-hash"), "Contoso.Editor", "1.2.3", out _, out _));
        Assert.IsFalse(WingetShowParser.TryParse("Found Contoso Editor [Contoso.Editor]\nVersion: 1.2.3\nPublisher: Contoso Publisher\n", "Contoso.Editor", "1.2.3", out _, out _));
    }

    [TestMethod]
    public void WingetSourceParser_AcceptsAnyRegisteredSourceAndClassifiesOfficialMetadataAsEvidenceOnly()
    {
        var official = "Field       Value\n--------------------------------------------------\nName        winget\nType        Microsoft.PreIndexed.Package\nArgument    https://cdn.winget.microsoft.com/cache\nData        Microsoft.Winget.Source_8wekyb3d8bbwe\nIdentifier  Microsoft.Winget.Source_8wekyb3d8bbwe\nTrust Level Trusted|StoreOrigin\nExplicit    false\nPriority    0\n";
        var parsedOfficial = WingetSourceParser.Parse(official, "winget");
        Assert.IsNotNull(parsedOfficial);
        Assert.IsTrue(parsedOfficial!.IsOfficialMicrosoftStable);

        var custom = "Field       Value\nName        contoso\nType        Microsoft.Rest\nArgument    https://packages.contoso.example/api\nData        contoso-data\nIdentifier  contoso-id\nTrust Level None\n";
        var parsedCustom = WingetSourceParser.Parse(custom, "contoso");
        Assert.IsNotNull(parsedCustom);
        Assert.AreEqual("contoso", parsedCustom!.Name);
        Assert.AreEqual("Microsoft.Rest", parsedCustom.Type);
        Assert.AreEqual("https://packages.contoso.example/api", parsedCustom.Argument);
        Assert.IsFalse(parsedCustom.IsOfficialMicrosoftStable);
        Assert.IsNull(WingetSourceParser.Parse(custom, "winget"));
        Assert.IsNull(WingetSourceParser.Parse("", "winget"));
    }

    private static ApplicationUninstallerEntry App(string name, string version, string publisher) => new()
    {
        DisplayName = name,
        DisplayVersion = version,
        Publisher = publisher,
        InstallLocation = @"C:\Fixture\" + name,
        RegistryKeyName = name,
        RegistryPath = @"HKLM\Software\Fixture\" + name,
        UninstallString = "MsiExec.exe /X{GUID}"
    };

    private sealed class QueueScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueueScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new Queue<ApplicationUninstallerEntry[]>(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue().ToList(), true);
    }

    private sealed class FakeGateway : IWingetHostGateway
    {
        private readonly Queue<bool> _installed;
        private readonly Queue<WingetPackageEvidence> _shows;
        private readonly ChildProcessResult _installResult;
        public FakeGateway(IEnumerable<bool> installed, IEnumerable<WingetPackageEvidence>? shows = null, ChildProcessResult? installResult = null)
        {
            _installed = new Queue<bool>(installed);
            _shows = new Queue<WingetPackageEvidence>(shows ?? Array.Empty<WingetPackageEvidence>());
            _installResult = installResult ?? new ChildProcessResult(0, false, "simulated Winget process");
        }
        public WingetSourceInfo Source { get; init; } = Official;
        public bool SourceChangesOnSecondRead { get; init; }
        public bool InstalledThrows { get; init; }
        public int GetSourceCalls { get; private set; }
        public int ShowCalls { get; private set; }
        public int InstallCalls { get; private set; }
        public string? LastSource { get; private set; }

        public Task<WingetSourceInfo> GetSourceAsync(string source, CancellationToken cancellationToken)
        {
            GetSourceCalls++;
            if (GetSourceCalls == 2 && SourceChangesOnSecondRead)
                return Task.FromResult(Source with { Argument = "https://changed.example/api" });
            return Task.FromResult(Source);
        }
        public Task<bool> IsInstalledAsync(string packageId, string source, CancellationToken cancellationToken)
        {
            LastSource = source;
            return InstalledThrows ? throw new HostSecurityException("WINGET_STATE_UNAVAILABLE", "simulated list failure") : Task.FromResult(_installed.Dequeue());
        }
        public Task<WingetPackageEvidence> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken)
        {
            ShowCalls++;
            LastSource = source;
            return Task.FromResult(_shows.Dequeue());
        }
        public Task<ChildProcessResult> InstallAsync(string packageId, string source, string version, CancellationToken cancellationToken)
        {
            InstallCalls++;
            LastSource = source;
            return Task.FromResult(_installResult);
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
