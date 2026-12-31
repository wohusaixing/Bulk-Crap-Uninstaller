/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BCU_agent;

public sealed class UniGetUiStatusInfo
{
    public bool Running { get; init; }
    public string Version { get; init; } = string.Empty;
    public string Transport { get; init; } = string.Empty;
    public string BaseAddress { get; init; } = string.Empty;
}

public sealed class UniGetUiManagerInfo
{
    public string Name { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public bool Ready { get; init; }
    public string HealthState { get; init; } = string.Empty;
    public string HealthReason { get; init; } = string.Empty;
}

public sealed class UniGetUiPackageInfo
{
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string NewVersion { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Manager { get; init; } = string.Empty;
    public bool IsUpgradable { get; init; }
    public bool SystemRestartPending { get; init; }
}

public sealed record UniGetUiReadResult<T>(bool Success, string? Error, T? Data, string RawOutput)
    where T : class;

public enum UniGetUiVerificationStatus
{
    Verified,
    Unverified,
    Failed
}

public sealed record UniGetUiWriteResult(
    UniGetUiVerificationStatus Verification,
    string Summary,
    string RawOutput,
    string? Error,
    IReadOnlyList<UniGetUiPackageInfo> RemainingUpdates);

/// <summary>
/// Structured client for the official bundled UniGetUI headless CLI. It only invokes a fixed
/// allow-list of read/write commands using argument lists (never a shell). Real changes are
/// performed by UniGetUI and the package managers it drives, not by BCU or bcu-agent-host.
/// Every write result is re-read from the backend and is never trusted from an exit code alone.
/// </summary>
public sealed class UniGetUiService
{
    public const string BackendDirectoryName = "unigetui";
    public const int DefaultUpdateTimeoutSeconds = 3600;

    private static readonly HashSet<string> SupportedManagers = new(StringComparer.Ordinal)
    {
        "apt", "aur", "bun", "cargo", "chocolatey", "dnf", "dotnet-tool", "flatpak", "homebrew",
        "installer", "macports", "msstore", "npm", "pacman", "pip", "powershell", "pwsh", "scoop",
        "snap", "uv", "vcpkg", "winget", "winps"
    };

    private static readonly HashSet<string> SupportedScopes = new(StringComparer.OrdinalIgnoreCase)
    {
        "user", "local", "machine", "global"
    };

    private static readonly Regex PackageIdPattern = new(
        @"\A[A-Za-z0-9@][A-Za-z0-9._+@/-]{0,199}\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new(
        @"\A[0-9A-Za-z][0-9A-Za-z._+~:-]{0,99}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SourcePattern = new(
        @"\A[A-Za-z0-9][A-Za-z0-9 ._+:/-]{0,119}\z", RegexOptions.CultureInvariant);

    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ManagerTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan InstalledTimeout = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan UpdatesTimeout = TimeSpan.FromSeconds(360);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SinglePackageUpdateTimeout = TimeSpan.FromMinutes(6);

    private readonly IProcessRunner _runner;

    public UniGetUiService(IProcessRunner? runner = null, string? bundleDirectory = null)
    {
        _runner = runner ?? new ProcessRunner();
        BundleDirectory = string.IsNullOrWhiteSpace(bundleDirectory)
            ? Path.Combine(AppContext.BaseDirectory, BackendDirectoryName)
            : Path.GetFullPath(bundleDirectory);
        CliExecutablePath = Path.Combine(BundleDirectory, "uniget.exe");
        GuiExecutablePath = Path.Combine(BundleDirectory, "UniGetUI.exe");
    }

    public string BundleDirectory { get; }
    public string CliExecutablePath { get; }
    public string GuiExecutablePath { get; }
    public bool IsBundlePresent => File.Exists(CliExecutablePath) && File.Exists(GuiExecutablePath);

    public static bool IsSupportedManagerId(string? managerId) =>
        !string.IsNullOrEmpty(managerId) && SupportedManagers.Contains(managerId);

