/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using Octokit;

namespace BCU_agent;

/// <summary>
/// Typed GitHub gateway backed by the official Octokit.NET SDK. Production read-only release
/// checks go through this instead of hand-written REST/JSON transport. Raw transport remains in
/// GitHubUpdateService only for the existing exact-tag upgrade path (which also consumes
/// publisher SHA256 digests not exposed by Octokit 14) and legacy injected test factories.
/// </summary>
public sealed class OctokitGitHubGateway : IGitHubLatestReleaseGateway, IGitHubRepositorySearchGateway
{
    private readonly IGitHubClient _client;

    public OctokitGitHubGateway(string? token = null)
        : this(CreateClient(token))
    {
    }

    public OctokitGitHubGateway(IGitHubClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public static GitHubClient CreateClient(string? token = null)
    {
        var client = new GitHubClient(new ProductHeaderValue("BCU-agent", "0.1"));
        if (!string.IsNullOrWhiteSpace(token))
            client.Credentials = new Credentials(token.Trim());
        return client;
    }

    public async Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(
        GitHubRepositoryMapping repository, CancellationToken cancellationToken = default)
    {
        try
        {
            var release = await _client.Repository.Release.GetLatest(repository.Owner, repository.Repository)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            return GitHubGatewayResult<GitHubLatestRelease>.Ok(MapRelease(release, repository));
        }
        catch (OperationCanceledException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.Cancelled);
        }
        catch (RateLimitExceededException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.RateLimited);
        }
        catch (SecondaryRateLimitExceededException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.RateLimited);
        }
        catch (NotFoundException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.NotFound);
        }
        catch (ForbiddenException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.Forbidden);
        }
        catch (AuthorizationException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.Forbidden);
        }
        catch (ApiException ex)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.ApiError, "GitHub API " + ex.StatusCode);
        }
        catch (HttpRequestException)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.Network);
        }
        catch (Exception)
        {
            return GitHubGatewayResult<GitHubLatestRelease>.Fail(GitHubGatewayFailure.Unknown);
        }
    }

    public async Task<GitHubGatewayResult<GitHubRepositorySearchPage>> SearchRepositoriesAsync(
        string query, int perPage, CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new SearchRepositoriesRequest(query) { PerPage = perPage };
            var page = await _client.Search.SearchRepo(request).WaitAsync(cancellationToken).ConfigureAwait(false);
            var items = page.Items
                .Where(r => !string.IsNullOrWhiteSpace(r.FullName) && r.Owner != null && !string.IsNullOrWhiteSpace(r.Owner.Login))
                .Select(r => new GitHubRepositorySearchItem(
                    r.Owner.Login,
                    r.Name,
                    r.FullName,
                    r.Description ?? string.Empty,
                    r.HtmlUrl ?? string.Empty,
                    r.StargazersCount,
                    r.Language,
                    r.UpdatedAt))
                .ToArray();
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Ok(
                new GitHubRepositorySearchPage(items, page.TotalCount, page.IncompleteResults));
        }
        catch (OperationCanceledException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.Cancelled);
        }
        catch (RateLimitExceededException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.RateLimited);
        }
        catch (SecondaryRateLimitExceededException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.RateLimited);
        }
        catch (NotFoundException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.NotFound);
        }
        catch (ForbiddenException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.Forbidden);
        }
        catch (AuthorizationException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.Forbidden);
        }
        catch (ApiException ex)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.ApiError, "GitHub API " + ex.StatusCode);
        }
        catch (HttpRequestException)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.Network);
        }
        catch (Exception)
        {
            return GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(GitHubGatewayFailure.Unknown);
        }
    }

    private static GitHubLatestRelease MapRelease(Release release, GitHubRepositoryMapping repository)
    {
        var assets = new List<GitHubGatewayAsset>();
        foreach (var asset in release.Assets ?? Array.Empty<ReleaseAsset>())
        {
            if (string.IsNullOrWhiteSpace(asset.Name) || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl))
                continue;
            if (!Uri.TryCreate(asset.BrowserDownloadUrl.Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || !IsGitHubAssetHost(uri.Host))
                continue;
            assets.Add(new GitHubGatewayAsset(asset.Name.Trim(), asset.Size, uri.AbsoluteUri, null));
        }
        return new GitHubLatestRelease(
            release.TagName,
            release.Name,
            SanitizeReleaseUrl(release.HtmlUrl, repository),
            release.PublishedAt,
            release.Draft,
            release.Prerelease,
            assets);
    }

    private static string? SanitizeReleaseUrl(string? raw, GitHubRepositoryMapping repository)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        var prefix = $"/{repository.Owner}/{repository.Repository}/releases/";
        return uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? uri.AbsoluteUri : null;
    }

    private static bool IsGitHubAssetHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
}

public enum GitHubGatewayFailure
{
    None,
    Cancelled,
    RateLimited,
    NotFound,
    Forbidden,
    Network,
    ApiError,
    Unknown
}

