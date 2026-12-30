/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Net;
using System.Net.Http.Headers;
using System.Text;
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
    public async Task Check_ReportsUpdateAvailableAndSendsExpectedReadOnlyRequest()
    {
        const string json = """
        {
          "tag_name": "v1.4.0",
          "name": "Demo 1.4",
          "html_url": "https://github.com/acme/demo/releases/tag/v1.4.0",
          "published_at": "2026-12-20T10:00:00Z",
          "draft": false,
          "prerelease": false,
          "assets": [
            {"name":"demo.exe","size":12345,"browser_download_url":"https://github.com/acme/demo/releases/download/v1.4.0/demo.exe"},
            {"name":"evil.exe","size":10,"browser_download_url":"https://example.test/evil.exe"}
          ]
        }
        """;
        var handler = new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, json)));
        var service = new GitHubUpdateService(() => new HttpClient(handler, disposeHandler: false), TimeSpan.FromSeconds(5));
        var result = await service.CheckAsync(App());

        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status, result.Reason);
        Assert.AreEqual("v1.4.0", result.LatestVersion);
        Assert.AreEqual("1.2.3", result.InstalledVersion);
        Assert.AreEqual("Demo 1.4", result.ReleaseName);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v1.4.0", result.ReleaseUrl);
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-20T10:00:00Z"), result.PublishedAtUtc);
        Assert.AreEqual(1, result.Assets.Count);
        Assert.AreEqual("demo.exe", result.Assets[0].Name);
        Assert.AreEqual(12345, result.Assets[0].Size);
        Assert.AreEqual(1, handler.Requests.Count);
        var req = handler.Requests[0];
        Assert.AreEqual("https://api.github.com/repos/acme/demo/releases/latest", req.Uri.ToString());
        Assert.AreEqual(HttpMethod.Get, req.Method);
        Assert.AreEqual("BCU-agent/0.1", req.UserAgent);
        Assert.AreEqual("application/vnd.github+json", req.Accept);
        Assert.IsFalse(req.HasAuthorization, "The read-only check must not send credentials/tokens.");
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

        var upToDate = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"tag_name\":\"1.2.3\"}"))), false)).CheckAsync(App(version: "1.2.4"));
        Assert.AreEqual(GitHubUpdateStatus.UpToDate, upToDate.Status, upToDate.Reason);
        Assert.AreEqual("1.2.4", upToDate.InstalledVersion);
        var prereleaseNewer = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"tag_name\":\"v1.2.3\"}"))), false)).CheckAsync(App(version: "1.2.3-beta.1"));
        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, prereleaseNewer.Status);
    }

    [TestMethod]
    public async Task Check_UnknownForPrereleaseDraftAndUnparseableTags()
    {
        const string prereleaseJson = "{\"tag_name\":\"v2.0.0\",\"draft\":false,\"prerelease\":true}";
        const string draftJson = "{\"tag_name\":\"v2.0.0\",\"draft\":true,\"prerelease\":false}";
        var pre = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, prereleaseJson))), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, pre.Status);
        StringAssert.Contains(pre.Reason, "prerelease");
        Assert.AreEqual(true, pre.IsPrerelease);
        var draft = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, draftJson))), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, draft.Status);
        StringAssert.Contains(draft.Reason, "draft");
        var badTag = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"tag_name\":\"nightly\"}"))), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, badTag.Status);
        StringAssert.Contains(badTag.Reason, "not reliably comparable");
    }

    [TestMethod]
    public async Task Check_UnknownForHttpErrorsMalformedJsonAndTimeout()
    {
        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.InternalServerError, HttpStatusCode.Found })
        {
            var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(status)));
            var result = await new GitHubUpdateService(() => new HttpClient(handler, false)).CheckAsync(App());
            Assert.AreEqual(GitHubUpdateStatus.Unknown, result.Status, status.ToString());
            Assert.AreEqual(1, handler.Requests.Count);
        }
        var malformed = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{not-json"))), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, malformed.Status);
        StringAssert.Contains(malformed.Reason, "malformed");
        var notObject = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "[]"))), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, notObject.Status);
        var network = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("offline")), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, network.Status);
        var slow = new StubHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Json(HttpStatusCode.OK, "{}"); });
        var timedOut = await new GitHubUpdateService(() => new HttpClient(slow, false), TimeSpan.FromMilliseconds(40)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.Unknown, timedOut.Status);
        StringAssert.Contains(timedOut.Reason, "timed out");
    }

    [TestMethod]
    public async Task Check_NoMappingOrInvalidInstalledVersionDoesNotRequestNetwork()
    {
        var handler = new StubHandler((_, _) => throw new AssertFailedException("Network must not be used."));
        var service = new GitHubUpdateService(() => new HttpClient(handler, false));
        var unmapped = await service.CheckAsync(App(about: "https://example.test/demo", installSource: "github"));
        Assert.AreEqual(GitHubUpdateStatus.Unknown, unmapped.Status);
        StringAssert.Contains(unmapped.Reason, "No explicit GitHub repository-root mapping");
        var badVersion = await service.CheckAsync(App(version: "unknown build"));
        Assert.AreEqual(GitHubUpdateStatus.Unknown, badVersion.Status);
        StringAssert.Contains(badVersion.Reason, "not a reliably comparable");
        Assert.AreEqual(0, handler.Requests.Count);
    }

    [TestMethod]
    public async Task Check_FiltersReleaseUrlAndAssetsToGitHubHttpsEvidenceOnly()
    {
        const string json = """
        {
          "tag_name":"v1.3.0",
          "html_url":"https://evil.example/acme/demo/releases/tag/v1.3.0",
          "assets":[
            {"name":"ok.exe","size":5,"browser_download_url":"https://objects.githubusercontent.com/ok.exe"},
            {"name":"http.exe","size":5,"browser_download_url":"http://github.com/acme/demo/releases/download/x/http.exe"},
            {"name":"other.exe","size":5,"browser_download_url":"https://evil.example/other.exe"}
          ]
        }
        """;
        var result = await new GitHubUpdateService(() => new HttpClient(new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, json))), false)).CheckAsync(App());
        Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status);
        Assert.IsNull(result.ReleaseUrl);
        Assert.AreEqual(1, result.Assets.Count);
        Assert.AreEqual("ok.exe", result.Assets[0].Name);
    }

    [TestMethod]
    public async Task AgentRuntime_ExposesInjectedGitHubUpdateService()
    {
        var root = Path.Combine(Path.GetTempPath(), "bcu-github-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"tag_name\":\"v1.4.0\"}")));
            var runtime = AgentRuntime.Create(dataDir: root, gitHubClientFactory: () => new HttpClient(handler, false));
            var result = await runtime.GitHubUpdates.CheckAsync(App());
            Assert.AreEqual(GitHubUpdateStatus.UpdateAvailable, result.Status);
            Assert.AreEqual(1, handler.Requests.Count);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _callback;
        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) => _callback = callback;
        public List<CapturedRequest> Requests { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new CapturedRequest(
                request.RequestUri!,
                request.Method,
                request.Headers.UserAgent.ToString(),
                request.Headers.Accept.ToString(),
                request.Headers.Authorization != null));
            return await _callback(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed record CapturedRequest(Uri Uri, HttpMethod Method, string UserAgent, string Accept, bool HasAuthorization);
}
