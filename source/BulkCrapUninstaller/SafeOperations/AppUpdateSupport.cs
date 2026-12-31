/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BCU_agent;
using BCU_agent.Shared;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Self-contained Chinese presentation for the original-BCU read-only application update dialog.
/// It only formats Shared read-only evidence and never downloads, executes or builds a download URL.
/// </summary>
public static class OriginalUpdateText
{
    public const string Unknown = "未知";

    public static string DescribeAppSummary(AppRecord? app)
    {
        if (app == null)
            return "未提供有效应用，无法检查更新。";
        // A single wrapping header line keeps name, version and publisher visible without a cramped
        // scrollable box. The read-only nature of the dialog is stated in the footer and check hints.
        return "名称：" + (string.IsNullOrWhiteSpace(app.DisplayName) ? "未命名软件" : app.DisplayName.Trim())
            + "    版本：" + (string.IsNullOrWhiteSpace(app.DisplayVersion) ? Unknown : app.DisplayVersion.Trim())
            + "    发布者：" + (string.IsNullOrWhiteSpace(app.Publisher) ? Unknown : app.Publisher.Trim());
    }

    public static string DescribeGitHubStatus(GitHubUpdateStatus status) => status switch
    {
        GitHubUpdateStatus.UpdateAvailable => "发现可用更新（UpdateAvailable）",
        GitHubUpdateStatus.UpToDate => "已是最新（UpToDate）",
        _ => "未知（Unknown）"
    };

    public static string DescribeScoopStatus(ScoopUpdateStatus status) => status switch
    {
        ScoopUpdateStatus.UpdateAvailable => "发现可用更新（UpdateAvailable）",
        ScoopUpdateStatus.UpToDate => "已是最新（UpToDate）",
        _ => "未知（Unknown）"
    };

    public static string DescribeGitHubReason(GitHubUpdateStatus status, string? rawReason)
    {
        if (status == GitHubUpdateStatus.UpdateAvailable) return "GitHub 最新稳定版发布标签的版本高于已安装版本。";
        if (status == GitHubUpdateStatus.UpToDate) return "已安装版本等于或高于 GitHub 最新稳定版发布标签。";
        if (string.IsNullOrWhiteSpace(rawReason)) return "GitHub 更新检查未得出可靠结论。";
        if (rawReason.StartsWith("GitHub API returned HTTP ", StringComparison.Ordinal))
        {
            var rest = rawReason["GitHub API returned HTTP ".Length..];
            var semi = rest.IndexOf(';');
            return "GitHub API 返回 HTTP " + (semi >= 0 ? rest[..semi] : rest) + "；只读检查不跟随重定向。";
        }
        if (rawReason.StartsWith("GitHub API request failed (", StringComparison.Ordinal))
            return "GitHub API 请求失败：" + rawReason["GitHub API request failed (".Length..].TrimEnd(')') + "。";
        return rawReason switch
        {
            "No explicit GitHub repository-root mapping in app metadata (name guessing is not allowed)." => "应用元数据中没有明确的 GitHub 仓库根映射；不允许根据名称猜测。",
            "Installed version is missing." => "缺少已安装版本，无法比较。",
            "Installed version is not a reliably comparable numeric release version." => "已安装版本不是可可靠比较的数字发布版本。",
            "GitHub API returned 403 (rate limit or access forbidden)." => "GitHub API 返回 403（触发限流或禁止访问）。",
            "GitHub API returned 404 (repository or release not found)." => "GitHub API 返回 404（仓库或发布不存在）。",
            "GitHub API response exceeded the read-only size limit." => "GitHub API 响应超过只读大小上限。",
            "GitHub API returned a non-object JSON response." => "GitHub API 返回的不是 JSON 对象。",
            "Latest release is marked draft; no update conclusion." => "最新发布被标记为草稿，不能得出更新结论。",
            "Latest release is marked prerelease; no stable update conclusion." => "最新发布被标记为预发布，不能得出稳定版更新结论。",
            "GitHub release JSON has no tag_name." => "GitHub 发布 JSON 缺少 tag_name。",
            "Latest release tag or installed version is not reliably comparable." => "最新发布标签或已安装版本无法可靠比较。",
            "The GitHub update check was cancelled." => "GitHub 更新检查已取消。",
            "The GitHub update check timed out." => "GitHub 更新检查超时。",
            "GitHub API returned malformed or unexpected JSON." => "GitHub API 返回了损坏或非预期的 JSON。",
            "The GitHub API response could not be read." => "无法读取 GitHub API 响应。",
            "The GitHub update check returned an unknown result." => "GitHub 更新检查返回未知结果。",
            _ => "GitHub 更新检查未得出可靠结论（技术详情：" + rawReason + "）。"
        };
    }

