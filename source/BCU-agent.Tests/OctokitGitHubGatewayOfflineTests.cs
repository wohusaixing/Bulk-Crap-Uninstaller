/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Net;
using System.Net.Http;
using BCU_agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Octokit;
using Octokit.Internal;

namespace BCU_agent.Tests;

/// <summary>
/// Drives the real OctokitGitHubGateway through Octokit's public Connection/IHttpClient seam using
/// an offline fake transport. No socket or real GitHub request is made here.
/// </summary>
[TestClass]
public sealed class OctokitGitHubGatewayOfflineTests
{
    private const string LatestJson = """
    {
      "url":"https://api.github.com/repos/acme/demo/releases/1",
      "assets_url":"https://api.github.com/repos/acme/demo/releases/1/assets",
      "upload_url":"https://uploads.github.com/repos/acme/demo/releases/1/assets{?name,label}",
      "html_url":"https://github.com/acme/demo/releases/tag/v1.4.0",
      "id":1,
      "node_id":"RE_1",
      "tag_name":"v1.4.0",
      "target_commitish":"main",
      "name":"Demo 1.4",
      "body":"",
      "draft":false,
      "prerelease":false,
      "created_at":"2026-12-20T09:00:00Z",
      "published_at":"2026-12-20T10:00:00Z",
      "assets":[
        {
          "url":"https://api.github.com/repos/acme/demo/releases/assets/1",
          "id":1, "node_id":"RA_1", "name":"demo.exe", "label":null, "state":"uploaded",
          "content_type":"application/octet-stream", "size":12345, "download_count":1,
          "created_at":"2026-12-20T09:05:00Z", "updated_at":"2026-12-20T09:05:00Z",
          "browser_download_url":"https://github.com/acme/demo/releases/download/v1.4.0/demo.exe",
          "digest":"sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
        },
        {
          "url":"https://api.github.com/repos/acme/demo/releases/assets/2",
          "id":2, "node_id":"RA_2", "name":"cdnsource.exe", "label":null, "state":"uploaded",
          "content_type":"application/octet-stream", "size":222, "download_count":1,
          "created_at":"2026-12-20T09:05:00Z", "updated_at":"2026-12-20T09:05:00Z",
          "browser_download_url":"https://objects.githubusercontent.com/cdnsource.exe"
        },
        {
          "url":"https://api.github.com/repos/acme/demo/releases/assets/3",
          "id":3, "node_id":"RA_3", "name":"evil.exe", "label":null, "state":"uploaded",
          "content_type":"application/octet-stream", "size":10, "download_count":1,
          "created_at":"2026-12-20T09:05:00Z", "updated_at":"2026-12-20T09:05:00Z",
          "browser_download_url":"https://evil.example/evil.exe"
        },
        {
          "url":"https://api.github.com/repos/acme/demo/releases/assets/4",
          "id":4, "node_id":"RA_4", "name":"http.exe", "label":null, "state":"uploaded",
          "content_type":"application/octet-stream", "size":10, "download_count":1,
          "created_at":"2026-12-20T09:05:00Z", "updated_at":"2026-12-20T09:05:00Z",
          "browser_download_url":"http://github.com/acme/demo/releases/download/v1.4.0/http.exe"
        }
      ]
    }
    """;

    private static GitHubRepositoryMapping Repo() => new("acme", "demo");

    private static (OctokitGitHubGateway Gateway, FakeOctokitHttpClient Transport) Create(
        Func<IRequest, CancellationToken, Task<IResponse>> handler)
    {
        var transport = new FakeOctokitHttpClient(handler);
        var connection = new Connection(new ProductHeaderValue("BCU-agent-tests", "0.1"), transport);
        return (new OctokitGitHubGateway(new GitHubClient(connection)), transport);
    }

    [TestMethod]
    public async Task LatestAndExactTag_UseOctokitTransportAndFilterEvidenceWithoutDigest()
    {
        var (gateway, transport) = Create((request, _) =>
            Task.FromResult<IResponse>(new FakeHttpResponse(HttpStatusCode.OK, LatestJson)));

        var latest = await gateway.GetLatestReleaseAsync(Repo());
        Assert.IsTrue(latest.Succeeded, latest.Failure.ToString());
        Assert.AreEqual("v1.4.0", latest.Value!.TagName);
        Assert.AreEqual("Demo 1.4", latest.Value.Name);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v1.4.0", latest.Value.HtmlUrl);
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-20T10:00:00Z"), latest.Value.PublishedAt);
        Assert.AreEqual(2, latest.Value.Assets.Count, "Only HTTPS GitHub-family asset hosts may be exposed.");
        Assert.AreEqual("demo.exe", latest.Value.Assets[0].Name);
        Assert.AreEqual(12345, latest.Value.Assets[0].Size);
        Assert.IsNull(latest.Value.Assets[0].DigestSha256, "Octokit 14 does not expose a publisher digest; do not issue a second request.");
        Assert.AreEqual("cdnsource.exe", latest.Value.Assets[1].Name);
        Assert.AreEqual(1, transport.Requests.Count);
        Assert.AreEqual(HttpMethod.Get, transport.Requests[0].Method);
        StringAssert.Contains(transport.Requests[0].Endpoint.ToString(), "repos/acme/demo/releases/latest");
        Assert.IsFalse(transport.Requests[0].Headers.ContainsKey("Authorization"), "The anonymous gateway must not send credentials.");

        var exact = await gateway.GetReleaseByTagAsync(Repo(), "v1.4.0");
        Assert.IsTrue(exact.Succeeded, exact.Failure.ToString());
        Assert.AreEqual("v1.4.0", exact.Value!.TagName);
        Assert.AreEqual("https://github.com/acme/demo/releases/tag/v1.4.0", exact.Value.HtmlUrl);
        Assert.AreEqual(2, exact.Value.Assets.Count);
        Assert.IsTrue(exact.Value.Assets.All(a => a.DigestSha256 == null));
        Assert.AreEqual(2, transport.Requests.Count);
        Assert.AreEqual(HttpMethod.Get, transport.Requests[1].Method);
        StringAssert.Contains(transport.Requests[1].Endpoint.ToString(), "repos/acme/demo/releases/tags/v1.4.0");
    }

