/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent;
using BCU_agent.Host;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostGitHubUpgradeTests
{
    private const string RepoArg = "acme/demo";
    private const string Asset = "demo-1.4.0-x64.msi";
    private const string AssetUrl = "https://github.com/acme/demo/releases/download/v1.4.0/" + Asset;
    private static readonly string Digest = new('a', 64);
    private const string DefaultDigest = "__fixture_default_digest__";

    [TestMethod]
    public async Task Upgrade_VerifiedOnlyAfterFreshDiscoveryShowsNewVersion()
    {
        var old = App("1.0.0");
        var newer = App("1.4.0");
        var scanner = new MutableScanner(old);
        var gateway = new FakeReleaseGateway(Release());
        var acquirer = new FakeAcquirer();
        var launcher = new FakeInstaller(_ => scanner.Current = new[] { newer });
        var approval = new FakeApproval(true);
        var audit = new MemoryAudit();
        var host = new GitHubUpgradeHost(scanner, gateway, acquirer, launcher, new FakeRevalidator(true), approval, audit);

        var report = await host.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.AreEqual(HostActionKind.UpgradeGithub, report.Kind);
        Assert.AreEqual(1, gateway.GatewayCalls);
        Assert.AreEqual(1, acquirer.Calls);
        Assert.AreEqual("github", acquirer.LastSource);
        Assert.AreEqual(AssetUrl, acquirer.LastUrl);
        Assert.AreEqual(Digest, acquirer.LastExpectedSha256);
        Assert.AreEqual(1, launcher.Calls);
        Assert.AreEqual(1, approval.Calls);
        Assert.IsTrue(report.Facts.Any(x => x.Label == "GitHub digest" && x.Value.Contains(Digest, StringComparison.Ordinal)));
        Assert.IsTrue(report.Facts.Any(x => x.Label == "Actual downloaded SHA256" && x.Value == Digest));
        CollectionAssert.AreEqual(new[] { "begin:UpgradeGithub", "phase:launching", "phase:revalidating", "finish:Verified" }, audit.Events);
    }

    [TestMethod]
    public async Task Upgrade_RejectsUnmappedWrongRepoAndNonUpgradeWithoutApprovalOrDownload()
    {
        var old = App("1.0.0");
        foreach (var scenario in new[] { "unmapped", "wrongrepo", "older", "equal" })
        {
            var source = scenario == "unmapped" ? App("1.0.0", about: "https://example.test/acme/demo") : old;
            var scanner = new MutableScanner(source);
            var gateway = new FakeReleaseGateway(Release());
            var acquirer = new FakeAcquirer();
            var launcher = new FakeInstaller(_ => scanner.Current = new[] { App("1.4.0") });
            var approval = new FakeApproval(true);
            var audit = new MemoryAudit();
            var host = new GitHubUpgradeHost(scanner, gateway, acquirer, launcher, new FakeRevalidator(true), approval, audit);
            var requestedRepo = scenario == "wrongrepo" ? "evil/demo" : RepoArg;
            var requestedTag = scenario == "equal" ? "v1.0.0" : scenario == "older" ? "v0.9.0" : "v1.4.0";

            var report = await host.UpgradeAsync(AppRecord.FromEntry(source).Id, requestedRepo, requestedTag, Asset);

            Assert.AreEqual(HostFinalStatus.Rejected, report.Status, scenario);
            Assert.AreEqual(0, acquirer.Calls, scenario);
            Assert.AreEqual(0, launcher.Calls, scenario);
            Assert.AreEqual(0, approval.Calls, scenario);
            Assert.AreEqual(0, audit.Events.Count, scenario);
        }
    }

    [TestMethod]
    public async Task Upgrade_RejectsDraftPrereleaseAndBadAssetsBeforeDownload()
    {
        var old = App("1.0.0");
        var badReleases = new[]
        {
            Release(isDraft: true), Release(isPrerelease: true),
            Release(assets: new[] { new GitHubReleaseAsset("other.msi", 100, AssetUrl, Digest) }),
            Release(assets: new[] { new GitHubReleaseAsset("demo.zip", 100, AssetUrl, Digest) }),
            Release(assets: new[] { new GitHubReleaseAsset(Asset, 100, "https://evil.test/" + Asset, Digest) })
        };
        foreach (var release in badReleases)
        {
            var scanner = new MutableScanner(old);
            var acquirer = new FakeAcquirer();
            var launcher = new FakeInstaller(_ => throw new AssertFailedException("must not install"));
            var approval = new FakeApproval(true);
            var host = new GitHubUpgradeHost(scanner, new FakeReleaseGateway(release), acquirer, launcher, new FakeRevalidator(true), approval, new MemoryAudit());

            var report = await host.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);

            Assert.AreEqual(HostFinalStatus.Rejected, report.Status, report.Summary);
            Assert.AreEqual(0, acquirer.Calls);
            Assert.AreEqual(0, launcher.Calls);
            Assert.AreEqual(0, approval.Calls);
        }
    }

    [TestMethod]
    public async Task Upgrade_DigestMismatchIsRejectedAndUnsignedNeverAllowedWithoutDigest()
    {
        var old = App("1.0.0");
        var scanner = new MutableScanner(old);
        var launcher = new FakeInstaller(_ => throw new AssertFailedException("must not install"));
        var audit = new MemoryAudit();
        var mismatch = new FakeAcquirer(sha256: new string('b', 64));
        var host = new GitHubUpgradeHost(scanner, new FakeReleaseGateway(Release()), mismatch, launcher, new FakeRevalidator(true), new FakeApproval(true), audit);
        var rejected = await host.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Rejected, rejected.Status);
        Assert.IsTrue(rejected.Notes.Contains("DIGEST_MISMATCH"), string.Join(",", rejected.Notes));
        Assert.AreEqual(0, launcher.Calls);
        Assert.AreEqual(0, audit.Events.Count);
        var projection = HostResultProjection.Create(rejected, Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Assert.AreEqual("UpgradeGithub", projection.ActionKind);
        Assert.AreEqual("Rejected", projection.Status);
        Assert.AreEqual("DIGEST_MISMATCH", projection.ErrorCode);

        var sizeScanner = new MutableScanner(old);
        var sizeHost = new GitHubUpgradeHost(sizeScanner, new FakeReleaseGateway(Release()), new FakeAcquirer(size: 99), launcher,
            new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());
        var wrongSize = await sizeHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Rejected, wrongSize.Status);
        Assert.Contains("ASSET_SIZE_MISMATCH", wrongSize.Notes);
        Assert.AreEqual(0, launcher.Calls);

        var unsignedScanner = new MutableScanner(old);
        var unsigned = new FakeAcquirer(signatureStatus: "unsigned");
        var host2 = new GitHubUpgradeHost(unsignedScanner, new FakeReleaseGateway(Release(digest: null)), unsigned, launcher, new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());
        var unsignedReport = await host2.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Rejected, unsignedReport.Status);
        Assert.Contains("UNTRUSTED_INSTALLER", unsignedReport.Notes);
        Assert.AreEqual(0, launcher.Calls);
    }

    [TestMethod]
    public async Task Upgrade_NoDigestButValidSignatureIsAllowedWithWarning()
    {
        var old = App("1.0.0");
        var newer = App("1.4.0");
        var scanner = new MutableScanner(old);
        var approval = new FakeApproval(true);
        var host = new GitHubUpgradeHost(scanner, new FakeReleaseGateway(Release(digest: null)), new FakeAcquirer(), new FakeInstaller(_ => scanner.Current = new[] { newer }),
            new FakeRevalidator(true), approval, new MemoryAudit());

        var report = await host.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.IsTrue(report.Facts.Any(x => x.Label == "GitHub digest" && x.Value.StartsWith("NONE", StringComparison.Ordinal)));
        Assert.IsNotNull(approval.LastProposal);
        Assert.IsTrue(approval.LastProposal!.Consequences.Any(x => x.Contains("missing GitHub digest", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Upgrade_CancelStagingChangeAndTargetChangeNeverLaunch()
    {
        var old = App("1.0.0");
        var launcher = new FakeInstaller(_ => throw new AssertFailedException("must not install"));
        var cancelAudit = new MemoryAudit();
        var cancelledHost = new GitHubUpgradeHost(new MutableScanner(old), new FakeReleaseGateway(Release()), new FakeAcquirer(), launcher,
            new FakeRevalidator(true), new FakeApproval(false), cancelAudit);
        Assert.AreEqual(HostFinalStatus.Cancelled, (await cancelledHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset)).Status);
        Assert.AreEqual(0, cancelAudit.Events.Count);

        var staleHost = new GitHubUpgradeHost(new MutableScanner(old), new FakeReleaseGateway(Release()), new FakeAcquirer(), launcher,
            new FakeRevalidator(false), new FakeApproval(true), new MemoryAudit());
        var stale = await staleHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Unverified, stale.Status);
        Assert.Contains("STAGING_CHANGED", stale.Notes);

        var changedScanner = new MutableScanner(old);
        var changedAcquirer = new FakeAcquirer(onAcquire: () => changedScanner.Current = new[] { App("1.1.0") });
        var changedHost = new GitHubUpgradeHost(changedScanner, new FakeReleaseGateway(Release()), changedAcquirer, launcher,
            new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());
        var changed = await changedHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Unverified, changed.Status);
        Assert.Contains("TARGET_CHANGED", changed.Notes);
        Assert.AreEqual(0, launcher.Calls);
    }

    [TestMethod]
    public async Task Upgrade_LookupOrDownloadCancellationAndInstallerTimeoutAreNeverSuccess()
    {
        var old = App("1.0.0");
        var launcher = new FakeInstaller(_ => throw new AssertFailedException("must not install"));
        var lookupHost = new GitHubUpgradeHost(new MutableScanner(old), new FakeReleaseGateway(Release(), throwCancelled: true), new FakeAcquirer(), launcher,
            new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());
        var lookupCancelled = await lookupHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Cancelled, lookupCancelled.Status);
        Assert.AreEqual(0, launcher.Calls);

        var downloadHost = new GitHubUpgradeHost(new MutableScanner(old), new FakeReleaseGateway(Release()), new FakeAcquirer(throwCancelled: true), launcher,
            new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());
        var downloadCancelled = await downloadHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Cancelled, downloadCancelled.Status);
        Assert.AreEqual(0, launcher.Calls);

        var timeoutAudit = new MemoryAudit();
        var timeoutHost = new GitHubUpgradeHost(new MutableScanner(old), new FakeReleaseGateway(Release()), new FakeAcquirer(),
            new FakeInstaller(_ => { }, new ChildProcessResult(0, true, "simulated timeout")), new FakeRevalidator(true), new FakeApproval(true), timeoutAudit);
        var timedOut = await timeoutHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Unverified, timedOut.Status);
        CollectionAssert.Contains(timeoutAudit.Events, "finish:Unverified");

        var failedRelease = new GitHubReleaseDetailsResult { Succeeded = false, Reason = "GitHub API returned 404." };
        var failedHost = new GitHubUpgradeHost(new MutableScanner(old), new FakeReleaseGateway(failedRelease), new FakeAcquirer(), launcher,
            new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());
        var unavailable = await failedHost.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);
        Assert.AreEqual(HostFinalStatus.Rejected, unavailable.Status);
        Assert.Contains("RELEASE_UNAVAILABLE", unavailable.Notes);
        Assert.AreEqual(0, launcher.Calls);
    }

    [TestMethod]
    public async Task Upgrade_OldVersionStillPresentOrVersionMismatchIsUnverifiedAndNoCleanup()
    {
        var old = App("1.0.0");
        foreach (var afterState in new[] { new[] { old }, new[] { App("1.3.9") }, new[] { old, App("1.4.0") } })
        {
            var scanner = new MutableScanner(old);
            var host = new GitHubUpgradeHost(scanner, new FakeReleaseGateway(Release()), new FakeAcquirer(), new FakeInstaller(_ => scanner.Current = afterState),
                new FakeRevalidator(true), new FakeApproval(true), new MemoryAudit());

            var report = await host.UpgradeAsync(AppRecord.FromEntry(old).Id, RepoArg, "v1.4.0", Asset);

            Assert.AreEqual(HostFinalStatus.Unverified, report.Status, report.Summary);
            Assert.IsFalse(report.CleanupEligible);
        }
    }

    [TestMethod]
    public async Task Service_GetReleaseByTagUsesTypedGatewayFiltersAssetsAndRejectsTagMismatch()
    {
        var gateway = new SharedReleaseGateway
        {
            Handler = (repo, tag, _) =>
            {
                Assert.AreEqual("acme", repo.Owner);
                Assert.AreEqual("demo", repo.Repository);
                Assert.AreEqual("v1.4.0", tag);
                return Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(new GitHubLatestRelease(
                    "v1.4.0", "Demo 1.4", "https://github.com/acme/demo/releases/tag/v1.4.0",
                    DateTimeOffset.Parse("2026-12-30T10:00:00Z"), false, false,
                    new[]
                    {
                        new GitHubGatewayAsset(Asset, 100, AssetUrl, null),
                        new GitHubGatewayAsset("bad.msi", 100, "https://evil.test/bad.msi", null)
                    })));
            }
        };
        var service = new GitHubUpdateService(gateway, TimeSpan.FromSeconds(5));
        var result = await service.GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");

        Assert.IsTrue(result.Succeeded, result.Reason);
        Assert.AreEqual("v1.4.0", result.Tag);
        Assert.AreEqual("Demo 1.4", result.ReleaseName);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v1.4.0", result.ReleaseUrl);
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-30T10:00:00Z"), result.PublishedAtUtc);
        Assert.AreEqual(1, result.Assets.Count, "Non-GitHub asset URLs must not be presented as evidence.");
        Assert.AreEqual(Asset, result.Assets[0].Name);
        Assert.AreEqual(100, result.Assets[0].Size);
        Assert.IsNull(result.Assets[0].DigestSha256, "Octokit 14 does not expose a publisher digest.");
        StringAssert.Contains(result.Reason, "Octokit 14 does not expose publisher digest");
        Assert.AreEqual(1, gateway.Calls);

        gateway.Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(new GitHubLatestRelease(
            "v9.9.9", "Wrong tag", null, null, false, false, Array.Empty<GitHubGatewayAsset>())));
        var tagMismatch = await service.GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsFalse(tagMismatch.Succeeded);
        StringAssert.Contains(tagMismatch.Reason, "different release tag");

        gateway.Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(
            GitHubGatewayFailure.ApiError, OctokitGitHubGateway.TagMismatchDetail));
        var gatewayMismatch = await service.GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsFalse(gatewayMismatch.Succeeded);
        StringAssert.Contains(gatewayMismatch.Reason, "different release tag");
    }

    private static ApplicationUninstallerEntry App(string version, string? about = "https://github.com/acme/demo")
    {
        return new ApplicationUninstallerEntry
        {
            DisplayName = "Demo App",
            DisplayVersion = version,
            Publisher = "Acme",
            InstallLocation = @"C:\Fixture\Demo",
            AboutUrl = about ?? string.Empty,
            RegistryKeyName = "DemoApp",
            RegistryPath = @"HKLM\Software\Acme\DemoApp",
            UninstallerKind = UninstallerType.InnoSetup,
            UninstallerFullFilename = @"C:\Fixture\Demo\unins000.exe",
            UninstallString = "\"C:\\Fixture\\Demo\\unins000.exe\"",
            BundleProviderKey = new Guid("11111111-1111-1111-1111-111111111111")
        };
    }

    private static GitHubReleaseDetailsResult Release(bool isDraft = false, bool isPrerelease = false, string? digest = DefaultDigest,
        IReadOnlyList<GitHubReleaseAsset>? assets = null)
    {
        var effectiveDigest = digest == DefaultDigest ? Digest : digest;
        return new GitHubReleaseDetailsResult
        {
            Succeeded = true,
            Repository = new GitHubRepositoryMapping("acme", "demo"),
            Tag = "v1.4.0",
            ReleaseName = "Demo 1.4",
            ReleaseUrl = "https://github.com/acme/demo/releases/tag/v1.4.0",
            IsDraft = isDraft,
            IsPrerelease = isPrerelease,
            Assets = assets ?? new[] { new GitHubReleaseAsset(Asset, 100, AssetUrl, effectiveDigest) }
        };
    }

    private sealed class MutableScanner : IHostScanner
    {
        public MutableScanner(params ApplicationUninstallerEntry[] entries) => Current = entries;
        public ApplicationUninstallerEntry[] Current { get; set; }
        public FreshScanResult ScanFresh() => new(Current.ToList(), true);
    }

    private sealed class FakeReleaseGateway : IGitHubReleaseGateway
    {
        private readonly GitHubReleaseDetailsResult _release;
        private readonly bool _throwCancelled;
        public FakeReleaseGateway(GitHubReleaseDetailsResult release, bool throwCancelled = false)
        {
            _release = release;
            _throwCancelled = throwCancelled;
        }
        public int GatewayCalls { get; private set; }
        public Task<GitHubReleaseDetailsResult> GetByTagAsync(GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken)
        {
            GatewayCalls++;
            Assert.AreEqual("acme", repository.Owner);
            Assert.AreEqual("demo", repository.Repository);
            if (_throwCancelled) throw new OperationCanceledException();
            return Task.FromResult(_release);
        }
    }

    private sealed class FakeAcquirer : IHostInstallerAcquirer
    {
        private readonly string _sha;
        private readonly string _signature;
        private readonly Action? _onAcquire;
        private readonly long _size;
        private readonly bool _throwCancelled;
        public FakeAcquirer(string? sha256 = null, string signatureStatus = "valid", Action? onAcquire = null, long? size = null, bool throwCancelled = false)
        {
            _sha = sha256 ?? Digest;
            _signature = signatureStatus;
            _onAcquire = onAcquire;
            _size = size ?? 100;
            _throwCancelled = throwCancelled;
        }
        public int Calls { get; private set; }
        public string? LastUrl { get; private set; }
        public string? LastSource { get; private set; }
        public string? LastExpectedSha256 { get; private set; }
        public Task<AcquiredInstaller> AcquireAsync(string url, string sourceKind, string? expectedSha256, CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = url;
            LastSource = sourceKind;
            LastExpectedSha256 = expectedSha256;
            _onAcquire?.Invoke();
            if (_throwCancelled) throw new OperationCanceledException();
            if (_signature != "valid")
                throw new HostSecurityException("UNTRUSTED_INSTALLER", "The protected host requires a valid Authenticode result.");
            return Task.FromResult(new AcquiredInstaller(@"C:\ProgramData\BCU Agent\staging\fixture\" + Asset, Asset, _sha, url, url,
                _signature, "CN=Acme Test Publisher", "Demo App", "Acme", _size));
        }
    }

    private sealed class FakeInstaller : IInstallLauncher
    {
        private readonly Action<AcquiredInstaller> _onLaunch;
        private readonly ChildProcessResult? _result;
        public FakeInstaller(Action<AcquiredInstaller> onLaunch, ChildProcessResult? result = null)
        {
            _onLaunch = onLaunch;
            _result = result;
        }
        public int Calls { get; private set; }
        public Task<ChildProcessResult> LaunchAsync(AcquiredInstaller installer, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.AreEqual(Asset, installer.FileName);
            Assert.AreEqual("valid", installer.SignatureStatus);
            _onLaunch(installer);
            return Task.FromResult(_result ?? new ChildProcessResult(0, false, "simulated upgrade"));
        }
    }

    private sealed class FakeRevalidator : IInstallerRevalidator
    {
        private readonly bool _unchanged;
        public FakeRevalidator(bool unchanged) => _unchanged = unchanged;
        public Task<bool> UnchangedAsync(AcquiredInstaller installer, CancellationToken cancellationToken) => Task.FromResult(_unchanged);
    }

    private sealed class FakeApproval : IHostApprovalUi
    {
        private readonly bool _result;
        public FakeApproval(bool result) => _result = result;
        public int Calls { get; private set; }
        public ActionProposal? LastProposal { get; private set; }
        public bool Confirm(ActionProposal proposal)
        {
            Calls++;
            LastProposal = proposal;
            return _result;
        }
    }

    private sealed class MemoryAudit : IHostAudit
    {
        public List<string> Events { get; } = new();
        public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) => Events.Add("begin:" + kind);
        public void Phase(Guid attemptId, string phase) => Events.Add("phase:" + phase);
        public void Finish(Guid attemptId, HostFinalStatus status, string detail) => Events.Add("finish:" + status);
    }

    private sealed class SharedReleaseGateway : IGitHubLatestReleaseGateway, IGitHubExactReleaseGateway
    {
        public Func<GitHubRepositoryMapping, string, CancellationToken, Task<GitHubGatewayResult<GitHubLatestRelease>>> Handler { get; set; } =
            (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound));
        public int Calls { get; private set; }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(
            GitHubRepositoryMapping repository, CancellationToken cancellationToken = default)
            => throw new AssertFailedException("Latest-release lookup must not be called by this exact-tag test.");

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetReleaseByTagAsync(
            GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Handler(repository, tag, cancellationToken);
        }
    }
}