    public static string DescribeScoopReason(ScoopUpdateStatus status, string? rawReason, string? installed, string? available, string? bucket)
    {
        if (status == ScoopUpdateStatus.UpdateAvailable)
            return $"Scoop 桶 “{bucket ?? Unknown}” 报告的版本 {available ?? Unknown} 高于已安装版本 {installed ?? Unknown}。";
        if (status == ScoopUpdateStatus.UpToDate)
            return $"已安装版本 {installed ?? Unknown} 等于或高于 Scoop 桶 “{bucket ?? Unknown}” 报告的版本 {available ?? Unknown}。";
        if (string.IsNullOrWhiteSpace(rawReason)) return "本地 Scoop 元数据不足、存在歧义或无法可靠比较。";
        if (rawReason.StartsWith("Bucket '", StringComparison.Ordinal))
            return rawReason.Contains("is newer than", StringComparison.Ordinal) ? "Scoop 桶清单报告的版本高于已安装版本。" : "已安装版本等于或新于 Scoop 桶清单版本。";
        return rawReason switch
        {
            "Configured Scoop root is empty." => "配置的 Scoop 根目录为空。",
            "Configured Scoop root is not an absolute directory path." => "配置的 Scoop 根目录不是绝对目录路径。",
            "SCOOP is set but is not an absolute directory path." => "环境变量 SCOOP 已设置，但不是绝对目录路径。",
            "Scoop root is unavailable: SCOOP and USERPROFILE are not usable." => "Scoop 根目录不可用：SCOOP 与 USERPROFILE 均不可用。",
            "Scoop root is unavailable." => "Scoop 根目录不可用。",
            "The application has no recorded install location; Scoop app mapping cannot be inferred from its name." => "应用没有记录安装位置，不能从显示名称推断 Scoop 映射。",
            "The application install location is not an absolute path." => "应用安装位置不是绝对路径。",
            "The application install location is not a valid path." => "应用安装位置不是有效路径。",
            "The application install location is not under <Scoop root>\\apps\\<app>; no mapping is guessed from the display name." => "应用安装位置不在 Scoop 根目录下的 apps\\<应用名> 目录中，不从显示名称猜测映射。",
            "The application install location does not identify a single app directory." => "应用安装位置无法确定唯一的 Scoop 应用目录。",
            "The Scoop app directory name is not a single safe path segment." => "Scoop 应用目录名不是安全的单级路径片段。",
            "Scoop root directory does not exist." => "Scoop 根目录不存在。",
            "Installed Scoop version metadata is missing: neither manifest.json nor a supported version fallback was found." => "缺少已安装 Scoop 版本元数据：未找到 manifest.json 或受支持的版本回退文件。",
            _ => "本地 Scoop 元数据不足、存在歧义或无法可靠比较（技术详情：" + rawReason + "）。"
        };
    }

