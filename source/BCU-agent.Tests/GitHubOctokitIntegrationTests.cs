/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Reflection;
using BCU_agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class GitHubOctokitIntegrationTests
{
    private sealed class FakeReleaseGateway : IGitHubLatestReleaseGateway
    {
        public Func<GitHubRepositoryMapping, CancellationToken, Task<GitHubGatewayResult<GitHubLatestRelease>>> Handler { get; init; } =
            (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound));
        public int Calls { get; private set; }

        public Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(GitHubRepositoryMapping repository, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Handler(repository, cancellationToken);
        }
    }

    private sealed class FakeSearchGateway : IGitHubRepositorySearchGateway
    {
        public Func<string, int, CancellationToken, Task<GitHubGatewayResult<GitHubRepositorySearchPage>>> Handler { get; init; } =
            (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.NotFound));
        public int Calls { get; private set; }
        public string? LastQuery { get; private set; }
        public int LastPerPage { get; private set; }

        public Task<GitHubGatewayResult<GitHubRepositorySearchPage>> SearchRepositoriesAsync(string query, int perPage, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastQuery = query;
            LastPerPage = perPage;
            return Handler(query, perPage, cancellationToken);
        }
    }

    private static AppRecord App(string? version = "1.2.3") => new()
    {
        Id = "app-0000000000000000",
        DisplayName = "Demo App",
        DisplayVersion = version,
        AboutUrl = "https://github.com/acme/demo"
    };

    private static GitHubLatestRelease Release(
        string? tag = "v2.0.0", bool draft = false, bool prerelease = false,
        IReadOnlyList<GitHubGatewayAsset>? assets = null) =>
        new(tag, "Demo Release", "https://github.com/acme/demo/releases/tag/v2.0.0",
            DateTimeOffset.Parse("2026-12-30T12:00:00Z"), draft, prerelease,
            assets ?? new[] { new GitHubGatewayAsset("setup.exe", 12345, "https://github.com/acme/demo/releases/download/v2.0.0/setup.exe", null) });

    [TestMethod]
    public void DefaultConstructors_UseOfficialOctokitGateway()
    {
        var update = new GitHubUpdateService();
        var latestField = typeof(GitHubUpdateService).GetField("_latestGateway", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(latestField);
        Assert.IsInstanceOfType(latestField!.GetValue(update), typeof(OctokitGitHubGateway));
        var exactField = typeof(GitHubUpdateService).GetField("_exactGateway", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(exactField);
        Assert.IsInstanceOfType(exactField!.GetValue(update), typeof(OctokitGitHubGateway));
        Assert.IsTrue(typeof(IGitHubExactReleaseGateway).IsAssignableFrom(typeof(OctokitGitHubGateway)));
        Assert.IsTrue(typeof(IGitHubLatestReleaseGateway).IsAssignableFrom(typeof(OctokitGitHubGateway)));
        Assert.IsTrue(typeof(IGitHubRepositorySearchGateway).IsAssignableFrom(typeof(OctokitGitHubGateway)));

        var search = new GitHubRepositorySearchService();
        var searchField = typeof(GitHubRepositorySearchService).GetField("_gateway", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(searchField);
        Assert.IsInstanceOfType(searchField!.GetValue(search), typeof(OctokitGitHubGateway));
    }

    [TestMethod]
    public async Task GatewayUpdateCheck_MapsNewerStableReleaseAndAssets()
    {
        GitHubRepositoryMapping? seenRepo = null;
        var gateway = new FakeReleaseGateway
        {
            Handler = (repo, _) => { seenRepo = repo; return Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release())); }
        };
        var result = await new GitHubUpdateService(gateway).CheckAsync(App());

        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status);
        Assert.AreEqual("acme", seenRepo!.Owner);
        Assert.AreEqual("demo", seenRepo.Repository);
        Assert.AreEqual("1.2.3", result.InstalledVersion);
        Assert.AreEqual("v2.0.0", result.LatestVersion);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v2.0.0", result.ReleaseUrl);
        Assert.AreEqual(1, result.Assets.Count);
        Assert.AreEqual("setup.exe", result.Assets[0].Name);
        Assert.IsNull(result.Assets[0].DigestSha256);
        Assert.AreEqual(1, gateway.Calls);
    }

    [TestMethod]
    public async Task GatewayUpdateCheck_UpToDateDraftPrereleaseAndBadTagAreConservative()
    {
        var upToDate = await new GitHubUpdateService(new FakeReleaseGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v1.2.3")))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.UpToDate, upToDate.Status);

        var draft = await new GitHubUpdateService(new FakeReleaseGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v2.0.0", draft: true)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, draft.Status);
        Assert.IsTrue(draft.IsDraft);

        var pre = await new GitHubUpdateService(new FakeReleaseGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("v2.0.0", prerelease: true)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, pre.Status);
        Assert.IsTrue(pre.IsPrerelease);

        var nightly = await new GitHubUpdateService(new FakeReleaseGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release("nightly")))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, nightly.Status);
    }

    [TestMethod]
    public async Task GatewayUpdateCheck_RateLimitNotFoundNetworkAndTimeoutBecomeUnknown()
    {
        foreach (var failure in new[] { GitHubGatewayFailure.RateLimited, GitHubGatewayFailure.NotFound, GitHubGatewayFailure.Forbidden, GitHubGatewayFailure.Network, GitHubGatewayFailure.Unknown })
        {
            var result = await new GitHubUpdateService(new FakeReleaseGateway
            {
                Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Fail(failure))
            }).CheckAsync(App());
            Assert.AreEqual(GitHubUpdateStatus.Unknown, result.Status, failure.ToString());
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Reason), failure.ToString());
        }

        var timedOut = await new GitHubUpdateService(new FakeReleaseGateway
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return GitHubGatewayResult<GitHubLatestRelease>.Ok(Release());
            }
        }, TimeSpan.FromMilliseconds(30)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, timedOut.Status);
        StringAssert.Contains(timedOut.Reason, "timed out");

        var invalid = await new GitHubUpdateService(new FakeReleaseGateway
        {
            Handler = (_, _) => Task.FromResult(GitHubGatewayResult<GitHubLatestRelease>.Ok(Release(null)))
        }).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, invalid.Status);
    }

    [TestMethod]
    public async Task GatewayUpdateCheck_NoExplicitRepositoryNeverCallsNetwork()
    {
        var gateway = new FakeReleaseGateway();
        var result = await new GitHubUpdateService(gateway).CheckAsync(new AppRecord
        {
            Id = "app-0000000000000000",
            DisplayName = "Demo",
            DisplayVersion = "1.0.0",
            AboutUrl = "https://example.test/demo"
        });
        Assert.AreEqual(GitHubUpdateStatus.Unknown, result.Status);
        Assert.AreEqual(0, gateway.Calls);
    }

    [TestMethod]
    public async Task RepositorySearch_UsesValidatedQueryClampsResultsAndCaches()
    {
        var gateway = new FakeSearchGateway
        {
            Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubRepositorySearchPage>.Ok(
                new GitHubRepositorySearchPage(
                    new[] { new GitHubRepositorySearchItem("octokit", "octokit.net", "octokit/octokit.net", "GitHub API client", "https://github.com/octokit/octokit.net", 3000, "C#", DateTimeOffset.Parse("2026-12-01T00:00:00Z")) },
                    42, false)))
        };
        var service = new GitHubRepositorySearchService(gateway, TimeSpan.FromSeconds(2));

        var empty = await service.SearchAsync("   ");
        Assert.IsFalse(empty.Succeeded);
        var injection = await service.SearchAsync("x\nmalicious", 10);
        Assert.IsFalse(injection.Succeeded);
        Assert.AreEqual(0, gateway.Calls);

        var result = await service.SearchAsync("  octokit  ", 100);
        Assert.IsTrue(result.Succeeded, result.Reason);
        Assert.AreEqual(42, result.TotalCount);
        Assert.AreEqual("octokit/octokit.net", result.Items[0].FullName);
        Assert.AreEqual(30, gateway.LastPerPage, "Result count must be clamped to 30.");
        Assert.AreEqual("octokit", gateway.LastQuery, "Query must be trimmed.");
        Assert.AreEqual(1, gateway.Calls);

        var cached = await service.SearchAsync("octokit", 100);
        Assert.IsTrue(cached.Succeeded);
        Assert.AreEqual(1, gateway.Calls, "Short-TTL cache should avoid a second identical request.");
    }

    [TestMethod]
    public async Task RepositorySearch_MapsRateLimitAndFailureToStructuredChineseResult()
    {
        var rate = new FakeSearchGateway { Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.RateLimited)) };
        var result = await new GitHubRepositorySearchService(rate).SearchAsync("demo");
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Reason, "限流");
        Assert.AreEqual(0, result.Items.Count);

        var network = new FakeSearchGateway { Handler = (_, _, _) => Task.FromResult(GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.Network)) };
        var failed = await new GitHubRepositorySearchService(network).SearchAsync("demo");
        Assert.IsFalse(failed.Succeeded);
        StringAssert.Contains(failed.Reason, "网络");
    }
}
