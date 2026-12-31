/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BCU_agent;

public enum GitHubUpdateStatus
{
    UpToDate,
    UpdateAvailable,
    Unknown
}

public sealed record GitHubRepositoryMapping(string Owner, string Repository)
{
    public string CanonicalUrl => $"https://github.com/{Owner}/{Repository}";
    public override string ToString() => Owner + "/" + Repository;
}

public sealed record GitHubReleaseAsset(string Name, long Size, string DownloadUrl, string? DigestSha256 = null);

public sealed record GitHubReleaseDetailsResult
{
    public bool Succeeded { get; init; }
    public string? Reason { get; init; }
    public GitHubRepositoryMapping? Repository { get; init; }
    public string? Tag { get; init; }
    public string? ReleaseName { get; init; }
    public string? ReleaseUrl { get; init; }
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public bool IsDraft { get; init; }
    public bool IsPrerelease { get; init; }
    public IReadOnlyList<GitHubReleaseAsset> Assets { get; init; } = Array.Empty<GitHubReleaseAsset>();
}

public sealed record GitHubUpdateResult
{
    public GitHubUpdateStatus Status { get; init; }
    public string? Reason { get; init; }
    public GitHubRepositoryMapping? Repository { get; init; }
    public string? InstalledVersion { get; init; }
    public string? LatestVersion { get; init; }
    public string? ReleaseName { get; init; }
    public string? ReleaseUrl { get; init; }
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public bool? IsPrerelease { get; init; }
    public bool? IsDraft { get; init; }
    public IReadOnlyList<GitHubReleaseAsset> Assets { get; init; } = Array.Empty<GitHubReleaseAsset>();
}

/// <summary>
/// Compares conservative numeric dotted release versions with optional leading v, prerelease
/// suffix and ignored build metadata. Non-numeric vendor versions are not guessed.
/// </summary>
public static class GitHubReleaseVersion
{
    public static bool TryCompare(string? left, string? right, out int comparison)
    {
        comparison = 0;
        if (!TryParse(left, out var a) || !TryParse(right, out var b))
            return false;
        var length = Math.Max(a.Core.Length, b.Core.Length);
        for (var i = 0; i < length; i++)
        {
            var av = i < a.Core.Length ? a.Core[i] : 0;
            var bv = i < b.Core.Length ? b.Core[i] : 0;
            if (av != bv)
            {
                comparison = av.CompareTo(bv);
                return true;
            }
        }
        if (a.Prerelease.Length == 0 && b.Prerelease.Length == 0)
            return true;
        if (a.Prerelease.Length == 0) { comparison = 1; return true; }
        if (b.Prerelease.Length == 0) { comparison = -1; return true; }
        var max = Math.Max(a.Prerelease.Length, b.Prerelease.Length);
        for (var i = 0; i < max; i++)
        {
            if (i >= a.Prerelease.Length) { comparison = -1; return true; }
            if (i >= b.Prerelease.Length) { comparison = 1; return true; }
            var ap = a.Prerelease[i];
            var bp = b.Prerelease[i];
            var an = int.TryParse(ap, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ai);
            var bn = int.TryParse(bp, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bi);
            if (an && bn)
            {
                if (ai != bi) { comparison = ai.CompareTo(bi); return true; }
            }
            else if (an != bn)
            {
                comparison = an ? -1 : 1;
                return true;
            }
            else
            {
                var c = string.CompareOrdinal(ap, bp);
                if (c != 0) { comparison = c < 0 ? -1 : 1; return true; }
            }
        }
        return true;
    }

    private static bool TryParse(string? raw, out Parsed parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var value = raw.Trim();
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        var plus = value.IndexOf('+');
        if (plus >= 0)
        {
            if (plus == value.Length - 1) return false;
            value = value[..plus];
        }
        var prerelease = Array.Empty<string>();
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            if (dash == 0 || dash == value.Length - 1) return false;
            prerelease = value[(dash + 1)..].Split('.');
            if (prerelease.Any(string.IsNullOrEmpty)) return false;
            value = value[..dash];
        }
        if (value.Length == 0) return false;
        var coreParts = value.Split('.');
        if (coreParts.Length == 0 || coreParts.Length > 4) return false;
        var core = new int[coreParts.Length];
        for (var i = 0; i < coreParts.Length; i++)
        {
            var part = coreParts[i];
            if (part.Length == 0 || !part.All(char.IsAsciiDigit)) return false;
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out core[i]))
                return false;
        }
        parsed = new Parsed(core, prerelease);
        return true;
    }

    private readonly record struct Parsed(int[] Core, string[] Prerelease);
}