    public static string DescribeGitHubUpdate(AppRecord? app, GitHubUpdateResult? result)
    {
        var lines = new List<string> { "GitHub 发布更新检查 — 只读证据" };
        if (app == null)
        {
            lines.Add("未提供有效应用，无法检查 GitHub 更新。");
            return string.Join(Environment.NewLine, lines);
        }
        if (result == null)
        {
            lines.Add("应用：" + app.DisplayName);
            lines.Add(GitHubUpdateService.TryMapRepository(app, out var initialRepo)
                ? "尚未执行检查。应用明确映射到 GitHub 仓库：" + initialRepo.Owner + "/" + initialRepo.Repository + "；将只读查询官方 Releases API。"
                : "尚未执行检查。应用元数据没有明确映射到 GitHub 仓库根；不会猜测仓库，也不会请求网络。");
            return string.Join(Environment.NewLine, lines);
        }

        // Put the actionable status/version/repository summary and digest warning in the first
        // visible lines so they are readable even when detailed asset prose below needs scrolling.
        lines.Add("状态：" + DescribeGitHubStatus(result.Status));
        var installedLabel = result.InstalledVersion ?? app.DisplayVersion ?? Unknown;
        var latestLabel = string.IsNullOrWhiteSpace(result.LatestVersion) ? Unknown : result.LatestVersion;
        lines.Add("版本：当前 " + installedLabel + " → 最新发布 " + latestLabel);
        var repoLabel = result.Repository != null ? result.Repository.Owner + "/" + result.Repository.Repository : "未映射";
        var appLabel = string.IsNullOrWhiteSpace(app.DisplayName) ? "未命名软件" : app.DisplayName;
        lines.Add("仓库：" + repoLabel + "    应用：" + appLabel);
        var assets = result.Assets ?? Array.Empty<GitHubReleaseAsset>();
        if (result.Status == GitHubUpdateStatus.UpdateAvailable)
        {
            var missingDigest = assets.Where(x => x != null && OriginalGitHubUpdatePolicy.IsInstallerAssetName(x.Name) && string.IsNullOrWhiteSpace(x.DigestSha256))
                .Select(x => x.Name).Distinct(StringComparer.Ordinal).ToList();
            if (missingDigest.Count > 0)
                lines.Add("资产核验：" + string.Join("、", missingDigest)
                    + " 未提供发布者 SHA256 摘要（缺失风险）；宿主须重查 release、下载到保护暂存区，核对实际 SHA256 与有效签名并自行确认。");
            else if (assets.Any(x => x != null && OriginalGitHubUpdatePolicy.IsInstallerAssetName(x.Name)))
                lines.Add("资产核验：宿主须重查 release、下载到保护暂存区，比对发布者摘要与实际 SHA256、有效签名并自行确认。");
        }
        lines.Add("说明：" + DescribeGitHubReason(result.Status, result.Reason));
        if (!string.IsNullOrWhiteSpace(result.ReleaseName)) lines.Add("发布名称：" + result.ReleaseName);
        if (result.PublishedAtUtc.HasValue)
            lines.Add("发布时间：" + result.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "（本地时间）");
        if (!string.IsNullOrWhiteSpace(result.ReleaseUrl)) lines.Add("发布页面：" + result.ReleaseUrl);
        if (result.IsPrerelease == true) lines.Add("该发布被标记为预发布，不据此得出稳定版更新结论。");
        if (result.IsDraft == true) lines.Add("该发布被标记为草稿，不据此得出更新结论。");
        lines.Add(string.Empty);
        lines.Add("GitHub 报告的发布资产（共 " + assets.Count + " 个）— 此处仅为证据；本对话框尚未下载或验证这些资产：");
        if (assets.Count == 0) lines.Add("  （未报告任何资产）");
        foreach (var asset in assets)
        {
            lines.Add("  - " + asset.Name + "（" + asset.Size.ToString("N0", CultureInfo.InvariantCulture) + " 字节）");
            lines.Add("    GitHub 报告摘要：" + (asset.DigestSha256 ?? "未提供发布者 SHA256 摘要（缺失风险）"));
            lines.Add("    下载地址（只展示，不访问）：" + asset.DownloadUrl);
        }
        lines.Add(string.Empty);
        lines.Add("没有下载、安装、升级或清理任何内容。");
        lines.Add("这是使用 GitHub 公共 API 的只读更新检查，不带任何凭据。它不能证明已安装应用来自该仓库，也不验证发布二进制文件，更不会产生执行许可。");
        lines.Add("受保护升级必须由宿主重新查询 release、下载到受保护暂存区、核对实际 SHA256 与有效签名并自行确认；本对话框从不下载或执行资产。");
        return string.Join(Environment.NewLine, lines);
    }