    [TestMethod]
    public async Task ExactTag_RejectsDifferentReturnedTagAndNeverSilentlyAcceptsIt()
    {
        var mismatchJson = LatestJson.Replace("\"tag_name\":\"v1.4.0\"", "\"tag_name\":\"v9.9.9\"", StringComparison.Ordinal);
        var (gateway, _) = Create((_, _) => Task.FromResult<IResponse>(new FakeHttpResponse(HttpStatusCode.OK, mismatchJson)));

        var raw = await gateway.GetReleaseByTagAsync(Repo(), "v1.4.0");
        Assert.IsFalse(raw.Succeeded);
        Assert.AreEqual(GitHubGatewayFailure.ApiError, raw.Failure);
        Assert.AreEqual(OctokitGitHubGateway.TagMismatchDetail, raw.Detail);

        var details = await new GitHubUpdateService(gateway).GetReleaseByTagAsync(Repo(), "v1.4.0");
        Assert.IsFalse(details.Succeeded);
        StringAssert.Contains(details.Reason, "different release tag");
    }

    [TestMethod]
    public async Task Gateway_MapsHttpStatusesAndTransportExceptionsToStableFailures()
    {
        var (notFoundGateway, _) = Create((_, _) => Task.FromResult<IResponse>(
            new FakeHttpResponse(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}")));
        var notFound = await notFoundGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.NotFound, notFound.Failure);

        var (forbiddenGateway, _) = Create((_, _) => Task.FromResult<IResponse>(
            new FakeHttpResponse(HttpStatusCode.Forbidden, "{\"message\":\"Forbidden\"}")));
        var forbidden = await forbiddenGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.Forbidden, forbidden.Failure);

        var (apiGateway, _) = Create((_, _) => Task.FromResult<IResponse>(
            new FakeHttpResponse(HttpStatusCode.InternalServerError, "{\"message\":\"boom\"}")));
        var api = await apiGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.ApiError, api.Failure);
        Assert.AreEqual("GitHub API 500", api.Detail);

        var (networkGateway, _) = Create((_, _) => throw new HttpRequestException("offline"));
        var network = await networkGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.Network, network.Failure);

        var (rateGateway, _) = Create((_, _) => throw new RateLimitExceededException(
            new FakeHttpResponse(HttpStatusCode.Forbidden, "{\"message\":\"rate limit\"}")));
        var rate = await rateGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.RateLimited, rate.Failure);

        var (secondaryGateway, _) = Create((_, _) => throw new SecondaryRateLimitExceededException(
            new FakeHttpResponse(HttpStatusCode.Forbidden, "{\"message\":\"secondary limit\"}")));
        var secondary = await secondaryGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.RateLimited, secondary.Failure);

        var (unknownGateway, _) = Create((_, _) => throw new InvalidOperationException("unexpected"));
        var unknown = await unknownGateway.GetLatestReleaseAsync(Repo());
        Assert.AreEqual(GitHubGatewayFailure.Unknown, unknown.Failure);
    }

    [TestMethod]
    public async Task Gateway_MapsCancellationAndSupportsServiceTimeoutWithoutRawFallback()
    {
        var (gateway, _) = Create(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new FakeHttpResponse(HttpStatusCode.OK, LatestJson);
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.CancelAfter(40);
        var cancelled = await gateway.GetReleaseByTagAsync(Repo(), "v1.4.0", cancellation.Token);
        Assert.AreEqual(GitHubGatewayFailure.Cancelled, cancelled.Failure);

        var timedOut = await new GitHubUpdateService(gateway, TimeSpan.FromMilliseconds(40))
            .GetReleaseByTagAsync(Repo(), "v1.4.0");
        Assert.IsFalse(timedOut.Succeeded);
        StringAssert.Contains(timedOut.Reason, "timed out");

        var (_, transport) = Create((_, _) => Task.FromResult<IResponse>(new FakeHttpResponse(HttpStatusCode.OK, LatestJson)));
        Assert.AreEqual(0, transport.Requests.Count, "Gateway construction alone must not send a request.");
    }

    private sealed class FakeOctokitHttpClient : IHttpClient
    {
        private readonly Func<IRequest, CancellationToken, Task<IResponse>> _handler;
        public FakeOctokitHttpClient(Func<IRequest, CancellationToken, Task<IResponse>> handler) => _handler = handler;
        public List<IRequest> Requests { get; } = new();

        public Task<IResponse> Send(IRequest request, CancellationToken cancellationToken, Func<object, object> pipeline)
        {
            Requests.Add(request);
            return _handler(request, cancellationToken);
        }

        public void SetRequestTimeout(TimeSpan timeout)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeHttpResponse : IResponse
    {
        public FakeHttpResponse(HttpStatusCode statusCode, string body)
        {
            StatusCode = statusCode;
            Body = body;
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "application/json" };
        }

        public object Body { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public ApiInfo ApiInfo => new(
            new Dictionary<string, Uri>(),
            new List<string>(),
            new List<string>(),
            string.Empty,
            new RateLimit(),
            TimeSpan.Zero);
        public HttpStatusCode StatusCode { get; }
        public string ContentType => "application/json";
    }
}
