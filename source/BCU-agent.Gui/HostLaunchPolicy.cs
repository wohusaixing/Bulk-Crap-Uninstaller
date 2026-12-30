/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BCU_agent.Gui;

public sealed record HostReadiness(bool Ready, string Reason, string? Signer);

/// <summary>
/// Pure GUI-side eligibility and argument construction for the separate protected host. The host
/// revalidates itself and recomputes the actual action after UAC; this is not an authorization.
/// </summary>
public static class HostLaunchPolicy
{
    private static readonly Regex AppId = new("^app-[0-9a-f]{16}$", RegexOptions.CultureInvariant);
    private static readonly Regex Hash = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedUninstall = new("^uninstall --app-id app-[0-9a-f]{16}$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedInstall = new("^install --url \"[^\"\\r\\n]+\" --source (github|vendor)( --sha256 [0-9a-f]{64})?$", RegexOptions.CultureInvariant);
    private static readonly Regex WingetPackageId = new("^[A-Za-z0-9][A-Za-z0-9._+-]{0,199}$", RegexOptions.CultureInvariant);
    private static readonly Regex WingetVersion = new("^[0-9A-Za-z][0-9A-Za-z._+~-]{0,99}$", RegexOptions.CultureInvariant);
    private static readonly Regex WingetSource = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedWinget = new("^install-winget --id [A-Za-z0-9][A-Za-z0-9._+-]{0,199} --version [0-9A-Za-z][0-9A-Za-z._+~-]{0,99}( --source [A-Za-z0-9][A-Za-z0-9._-]{0,63})?$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedWingetUninstall = new("^uninstall-winget --id [A-Za-z0-9][A-Za-z0-9._+-]{0,199} --source [A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedWingetUpgrade = new("^upgrade-winget --id [A-Za-z0-9][A-Za-z0-9._+-]{0,199} --source [A-Za-z0-9][A-Za-z0-9._-]{0,63} --version [0-9A-Za-z][0-9A-Za-z._+~-]{0,99}$", RegexOptions.CultureInvariant);
    private static readonly Regex GitHubOwner = new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$", RegexOptions.CultureInvariant);
    private static readonly Regex GitHubRepository = new("^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);
    private static readonly Regex GitHubTag = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant);
    private static readonly Regex GitHubAsset = new("^[A-Za-z0-9_+()\\-\\[\\]][A-Za-z0-9._+()\\-\\[\\]]{0,195}\\.(?:msi|exe)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex CheckedGitHubUpgrade = new("^upgrade-github --app-id app-[0-9a-f]{16} --repo [A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9._-]{1,100} --tag [A-Za-z0-9][A-Za-z0-9._-]{0,127} --asset [A-Za-z0-9_+()\\-\\[\\]][A-Za-z0-9._+()\\-\\[\\]]{0,195}\\.(?:msi|exe)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex CheckedAudit = new("^host-audit --limit (?:[1-9][0-9]{0,2})$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedListBackups = new("^list-backups$", RegexOptions.CultureInvariant);
    private static readonly Regex CheckedRestoreBackup = new("^restore-backup --id [0-9a-f]{32}$", RegexOptions.CultureInvariant);
    private static readonly Regex BackupId = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);
    public static string ProtectedHostExecutable =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BCU Agent", "host", "bcu-agent-host.exe");

    public static HostReadiness Inspect(bool exists, bool isReparsePoint, SignatureEvidence? signature)
    {
        if (!exists)
            return new(false, "Protected host is not installed. Deploy and verify it before real actions; this GUI cannot install, uninstall or clean software directly.", null);
        if (isReparsePoint)
            return new(false, "Protected host path is a reparse point; refusing to offer execution.", null);
        if (signature?.Status != "valid" || string.IsNullOrWhiteSpace(signature.SignerSubject))
            return new(false, "Protected host signature is not valid. Execution stays disabled until the administrator-provisioned host has a trusted Authenticode signature.", signature?.SignerSubject);
        return new(true, "Protected host is present at the administrator-protected path with valid Authenticode evidence. The host will request UAC and show its own confirmation and verification.", signature.SignerSubject);
    }

    public static HostReadiness InspectProduction()
    {
        var path = ProtectedHostExecutable;
        var exists = File.Exists(path);
        var reparse = exists && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        var signature = exists && !reparse ? new AuthenticodeVerifier().Inspect(path) : null;
        return Inspect(exists, reparse, signature);
    }

    public static string BuildUninstallArguments(string appId)
    {
        if (!AppId.IsMatch(appId))
            throw new ArgumentException("The selected inventory id is not a valid local app-id.", nameof(appId));
        return "uninstall --app-id " + appId;
    }

    public static string BuildInstallArguments(Uri url, string sourceKind, string? expectedSha256)
    {
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(url.Host) || !string.IsNullOrEmpty(url.UserInfo))
            throw new ArgumentException("Only an absolute HTTPS URL without credentials may be sent to the host.", nameof(url));
        if (sourceKind is not ("github" or "vendor"))
            throw new ArgumentException("Source must be github or vendor.", nameof(sourceKind));
        var args = "install --url " + Quote(url.AbsoluteUri) + " --source " + sourceKind;
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            if (!Hash.IsMatch(expectedSha256))
                throw new ArgumentException("Expected SHA256 must be exactly 64 hexadecimal characters.", nameof(expectedSha256));
            args += " --sha256 " + expectedSha256.ToLowerInvariant();
        }
        return args;
    }

    /// <summary>
    /// Builds the only Winget install intent the normal GUI may submit. The package id and exact
    /// version come from a completed preview; an optional registered source name is also checked.
    /// No scope/architecture/installer-index/silent/force/arbitrary arguments are permitted.
    /// </summary>
    public static bool TryBuildWingetInstallArguments(string? packageId, string? version, out string arguments) =>
        TryBuildWingetInstallArguments(packageId, version, "winget", out arguments);

    public static bool TryBuildWingetInstallArguments(string? packageId, string? version, string? source, out string arguments)
    {
        arguments = string.Empty;
        if (string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(version)
            || string.IsNullOrEmpty(source)
            || !WingetPackageId.IsMatch(packageId) || !WingetVersion.IsMatch(version) || !WingetSource.IsMatch(source))
            return false;
        var candidate = "install-winget --id " + packageId + " --version " + version;
        if (!source.Equals("winget", StringComparison.OrdinalIgnoreCase))
            candidate += " --source " + source;
        if (!CheckedWinget.IsMatch(candidate))
            return false;
        arguments = candidate;
        return true;
    }

    public static string BuildWingetInstallArguments(string packageId, string version)
    {
        if (!TryBuildWingetInstallArguments(packageId, version, out var arguments))
            throw new ArgumentException("Winget execution requires an exact validated package id and version, with no extra options.", nameof(packageId));
        return arguments;
    }

    public static string BuildWingetInstallArguments(string packageId, string version, string source)
    {
        if (!TryBuildWingetInstallArguments(packageId, version, source, out var arguments))
            throw new ArgumentException("Winget install requires a validated exact package id, version and registered source name, with no extra options.", nameof(packageId));
        return arguments;
    }

    /// <summary>Builds the exact installed-package Winget uninstall intent; the host resolves and pins installed version.</summary>
    public static bool TryBuildWingetUninstallArguments(string? packageId, string? source, out string arguments)
    {
        arguments = string.Empty;
        if (string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(source)
            || !WingetPackageId.IsMatch(packageId) || !WingetSource.IsMatch(source))
            return false;
        var candidate = "uninstall-winget --id " + packageId + " --source " + source;
        if (!CheckedWingetUninstall.IsMatch(candidate))
            return false;
        arguments = candidate;
        return true;
    }

    public static string BuildWingetUninstallArguments(string packageId, string source)
    {
        if (!TryBuildWingetUninstallArguments(packageId, source, out var arguments))
            throw new ArgumentException("Winget uninstall requires a validated exact package id and registered source name, with no extra options.", nameof(packageId));
        return arguments;
    }

    /// <summary>Explicit upgrade intent: an exact package/source plus the user-entered target version; never auto-latest.</summary>
    public static bool TryBuildWingetUpgradeArguments(string? packageId, string? source, string? targetVersion, out string arguments)
    {
        arguments = string.Empty;
        if (string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(source) || string.IsNullOrEmpty(targetVersion)
            || !WingetPackageId.IsMatch(packageId) || !WingetSource.IsMatch(source) || !WingetVersion.IsMatch(targetVersion))
            return false;
        var candidate = "upgrade-winget --id " + packageId + " --source " + source + " --version " + targetVersion;
        if (!CheckedWingetUpgrade.IsMatch(candidate))
            return false;
        arguments = candidate;
        return true;
    }

    public static string BuildWingetUpgradeArguments(string packageId, string source, string targetVersion)
    {
        if (!TryBuildWingetUpgradeArguments(packageId, source, targetVersion, out var arguments))
            throw new ArgumentException("Winget upgrade requires a validated exact package id, registered source name and explicit target version, with no extra options.", nameof(packageId));
        return arguments;
    }

    /// <summary>
    /// Builds the only GitHub upgrade intent the GUI may submit: exact inventory id, explicit
    /// owner/repository root, exact release tag and exact .msi/.exe asset filename. The GUI never
    /// supplies a download URL or path. To keep the unquoted argument vector unambiguous, asset
    /// names accepted here are limited to safe ASCII non-whitespace characters.
    /// </summary>
    public static bool TryBuildGitHubUpgradeArguments(string? appId, string? repository, string? tag, string? assetName, out string arguments)
    {
        arguments = string.Empty;
        if (string.IsNullOrEmpty(appId) || !AppId.IsMatch(appId)
            || string.IsNullOrEmpty(repository) || string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(assetName))
            return false;
        var parts = repository.Split('/');
        if (parts.Length != 2 || !GitHubOwner.IsMatch(parts[0]) || !GitHubRepository.IsMatch(parts[1])
            || parts[1] is "." or "..")
            return false;
        if (!GitHubTag.IsMatch(tag) || !GitHubAsset.IsMatch(assetName))
            return false;
        var candidate = "upgrade-github --app-id " + appId + " --repo " + repository + " --tag " + tag + " --asset " + assetName;
        if (!CheckedGitHubUpgrade.IsMatch(candidate))
            return false;
        arguments = candidate;
        return true;
    }

    public static string BuildGitHubUpgradeArguments(string appId, string repository, string tag, string assetName)
    {
        if (!TryBuildGitHubUpgradeArguments(appId, repository, tag, assetName, out var arguments))
            throw new ArgumentException("GitHub upgrade requires an exact app id, owner/repository root, release tag and plain .msi/.exe asset name, with no extra options.", nameof(appId));
        return arguments;
    }

    public static string BuildAuditArguments(int limit = 100)
    {
        if (limit is < 1 or > 500)
            throw new ArgumentOutOfRangeException(nameof(limit), "Audit export limit must be between 1 and 500.");
        var arguments = "host-audit --limit " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!CheckedAudit.IsMatch(arguments))
            throw new ArgumentException("Audit export arguments are invalid.", nameof(limit));
        return arguments;
    }