    public static bool TryValidatePackageId(string? packageId, out string reason)
    {
        if (string.IsNullOrWhiteSpace(packageId) || !PackageIdPattern.IsMatch(packageId)
            || packageId.Contains("..", StringComparison.Ordinal))
        {
            reason = "包 ID 为空、过长或包含不允许的字符。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static bool TryValidateVersion(string? version, out string reason)
    {
        if (!string.IsNullOrEmpty(version) && !VersionPattern.IsMatch(version))
        {
            reason = "版本号包含不允许的字符或过长。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static bool TryValidateScope(string? scope, out string reason)
    {
        if (!string.IsNullOrEmpty(scope) && !SupportedScopes.Contains(scope))
        {
            reason = "scope 只允许 user、local、machine 或 global。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static bool TryValidateSource(string? source, out string reason)
    {
        if (!string.IsNullOrEmpty(source) && !SourcePattern.IsMatch(source))
        {
            reason = "source 包含不允许的字符或过长。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static bool TryValidateQuery(string? query, out string normalized, out string reason)
    {
        normalized = (query ?? string.Empty).Trim();
        if (normalized.Length == 0 || normalized.Length > 100 || normalized[0] == '-'
            || normalized.Any(c => char.IsControl(c)))
        {
            reason = "搜索关键词需为 1–100 个字符，不能以“-”开头或包含控制字符。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public async Task<UniGetUiReadResult<UniGetUiStatusInfo>> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var run = await RunJsonAsync(new[] { "status" }, StatusTimeout, cancellationToken).ConfigureAwait(false);
        if (!run.Success || run.Document == null)
            return ReadFail<UniGetUiStatusInfo>(run.Error, run.RawOutput);
        using var doc = run.Document;
        var root = doc.RootElement;
        var status = new UniGetUiStatusInfo
        {
            Running = GetBool(root, "running"),
            Version = GetString(root, "version"),
            Transport = GetString(root, "transport"),
            BaseAddress = GetString(root, "baseAddress")
        };
        return new UniGetUiReadResult<UniGetUiStatusInfo>(true, null, status, run.RawOutput);
    }

    public async Task<UniGetUiReadResult<IReadOnlyList<UniGetUiManagerInfo>>> GetManagersAsync(
        CancellationToken cancellationToken = default)
    {
        var run = await RunJsonAsync(new[] { "manager", "list" }, ManagerTimeout, cancellationToken).ConfigureAwait(false);
        if (!run.Success || run.Document == null)
            return ReadFail<IReadOnlyList<UniGetUiManagerInfo>>(run.Error, run.RawOutput);
        using var doc = run.Document;
        if (!doc.RootElement.TryGetProperty("managers", out var array) || array.ValueKind != JsonValueKind.Array)
            return ReadFail<IReadOnlyList<UniGetUiManagerInfo>>("UniGetUI 返回值缺少 managers 列表。", run.RawOutput);
        var managers = new List<UniGetUiManagerInfo>();
        foreach (var item in array.EnumerateArray())
        {
            var health = item.TryGetProperty("health", out var h) && h.ValueKind == JsonValueKind.Object ? h : default;
            managers.Add(new UniGetUiManagerInfo
            {
                Name = GetString(item, "name"),
                DisplayName = GetString(item, "displayName"),
                Enabled = GetBool(item, "enabled"),
                Ready = GetBool(item, "ready"),
                HealthState = health.ValueKind == JsonValueKind.Object ? GetString(health, "state") : string.Empty,
                HealthReason = health.ValueKind == JsonValueKind.Object ? GetString(health, "reason") : string.Empty
            });
        }
        return new UniGetUiReadResult<IReadOnlyList<UniGetUiManagerInfo>>(true, null, managers, run.RawOutput);
    }

    public async Task<UniGetUiReadResult<IReadOnlyList<UniGetUiPackageInfo>>> GetInstalledAsync(
        string managerId, CancellationToken cancellationToken = default)
    {
        if (!IsSupportedManagerId(managerId))
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>("不支持的 UniGetUI 管理器 ID。", string.Empty);
        var run = await RunJsonAsync(new[] { "package", "installed", "--manager", managerId }, InstalledTimeout, cancellationToken).ConfigureAwait(false);
        return ParsePackages(run, "packages");
    }

    public async Task<UniGetUiReadResult<IReadOnlyList<UniGetUiPackageInfo>>> GetUpdatesAsync(
        string managerId, bool refresh = true, CancellationToken cancellationToken = default)
    {
        if (!IsSupportedManagerId(managerId))
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>("不支持的 UniGetUI 管理器 ID。", string.Empty);
        var args = new List<string> { "package", "updates", "--manager", managerId };
        if (refresh) args.Add("--refresh");
        var run = await RunJsonAsync(args, UpdatesTimeout, cancellationToken).ConfigureAwait(false);
        return ParsePackages(run, "updates");
    }

    public async Task<UniGetUiReadResult<IReadOnlyList<UniGetUiPackageInfo>>> SearchAsync(
        string managerId, string query, int maxResults = 20, CancellationToken cancellationToken = default)
    {
        if (!IsSupportedManagerId(managerId))
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>("不支持的 UniGetUI 管理器 ID。", string.Empty);
        if (maxResults is < 1 or > 50)
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>("搜索条数上限必须在 1–50 之间。", string.Empty);
        if (!TryValidateQuery(query, out var normalized, out var queryReason))
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>(queryReason, string.Empty);
        var run = await RunJsonAsync(new[]
        {
            "package", "search", "--manager", managerId, "--query", normalized, "--max-results",
            maxResults.ToString(CultureInfo.InvariantCulture)
        }, SearchTimeout, cancellationToken).ConfigureAwait(false);
        return ParsePackages(run, "packages");
    }

    /// <summary>
    /// Installs one package via official UniGetUI, then re-reads installed packages and verifies
    /// the matching id and (when known) the requested version. It never retries or auto-cleans.
    /// </summary>
    public async Task<UniGetUiWriteResult> InstallAsync(
        string managerId,
        string packageId,
        string? version = null,
        string? source = null,
        string? scope = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupportedManagerId(managerId))
            return WriteFailed("不支持的 UniGetUI 管理器 ID。", string.Empty);
        if (!TryValidatePackageId(packageId, out var idReason))
            return WriteFailed(idReason, string.Empty);
        if (!TryValidateVersion(version, out var versionReason))
            return WriteFailed(versionReason, string.Empty);
        if (!TryValidateSource(source, out var sourceReason))
            return WriteFailed(sourceReason, string.Empty);
        if (!TryValidateScope(scope, out var scopeReason))
            return WriteFailed(scopeReason, string.Empty);

        var args = new List<string> { "package", "install", "--manager", managerId, "--id", packageId };
        if (!string.IsNullOrEmpty(version)) { args.Add("--version"); args.Add(version); }
        if (!string.IsNullOrEmpty(source)) { args.Add("--source"); args.Add(source); }
        if (!string.IsNullOrEmpty(scope)) { args.Add("--scope"); args.Add(scope); }
        args.Add("--wait"); args.Add("true");

        var run = await RunJsonAsync(args, InstallTimeout, cancellationToken).ConfigureAwait(false);
        if (!run.Success)
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Failed,
                "UniGetUI 安装命令未成功完成：" + (run.Error ?? "未知错误"), run.RawOutput, run.Error, Array.Empty<UniGetUiPackageInfo>());

        var expectedVersion = version;
        if (string.IsNullOrEmpty(expectedVersion) && run.Document != null)
            expectedVersion = TryReadVersionFromInstallResponse(run.Document);
        run.Dispose();

        var readBack = await GetInstalledAsync(managerId, cancellationToken).ConfigureAwait(false);
        if (!readBack.Success || readBack.Data == null)
        {
            var raw = CombineRaw(run.RawOutput, readBack.RawOutput);
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
                "UniGetUI 安装命令返回成功，但无法回读已安装列表，结果未验证。", raw,
                readBack.Error ?? "无法回读已安装列表。", Array.Empty<UniGetUiPackageInfo>());
        }

        var match = readBack.Data.FirstOrDefault(p =>
            string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Manager, managerId, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
                "UniGetUI 安装命令返回成功，但回读已安装列表未找到同 ID 的包；结果未验证。", run.RawOutput,
                "回读未找到已安装包。", Array.Empty<UniGetUiPackageInfo>());
        }
        if (string.IsNullOrEmpty(expectedVersion))
        {
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
                $"UniGetUI 安装命令返回成功，回读到已安装包 {match.Id}（版本 {match.Version}），但请求未提供可核对的版本；结果未验证。",
                run.RawOutput, "未提供可核对的版本。", Array.Empty<UniGetUiPackageInfo>());
        }
        if (!string.Equals(match.Version, expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
                $"UniGetUI 安装命令返回成功，但回读版本为 {match.Version}，与目标版本 {expectedVersion} 不一致；结果未验证。",
                run.RawOutput, "回读版本不一致。", Array.Empty<UniGetUiPackageInfo>());
        }
        return new UniGetUiWriteResult(UniGetUiVerificationStatus.Verified,
            $"UniGetUI 安装完成并已回读核验：{match.Name}（{match.Id}）版本 {match.Version}。",
            run.RawOutput, null, Array.Empty<UniGetUiPackageInfo>());
    }

    /// <summary>
    /// Upgrades exactly one listed package via official UniGetUI's single-package command. No
    /// version/source/scope/force/interactive/elevated options are supplied. Verified only when both
    /// refreshed read-backs succeed and show: the installed manager+id at the expected new version,
    /// and the target no longer present in the refreshed updates list. Timeouts and unclear outcomes
    /// are Unverified (the backend may still be working in the background) and are never retried.
    /// </summary>
    public async Task<UniGetUiWriteResult> UpdatePackageAsync(
        string managerId,
        string packageId,
        string expectedNewVersion,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupportedManagerId(managerId))
            return WriteFailed("不支持的 UniGetUI 管理器 ID。", string.Empty);
        if (!TryValidatePackageId(packageId, out var idReason))
            return WriteFailed(idReason, string.Empty);
        var expectedVersion = (expectedNewVersion ?? string.Empty).Trim();
        if (expectedVersion.Length == 0)
            return WriteFailed("单包升级必须提供可核对的目标新版本。", string.Empty);
        if (!TryValidateVersion(expectedVersion, out var versionReason))
            return WriteFailed(versionReason, string.Empty);

        var args = new[] { "package", "update", "--manager", managerId, "--id", packageId, "--wait", "true" };
        string commandRaw;
        using (var run = await RunJsonAsync(args, SinglePackageUpdateTimeout, cancellationToken).ConfigureAwait(false))
        {
            if (!run.Success)
            {
                if (IsTimeoutLikeError(run.Error))
                {
                    return new UniGetUiWriteResult(
                        UniGetUiVerificationStatus.Unverified,
                        "UniGetUI 单包升级命令超时或官方等待超时：升级可能仍在后台运行，结果未验证；不会自动重试、重启或清理。",
                        run.RawOutput, run.Error ?? "UniGetUI 命令超时。", Array.Empty<UniGetUiPackageInfo>());
                }
                return new UniGetUiWriteResult(
                    UniGetUiVerificationStatus.Failed,
                    "UniGetUI 单包升级命令未成功完成：" + (run.Error ?? "未知错误"),
                    run.RawOutput, run.Error, Array.Empty<UniGetUiPackageInfo>());
            }
            commandRaw = run.RawOutput;
        }

        var installedRead = await GetInstalledAsync(managerId, cancellationToken).ConfigureAwait(false);
        var updatesRead = await GetUpdatesAsync(managerId, refresh: true, cancellationToken).ConfigureAwait(false);
        var raw = CombineRaw(commandRaw, CombineRaw(installedRead.RawOutput, updatesRead.RawOutput));
        var installedOk = installedRead.Success && installedRead.Data != null;
        var updatesOk = updatesRead.Success && updatesRead.Data != null;
        IReadOnlyList<UniGetUiPackageInfo> remaining = updatesOk
            ? updatesRead.Data!
            : Array.Empty<UniGetUiPackageInfo>();
        if (!installedOk || !updatesOk)
        {
            var failures = new List<string>();
            if (!installedOk) failures.Add("已安装列表：" + (installedRead.Error ?? "回读失败"));
            if (!updatesOk) failures.Add("可升级列表：" + (updatesRead.Error ?? "回读失败"));
            var summary = installedOk
                ? "UniGetUI 单包升级命令返回成功，但无法重新查询该管理器的可升级列表；结果未验证，不自动重试。"
                : updatesOk
                    ? "UniGetUI 单包升级命令返回成功，但无法回读已安装列表；结果未验证，不自动重试。"
                    : "UniGetUI 单包升级命令返回成功，但无法回读已安装列表与可升级列表；结果未验证，不自动重试。";
            return new UniGetUiWriteResult(
                UniGetUiVerificationStatus.Unverified, summary, raw,
                string.Join("；", failures), remaining);
        }

        var installed = installedRead.Data!;
        var updates = updatesRead.Data!;
        var match = installed.FirstOrDefault(p => MatchesPackage(p, managerId, packageId));
        if (match == null)
        {
            return new UniGetUiWriteResult(
                UniGetUiVerificationStatus.Unverified,
                $"UniGetUI 单包升级命令返回成功，但回读已安装列表未找到 {packageId}（管理器 {managerId}）；结果未验证，不自动重试。",
                raw, "回读未找到已安装包。", remaining);
        }
        var displayName = string.IsNullOrWhiteSpace(match.Name) ? packageId : match.Name.Trim();
        var installedVersion = (match.Version ?? string.Empty).Trim();
        if (!string.Equals(installedVersion, expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            var actual = installedVersion.Length == 0 ? "（空）" : installedVersion;
            return new UniGetUiWriteResult(
                UniGetUiVerificationStatus.Unverified,
                $"UniGetUI 单包升级命令返回成功，但回读已安装版本为 {actual}，与目标新版本 {expectedVersion} 不一致（{displayName} / {match.Id}）；结果未验证，不自动重试。",
                raw, "回读版本与目标新版本不一致。", remaining);
        }
        var stillListed = updates.FirstOrDefault(p => MatchesPackage(p, managerId, packageId));
        if (stillListed != null)
        {
            var targetNote = string.IsNullOrWhiteSpace(stillListed.NewVersion)
                ? "（目标新版本为空）"
                : " → " + stillListed.NewVersion.Trim();
            return new UniGetUiWriteResult(
                UniGetUiVerificationStatus.Unverified,
                $"UniGetUI 单包升级命令返回成功且回读版本为 {installedVersion}，但刷新后的可升级列表仍包含 {displayName}（{match.Id}）{targetNote}；结果未验证，不自动重试。",
                raw, "目标包仍出现在刷新后的可升级列表中。", remaining);
        }
        return new UniGetUiWriteResult(
            UniGetUiVerificationStatus.Verified,
            $"单包升级并已回读核验：{displayName}（{match.Id}）已升级至 {installedVersion}（目标新版本 {expectedVersion}）；其他剩余 {remaining.Count} 项未动。",
            raw, null, remaining);
    }

    /// <summary>
    /// LEGACY bulk operation retained for service compatibility and existing service tests only.
    /// The original BCU dialog no longer exposes or calls this method; single-package upgrades must
    /// use <see cref="UpdatePackageAsync"/> after explicit per-item confirmation.
    /// </summary>
    public async Task<UniGetUiWriteResult> UpdateManagerAsync(
        string managerId,
        IReadOnlyCollection<string>? expectedUpdatedIds = null,
        int timeoutSeconds = DefaultUpdateTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupportedManagerId(managerId))
            return WriteFailed("不支持的 UniGetUI 管理器 ID。", string.Empty);
        if (timeoutSeconds is < 30 or > 7200)
            return WriteFailed("升级超时必须在 30–7200 秒之间。", string.Empty);

        var args = new List<string>
        {
            "package", "update-manager", "--manager", managerId, "--wait", "true",
            "--timeout", timeoutSeconds.ToString(CultureInfo.InvariantCulture)
        };
        var processTimeout = TimeSpan.FromSeconds(timeoutSeconds + 120);
        var run = await RunJsonAsync(args, processTimeout, cancellationToken).ConfigureAwait(false);
        if (!run.Success)
        {
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Failed,
                "UniGetUI 升级命令未成功完成：" + (run.Error ?? "未知错误"), run.RawOutput,
                run.Error, Array.Empty<UniGetUiPackageInfo>());
        }
        run.Dispose();

        var readBack = await GetUpdatesAsync(managerId, refresh: true, cancellationToken).ConfigureAwait(false);
        if (!readBack.Success || readBack.Data == null)
        {
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
                "UniGetUI 升级命令返回成功，但无法重新查询该管理器的可升级列表；结果未验证。",
                CombineRaw(run.RawOutput, readBack.RawOutput), readBack.Error ?? "无法回读更新列表。",
                Array.Empty<UniGetUiPackageInfo>());
        }

        var remaining = readBack.Data;
        var expected = expectedUpdatedIds?
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (expected is { Count: > 0 })
        {
            var still = remaining.Where(p => expected.Contains(p.Id)).ToList();
            if (still.Count == 0)
            {
                var note = remaining.Count == 0
                    ? "回读该管理器已无可用更新。"
                    : $"先前列出的目标已不再可升级；另有 {remaining.Count} 个其他可升级项。";
                return new UniGetUiWriteResult(UniGetUiVerificationStatus.Verified,
                    "UniGetUI 升级命令完成并已回读核验：" + note,
                    CombineRaw(run.RawOutput, readBack.RawOutput), null, remaining);
            }
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
                "UniGetUI 升级命令返回成功，但回读仍显示目标可升级：" + string.Join("、", still.Select(p => p.Id)) + "；结果未验证。",
                CombineRaw(run.RawOutput, readBack.RawOutput), "仍有目标可升级。", remaining);
        }

        if (remaining.Count == 0)
        {
            return new UniGetUiWriteResult(UniGetUiVerificationStatus.Verified,
                "UniGetUI 升级命令完成并已回读核验：该管理器已无可用更新。",
                CombineRaw(run.RawOutput, readBack.RawOutput), null, remaining);
        }
        return new UniGetUiWriteResult(UniGetUiVerificationStatus.Unverified,
            $"UniGetUI 升级命令返回成功，但回读仍有 {remaining.Count} 个可升级项；结果未验证。",
            CombineRaw(run.RawOutput, readBack.RawOutput), "回读仍存在可升级项。", remaining);
    }

