/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BCU_agent.Shared;

public sealed record HostReadiness(bool Ready, string Reason, string? Signer);

/// <summary>
/// Pure normal-privilege UI eligibility and argument construction for the separate protected host.
/// The host revalidates itself and recomputes the actual action after UAC; this is not an authorization.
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
            return new(false, "受保护宿主尚未安装。执行真实操作前必须先部署并验证它；本界面不会直接安装、卸载或清理软件。", null);
        if (isReparsePoint)
            return new(false, "受保护宿主路径是重解析点，出于安全考虑不提供执行入口。", null);
        if (signature?.Status != "valid" || string.IsNullOrWhiteSpace(signature.SignerSubject))
            return new(false, "受保护宿主的数字签名无效。在管理员预置的宿主具有可信 Authenticode 签名之前，执行入口保持禁用。", signature?.SignerSubject);
        return new(true, "受保护宿主已位于管理员保护路径，且 Authenticode 签名证据有效。宿主会请求 UAC，并展示它自己的确认窗口与核验结果。", signature.SignerSubject);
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
            throw new ArgumentException("所选盘点条目的本地应用 ID 无效。", nameof(appId));
        return "uninstall --app-id " + appId;
    }

    public static string BuildInstallArguments(Uri url, string sourceKind, string? expectedSha256)
    {
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(url.Host) || !string.IsNullOrEmpty(url.UserInfo))
            throw new ArgumentException("只有不含凭据的绝对 HTTPS URL 才能提交给宿主。", nameof(url));
        if (sourceKind is not ("github" or "vendor"))
            throw new ArgumentException("来源类型必须是 GitHub（github）或厂商官网（vendor）。", nameof(sourceKind));
        var args = "install --url " + Quote(url.AbsoluteUri) + " --source " + sourceKind;
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            if (!Hash.IsMatch(expectedSha256))
                throw new ArgumentException("预期 SHA256 必须恰好为 64 位十六进制字符。", nameof(expectedSha256));
            args += " --sha256 " + expectedSha256.ToLowerInvariant();
        }
        return args;
    }

    /// <summary>
    /// Builds the only Winget install intent the normal-privilege UI may submit. The package id and exact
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
            throw new ArgumentException("Winget 安装需要经过校验的精确包 ID 与版本，不允许附加任何选项。", nameof(packageId));
        return arguments;
    }

    public static string BuildWingetInstallArguments(string packageId, string version, string source)
    {
        if (!TryBuildWingetInstallArguments(packageId, version, source, out var arguments))
            throw new ArgumentException("Winget 安装需要经过校验的精确包 ID、版本和已注册源名称，不允许附加任何选项。", nameof(packageId));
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
            throw new ArgumentException("Winget 卸载需要经过校验的精确包 ID 和已注册源名称，不允许附加任何选项。", nameof(packageId));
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
            throw new ArgumentException("Winget 升级需要经过校验的精确包 ID、已注册源名称和显式目标版本，不允许附加任何选项。", nameof(packageId));
        return arguments;
    }

    /// <summary>
    /// Builds the only GitHub upgrade intent the normal-privilege UI may submit: exact inventory id, explicit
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
            throw new ArgumentException("GitHub 升级需要精确的应用 ID、owner/repository 仓库根、发布标签和不含路径的 .msi/.exe 资产文件名，不允许附加任何选项。", nameof(appId));
        return arguments;
    }

    public static string BuildAuditArguments(int limit = 100)
    {
        if (limit is < 1 or > 500)
            throw new ArgumentOutOfRangeException(nameof(limit), "审计导出条数必须在 1 到 500 之间。");
        var arguments = "host-audit --limit " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!CheckedAudit.IsMatch(arguments))
            throw new ArgumentException("审计导出参数无效。", nameof(limit));
        return arguments;
    }

    public static string BuildListBackupsArguments() => "list-backups";

    public static string BuildRestoreBackupArguments(string backupId)
    {
        var normalized = backupId?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!BackupId.IsMatch(normalized))
            throw new ArgumentException("备份 ID 必须恰好为 32 位小写十六进制 GUID 字符。", nameof(backupId));
        var arguments = "restore-backup --id " + normalized;
        if (!CheckedRestoreBackup.IsMatch(arguments))
            throw new ArgumentException("恢复备份参数无效。", nameof(backupId));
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
            throw new ArgumentException("只允许提交宿主的高阶卸载、安装、Winget/GitHub 升级、审计或备份意图。", nameof(checkedArguments));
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
