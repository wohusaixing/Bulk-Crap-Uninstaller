/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BCU_agent;
using UninstallTools;

namespace BCU_agent.Host;

public interface IGitHubReleaseGateway
{
    Task<GitHubReleaseDetailsResult> GetByTagAsync(GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken);
}

public sealed class GitHubReleaseGateway : IGitHubReleaseGateway
{
    private readonly GitHubUpdateService _service;
    public GitHubReleaseGateway(GitHubUpdateService? service = null) => _service = service ?? new GitHubUpdateService();
    public Task<GitHubReleaseDetailsResult> GetByTagAsync(GitHubRepositoryMapping repository, string tag, CancellationToken cancellationToken) =>
        _service.GetReleaseByTagAsync(repository, tag, cancellationToken);
}

/// <summary>
/// Explicit GitHub Release upgrade. It never accepts a caller-supplied URL or path. Repository
/// identity must already be present in the freshly discovered app's metadata, the exact tag and
/// exact asset are pinned, download happens in protected staging, and post-upgrade attribution is
/// verified by fresh discovery. It never downgrades, auto-restarts or cleans leftovers.
/// </summary>
public sealed class GitHubUpgradeHost
{
    private static readonly Regex AppIdPattern = new("^app-[0-9a-f]{16}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TagPattern = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly IHostScanner _scanner;
    private readonly IGitHubReleaseGateway _releases;
    private readonly IHostInstallerAcquirer _acquirer;
    private readonly IInstallLauncher _installer;
    private readonly IInstallerRevalidator _revalidator;
    private readonly IHostApprovalUi _approval;
    private readonly IHostAudit _audit;
    private int _used;

    public GitHubUpgradeHost(IHostScanner scanner, IGitHubReleaseGateway releases, IHostInstallerAcquirer acquirer, IInstallLauncher installer,
        IInstallerRevalidator revalidator, IHostApprovalUi approval, IHostAudit audit)
    {
        _scanner = scanner;
        _releases = releases;
        _acquirer = acquirer;
        _installer = installer;
        _revalidator = revalidator;
        _approval = approval;
        _audit = audit;
    }

    public async Task<HostReport> UpgradeAsync(string appId, string repoArgument, string tag, string assetName, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _used, 1) != 0)
            throw new InvalidOperationException("A host process may propose only one action.");
        if (string.IsNullOrEmpty(appId) || !AppIdPattern.IsMatch(appId))
            return Fail(HostFinalStatus.Rejected, "The application id is not a valid local inventory id.", "INVALID_APP_ID");
        if (string.IsNullOrWhiteSpace(tag) || !TagPattern.IsMatch(tag))
            return Fail(HostFinalStatus.Rejected, "The release tag is not a strict explicit tag.", "INVALID_TAG");
        if (!TryNormalizeRepositoryArgument(repoArgument, out var repository))
            return Fail(HostFinalStatus.Rejected, "The repository must be an explicit owner/repository root.", "INVALID_REPOSITORY");
        if (!IsAllowedAssetName(assetName))
            return Fail(HostFinalStatus.Rejected, "The exact release asset must be a plain .msi or .exe filename.", "INVALID_ASSET");