    private static UniGetUiWriteResult WriteFailed(string error, string raw) =>
        new(UniGetUiVerificationStatus.Failed, error, raw, error, Array.Empty<UniGetUiPackageInfo>());

    private static bool MatchesPackage(UniGetUiPackageInfo package, string managerId, string packageId) =>
        string.Equals(package.Manager, managerId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(package.Id, packageId, StringComparison.OrdinalIgnoreCase);

    private static bool IsTimeoutLikeError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return false;
        return error.Contains("超时", StringComparison.Ordinal)
            || error.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || error.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || error.Contains("time limit", StringComparison.OrdinalIgnoreCase);
    }

    private static UniGetUiReadResult<T> ReadFail<T>(string? error, string raw) where T : class =>
        new(false, error ?? "UniGetUI 命令失败。", null, raw);

    private static string CombineRaw(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first)) return second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return Clip(first + "\r\n[回读]\r\n" + second);
    }

    private UniGetUiReadResult<IReadOnlyList<UniGetUiPackageInfo>> ParsePackages(JsonRun run, string arrayProperty)
    {
        if (!run.Success || run.Document == null)
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>(run.Error, run.RawOutput);
        using var doc = run.Document;
        if (!doc.RootElement.TryGetProperty(arrayProperty, out var array) || array.ValueKind != JsonValueKind.Array)
            return ReadFail<IReadOnlyList<UniGetUiPackageInfo>>($"UniGetUI 返回值缺少 {arrayProperty} 列表。", run.RawOutput);
        var packages = new List<UniGetUiPackageInfo>();
        foreach (var item in array.EnumerateArray())
        {
            packages.Add(new UniGetUiPackageInfo
            {
                Name = GetString(item, "name"),
                Id = GetString(item, "id"),
                Version = GetString(item, "version"),
                NewVersion = GetString(item, "newVersion"),
                Source = GetString(item, "source"),
                Manager = GetString(item, "manager"),
                IsUpgradable = GetBool(item, "isUpgradable"),
                SystemRestartPending = GetBool(item, "systemRestartPending")
            });
        }
        return new UniGetUiReadResult<IReadOnlyList<UniGetUiPackageInfo>>(true, null, packages, run.RawOutput);
    }