    public static string DescribeScoopUpdate(AppRecord? app, ScoopUpdateResult? result)
    {
        var lines = new List<string> { "Scoop 更新检查 — 只读本地证据" };
        if (app == null)
        {
            lines.Add("未提供有效应用，无法检查 Scoop 更新。");
            return string.Join(Environment.NewLine, lines);
        }
        if (result == null)
        {
            lines.Add("应用：" + app.DisplayName);
            lines.Add("尚未执行检查。仅当安装位置明确位于 Scoop 根目录的 apps\\<应用名> 下时才会读取本地清单；Scoop 实际升级尚未实现，也不提供升级按钮。");
            return string.Join(Environment.NewLine, lines);
        }
        lines.Add("状态：" + DescribeScoopStatus(result.Status));
        lines.Add("当前已安装版本：" + (result.InstalledVersion ?? app.DisplayVersion ?? Unknown));
        lines.Add("本地桶清单可用版本：" + (result.AvailableVersion ?? Unknown));
        lines.Add("应用：" + (string.IsNullOrWhiteSpace(app.DisplayName) ? "未命名软件" : app.DisplayName));
        lines.Add("说明：" + DescribeScoopReason(result.Status, result.Reason, result.InstalledVersion, result.AvailableVersion, result.Bucket));
        lines.Add("Scoop 应用名：" + (result.AppName ?? Unknown));
        lines.Add("Scoop 根目录：" + (result.ScoopRoot ?? Unknown));
        lines.Add("桶（bucket）：" + (result.Bucket ?? Unknown));
        lines.Add("已安装元数据文件：" + (result.InstalledManifestPath ?? "未找到"));
        lines.Add("可用桶清单文件：" + (result.AvailableManifestPath ?? "未找到"));
        if (!string.IsNullOrWhiteSpace(result.Reason)) lines.Add("共享服务原始原因：" + result.Reason);
        lines.Add(string.Empty);
        lines.Add("未调用 Scoop 或 PowerShell，没有下载、安装、升级或写任何文件。");
        lines.Add("仅只读本地元数据，不从显示名称或版本猜测映射。Scoop 实际升级尚未实现，本对话框不提供 Scoop 升级按钮，也不会运行 scoop 命令。");
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>
/// Pure read-only check and protected-upgrade eligibility for the selected application. It reuses
/// Shared repository mapping and strict HostLaunchPolicy argument validation; it never downloads,
/// opens a URL or starts any process.
/// </summary>
public static class OriginalGitHubUpdatePolicy
{
    public static bool CanCheck(GitHubUpdateService? service, AppRecord? app, bool busy, out string reason)
    {
        if (busy)
        {
            reason = "正在检查更新，请稍候。";
            return false;
        }
        if (service == null)
        {
            reason = "GitHub 更新检查服务不可用。";
            return false;
        }
        if (app == null)
        {
            reason = "未提供有效应用，无法检查 GitHub 更新。";
            return false;
        }
        if (!GitHubUpdateService.TryMapRepository(app, out var repository))
        {
            reason = "应用元数据没有明确映射到 GitHub 仓库根；不会根据名称猜测，也不会请求网络。";
            return false;
        }
        reason = "将只读查询 GitHub 仓库 " + repository.Owner + "/" + repository.Repository + " 的最新稳定发布；不会下载或执行任何文件。";
        return true;
    }

    /// <summary>Preferred asset is the first .msi/.exe; otherwise the first reported asset (which cannot be upgraded).</summary>
    public static string PreferredAssetName(IReadOnlyList<GitHubReleaseAsset>? assets)
    {
        if (assets == null || assets.Count == 0) return string.Empty;
        var preferred = assets.FirstOrDefault(x => IsInstallerAssetName(x?.Name));
        return (preferred ?? assets[0])?.Name ?? string.Empty;
    }

    public static bool IsInstallerAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && (name!.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    public static bool TryBuildArguments(
        AppRecord? app,
        string? checkedAppId,
        GitHubUpdateResult? result,
        string? selectedAssetName,
        out string arguments,
        out string reason)
    {
        arguments = string.Empty;
        if (app == null)
        {
            reason = "未提供有效应用，不能准备受保护 GitHub 升级。";
            return false;
        }
        if (result == null || !string.Equals(checkedAppId, app.Id, StringComparison.Ordinal))
        {
            reason = "请先对当前应用执行只读 GitHub 更新检查。";
            return false;
        }
        if (result.Status != GitHubUpdateStatus.UpdateAvailable)
        {
            reason = result.Status == GitHubUpdateStatus.UpToDate
                ? "最近一次 GitHub 检查显示已安装版本就是最新版本。"
                : "最近一次 GitHub 检查结果为“未知”，无法准备受保护升级。";
            return false;
        }
        if (!GitHubUpdateService.TryMapRepository(app, out var mapped) || !SameRepository(mapped, result.Repository))
        {
            reason = "更新结果对应的仓库与当前应用明确映射的 GitHub 仓库不一致。";
            return false;
        }
        var installed = result.InstalledVersion ?? app.DisplayVersion;
        if (!GitHubReleaseVersion.TryCompare(result.LatestVersion, installed, out var comparison) || comparison <= 0)
        {
            reason = "报告的发布标签无法可靠判断为高于已安装版本的新版本。";
            return false;
        }
        var assets = result.Assets ?? Array.Empty<GitHubReleaseAsset>();
        if (assets.Count == 0)
        {
            reason = "该发布没有报告任何资产，无法选择受保护升级资产。";
            return false;
        }
        if (string.IsNullOrWhiteSpace(selectedAssetName))
        {
            reason = "请选择一个文件名以 .msi 或 .exe 结尾的发布资产。";
            return false;
        }
        var matches = assets.Where(x => x != null && string.Equals(x.Name, selectedAssetName, StringComparison.Ordinal)).ToList();
        if (matches.Count != 1)
        {
            reason = matches.Count == 0
                ? "所选资产不在本次 GitHub 发布检查结果中。"
                : "该发布报告了多个同名资产；请选择具有唯一资产的发布版本。";
            return false;
        }
        var asset = matches[0];
        if (!IsInstallerAssetName(asset.Name))
        {
            reason = "此受保护升级路径只能选择 .msi 或 .exe 发布资产。";
            return false;
        }
        if (!HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app.Id, mapped.Owner + "/" + mapped.Repository, result.LatestVersion, asset.Name, out arguments))
        {
            reason = "应用 ID、仓库、发布标签或资产文件名未通过宿主启动策略校验。";
            return false;
        }
        reason = asset.DigestSha256 == null
            ? "未提供发布者摘要；宿主会重查 release、下载到保护暂存区、核对实际 SHA256 与有效签名并自行确认。"
            : "宿主会重查 release、下载到保护暂存区，比对 GitHub 摘要、实际 SHA256 与有效签名并自行确认。";
        return true;
    }

    private static bool SameRepository(GitHubRepositoryMapping mapped, GitHubRepositoryMapping? reported) =>
        reported != null
        && string.Equals(mapped.Owner, reported.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(mapped.Repository, reported.Repository, StringComparison.OrdinalIgnoreCase);
}

public static class OriginalScoopUpdatePolicy
{
    public static bool CanCheck(ScoopUpdateService? service, AppRecord? app, bool busy, out string reason)
    {
        if (busy)
        {
            reason = "另一个操作正在进行，请稍候。";
            return false;
        }
        if (service == null)
        {
            reason = "Scoop 更新检查服务不可用。";
            return false;
        }
        if (app == null)
        {
            reason = "未提供有效应用，无法检查 Scoop 更新。";
            return false;
        }
        if (!service.TryMapApp(app, out var appName, out _))
        {
            reason = service.Root == null
                ? "未找到可用的 Scoop 根目录（未配置或路径无效）。"
                : "所选应用的安装位置不在 Scoop 根目录的 apps\\<应用名> 布局下，不能从名称猜测映射。";
            return false;
        }
        reason = "所选应用映射到 Scoop 应用“" + appName + "”（根目录：" + service.Root + "）；仅读取本地元数据，不调用 Scoop/PowerShell，也不提供实际升级。";
        return true;
    }
}