        FreshScanResult baseline;
        try { baseline = ScanRequired(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail(HostFinalStatus.Unverified, "Fresh discovery failed; nothing was downloaded or executed.", "SCAN_FAILED");
        }
        var targetMatches = baseline.Entries.Where(x => string.Equals(AppIdentity.Create(x), appId, StringComparison.Ordinal)).ToList();
        if (targetMatches.Count != 1)
            return Fail(HostFinalStatus.Rejected, targetMatches.Count == 0 ? "The target application is not in fresh discovery." : "The target application identity is ambiguous.", "TARGET_AMBIGUOUS");
        var target = targetMatches[0];
        if (target.IsProtected || target.SystemComponent || target.IsUpdate)
            return Fail(HostFinalStatus.Unsupported, "Protected, system-component and update entries are not eligible.", "UNSUPPORTED_TARGET");
        var installedVersion = target.DisplayVersion?.Trim();
        if (string.IsNullOrWhiteSpace(installedVersion))
            return Fail(HostFinalStatus.Rejected, "The installed version is missing, so an explicit newer release cannot be established.", "VERSION_UNKNOWN");
        var targetRecord = AppRecord.FromEntry(target);
        if (!GitHubUpdateService.TryMapRepository(targetRecord, out var mappedRepo) || !SameRepository(mappedRepo, repository))
            return Fail(HostFinalStatus.Rejected, "Fresh app metadata does not explicitly map to the requested GitHub repository root.", "REPOSITORY_NOT_MAPPED");
        if (!GitHubReleaseVersion.TryCompare(tag, installedVersion, out var versionComparison))
            return Fail(HostFinalStatus.Rejected, "Installed version or release tag is not a reliably comparable numeric release version.", "VERSION_NOT_COMPARABLE");
        if (versionComparison <= 0)
            return Fail(HostFinalStatus.Rejected, "The requested release is not newer than the installed version. Downgrades and reinstalls are rejected.", "NOT_AN_UPGRADE");

        GitHubReleaseDetailsResult release;
        try { release = await _releases.GetByTagAsync(repository, tag, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            return Fail(HostFinalStatus.Cancelled, "Cancelled while querying release metadata; nothing was downloaded or executed.", "RELEASE_LOOKUP_CANCELLED");
        }
        catch (Exception ex)
        {
            return Fail(HostFinalStatus.Unverified, "Release lookup failed (" + ex.GetType().Name + "); nothing was downloaded or executed.", "RELEASE_LOOKUP_FAILED");
        }
        if (release == null || !release.Succeeded || release.Repository == null || !SameRepository(release.Repository, repository))
            return Fail(HostFinalStatus.Rejected, release?.Reason ?? "GitHub release metadata was unavailable.", "RELEASE_UNAVAILABLE");
        if (!string.Equals(release.Tag, tag, StringComparison.Ordinal))
            return Fail(HostFinalStatus.Rejected, "GitHub returned a different tag than the explicit request.", "TAG_MISMATCH");
        if (release.IsDraft || release.IsPrerelease)
            return Fail(HostFinalStatus.Rejected, "Draft and prerelease GitHub releases are not enabled for this explicit upgrade flow.", release.IsDraft ? "DRAFT_RELEASE" : "PRERELEASE_NOT_ENABLED");
        var matchingAssets = release.Assets.Where(x => string.Equals(x.Name, assetName, StringComparison.Ordinal)).ToList();
        if (matchingAssets.Count != 1)
            return Fail(HostFinalStatus.Rejected, matchingAssets.Count == 0 ? "The exact asset is not present in this release." : "The asset name is ambiguous in this release.", "ASSET_NOT_FOUND");
        var asset = matchingAssets[0];
        if (!IsAllowedAssetName(asset.Name) || !Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var assetUri)
            || assetUri.Scheme != Uri.UriSchemeHttps || !IsGitHubDownloadHost(assetUri.Host) || !string.IsNullOrEmpty(assetUri.UserInfo) || !assetUri.IsDefaultPort)
            return Fail(HostFinalStatus.Rejected, "The release asset is not a permitted HTTPS GitHub .msi/.exe download.", "UNTRUSTED_ASSET_URL");
        if (asset.Size < 0)
            return Fail(HostFinalStatus.Rejected, "The release asset has an invalid declared size.", "INVALID_ASSET_SIZE");

        AcquiredInstaller acquired;
        try
        {
            acquired = await _acquirer.AcquireAsync(asset.DownloadUrl, "github", asset.DigestSha256, cancellationToken).ConfigureAwait(false);
        }
        catch (HostSecurityException ex)
        {
            return Fail(HostFinalStatus.Rejected, ex.Message, ex.Code);
        }
        catch (OperationCanceledException)
        {
            return Fail(HostFinalStatus.Cancelled, "Cancelled during GitHub asset acquisition; nothing was executed.", "DOWNLOAD_CANCELLED");
        }
        catch (Exception ex)
        {
            return Fail(HostFinalStatus.Unverified, "GitHub asset acquisition failed unexpectedly (" + ex.GetType().Name + "); nothing was executed.", "DOWNLOAD_FAILED");
        }
        if (asset.DigestSha256 != null && !string.Equals(acquired.Sha256, asset.DigestSha256, StringComparison.OrdinalIgnoreCase))
            return Fail(HostFinalStatus.Rejected, "Downloaded asset SHA256 does not match the GitHub release digest. The installer was not executed.", "DIGEST_MISMATCH");
        if (asset.Size > 0 && acquired.Size != asset.Size)
            return Fail(HostFinalStatus.Rejected, "Downloaded asset size does not match the GitHub release metadata. The installer was not executed.", "ASSET_SIZE_MISMATCH");
        if (acquired.SignatureStatus != "valid")
            return Fail(HostFinalStatus.Rejected, "The downloaded asset does not have a valid Authenticode signature; this upgrade flow does not execute unsigned assets.", "UNTRUSTED_INSTALLER");
        if (!IsAllowedAssetName(acquired.FileName))
            return Fail(HostFinalStatus.Rejected, "The acquired file is not a permitted .msi/.exe asset.", "UNTRUSTED_INSTALLER");

        var facts = new List<HostFact>
        {
            new("Application", target.DisplayName ?? "(unnamed)"),
            new("Repository", repository.ToString()),
            new("Installed version", installedVersion),
            new("Target release tag", tag),
            new("Signed version target", "Release tag must match the new installed version by numeric comparison."),
            new("Release name", release.ReleaseName ?? "(unnamed)"),
            new("Release URL", release.ReleaseUrl ?? "(not supplied)"),
            new("Asset", asset.Name),
            new("Declared asset size", asset.Size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes"),
            new("GitHub digest", asset.DigestSha256 == null ? "NONE — no publisher digest; relies on downloaded SHA256 and valid Authenticode evidence" : "sha256:" + asset.DigestSha256),
            new("Actual downloaded SHA256", acquired.Sha256),
            new("Downloaded source URL", acquired.SourceUrl),
            new("Final download URL", acquired.FinalUrl),
            new("Authenticode", "valid: " + (acquired.SignerSubject ?? "(catalog signer)")),
            new("Installer type", Path.GetExtension(acquired.FileName)),
            new("Execution", "Protected staging copy, elevated, fixed installer invocation with no caller-supplied arguments")
        };
        var proposal = new ActionProposal
        {
            Kind = HostActionKind.UpgradeGithub,
            Title = "Upgrade this application from its GitHub release?",
            Facts = facts,
            Consequences = new[]
            {
                "The downloaded installer will run with this elevated host's administrator token from protected staging. Its vendor UI may appear.",
                "The installer may replace application files, services or registry state and may require a restart. This host never reboots automatically.",
                "Success requires fresh discovery to show exactly the new installed version for the matching product and no old version remaining. Otherwise the result is unverified.",
                "A valid Authenticode signature proves publisher/integrity evidence, not that the new release is benign. A missing GitHub digest means only the host-computed SHA256 and signature evidence are available."
            },
            Warnings = new[]
            {
                "Approving third-party installer code as administrator gives it admin rights; it can then change the host, backups and audits.",
                "The repository mapping comes from local app metadata and is not proof that this installed product was originally downloaded from that repository.",
                "No automatic cleanup, no automatic restart, no downgrade, and no automatic retry after an unverified result."
            }
        };
        if (!_approval.Confirm(proposal))
            return Fail(HostFinalStatus.Cancelled, "The user cancelled. Nothing was executed.", "CANCELLED", facts);

        try
        {
            if (!await _revalidator.UnchangedAsync(acquired, cancellationToken).ConfigureAwait(false))
                return Fail(HostFinalStatus.Unverified, "Protected staging bytes or signature changed after confirmation; nothing was executed.", "STAGING_CHANGED", facts);
            var recheck = ScanRequired();
            var still = recheck.Entries.Where(x => string.Equals(AppIdentity.Create(x), appId, StringComparison.Ordinal)).ToList();
            if (still.Count != 1 || !SameTarget(target, still[0]))
                return Fail(HostFinalStatus.Unverified, "Installed target changed after confirmation; the approval was not used and nothing was executed.", "TARGET_CHANGED", facts);
            var recheckRecord = AppRecord.FromEntry(still[0]);
            if (!GitHubUpdateService.TryMapRepository(recheckRecord, out var recheckRepo) || !SameRepository(recheckRepo, repository))
                return Fail(HostFinalStatus.Unverified, "Repository metadata changed after confirmation; the approval was not used and nothing was executed.", "TARGET_CHANGED", facts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail(HostFinalStatus.Unverified, "Pre-execution verification failed (" + ex.GetType().Name + "); nothing was executed.", "PRE_EXECUTION_VERIFICATION_FAILED", facts);
        }

        var attempt = Guid.NewGuid();
        _audit.Begin(attempt, HostActionKind.UpgradeGithub, Digest(appId + "\n" + repository + "\n" + tag + "\n" + asset.Name + "\n" + acquired.Sha256));
        _audit.Phase(attempt, "launching");
        ChildProcessResult child;
        try { child = await _installer.LaunchAsync(acquired, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _audit.Finish(attempt, HostFinalStatus.Unverified, "Cancelled while installer may be running; effects unknown.");
            return Fail(HostFinalStatus.Unverified, "Cancelled while the installer may be running. Effects are unknown; uninstall/cleanup is not offered.", "CANCELLED_WHILE_RUNNING", facts);
        }
        catch (Exception ex)
        {
            _audit.Finish(attempt, HostFinalStatus.Unverified, "Installer launch/outcome unknown: " + ex.GetType().Name);
            return Fail(HostFinalStatus.Unverified, "The installer could not be started or its outcome is unknown (" + ex.GetType().Name + "). Upgrade is unverified.", "LAUNCH_UNKNOWN", facts);
        }
        if (child.TimedOut)
        {
            _audit.Finish(attempt, HostFinalStatus.Unverified, "Timed out waiting; installer may still run.");
            return Report(child.ExitCode, HostFinalStatus.Unverified, "Timed out waiting for the installer. It may still be running; no success is claimed and it was not killed.", facts, new[] { "Observation: " + child.Observation });
        }

        _audit.Phase(attempt, "revalidating");
        FreshScanResult after;
        try { after = ScanRequired(); }
        catch
        {
            _audit.Finish(attempt, HostFinalStatus.Unverified, "Post-upgrade discovery failed.");
            return Report(child.ExitCode, HostFinalStatus.Unverified, "The installer exited, but fresh discovery failed. Upgrade is unverified.", facts);
        }
        var related = after.Entries.Where(x => IsSameProduct(x, target)).ToList();
        HostFinalStatus status;
        string summary;
        if (related.Count == 1
            && GitHubReleaseVersion.TryCompare(related[0].DisplayVersion?.Trim(), tag, out var nowCmp) && nowCmp == 0)
        {
            status = HostFinalStatus.Verified;
            summary = "Fresh discovery shows exactly one matching application at the target release version and no old version remains. GitHub upgrade verified.";
        }
        else if (related.Count == 0)
        {
            status = HostFinalStatus.Unverified;
            summary = "The installer exited, but fresh discovery finds no matching application. Upgrade is unverified.";
        }
        else
        {
            status = HostFinalStatus.Unverified;
            summary = "Fresh discovery still shows the old version, a different version, or multiple matching entries. Upgrade is unverified; no cleanup is offered.";
        }
        _audit.Finish(attempt, status, summary);
        return Report(child.ExitCode, status, summary, facts, new[]
        {
            "Observation: " + child.Observation,
            "Product-matching installed entries after upgrade: " + related.Count + "; versions: " + string.Join(", ", related.Select(x => x.DisplayVersion ?? "unknown"))
        });
    }

    private static bool TryNormalizeRepositoryArgument(string raw, out GitHubRepositoryMapping repository)
    {
        repository = null!;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var value = raw.Trim();
        if (value.Contains("://", StringComparison.Ordinal) || value.Contains('\\') || value.Contains('?') || value.Contains('#') || value.Contains('@'))
            return false;
        if (!GitHubUpdateService.TryParseRepositoryUrl("https://github.com/" + value, out var mapped))
            return false;
        if (!string.Equals(mapped.ToString(), value.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return false;
        repository = mapped;
        return true;
    }

    private static bool SameRepository(GitHubRepositoryMapping a, GitHubRepositoryMapping b) =>
        string.Equals(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Repository, b.Repository, StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedAssetName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) return false;
        if (name.Any(c => char.IsControl(c) || c == '/' || c == '\\' || c == ':' || c == '"' || c == '*' || c == '?' || c == '<' || c == '>' || c == '|'))
            return false;
        if (!string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) || name is "." or "..")
            return false;
        var ext = Path.GetExtension(name);
        return ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGitHubDownloadHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private static bool SameTarget(ApplicationUninstallerEntry a, ApplicationUninstallerEntry b) =>
        string.Equals(a.DisplayName, b.DisplayName, StringComparison.Ordinal)
        && string.Equals(a.Publisher, b.Publisher, StringComparison.Ordinal)
        && string.Equals(a.DisplayVersion, b.DisplayVersion, StringComparison.Ordinal)
        && string.Equals(a.InstallLocation, b.InstallLocation, StringComparison.OrdinalIgnoreCase)
        && a.BundleProviderKey == b.BundleProviderKey;

    private static bool IsSameProduct(ApplicationUninstallerEntry candidate, ApplicationUninstallerEntry target)
    {
        if (candidate.IsProtected || candidate.SystemComponent) return false;
        var name = !string.IsNullOrWhiteSpace(target.DisplayName)
                   && string.Equals(candidate.DisplayName?.Trim(), target.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase);
        var publisherMatches = string.IsNullOrWhiteSpace(target.Publisher) || string.IsNullOrWhiteSpace(candidate.Publisher)
            || string.Equals(candidate.Publisher.Trim(), target.Publisher.Trim(), StringComparison.OrdinalIgnoreCase);
        if (name && publisherMatches) return true;
        return target.BundleProviderKey != Guid.Empty && candidate.BundleProviderKey == target.BundleProviderKey;
    }

    private FreshScanResult ScanRequired() => _scanner.ScanFresh() ?? throw new InvalidOperationException("Scanner returned null.");

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static HostReport Fail(HostFinalStatus status, string summary, string code, IReadOnlyList<HostFact>? facts = null) =>
        new() { Kind = HostActionKind.UpgradeGithub, Status = status, Summary = summary, Notes = new[] { code }, Facts = facts ?? Array.Empty<HostFact>() };

    private static HostReport Report(int? exitCode, HostFinalStatus status, string summary, IReadOnlyList<HostFact> facts, IReadOnlyList<string>? notes = null) =>
        new() { Kind = HostActionKind.UpgradeGithub, Status = status, Summary = summary, ProcessExitCode = exitCode, Facts = facts, Notes = notes ?? Array.Empty<string>() };
}