    private async Task<JsonRun> RunJsonAsync(
        IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            throw new OperationCanceledException(cancellationToken);
        ProcessOutput output;
        try
        {
            output = await _runner.RunAsync(CliExecutablePath, arguments, BundleDirectory, timeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AgentException ex) when (ex.Code == "PROCESS_TIMEOUT")
        {
            return JsonRun.Fail($"UniGetUI 命令超时（{Math.Round(timeout.TotalSeconds)} 秒）：未获得可验证结果。", string.Empty);
        }
        catch (Exception ex) when (ex is AgentException or Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return JsonRun.Fail("无法运行 UniGetUI 后端：" + ex.Message, string.Empty);
        }

        var raw = FormatRaw(output);
        if (output.ExitCode != 0)
        {
            var message = TryReadMessage(output.StdOut);
            return JsonRun.Fail("UniGetUI 命令失败（退出码 " + output.ExitCode + "）：" +
                                (message ?? Clip(output.StdErr).Trim()), raw);
        }
        if (string.IsNullOrWhiteSpace(output.StdOut))
            return JsonRun.Fail("UniGetUI 没有返回任何内容，结果无法验证。", raw);
        try
        {
            var document = JsonDocument.Parse(output.StdOut.Trim());
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                return JsonRun.Fail("UniGetUI 返回的不是 JSON 对象。", raw);
            }
            if (document.RootElement.TryGetProperty("status", out var status) &&
                (status.ValueKind != JsonValueKind.String ||
                 !string.Equals(status.GetString(), "success", StringComparison.OrdinalIgnoreCase)))
            {
                var message = GetString(document.RootElement, "message");
                document.Dispose();
                return JsonRun.Fail("UniGetUI 返回失败状态：" + (string.IsNullOrEmpty(message) ? "未知错误" : message), raw);
            }
            return new JsonRun(true, null, raw, output.StdOut, document);
        }
        catch (JsonException)
        {
            return JsonRun.Fail("UniGetUI 返回了无法解析的 JSON；结果无法验证。", raw);
        }
    }