public sealed record GitHubGatewayResult<T>(bool Succeeded, T? Value, GitHubGatewayFailure Failure, string? Detail = null)
{
    public static GitHubGatewayResult<T> Ok(T value) => new(true, value, GitHubGatewayFailure.None);
    public static GitHubGatewayResult<T> Fail(GitHubGatewayFailure failure, string? detail = null) => new(false, default, failure, detail);
}

public sealed record GitHubGatewayAsset(string Name, long Size, string BrowserDownloadUrl, string? DigestSha256);
public sealed record GitHubLatestRelease(
    string? TagName,
    string? Name,
    string? HtmlUrl,
    DateTimeOffset? PublishedAt,
    bool Draft,
    bool Prerelease,
    IReadOnlyList<GitHubGatewayAsset> Assets);

public interface IGitHubLatestReleaseGateway
{
    Task<GitHubGatewayResult<GitHubLatestRelease>> GetLatestReleaseAsync(GitHubRepositoryMapping repository, CancellationToken cancellationToken = default);
}

public sealed record GitHubRepositorySearchItem(string Owner, string Name, string FullName, string Description, string HtmlUrl, int Stars, string? Language, DateTimeOffset UpdatedAt);
public sealed record GitHubRepositorySearchPage(IReadOnlyList<GitHubRepositorySearchItem> Items, int TotalCount, bool IncompleteResults);

public interface IGitHubRepositorySearchGateway
{
    Task<GitHubGatewayResult<GitHubRepositorySearchPage>> SearchRepositoriesAsync(string query, int perPage, CancellationToken cancellationToken = default);
}

public sealed record GitHubRepositorySearchResult(bool Succeeded, string Reason, IReadOnlyList<GitHubRepositorySearchItem> Items, int TotalCount, bool IncompleteResults = false);

/// <summary>Read-only GitHub repository search using Octokit.NET with a short in-memory cache.</summary>
public sealed class GitHubRepositorySearchService
{
    private readonly IGitHubRepositorySearchGateway _gateway;
    private readonly TimeSpan _timeout;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, (DateTimeOffset At, GitHubRepositorySearchResult Result)> _cache = new(StringComparer.Ordinal);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    public GitHubRepositorySearchService(IGitHubRepositorySearchGateway? gateway = null, TimeSpan? timeout = null)
    {
        _gateway = gateway ?? new OctokitGitHubGateway();
        _timeout = timeout ?? TimeSpan.FromSeconds(15);
    }

    public async Task<GitHubRepositorySearchResult> SearchAsync(string query, int maxResults = 10, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new GitHubRepositorySearchResult(false, "请输入要搜索的 GitHub 仓库关键词。", Array.Empty<GitHubRepositorySearchItem>(), 0);
        query = query.Trim();
        if (query.Length > 256 || query.Any(char.IsControl))
            return new GitHubRepositorySearchResult(false, "GitHub 搜索关键词无效（最长 256 个字符，不能包含控制字符）。", Array.Empty<GitHubRepositorySearchItem>(), 0);
        var perPage = Math.Clamp(maxResults, 1, 30);
        var key = perPage + ":" + query.ToLowerInvariant();
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheTtl)
                return cached.Result;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var result = await _gateway.SearchRepositoriesAsync(query, perPage, timeout.Token).ConfigureAwait(false);
        GitHubRepositorySearchResult mapped;
        if (result.Succeeded && result.Value != null)
            mapped = new GitHubRepositorySearchResult(true, "GitHub 仓库搜索完成（来自 Octokit.NET 官方 SDK）。", result.Value.Items, result.Value.TotalCount, result.Value.IncompleteResults);
        else
        {
            var reason = MapFailure(result.Failure, cancellationToken.IsCancellationRequested);
            mapped = new GitHubRepositorySearchResult(false, reason, Array.Empty<GitHubRepositorySearchItem>(), 0);
        }
        if (mapped.Succeeded)
        {
            lock (_cacheLock) _cache[key] = (DateTimeOffset.UtcNow, mapped);
        }
        return mapped;
    }

    internal static string MapFailure(GitHubGatewayFailure failure, bool externallyCancelled) => failure switch
    {
        GitHubGatewayFailure.Cancelled when externallyCancelled => "GitHub 查询已取消。",
        GitHubGatewayFailure.Cancelled => "GitHub 查询超时。",
        GitHubGatewayFailure.RateLimited => "GitHub API 已限流；公共搜索可稍后重试，或配置自己的 GitHub token 提高配额。",
        GitHubGatewayFailure.NotFound => "GitHub 仓库或发布不存在，或当前凭据无权访问。",
        GitHubGatewayFailure.Forbidden => "GitHub API 拒绝访问（403，可能是限流或权限不足）。",
        GitHubGatewayFailure.Network => "连接 GitHub 失败（网络/TLS 错误）。",
        GitHubGatewayFailure.ApiError => "GitHub API 返回错误：" + failure,
        _ => "GitHub 查询返回未知结果。"
    };
}