/// <summary>
/// Read-only GitHub Release check. It never downloads an asset, runs an installer or creates an
/// upgrade plan. A repository mapping must be explicitly present in app metadata; names are never
/// used to guess a repository.
/// </summary>
public sealed class GitHubUpdateService
{
    public const int MaximumResponseCharacters = 2_000_000;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private static readonly Regex OwnerPattern = new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RepoPattern = new("^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly Func<HttpClient> _clientFactory;
    private readonly IGitHubLatestReleaseGateway? _octokitGateway;
    private readonly TimeSpan _timeout;

    /// <summary>
    /// Without a custom HttpClient factory, read-only latest-release checks use the official
    /// Octokit.NET gateway. Legacy injected fake HTTP handlers remain supported for existing tests.
    /// </summary>
    public GitHubUpdateService(Func<HttpClient>? httpClientFactory = null, TimeSpan? timeout = null)
    {
        _clientFactory = httpClientFactory ?? CreateClient;
        _octokitGateway = httpClientFactory == null ? new OctokitGitHubGateway() : null;
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>Uses an injected typed GitHub gateway (production Octokit or a test fake).</summary>
    public GitHubUpdateService(IGitHubLatestReleaseGateway gateway, TimeSpan? timeout = null)
    {
        _octokitGateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _clientFactory = CreateClient;
        _timeout = timeout ?? DefaultTimeout;
    }

    public static bool TryMapRepository(AppRecord app, out GitHubRepositoryMapping repository)
    {
        repository = null!;
        ArgumentNullException.ThrowIfNull(app);
        foreach (var candidate in new[] { app.AboutUrl, app.InstallSource })
        {
            if (TryParseRepositoryUrl(candidate, out var mapping))
            {
                repository = mapping;
                return true;
            }
        }
        return false;
    }

    public static bool TryParseRepositoryUrl(string? text, out GitHubRepositoryMapping repository)
    {
        repository = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var raw = text.Trim();
        if (raw.Contains('\\') || raw.Contains('%'))
            return false;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme is not ("https" or "http"))
            return false;
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            // accepted canonical host
        }
        else if (uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            // accepted alternate host explicitly allowed by the product contract
        }
        else
            return false;
        if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        var path = uri.AbsolutePath;
        if (!path.StartsWith('/')) return false;
        var trimmed = path.Trim('/');
        var parts = trimmed.Split('/');
        if (parts.Length != 2 || parts.Any(string.IsNullOrEmpty)) return false;
        var owner = parts[0];
        var repo = parts[1];
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repo = repo[..^4];
        if (!OwnerPattern.IsMatch(owner) || !RepoPattern.IsMatch(repo) || repo is "." or "..")
            return false;
        repository = new GitHubRepositoryMapping(owner, repo);
        return true;
    }