    public static string BuildListBackupsArguments() => "list-backups";

    public static string BuildRestoreBackupArguments(string backupId)
    {
        var normalized = backupId?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!BackupId.IsMatch(normalized))
            throw new ArgumentException("Backup id must be exactly 32 lowercase hexadecimal GUID characters.", nameof(backupId));
        var arguments = "restore-backup --id " + normalized;
        if (!CheckedRestoreBackup.IsMatch(arguments))
            throw new ArgumentException("Restore arguments are invalid.", nameof(backupId));
        return arguments;
    }

    public static ProcessStartInfo CreateStartInfo(string checkedArguments)
    {
        var checkedAuditLimit = false;
        if (!string.IsNullOrWhiteSpace(checkedArguments) && CheckedAudit.IsMatch(checkedArguments))
        {
            var limitText = checkedArguments["host-audit --limit ".Length..];
            checkedAuditLimit = int.TryParse(limitText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                                && parsed is >= 1 and <= 500;
        }
        if (string.IsNullOrWhiteSpace(checkedArguments)
            || !(CheckedUninstall.IsMatch(checkedArguments) || CheckedInstall.IsMatch(checkedArguments) || CheckedWinget.IsMatch(checkedArguments) || CheckedWingetUninstall.IsMatch(checkedArguments) || CheckedWingetUpgrade.IsMatch(checkedArguments)
                || CheckedGitHubUpgrade.IsMatch(checkedArguments)
                || checkedAuditLimit || CheckedListBackups.IsMatch(checkedArguments) || CheckedRestoreBackup.IsMatch(checkedArguments)))
            throw new ArgumentException("Only host high-level uninstall/install/Winget/GitHub upgrade/audit/backup intents are permitted.", nameof(checkedArguments));
        var host = ProtectedHostExecutable;
        return new ProcessStartInfo
        {
            FileName = host,
            Arguments = checkedArguments,
            WorkingDirectory = Path.GetDirectoryName(host)!,
            UseShellExecute = true,
            Verb = "runas"
        };
    }

    private static string Quote(string value)
    {
        var sb = new System.Text.StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
                backslashes = 0;
                continue;
            }
            sb.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }
}
