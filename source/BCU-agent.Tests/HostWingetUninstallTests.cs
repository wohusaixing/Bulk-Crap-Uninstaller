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
public sealed class HostWingetUninstallTests
{
    private static readonly string Hash = new('a', 64);
    private static readonly WingetSourceInfo Official = new("winget", "Microsoft.PreIndexed.Package", "https://cdn.winget.microsoft.com/cache",
        "Microsoft.Winget.Source_8wekyb3d8bbwe", "Microsoft.Winget.Source_8wekyb3d8bbwe", "Trusted|StoreOrigin", true);
    private static readonly WingetSourceInfo Custom = new("contoso", "Microsoft.Rest", "https://packages.contoso.example/api", "contoso-data", "contoso-id", "None", false);

    private static WingetInstallerEvidence Installer(string? hash, string arch = "x64", string type = "msi") =>
        new(type, "https://example.test/setup.msi", hash, arch, "machine", "en-US");

    private static WingetPackageEvidence Evidence(string version = "1.2.3", IReadOnlyList<WingetInstallerEvidence>? installers = null) =>
        new("Contoso.Editor", "Contoso Editor", version, "Contoso Publisher", installers ?? new[] { Installer(Hash) });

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

    [TestMethod]
    public async Task Uninstall_VerifiedOnlyAfterWingetGoneAndNoMatchingBcuProduct()
    {
        var target = App("Contoso Editor", "1.2.3", "Contoso Publisher");
        var baseline = App("Existing Base", "1.0", "Other");
        var gateway = new FakeGateway(new[] { "1.2.3", "1.2.3", (string?)null }, new[] { Evidence(), Evidence() });
        var approval = new FakeApproval(true);
        var audit = new MemoryAudit();
        var host = new WingetUninstallHost(new QueueScanner(new[] { baseline, target }, new[] { baseline }), gateway, approval, audit);

        var report = await host.UninstallAsync("Contoso.Editor", "winget");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual(HostActionKind.UninstallWinget, report.Kind);
        Assert.AreEqual(1, gateway.UninstallCalls);
        Assert.AreEqual("1.2.3", gateway.LastVersion);
        Assert.AreEqual("winget", gateway.LastSource);
        Assert.AreEqual(1, approval.Proposals.Count);
        Assert.IsTrue(approval.Proposals[0].Facts.Any(x => x.Label == "Installed version" && x.Value == "1.2.3"));
        CollectionAssert.Contains(approval.Proposals[0].Consequences.ToList(), "Winget uninstall does not delete leftover files/settings/registry values. No automatic cleanup is performed; such residual cleanup requires its own user confirmation and supported cleanup capability.");
        CollectionAssert.AreEqual(new[] { "begin:UninstallWinget", "phase:revalidating", "phase:launching", "phase:revalidating", "finish:Verified" }, audit.Events);
        Assert.IsNull(report.Cleanup);
        Assert.IsTrue(report.Notes.Any(x => x.Contains("No automatic cleanup", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Uninstall_NotInstalledOrVersionMismatchRejectedBeforeApproval()
    {
        var g1 = new FakeGateway(new string?[] { null });
        var a1 = new FakeApproval(true);
        var h1 = new WingetUninstallHost(new QueueScanner(), g1, a1, new MemoryAudit());
        Assert.AreEqual(HostFinalStatus.Rejected, (await h1.UninstallAsync("Contoso.Editor", "winget")).Status);
        Assert.AreEqual(0, a1.Proposals.Count);
        Assert.AreEqual(0, g1.UninstallCalls);

        var g2 = new FakeGateway(new string?[] { "1.2.3" });
        var a2 = new FakeApproval(true);
        var h2 = new WingetUninstallHost(new QueueScanner(), g2, a2, new MemoryAudit());
        var mismatch = await h2.UninstallAsync("Contoso.Editor", "winget", "9.9.9");
        Assert.AreEqual(HostFinalStatus.Rejected, mismatch.Status);
        StringAssert.Contains(mismatch.Summary, "does not match");
        Assert.AreEqual(0, a2.Proposals.Count);
        Assert.AreEqual(0, g2.UninstallCalls);
        Assert.AreEqual(0, g2.ShowCalls);
    }

    [TestMethod]
    public async Task Uninstall_InvalidIdSourceOrVersionNeverQueriesOrLaunches()
    {
        foreach (var (id, source, version) in new[] { ("bad\nid", "winget", (string?)null), ("Good.Id", "bad source!", null), ("Good.Id", "winget --force", null), ("Good.Id", "winget", "bad version\n") })
        {
            var gateway = new FakeGateway(Array.Empty<string?>());
            var host = new WingetUninstallHost(new QueueScanner(), gateway, new FakeApproval(true), new MemoryAudit());
            var report = await host.UninstallAsync(id, source, version);
            Assert.AreEqual(HostFinalStatus.Rejected, report.Status);
            Assert.AreEqual(0, gateway.UninstallCalls);
            Assert.AreEqual(0, gateway.GetSourceCalls);
        }
    }

    [TestMethod]
    public async Task Uninstall_CancelAndVersionChangedAfterApprovalNeverLaunch()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var gCancel = new FakeGateway(new[] { "1.2.3" }, new[] { Evidence() });
        var audit = new MemoryAudit();
        var hCancel = new WingetUninstallHost(new QueueScanner(new[] { baseline }), gCancel, new FakeApproval(false), audit);
        Assert.AreEqual(HostFinalStatus.Cancelled, (await hCancel.UninstallAsync("Contoso.Editor", "winget")).Status);
        Assert.AreEqual(0, gCancel.UninstallCalls);
        Assert.AreEqual(0, audit.Events.Count);

        var gStale = new FakeGateway(new[] { "1.2.3", "2.0.0" }, new[] { Evidence() });
        var hStale = new WingetUninstallHost(new QueueScanner(new[] { baseline }), gStale, new FakeApproval(true), new MemoryAudit());
        var stale = await hStale.UninstallAsync("Contoso.Editor", "winget");
        Assert.AreEqual(HostFinalStatus.Rejected, stale.Status);
        StringAssert.Contains(stale.Summary, "PLAN_STALE");
        Assert.AreEqual(0, gStale.UninstallCalls);
    }

    [TestMethod]
    public async Task Uninstall_CustomSourceAndMultipleOrMissingHashInstallersAcceptedWithRiskEvidence()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var target = App("Contoso Editor", "1.2.3", "Contoso Publisher");
        var evidence = Evidence("1.2.3", new[] { Installer(Hash, "x64", "msi"), Installer(null, "arm64", "exe") });
        var gateway = new FakeGateway(new[] { "1.2.3", "1.2.3", (string?)null }, new[] { evidence, evidence }) { Source = Custom };
        var approval = new FakeApproval(true);
        var host = new WingetUninstallHost(new QueueScanner(new[] { baseline, target }, new[] { baseline }), gateway, approval, new MemoryAudit());

        var report = await host.UninstallAsync("Contoso.Editor", "contoso");

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual("contoso", gateway.LastSource);
        var proposal = approval.Proposals.Single();
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Source name" && x.Value == "contoso"));
        Assert.IsTrue(proposal.Facts.Any(x => x.Label == "Source trust metadata" && x.Value.Contains("NOT independently verified")));
        Assert.IsTrue(proposal.Warnings.Any(x => x.Contains("custom/registered source")));
        Assert.IsTrue(proposal.Warnings.Any(x => x.Contains("2 installer entries")));
        Assert.IsTrue(proposal.Warnings.Any(x => x.Contains("no manifest SHA256")));
    }

    [TestMethod]
    public async Task Uninstall_FailureTimeoutAndConflictingInventoryEvidenceNeverReportVerified()
    {
        var baseline = App("Existing Base", "1.0", "Other");
        var target = App("Contoso Editor", "1.2.3", "Contoso Publisher");

        var gFail = new FakeGateway(new[] { "1.2.3", "1.2.3", "1.2.3" }, new[] { Evidence(), Evidence() }, new ChildProcessResult(1603, false, "failed"));
        var hFail = new WingetUninstallHost(new QueueScanner(new[] { baseline, target }, new[] { baseline, target }), gFail, new FakeApproval(true), new MemoryAudit());
        var fail = await hFail.UninstallAsync("Contoso.Editor", "winget");
        Assert.AreEqual(HostFinalStatus.Failed, fail.Status);
        Assert.IsNull(fail.Cleanup);

        var gTimeout = new FakeGateway(new[] { "1.2.3", "1.2.3" }, new[] { Evidence(), Evidence() }, new ChildProcessResult(null, true, "still running"));
        var hTimeout = new WingetUninstallHost(new QueueScanner(new[] { baseline, target }), gTimeout, new FakeApproval(true), new MemoryAudit());
        Assert.AreEqual(HostFinalStatus.Unverified, (await hTimeout.UninstallAsync("Contoso.Editor", "winget")).Status);

        var gGoneButBcuRemains = new FakeGateway(new[] { "1.2.3", "1.2.3", (string?)null }, new[] { Evidence(), Evidence() });
        var hConflict = new WingetUninstallHost(new QueueScanner(new[] { baseline, target }, new[] { baseline, target }), gGoneButBcuRemains, new FakeApproval(true), new MemoryAudit());
        var conflict = await hConflict.UninstallAsync("Contoso.Editor", "winget");
        Assert.AreEqual(HostFinalStatus.Unverified, conflict.Status);
        StringAssert.Contains(conflict.Summary, "fresh BCU discovery still shows");
        Assert.IsNull(conflict.Cleanup);
    }

    [TestMethod]
    public void InstalledVersionAndSourceListParsersAreStrict()
    {
        var table = "Name   Id              Version Source\n-----  --------------  ------- ------\nuv     astral-sh.uv    0.14.0  winget\n";
        Assert.IsTrue(WingetInstalledListParser.TryParseVersion(table, "astral-sh.uv", out var version, out var reason), reason);
        Assert.AreEqual("0.14.0", version);
        Assert.IsFalse(WingetInstalledListParser.TryParseVersion(table, "other.id", out _, out _));
        Assert.IsFalse(WingetInstalledListParser.TryParseVersion("uv astral-sh.uv\n", "astral-sh.uv", out _, out _));
        Assert.IsFalse(WingetInstalledListParser.TryParseVersion(table.Replace("0.14.0", "bad@version"), "astral-sh.uv", out _, out _));
        Assert.IsFalse(WingetInstalledListParser.TryParseVersion(table + "uv astral-sh.uv 9.9.9 winget\n", "astral-sh.uv", out _, out _));

        var sources = "Name        Argument                                      Explicit\n------------------------------------------------------------------\nmsstore     https://store.example/v9.0                         false\nwinget      https://cdn.example/cache                          false\ncontoso     https://packages.contoso.example/api                true\n";
        CollectionAssert.AreEqual(new[] { "msstore", "winget", "contoso" }, WingetSourceListParser.ParseNames(sources).ToArray());
        Assert.AreEqual(0, WingetSourceListParser.ParseNames("Name Argument Explicit\n---\n").Count);
    }

    private sealed class QueueScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueueScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new Queue<ApplicationUninstallerEntry[]>(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue().ToList(), true);
    }

    private sealed class FakeGateway : IWingetUninstallGateway
    {
        private readonly Queue<string?> _versions;
        private readonly Queue<WingetPackageEvidence> _shows;
        private readonly ChildProcessResult _uninstallResult;

        public FakeGateway(IEnumerable<string?> versions, IEnumerable<WingetPackageEvidence>? shows = null, ChildProcessResult? uninstallResult = null)
        {
            _versions = new Queue<string?>(versions);
            _shows = new Queue<WingetPackageEvidence>(shows ?? Array.Empty<WingetPackageEvidence>());
            _uninstallResult = uninstallResult ?? new ChildProcessResult(0, false, "simulated Winget uninstall");
        }

        public WingetSourceInfo Source { get; init; } = Official;
        public int GetSourceCalls { get; private set; }
        public int ShowCalls { get; private set; }
        public int UninstallCalls { get; private set; }
        public string? LastSource { get; private set; }
        public string? LastVersion { get; private set; }

        public Task<WingetSourceInfo> GetSourceAsync(string source, CancellationToken cancellationToken)
        {
            GetSourceCalls++;
            LastSource = source;
            return Task.FromResult(Source);
        }

        public Task<WingetPackageEvidence> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken)
        {
            ShowCalls++;
            LastSource = source;
            LastVersion = version;
            return Task.FromResult(_shows.Dequeue());
        }

        public Task<bool> IsInstalledAsync(string packageId, string source, CancellationToken cancellationToken) =>
            Task.FromResult(_versions.Peek() != null);

        public Task<ChildProcessResult> InstallAsync(string packageId, string source, string version, CancellationToken cancellationToken) =>
            throw new AssertFailedException("Uninstall host must not call InstallAsync.");

        public Task<string?> GetInstalledVersionAsync(string packageId, string source, CancellationToken cancellationToken)
        {
            LastSource = source;
            return Task.FromResult(_versions.Dequeue());
        }

        public Task<ChildProcessResult> UninstallAsync(string packageId, string source, string installedVersion, CancellationToken cancellationToken)
        {
            UninstallCalls++;
            LastSource = source;
            LastVersion = installedVersion;
            return Task.FromResult(_uninstallResult);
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
