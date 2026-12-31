/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class GitHubUpdateTests
{
    private static AppRecord App(string? about = "https://github.com/acme/demo", string? installSource = null, string? version = "1.2.3") => new()
    {
        Id = "app-0000000000000000",
        DisplayName = "Demo App",
        DisplayVersion = version,
        Publisher = "Acme",
        AboutUrl = about,
        InstallSource = installSource
    };

    private static GitHubGatewayAsset Asset(
        string name = "demo.exe", long size = 12345, string? url = null, string? digest = null) =>
        new(name, size, url ?? "https://github.com/acme/demo/releases/download/v1.4.0/" + name, digest);

    private static GitHubLatestRelease Release(
        string? tag = "v1.4.0",
        string? name = "Demo 1.4",
        string? htmlUrl = "https://github.com/acme/demo/releases/tag/v1.4.0",
        bool draft = false,
        bool prerelease = false,
        IReadOnlyList<GitHubGatewayAsset>? assets = null,
        DateTimeOffset? publishedAt = null) =>
        new(tag, name, htmlUrl, publishedAt ?? DateTimeOffset.Parse("2026-12-20T10:00:00Z"), draft, prerelease,
            assets ?? new[] { Asset() });

    [TestMethod]
    public void RepositoryMapping_RequiresExplicitGitHubRepositoryRoot()
    {
        Assert.IsTrue(GitHubUpdateService.TryMapRepository(App(), out var repo));
        Assert.AreEqual("acme", repo.Owner);
        Assert.AreEqual("demo", repo.Repository);
        foreach (var valid in new[]
                 {
                     "https://github.com/acme/demo/", "http://www.github.com/acme/demo", "https://www.github.com/acme/demo.git", "http://github.com/acme/demo.git/"
                 })
        {
            Assert.IsTrue(GitHubUpdateService.TryParseRepositoryUrl(valid, out var mapped), valid);
            Assert.AreEqual("acme/demo", mapped.ToString(), valid);
        }
        foreach (var invalid in new[]
                 {
                     "https://github.com/acme", "https://github.com/acme/demo/issues", "https://github.com/acme/demo/releases/latest",
                     "https://api.github.com/repos/acme/demo", "https://github.com.evil.example/acme/demo", "https://gitlab.com/acme/demo",
                     "https://github.com/acme/demo?tab=readme", "https://github.com/acme/demo#readme", "https://github.com/acme/demo/extra",
                     "https://user@github.com/acme/demo", "https://github.com:444/acme/demo", "git@github.com:acme/demo.git", "demo on GitHub",
                     "https://github.com/acme/%64emo", "https://github.com/acme/..", "https://github.com/acme/demo\\evil", "ftp://github.com/acme/demo"
                 })
            Assert.IsFalse(GitHubUpdateService.TryParseRepositoryUrl(invalid, out _), invalid);

        Assert.IsFalse(GitHubUpdateService.TryMapRepository(App(about: "https://example.test/demo", installSource: "github"), out _));
        Assert.IsTrue(GitHubUpdateService.TryMapRepository(App(about: "https://example.test/demo", installSource: "https://github.com/acme/demo"), out var fallback));
        Assert.AreEqual("acme/demo", fallback.ToString());
    }

    [TestMethod]
    public async Task Check_ReportsUpdateAvailableAndMapsTypedReleaseAndAssets()
    {
        GitHubRepositoryMapping? seenRepo = null;
        var gateway = new FakeLatestGateway
        {
            Handler = (repo, _) =>
            {
                seenRepo = repo;
                return Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(
                    assets: new[] { Asset("demo.exe", 12345), Asset("notes.txt", 9, "https://github.com/acme/demo/releases/download/v1.4.0/notes.txt") })));
            }
        };
        var result = await new GitHubUpdateService(gateway, TimeSpan.FromSeconds(5)).CheckAsync(App());

        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status, result.Reason);
        Assert.AreEqual("v1.4.0", result.LatestVersion);
        Assert.AreEqual("1.2.3", result.InstalledVersion);
        Assert.AreEqual("Demo 1.4", result.ReleaseName);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v1.4.0", result.ReleaseUrl);
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-20T10:00:00Z"), result.PublishedAtUtc);
        Assert.AreEqual(2, result.Assets.Count);
        Assert.AreEqual("demo.exe", result.Assets[0].Name);
        Assert.AreEqual(12345, result.Assets[0].Size);
        Assert.IsNull(result.Assets[0].DigestSha256, "Octokit 14 must not invent a publisher digest.");
        Assert.AreEqual(1, gateway.Calls);
        Assert.AreEqual("acme", seenRepo!.Owner);
        Assert.AreEqual("demo", seenRepo.Repository);
    }

    [TestMethod]
    public async Task Check_ComparesNumericDottedAndPrereleaseVersionsConservatively()
    {
        Assert.IsTrue(GitHubReleaseVersion.TryCompare("v1.4.0", "1.2.3", out var forward));
        Assert.IsTrue(forward > 0);
        Assert.IsTrue(GitHubReleaseVersion.TryCompare("1.2.3", "v1.2.3+build.7", out var equal));
        Assert.AreEqual(0, equal);
        Assert.IsTrue(GitHubReleaseVersion.TryCompare("1.2.3-beta.2", "1.2.3-beta.1", out var beta));
        Assert.IsTrue(beta > 0);
        Assert.IsTrue(GitHubReleaseVersion.TryCompare("1.2.3-beta.1", "1.2.3", out var release));
        Assert.IsTrue(release < 0);
        Assert.IsFalse(GitHubReleaseVersion.TryCompare("nightly", "1.2.3", out _));
        Assert.IsFalse(GitHubReleaseVersion.TryCompare("v", "1.2.3", out _));
        Assert.IsFalse(GitHubReleaseVersion.TryCompare("1.2.3-", "1.2.3", out _));

        var upToDate = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("1.2.3")))
        }).CheckAsync(App(version: "1.2.4"));
        Assert.AreEqual(GitHubUpdateStatus.UpToDate, upToDate.Status, upToDate.Reason);
        Assert.AreEqual("1.2.4", upToDate.InstalledVersion);
        var prereleaseNewer = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v1.2.3")))
        }).CheckAsync(App(version: "1.2.3-beta.1"));
        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, prereleaseNewer.Status);
    }

    [TestMethod]
    public async Task Check_UnknownForPrereleaseDraftAndUnparseableTags()
    {
        var pre = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v2.0.0", prerelease: true)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, pre.Status);
        StringAssert.Contains(pre.Reason, "prerelease");
        Assert.AreEqual(true, pre.IsPrerelease);
        Assert.AreEqual("v2.0.0", pre.LatestVersion);
        Assert.AreEqual("Demo 1.4", pre.ReleaseName);

        var draft = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v2.0.0", draft: true)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, draft.Status);
        StringAssert.Contains(draft.Reason, "draft");
        Assert.IsTrue(draft.IsDraft);

        var badTag = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("nightly", prerelease: false, draft: false)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, badTag.Status);
        StringAssert.Contains(badTag.Reason, "not reliably comparable");

        var missingTag = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(null)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, missingTag.Status);
        StringAssert.Contains(missingTag.Reason, "no tag_name");
    }

    [TestMethod]
    public async Task Check_UnknownForGatewayFailuresTimeoutCancellationAndApiErrors()
    {
        foreach (var failure in new[] { GitHubGatewayFailure.RateLimited, GitHubGatewayFailure.NotFound, GitHubGatewayFailure.Forbidden, GitHubGatewayFailure.Network, GitHubGatewayFailure.Unknown })
        {
            var gateway = new FakeLatestGateway
            {
                Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(failure))
            };
            var result = await new GitHubUpdateService(gateway).CheckAsync(App());
            Assert.AreEqual(GitHubUpdateStatus.Unknown, result.Status, failure.ToString());
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Reason), failure.ToString());
            Assert.AreEqual(1, gateway.Calls, failure.ToString());
        }

        var rate = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.RateLimited))
        }).CheckAsync(App());
        StringAssert.Contains(rate.Reason, "403");
        StringAssert.Contains(rate.Reason, "rate limit");

        var notFound = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound))
        }).CheckAsync(App());
        StringAssert.Contains(notFound.Reason, "404");

        var apiError = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.ApiError, "GitHub API 500"))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, apiError.Status);
        StringAssert.Contains(apiError.Reason, "HTTP 500");

        var network = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.Network))
        }).CheckAsync(App());
        StringAssert.Contains(network.Reason, "request failed");

        var slow = new FakeLatestGateway
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return GitHubGatewayResult<GitHubLatestRelease>.Ok(Release());
            }
        };
        var timedOut = await new GitHubUpdateService(slow, TimeSpan.FromMilliseconds(40)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, timedOut.Status);
        StringAssert.Contains(timedOut.Reason, "timed out");

        using var cancellation = new CancellationTokenSource();
        cancellation.CancelAfter(30);
        var cancelled = await new GitHubUpdateService(new FakeLatestGateway
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return GitHubGatewayResult<GitHubLatestRelease>.Ok(Release());
            }
        }, TimeSpan.FromSeconds(10)).CheckAsync(App(), cancellation.Token);
        Assert.AreEqual(GitHubUpdateStatus.Unknown, cancelled.Status);
        StringAssert.Contains(cancelled.Reason, "cancelled");
    }

    [TestMethod]
    public async Task Check_NoMappingOrInvalidInstalledVersionDoesNotRequestGateway()
    {
        var gateway = new FakeLatestGateway
        {
            Handler = (_, _) => throw new AssertFailedException("The gateway must not be called.")
        };
        var service = new GitHubUpdateService(gateway);
        var unmapped = await service.CheckAsync(App(about: "https://example.test/demo", installSource: "github"));
        Assert.AreEqual(GitHubUpdateStatus.Unknown, unmapped.Status);
        StringAssert.Contains(unmapped.Reason, "No explicit GitHub repository-root mapping");

        var badVersion = await service.CheckAsync(App(version: "unknown build"));
        Assert.AreEqual(GitHubUpdateStatus.Unknown, badVersion.Status);
        StringAssert.Contains(badVersion.Reason, "not a reliably comparable");

        var missingVersion = await service.CheckAsync(App(version: null));
        Assert.AreEqual(GitHubUpdateStatus.Unknown, missingVersion.Status);
        StringAssert.Contains(missingVersion.Reason, "Installed version is missing");
        Assert.AreEqual(0, gateway.Calls);
    }

    [TestMethod]
    public async Task Check_FiltersReleaseUrlAndAssetsFromInjectedGatewayToGitHubHttpsEvidenceOnly()
    {
        var gateway = new FakeLatestGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(
                tag: "v1.3.0",
                htmlUrl: "https://evil.example/acme/demo/releases/tag/v1.3.0",
                assets: new[]
                {
                    Asset("ok.exe", 5, "https://objects.githubusercontent.com/ok.exe"),
                    Asset("http.exe", 5, "http://github.com/acme/demo/releases/download/x/http.exe"),
                    Asset("other.exe", 5, "https://evil.example/other.exe"),
                    Asset(" ", 5, "https://github.com/acme/demo/releases/download/x/blank.exe")
                })))
        };
        var result = await new GitHubUpdateService(gateway).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status);
        Assert.IsNull(result.ReleaseUrl);
        Assert.AreEqual(1, result.Assets.Count);
        Assert.AreEqual("ok.exe", result.Assets[0].Name);
    }

    [TestMethod]
    public async Task ExactRelease_MapsTypedGatewayResponseDraftPrereleaseAndTagMismatch()
    {
        var gateway = new FakeCombinedGateway
        {
            ExactHandler = (repo, tag, _) =>
            {
                Assert.AreEqual("acme", repo.Owner);
                Assert.AreEqual("demo", repo.Repository);
                Assert.AreEqual("v1.4.0", tag, "The service must trim the requested tag before querying.");
                return Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(
                    tag: "v1.4.0",
                    name: "Demo 1.4",
                    publishedAt: DateTimeOffset.Parse("2026-12-30T10:00:00Z"),
                    assets: new[]
                    {
                        Asset("demo.msi", 100, "https://github.com/acme/demo/releases/download/v1.4.0/demo.msi"),
                        Asset("evil.msi", 100, "https://evil.test/evil.msi")
                    })));
            }
        };
        var service = new GitHubUpdateService(gateway, TimeSpan.FromSeconds(5));
        var result = await service.GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "  v1.4.0  ");

        Assert.IsTrue(result.Succeeded, result.Reason);
        Assert.AreEqual("v1.4.0", result.Tag);
        Assert.AreEqual("Demo 1.4", result.ReleaseName);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v1.4.0", result.ReleaseUrl);
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-30T10:00:00Z"), result.PublishedAtUtc);
        Assert.AreEqual(1, result.Assets.Count, "Non-GitHub asset URLs must be filtered out.");
        Assert.AreEqual("demo.msi", result.Assets[0].Name);
        Assert.AreEqual(100, result.Assets[0].Size);
        Assert.IsNull(result.Assets[0].DigestSha256, "Octokit 14 does not expose a publisher digest.");
        StringAssert.Contains(result.Reason, "Octokit 14 does not expose publisher digest");
        Assert.AreEqual(1, gateway.ExactCalls);
        Assert.AreEqual(0, gateway.LatestCalls);

        var draftExact = new FakeExactGateway
        {
            Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(tag: "v1.4.0", draft: true)))
        };
        var draft = await new GitHubUpdateService(new FakeLatestGateway(), draftExact)
            .GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsTrue(draft.Succeeded, draft.Reason);
        Assert.IsTrue(draft.IsDraft);
        StringAssert.Contains(draft.Reason, "draft");
        Assert.AreEqual(1, draftExact.Calls);
        Assert.AreEqual(0, draftExact.LatestCalls);

        var pre = await new GitHubUpdateService(new FakeExactGateway
        {
            Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(tag: "v1.4.0", prerelease: true)))
        }).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsTrue(pre.Succeeded, pre.Reason);
        Assert.IsTrue(pre.IsPrerelease);
        StringAssert.Contains(pre.Reason, "prerelease");

        var tagMismatch = await new GitHubUpdateService(new FakeExactGateway
        {
            Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(tag: "v9.9.9")))
        }).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsFalse(tagMismatch.Succeeded);
        StringAssert.Contains(tagMismatch.Reason, "different release tag");

        var gatewayMismatch = await new GitHubUpdateService(new FakeExactGateway
        {
            Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.ApiError, OctokitGitHubGateway.TagMismatchDetail))
        }).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsFalse(gatewayMismatch.Succeeded);
        StringAssert.Contains(gatewayMismatch.Reason, "different release tag");
    }

    [TestMethod]
    public async Task ExactRelease_GatewayFailuresCancellationTimeoutAndMissingExactSupport()
    {
        foreach (var failure in new[] { GitHubGatewayFailure.RateLimited, GitHubGatewayFailure.Forbidden, GitHubGatewayFailure.NotFound, GitHubGatewayFailure.Network, GitHubGatewayFailure.ApiError, GitHubGatewayFailure.Unknown })
        {
            var gateway = new FakeExactGateway
            {
                Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(failure, failure == GitHubGatewayFailure.ApiError ? "GitHub API 500" : null))
            };
            var failed = await new GitHubUpdateService(gateway).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
            Assert.IsFalse(failed.Succeeded, failure.ToString());
            Assert.AreEqual(1, gateway.Calls, failure.ToString());
            if (failure == GitHubGatewayFailure.ApiError) StringAssert.Contains(failed.Reason, "HTTP 500");
            if (failure == GitHubGatewayFailure.NotFound) StringAssert.Contains(failed.Reason, "404");
            if (failure == GitHubGatewayFailure.Network) StringAssert.Contains(failed.Reason, "request failed");
        }

        var slow = new FakeExactGateway
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return GitHubGatewayResult<GitHubLatestRelease>.Ok(Release());
            }
        };
        var timedOut = await new GitHubUpdateService(slow, TimeSpan.FromMilliseconds(40))
            .GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsFalse(timedOut.Succeeded);
        StringAssert.Contains(timedOut.Reason, "timed out");

        using var cancellation = new CancellationTokenSource();
        cancellation.CancelAfter(30);
        var cancelled = await new GitHubUpdateService(new FakeExactGateway
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return GitHubGatewayResult<GitHubLatestRelease>.Ok(Release());
            }
        }, TimeSpan.FromSeconds(10)).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0", cancellation.Token);
        Assert.IsFalse(cancelled.Succeeded);
        StringAssert.Contains(cancelled.Reason, "cancelled");

        var onlyLatest = new FakeLatestGateway();
        var unsupported = await new GitHubUpdateService(onlyLatest).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "v1.4.0");
        Assert.IsFalse(unsupported.Succeeded);
        StringAssert.Contains(unsupported.Reason, "does not implement exact-tag");
        Assert.AreEqual(0, onlyLatest.Calls);

        var missingRepo = await new GitHubUpdateService(new FakeExactGateway()).GetReleaseByTagAsync(null!, "v1.4.0");
        Assert.IsFalse(missingRepo.Succeeded);
        StringAssert.Contains(missingRepo.Reason, "repository mapping is required");
        var missingTag = await new GitHubUpdateService(new FakeExactGateway()).GetReleaseByTagAsync(new GitHubRepositoryMapping("acme", "demo"), "   ");
        Assert.IsFalse(missingTag.Succeeded);
        StringAssert.Contains(missingTag.Reason, "release tag is required");
    }

    [TestMethod]
    public void Sha256DigestNormalizer_RequiresSha256PrefixAnd64HexCharacters()
    {
        Assert.IsTrue(GitHubUpdateService.TryNormalizeSha256Digest("sha256:" + new string('A', 64), out var normalized));
        Assert.AreEqual(new string('a', 64), normalized);
        Assert.IsFalse(GitHubUpdateService.TryNormalizeSha256Digest(null, out _));
        Assert.IsFalse(GitHubUpdateService.TryNormalizeSha256Digest("sha256:nope", out _));
        Assert.IsFalse(GitHubUpdateService.TryNormalizeSha256Digest(new string('a', 64), out _));
        Assert.IsFalse(GitHubUpdateService.TryNormalizeSha256Digest("sha512:" + new string('a', 64), out _));
        Assert.IsFalse(GitHubUpdateService.TryNormalizeSha256Digest("sha256:" + new string('g', 64), out _));
    }

    [TestMethod]
    public async Task AgentRuntime_ExposesInjectedTypedGitHubGateway()
    {
        var root = Path.Combine(Path.GetTempPath(), "bcu-github-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var gateway = new FakeLatestGateway
            {
                Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v1.4.0")))
            };
            var runtime = AgentRuntime.Create(dataDir: root, gitHubReleaseGateway: gateway);
            var result = await runtime.GitHubUpdates.CheckAsync(App());
            Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status, result.Reason);
            Assert.AreEqual(1, gateway.Calls);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FakeLatestGateway : IGitHubLatestReleaseGateway
    {
        public Func<GitHubRepositoryMapping, CancellationToken, Task<GitHubGatewayResult<GitHubLatestRelease>>> Handler { get; init; } =
            (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound));
        public int Calls { get; private set; }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(
            GitHubRepositoryMapping repository, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Handler(repository, cancellationToken);
        }
    }

    private sealed class FakeExactGateway : IGitHubLatestReleaseGateway, IGitHubExactReleaseGateway
    {
        public Func<GitHubRepositoryMapping, string, CancellationToken, Task<GitHubGatewayResult<GitHubLatestRelease>>> Handler { get; init; } =
            (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound));
        public int Calls { get; private set; }
        public int LatestCalls { get; private set; }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(
            GitHubRepositoryMapping repository, CancellationToken cancellationToken = default)
        {
            LatestCalls++;
            throw new AssertFailedException("Latest-release lookup must not be used by an exact-tag test.");
        }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetReleaseByTagAsync(
            GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Handler(repository, tag, cancellationToken);
        }
    }

    private sealed class FakeCombinedGateway : IGitHubLatestReleaseGateway, IGitHubExactReleaseGateway
    {
        public Func<GitHubRepositoryMapping, CancellationToken, Task<GitHubGatewayResult<GitHubLatestRelease>>> LatestHandler { get; init; } =
            (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound));
        public Func<GitHubRepositoryMapping, string, CancellationToken, Task<GitHubGatewayResult<GitHubLatestRelease>>> ExactHandler { get; init; } =
            (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound));
        public int LatestCalls { get; private set; }
        public int ExactCalls { get; private set; }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(
            GitHubRepositoryMapping repository, CancellationToken cancellationToken = default)
        {
            LatestCalls++;
            return LatestHandler(repository, cancellationToken);
        }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetReleaseByTagAsync(
            GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken = default)
        {
            ExactCalls++;
            return ExactHandler(repository, tag, cancellationToken);
        }
    }
}