    public async Task<GitHubUpdateResult> CheckAsync(AppRecord app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var repoFound = TryMapRepository(app, out var repository);
        var installedRaw = app.DisplayVersion?.Trim();
        if (!repoFound)
            return Unknown(null, installedRaw, "No explicit GitHub repository-root mapping in app metadata (name guessing is not allowed).");
        if (string.IsNullOrWhiteSpace(installedRaw))
            return Unknown(repository, null, "Installed version is missing.");
        if (!GitHubReleaseVersion.TryCompare(installedRaw, installedRaw, out _))
            return Unknown(repository, installedRaw, "Installed version is not a reliably comparable numeric release version.");

        if (_octokitGateway != null)
            return await CheckWithOctokitAsync(repository, installedRaw, cancellationToken).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var token = timeout.Token;
        try
        {
            using var client = _clientFactory();
            var api = new Uri($"https://api.github.com/repos/{repository.Owner}/{repository.Repository}/releases/latest");
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.UserAgent.ParseAdd("BCU-agent/0.1");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                return Unknown(repository, installedRaw, "GitHub API returned 403 (rate limit or access forbidden).");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return Unknown(repository, installedRaw, "GitHub API returned 404 (repository or release not found).");
            if (!response.IsSuccessStatusCode)
                return Unknown(repository, installedRaw, $"GitHub API returned HTTP {(int)response.StatusCode}; redirects are not followed for this check.");
            if (response.Content.Headers.ContentLength is > MaximumResponseCharacters)
                return Unknown(repository, installedRaw, "GitHub API response exceeded the read-only size limit.");
            string body;
            await using (var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var buffer = new char[8192];
                var sb = new StringBuilder();
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                {
                    if (sb.Length + read > MaximumResponseCharacters)
                        return Unknown(repository, installedRaw, "GitHub API response exceeded the read-only size limit.");
                    sb.Append(buffer, 0, read);
                }
                body = sb.ToString();
            }
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Unknown(repository, installedRaw, "GitHub API returned a non-object JSON response.");
            var tag = OptionalString(root, "tag_name");
            var name = OptionalString(root, "name");
            var htmlUrl = OptionalString(root, "html_url");
            var publishedRaw = OptionalString(root, "published_at");
            var isDraft = OptionalBool(root, "draft");
            var isPrerelease = OptionalBool(root, "prerelease");
            if (isDraft == true)
                return new GitHubUpdateResult { Status = GitHubUpdateStatus.Unknown, Reason = "Latest release is marked draft; no update conclusion.", Repository = repository, InstalledVersion = installedRaw, LatestVersion = tag, ReleaseName = name, IsDraft = true, IsPrerelease = isPrerelease };
            if (isPrerelease == true)
                return new GitHubUpdateResult { Status = GitHubUpdateStatus.Unknown, Reason = "Latest release is marked prerelease; no stable update conclusion.", Repository = repository, InstalledVersion = installedRaw, LatestVersion = tag, ReleaseName = name, IsDraft = false, IsPrerelease = true };
            if (string.IsNullOrWhiteSpace(tag))
                return Unknown(repository, installedRaw, "GitHub release JSON has no tag_name.");
            if (!GitHubReleaseVersion.TryCompare(tag, installedRaw, out var comparison))
                return new GitHubUpdateResult { Status = GitHubUpdateStatus.Unknown, Reason = "Latest release tag or installed version is not reliably comparable.", Repository = repository, InstalledVersion = installedRaw, LatestVersion = tag.Trim(), ReleaseName = name, IsDraft = isDraft, IsPrerelease = isPrerelease };
            var assets = ParseAssets(root, repository);
            var releaseUrl = SanitizeReleaseUrl(htmlUrl, repository);
            DateTimeOffset? publishedAt = DateTimeOffset.TryParse(publishedRaw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var dt) ? dt : null;
            var status = comparison > 0 ? GitHubUpdateStatus.UpdateAvailable : GitHubUpdateStatus.UpToDate;
            return new GitHubUpdateResult
            {
                Status = status,
                Reason = comparison > 0
                    ? "GitHub's latest stable release tag is newer than the installed version."
                    : "Installed version is equal to or newer than GitHub's latest stable release tag.",
                Repository = repository,
                InstalledVersion = installedRaw,
                LatestVersion = tag.Trim(),
                ReleaseName = name,
                ReleaseUrl = releaseUrl,
                PublishedAtUtc = publishedAt,
                IsPrerelease = isPrerelease,
                IsDraft = isDraft,
                Assets = assets
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Unknown(repository, installedRaw, "The GitHub update check was cancelled.");
        }
        catch (OperationCanceledException)
        {
            return Unknown(repository, installedRaw, "The GitHub update check timed out.");
        }
        catch (HttpRequestException ex)
        {
            return Unknown(repository, installedRaw, "GitHub API request failed (" + ex.GetType().Name + ").");
        }
        catch (JsonException)
        {
            return Unknown(repository, installedRaw, "GitHub API returned malformed or unexpected JSON.");
        }
        catch (IOException)
        {
            return Unknown(repository, installedRaw, "The GitHub API response could not be read.");
        }
        catch (Exception)
        {
            return Unknown(repository, installedRaw, "The GitHub update check returned an unknown result.");
        }
    }

    private async Task<GitHubUpdateResult> CheckWithOctokitAsync(
        GitHubRepositoryMapping repository, string installedRaw, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            var response = await _octokitGateway!.GetLatestReleaseAsync(repository, timeout.Token).ConfigureAwait(false);
            if (!response.Succeeded || response.Value == null)
            {
                var reason = GitHubRepositorySearchService.MapFailure(response.Failure, cancellationToken.IsCancellationRequested);
                return Unknown(repository, installedRaw, reason);
            }
            var release = response.Value;
            var tag = release.TagName?.Trim();
            var name = release.Name;
            if (release.Draft)
            {
                return new GitHubUpdateResult
                {
                    Status = GitHubUpdateStatus.Unknown,
                    Reason = "Latest release is marked draft; no update conclusion.",
                    Repository = repository,
                    InstalledVersion = installedRaw,
                    LatestVersion = tag,
                    ReleaseName = name,
                    IsDraft = true,
                    IsPrerelease = release.Prerelease
                };
            }
            if (release.Prerelease)
            {
                return new GitHubUpdateResult
                {
                    Status = GitHubUpdateStatus.Unknown,
                    Reason = "Latest release is marked prerelease; no stable update conclusion.",
                    Repository = repository,
                    InstalledVersion = installedRaw,
                    LatestVersion = tag,
                    ReleaseName = name,
                    IsDraft = false,
                    IsPrerelease = true
                };
            }
            if (string.IsNullOrWhiteSpace(tag))
                return Unknown(repository, installedRaw, "GitHub release metadata has no tag_name.");
            if (!GitHubReleaseVersion.TryCompare(tag, installedRaw, out var comparison))
            {
                return new GitHubUpdateResult
                {
                    Status = GitHubUpdateStatus.Unknown,
                    Reason = "Latest release tag or installed version is not reliably comparable.",
                    Repository = repository,
                    InstalledVersion = installedRaw,
                    LatestVersion = tag,
                    ReleaseName = name
                };
            }
            var assets = release.Assets
                .Select(a => new GitHubReleaseAsset(a.Name, a.Size, a.BrowserDownloadUrl, a.DigestSha256))
                .ToList();
            return new GitHubUpdateResult
            {
                Status = comparison > 0 ? GitHubUpdateStatus.UpdateAvailable : GitHubUpdateStatus.UpToDate,
                Reason = comparison > 0
                    ? "GitHub's latest stable release tag is newer than the installed version."
                    : "Installed version is equal to or newer than GitHub's latest stable release tag.",
                Repository = repository,
                InstalledVersion = installedRaw,
                LatestVersion = tag,
                ReleaseName = name,
                ReleaseUrl = release.HtmlUrl,
                PublishedAtUtc = release.PublishedAt,
                IsDraft = false,
                IsPrerelease = false,
                Assets = assets
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Unknown(repository, installedRaw, "The GitHub update check was cancelled.");
        }
        catch (OperationCanceledException)
        {
            return Unknown(repository, installedRaw, "The GitHub update check timed out.");
        }
        catch (Exception)
        {
            return Unknown(repository, installedRaw, "The GitHub update check returned an unknown result.");
        }
    }

    /// <summary>
    /// Fetches one exact release tag from the public GitHub API. This is still read-only and never
    /// downloads an asset. Draft/prerelease markers are returned rather than silently accepted.
    /// </summary>
    public async Task<GitHubReleaseDetailsResult> GetReleaseByTagAsync(GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken = default)
    {
        if (repository == null)
            return ReleaseFailed(null, null, "A GitHub repository mapping is required.");
        if (string.IsNullOrWhiteSpace(tag))
            return ReleaseFailed(repository, null, "A release tag is required.");
        tag = tag.Trim();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var token = timeout.Token;
        try
        {
            using var client = _clientFactory();
            var api = new Uri($"https://api.github.com/repos/{Uri.EscapeDataString(repository.Owner)}/{Uri.EscapeDataString(repository.Repository)}/releases/tags/{Uri.EscapeDataString(tag)}");
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.UserAgent.ParseAdd("BCU-agent/0.1");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                return ReleaseFailed(repository, tag, "GitHub API returned 403 (rate limit or access forbidden).");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return ReleaseFailed(repository, tag, "GitHub API returned 404 (release tag not found).");
            if (!response.IsSuccessStatusCode)
                return ReleaseFailed(repository, tag, $"GitHub API returned HTTP {(int)response.StatusCode}; redirects are not followed.");
            if (response.Content.Headers.ContentLength is > MaximumResponseCharacters)
                return ReleaseFailed(repository, tag, "GitHub API response exceeded the release metadata size limit.");
            string body;
            await using (var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var buffer = new char[8192];
                var sb = new StringBuilder();
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                {
                    if (sb.Length + read > MaximumResponseCharacters)
                        return ReleaseFailed(repository, tag, "GitHub API response exceeded the release metadata size limit.");
                    sb.Append(buffer, 0, read);
                }
                body = sb.ToString();
            }
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ReleaseFailed(repository, tag, "GitHub API returned a non-object JSON response.");
            var actualTag = OptionalString(root, "tag_name")?.Trim();
            var name = OptionalString(root, "name");
            var htmlUrl = SanitizeReleaseUrl(OptionalString(root, "html_url"), repository);
            var publishedRaw = OptionalString(root, "published_at");
            var isDraft = OptionalBool(root, "draft") == true;
            var isPrerelease = OptionalBool(root, "prerelease") == true;
            if (!string.Equals(actualTag, tag, StringComparison.Ordinal))
                return ReleaseFailed(repository, tag, "GitHub returned a different release tag than requested.");
            var assets = ParseAssets(root, repository);
            DateTimeOffset? publishedAt = DateTimeOffset.TryParse(publishedRaw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var dt) ? dt : null;
            return new GitHubReleaseDetailsResult
            {
                Succeeded = true,
                Reason = isDraft ? "Release is marked draft." : isPrerelease ? "Release is marked prerelease." : "Exact release metadata retrieved.",
                Repository = repository,
                Tag = actualTag,
                ReleaseName = name,
                ReleaseUrl = htmlUrl,
                PublishedAtUtc = publishedAt,
                IsDraft = isDraft,
                IsPrerelease = isPrerelease,
                Assets = assets
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ReleaseFailed(repository, tag, "The GitHub release lookup was cancelled.");
        }
        catch (OperationCanceledException)
        {
            return ReleaseFailed(repository, tag, "The GitHub release lookup timed out.");
        }
        catch (HttpRequestException ex)
        {
            return ReleaseFailed(repository, tag, "GitHub API request failed (" + ex.GetType().Name + ").");
        }
        catch (JsonException)
        {
            return ReleaseFailed(repository, tag, "GitHub API returned malformed or unexpected JSON.");
        }
        catch (IOException)
        {
            return ReleaseFailed(repository, tag, "The GitHub API response could not be read.");
        }
        catch (Exception)
        {
            return ReleaseFailed(repository, tag, "The GitHub release lookup returned an unknown result.");
        }
    }

    private static List<GitHubReleaseAsset> ParseAssets(JsonElement root, GitHubRepositoryMapping repository)
    {
        var assets = new List<GitHubReleaseAsset>();
        if (!root.TryGetProperty("assets", out var array) || array.ValueKind != JsonValueKind.Array)
            return assets;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = OptionalString(item, "name");
            var url = OptionalString(item, "browser_download_url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !IsGitHubAssetHost(uri.Host))
                continue;
            var size = item.TryGetProperty("size", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Number && sizeEl.TryGetInt64(out var n) && n >= 0 ? n : 0L;
            string? digest = null;
            if (item.TryGetProperty("digest", out var digestEl) && digestEl.ValueKind == JsonValueKind.String)
            {
                var rawDigest = digestEl.GetString();
                if (!string.IsNullOrWhiteSpace(rawDigest))
                {
                    if (!TryNormalizeSha256Digest(rawDigest, out digest))
                        continue; // malformed publisher digest: do not present this asset as verified evidence
                }
            }
            assets.Add(new GitHubReleaseAsset(name.Trim(), size, uri.AbsoluteUri, digest));
        }
        return assets;
    }

    private static string? SanitizeReleaseUrl(string? raw, GitHubRepositoryMapping repository)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        var prefix = $"/{repository.Owner}/{repository.Repository}/releases/";
        return uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? uri.AbsoluteUri : null;
    }

    private static bool IsGitHubAssetHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private static string? OptionalString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? OptionalBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static GitHubUpdateResult Unknown(GitHubRepositoryMapping? repository, string? installedRaw, string reason) =>
        new() { Status = GitHubUpdateStatus.Unknown, Reason = reason, Repository = repository, InstalledVersion = installedRaw };

    private static GitHubReleaseDetailsResult ReleaseFailed(GitHubRepositoryMapping? repository, string? tag, string reason) =>
        new() { Succeeded = false, Reason = reason, Repository = repository, Tag = tag };

    /// <summary>Accepts only a "sha256:" prefixed 64-hex GitHub asset digest; returns lowercase hex.</summary>
    public static bool TryNormalizeSha256Digest(string? raw, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var value = raw.Trim();
        if (!value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return false;
        var hex = value["sha256:".Length..].Trim();
        if (hex.Length != 64 || hex.Any(c => !Uri.IsHexDigit(c))) return false;
        normalized = hex.ToLowerInvariant();
        return true;
    }

    private static HttpClient CreateClient()
    {
        var proxy = SystemProxyResolver.GetCurrentProxy();
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = proxy != null, Proxy = proxy };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
