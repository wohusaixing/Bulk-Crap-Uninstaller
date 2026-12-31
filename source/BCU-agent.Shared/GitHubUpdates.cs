/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Globalization;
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
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private static readonly Regex OwnerPattern = new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RepoPattern = new("^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private const string TagMismatchDetail = "TAG_MISMATCH";
    private readonly IGitHubLatestReleaseGateway _latestGateway;
    private readonly IGitHubExactReleaseGateway? _exactGateway;
    private readonly TimeSpan _timeout;

    /// <summary>
    /// Production constructor: all latest-release and exact-tag queries go through official
    /// Octokit.NET. There is no hand-written HTTP fallback.
    /// </summary>
    public GitHubUpdateService()
        : this(new OctokitGitHubGateway())
    {
    }

    /// <summary>
    /// Uses one injected typed gateway. If it also implements <see cref="IGitHubExactReleaseGateway"/>,
    /// exact-tag lookups use it; otherwise exact-tag lookups fail explicitly without any raw fallback.
    /// </summary>
    public GitHubUpdateService(IGitHubLatestReleaseGateway gateway, TimeSpan? timeout = null)
    {
        _latestGateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _exactGateway = gateway as IGitHubExactReleaseGateway;
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>Uses separate injected latest-release and exact-tag typed gateways.</summary>
    public GitHubUpdateService(IGitHubLatestReleaseGateway latestGateway, IGitHubExactReleaseGateway exactGateway, TimeSpan? timeout = null)
    {
        _latestGateway = latestGateway ?? throw new ArgumentNullException(nameof(latestGateway));
        _exactGateway = exactGateway ?? throw new ArgumentNullException(nameof(exactGateway));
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

        return await CheckWithGatewayAsync(repository, installedRaw, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GitHubUpdateResult> CheckWithGatewayAsync(
        GitHubRepositoryMapping repository, string installedRaw, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            var response = await _latestGateway.GetLatestReleaseAsync(repository, timeout.Token).ConfigureAwait(false);
            if (!response.Succeeded || response.Value == null)
            {
                return Unknown(repository, installedRaw, MapLatestFailure(response, cancellationToken.IsCancellationRequested));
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
                ReleaseUrl = GitHubReleaseEvidencePolicy.SanitizeReleaseUrl(release.HtmlUrl, repository),
                PublishedAtUtc = release.PublishedAt,
                IsDraft = false,
                IsPrerelease = false,
                Assets = MapAssets(release.Assets)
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
    /// Fetches one exact release tag through the injected typed gateway (production: official
    /// Octokit.NET). Still read-only and never downloads an asset. Draft/prerelease markers are
    /// returned rather than silently accepted. Octokit 14 does not expose GitHub's publisher digest
    /// property, so mapped assets have DigestSha256 = null; the host retains its existing warning
    /// and relies on host-computed SHA256, declared asset size and mandatory valid Authenticode.
    /// </summary>
    public async Task<GitHubReleaseDetailsResult> GetReleaseByTagAsync(GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken = default)
    {
        if (repository == null)
            return ReleaseFailed(null, null, "A GitHub repository mapping is required.");
        if (string.IsNullOrWhiteSpace(tag))
            return ReleaseFailed(repository, null, "A release tag is required.");
        tag = tag.Trim();
        if (_exactGateway == null)
            return ReleaseFailed(repository, tag, "Exact GitHub release lookup is unavailable: the configured gateway does not implement exact-tag queries.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            var response = await _exactGateway.GetReleaseByTagAsync(repository, tag, timeout.Token).ConfigureAwait(false);
            if (!response.Succeeded || response.Value == null)
                return ReleaseFailed(repository, tag, MapExactFailure(response, cancellationToken.IsCancellationRequested));
            var release = response.Value;
            var actualTag = release.TagName?.Trim();
            if (!string.Equals(actualTag, tag, StringComparison.Ordinal))
                return ReleaseFailed(repository, tag, "GitHub returned a different release tag than requested.");
            return new GitHubReleaseDetailsResult
            {
                Succeeded = true,
                Reason = release.Draft
                    ? "Release is marked draft."
                    : release.Prerelease
                        ? "Release is marked prerelease."
                        : "Exact release metadata retrieved through Octokit.NET (Octokit 14 does not expose publisher digest).",
                Repository = repository,
                Tag = actualTag,
                ReleaseName = release.Name,
                ReleaseUrl = GitHubReleaseEvidencePolicy.SanitizeReleaseUrl(release.HtmlUrl, repository),
                PublishedAtUtc = release.PublishedAt,
                IsDraft = release.Draft,
                IsPrerelease = release.Prerelease,
                Assets = MapAssets(release.Assets)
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
        catch (Exception)
        {
            return ReleaseFailed(repository, tag, "The GitHub release lookup returned an unknown result.");
        }
    }

    private static List<GitHubReleaseAsset> MapAssets(IReadOnlyList<GitHubGatewayAsset>? assets)
    {
        var mapped = new List<GitHubReleaseAsset>();
        if (assets == null)
            return mapped;
        foreach (var asset in assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Name)) continue;
            // Recheck the evidence rule even when the gateway is injected: only HTTPS GitHub asset
            // hosts are presented. DigestSha256 is null for the production Octokit gateway.
            if (!GitHubReleaseEvidencePolicy.TryNormalizeAssetDownloadUrl(asset.BrowserDownloadUrl, out var normalizedUrl))
                continue;
            mapped.Add(new GitHubReleaseAsset(asset.Name.Trim(), asset.Size, normalizedUrl, asset.DigestSha256));
        }
        return mapped;
    }

    private static string MapLatestFailure(GitHubGatewayResult<GitHubLatestRelease> response, bool externallyCancelled)
    {
        if (response.Failure == GitHubGatewayFailure.Cancelled)
            return externallyCancelled ? "The GitHub update check was cancelled." : "The GitHub update check timed out.";
        return response.Failure switch
        {
            GitHubGatewayFailure.RateLimited or GitHubGatewayFailure.Forbidden => "GitHub API returned 403 (rate limit or access forbidden).",
            GitHubGatewayFailure.NotFound => "GitHub API returned 404 (repository or release not found).",
            GitHubGatewayFailure.Network => "GitHub API request failed (HttpRequestException).",
            GitHubGatewayFailure.ApiError => ApiFailureReason(response.Detail, "redirects are not followed for this check."),
            _ => "The GitHub update check returned an unknown result."
        };
    }

    private static string MapExactFailure(GitHubGatewayResult<GitHubLatestRelease> response, bool externallyCancelled)
    {
        if (response.Failure == GitHubGatewayFailure.ApiError && string.Equals(response.Detail, TagMismatchDetail, StringComparison.Ordinal))
            return "GitHub returned a different release tag than requested.";
        if (response.Failure == GitHubGatewayFailure.Cancelled)
            return externallyCancelled ? "The GitHub release lookup was cancelled." : "The GitHub release lookup timed out.";
        return response.Failure switch
        {
            GitHubGatewayFailure.RateLimited or GitHubGatewayFailure.Forbidden => "GitHub API returned 403 (rate limit or access forbidden).",
            GitHubGatewayFailure.NotFound => "GitHub API returned 404 (release tag not found).",
            GitHubGatewayFailure.Network => "GitHub API request failed (HttpRequestException).",
            GitHubGatewayFailure.ApiError => ApiFailureReason(response.Detail, "redirects are not followed."),
            _ => "The GitHub release lookup returned an unknown result."
        };
    }

    private static string ApiFailureReason(string? detail, string redirectNote)
    {
        const string prefix = "GitHub API ";
        if (!string.IsNullOrWhiteSpace(detail) && detail.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(detail[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var statusCode)
            && statusCode is >= 100 and <= 599)
        {
            return $"GitHub API returned HTTP {statusCode}; {redirectNote}";
        }
        return "GitHub API request failed (" + (string.IsNullOrWhiteSpace(detail) ? "ApiException" : detail) + ").";
    }

    private static GitHubUpdateResult Unknown(GitHubRepositoryMapping? repository, string? installedRaw, string reason) =>
        new() { Status = GitHubUpdateStatus.Unknown, Reason = reason, Repository = repository, InstalledVersion = installedRaw };

    private static GitHubReleaseDetailsResult ReleaseFailed(GitHubRepositoryMapping? repository, string? tag, string reason) =>
        new() { Succeeded = false, Reason = reason, Repository = repository, Tag = tag };

    /// <summary>
    /// Pure format validator for a "sha256:" prefixed 64-hex digest, retained for compatibility and
    /// tests. Production Octokit 14 release metadata does not expose this field, so it is not used
    /// to fabricate a publisher digest.
    /// </summary>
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
}