    private static string FormatRaw(ProcessOutput output)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(output.StdOut)) sb.Append(output.StdOut.Trim());
        if (!string.IsNullOrWhiteSpace(output.StdErr))
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.Append("[stderr] ").Append(output.StdErr.Trim());
        }
        return Clip(sb.ToString());
    }

    private static string Clip(string? text, int max = 20000)
    {
        var value = text ?? string.Empty;
        return value.Length <= max ? value : value[..max] + "\r\n…（输出已截断）";
    }

    private static string GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool GetBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();

    private static string? TryReadMessage(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var message = GetString(doc.RootElement, "message");
            return string.IsNullOrWhiteSpace(message) ? null : message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryReadVersionFromInstallResponse(JsonDocument? document)
    {
        if (document == null || document.RootElement.ValueKind != JsonValueKind.Object) return null;
        var root = document.RootElement;
        var direct = GetString(root, "version");
        if (!string.IsNullOrEmpty(direct)) return direct;
        if (root.TryGetProperty("package", out var package) && package.ValueKind == JsonValueKind.Object)
        {
            var nested = GetString(package, "version");
            if (!string.IsNullOrEmpty(nested)) return nested;
        }
        return null;
    }

    private sealed class JsonRun : IDisposable
    {
        public bool Success { get; }
        public string? Error { get; }
        public string RawOutput { get; }
        public string StdOut { get; }
        public JsonDocument? Document { get; }

        public JsonRun(bool success, string? error, string rawOutput, string stdOut, JsonDocument? document)
        {
            Success = success; Error = error; RawOutput = rawOutput; StdOut = stdOut; Document = document;
        }

        public static JsonRun Fail(string error, string raw) => new(false, error, raw, string.Empty, null);
        public void Dispose() => Document?.Dispose();
    }
}
