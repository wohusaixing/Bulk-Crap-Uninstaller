/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Shared;

namespace BCU_agent.Gui;

/// <summary>
/// Single place for the normal-privilege workbench's user-facing Chinese copy and for display
/// translations of shared/host status values. Technical product names and raw evidence values
/// (Winget, GitHub, Scoop, SHA256, URLs, signer subjects, exception text) are kept verbatim.
/// </summary>
public static class UiText
{
    public const string FontFamilyName = "Microsoft YaHei UI";
    public const string AppTitle = "BCU Agent 软件管理工作台";

    public const string TabInstalled = "已安装软件";
    public const string TabWinget = "Winget 发现与预览";
    public const string TabInstaller = "已验证安装包";
    public const string TabHost = "宿主、结果与恢复";

    public const string SearchLabel = "搜索软件：";
    public const string SearchPlaceholder = "按名称、发布者或安装位置筛选";
    public const string RefreshInventory = "刷新软件清单";
    public const string PreviewUninstall = "预览卸载（不执行）";
    public const string CheckGitHub = "检查 GitHub 更新（只读）";
    public const string CheckScoop = "检查 Scoop 更新（只读）";
    public const string RunUninstall = "受保护卸载…";
    public const string RefreshHostState = "刷新宿主状态";
    public const string GitHubAssetLabel = "GitHub 发布资产：";
    public const string RunGitHubUpgrade = "受保护 GitHub 升级…";
    public const string NoApplicationSelected = "尚未选择应用";
    public const string HostStateChecking = "宿主状态：正在检查…";
    public const string HostStateReady = "宿主状态：已就绪（签名有效）";
    public const string HostStateNotReady = "宿主状态：未就绪";

    public const string ColumnName = "名称";
    public const string ColumnVersion = "版本";
    public const string ColumnPublisher = "发布者";
    public const string ColumnUninstallKind = "卸载类型";

    public const string InstalledListTitle = "已安装软件列表";
    public const string InstalledDetailsTitle = "应用详情";
    public const string DetailsPlaceholder =
        "请在左侧列表中选择一个应用以查看已记录的证据。\r\n\r\n预览与受保护执行彼此分离；本工作台进程自身不会移除软件。";

    public const string Unknown = "未知";
    public const string None = "无";
    public const string Yes = "是";
    public const string No = "否";

    public const string WingetSourceLabel = "已注册源：";
    public const string WingetReloadSources = "刷新已注册源（只读）";
    public const string WingetQueryLabel = "搜索关键词：";
    public const string WingetSearch = "搜索 Winget（只读）";
    public const string WingetExactIdLabel = "精确包 ID：";
    public const string WingetPreview = "生成安装预览（不执行）";
    public const string WingetTargetLabel = "显式升级目标版本：";
    public const string WingetSourceSection = "1. Winget 来源选择与只读搜索";
    public const string WingetActionSection = "2. 精确包 ID、安装预览与受保护操作";
    public const string WingetRunInstall = "受保护 Winget 安装…";
    public const string WingetRunUninstall = "受保护 Winget 卸载…";
    public const string WingetRunUpgrade = "受保护 Winget 升级…";
    public const string WingetEvidenceSection = "Winget 证据与预览输出（只读）";
    public const string WingetSourceHint =
        "允许任意已注册源（包括自定义或第三方源）。来源元数据、多个安装器以及缺少 SHA256 的风险会在预览和宿主确认窗口中明确展示。";
    public const string WingetActionHint =
        "安装必须先取得精确版本预览；卸载由宿主解析当前已装版本；升级必须输入明确目标版本，宿主会确认“当前版本 → 目标版本”并核验结果。界面从不直接调用 Winget。";

    public const string InstallerSourceSection = "1. 安装包地址、来源与预期哈希";
    public const string InstallerActionSection = "2. 下载检验、安装预览与受保护安装";
    public const string InstallerEvidenceSection = "检验证据与预览输出（只读）";
    public const string InstallerUrlLabel = "HTTPS 安装包 URL：";
    public const string InstallerUrlPlaceholder = "例如 https://github.com/… 或厂商官方下载地址";
    public const string InstallerSourceKindLabel = "来源类型：";
    public const string InstallerShaLabel = "预期 SHA256（可选）：";
    public const string InstallerShaPlaceholder = "可选：64 位十六进制 SHA256";
    public const string InstallerInspect = "下载并仅检验";
    public const string InstallerPreview = "生成安装预览";
    public const string InstallerRun = "受保护安装…";
    public const string InstallerHint =
        "“下载并仅检验”只把文件保存到普通用户隔离区并记录证据，绝不执行。只有签名有效、来源与 URL 匹配且宿主确认后，才可能通过受保护宿主安装；预览不是执行许可。";

    public const string HostStateTitle = "受保护宿主状态";
    public const string HostRefreshResults = "刷新宿主状态与结果";
    public const string HostResultsPollingHint = "仅显示结果投影，不是批准；每 2 秒自动刷新，过期结果不会被当作新请求的完成。";
    public const string HostResultsTab = "结果与状态";
    public const string HostReviewTab = "审计与备份";
    public const string HostResultsPlaceholder = "正在读取仅用于显示的宿主结果投影…";
    public const string HostReviewPlaceholder =
        "尚未载入审计或备份显示副本。请先刷新，再通过 UAC 使用受保护宿主命令。显示副本不是权威记录，也绝不是执行许可。";
    public const string HostExportAudit = "导出受保护审计…";
    public const string HostListBackups = "列出受保护备份…";
    public const string HostBackupLabel = "备份：";
    public const string HostRestoreBackup = "恢复所选备份…";
    public const string HostReviewHint =
        "审计/备份视图是宿主写入、当前用户可修改的显示副本，不是批准。恢复前宿主会重新校验备份身份与目标位置并再次确认，宿主不会自动重启或清理；本界面从不直接改文件或注册表。需要已部署且签名有效的宿主，并由你响应 UAC。";

    public static bool IsChineseCopy(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var ch in text)
            if (ch >= '\u4e00' && ch <= '\u9fff') return true;
        return false;
    }

    public static string DescribeUninstallerKind(string? kind) => kind switch
    {
        null or "" => Unknown,
        "Msiexec" => "MSI",
        "InnoSetup" => "Inno Setup",
        "Nsis" => "NSIS",
        "InstallShield" => "InstallShield",
        "SdbInst" => "SdbInst",
        "WindowsFeature" => "Windows 功能",
        "StoreApp" => "Store/MSIX 应用",
        "Steam" => "Steam",
        "Oculus" => "Oculus",
        "Chocolatey" => "Chocolatey",
        "PowerShell" => "PowerShell",
        "SimpleDelete" => "仅删除文件",
        "WindowsUpdate" => "Windows 更新",
        "Unknown" or "unknown" => "其他/未知",
        _ => kind
    };

    public static string DescribeHostStatus(string? status) => status switch
    {
        null or "" => Unknown,
        "Verified" => "已验证（Verified）",
        "Partial" => "部分完成（Partial）",
        "Failed" => "失败（Failed）",
        "Unverified" => "未验证（Unverified）",
        "Rejected" => "已拒绝（Rejected）",
        "Cancelled" => "已取消（Cancelled）",
        "Busy" => "宿主忙（Busy）",
        "Interrupted" => "被中断（Interrupted）",
        "Unsupported" => "不支持（Unsupported）",
        _ => status
    };

    public static string DescribeHostAction(string? action) => action switch
    {
        null or "" => Unknown,
        "Uninstall" => "卸载（Uninstall）",
        "InstallFile" => "文件安装（InstallFile）",
        "InstallWinget" => "Winget 安装（InstallWinget）",
        "UninstallWinget" => "Winget 卸载（UninstallWinget）",
        "UpgradeWinget" => "Winget 升级（UpgradeWinget）",
        "UpgradeGithub" => "GitHub 升级（UpgradeGithub）",
        "CleanupFiles" => "文件清理（CleanupFiles）",
        "RestoreBackup" => "恢复备份（RestoreBackup）",
        _ => action
    };

    public static string DescribeCleanupStatus(string? status) => status switch
    {
        null or "" => Unknown,
        "Completed" => "已完成（Completed）",
        "Partial" => "部分完成（Partial）",
        "Failed" => "失败（Failed）",
        "Rejected" => "已拒绝（Rejected）",
        "Cancelled" => "已取消（Cancelled）",
        _ => status
    };

    public static string DescribeCleanupOutcome(string? outcome) => outcome switch
    {
        null or "" => Unknown,
        "Quarantined" => "已隔离（Quarantined）",
        "Restored" => "已恢复（Restored）",
        "Skipped" => "已跳过（Skipped）",
        "Failed" => "失败（Failed）",
        _ => outcome
    };

    public static string DescribeCleanupKind(string? kind) => kind switch
    {
        "File" => "文件",
        "Directory" => "目录",
        "RegistryKey" => "注册表项",
        "RegistryValue" => "注册表值",
        _ => kind ?? Unknown
    };

    public static string DescribeFactLabel(string? label) => label switch
    {
        null or "" => "字段",
        "Application" => "应用",
        "Package" => "软件包",
        "Installed version" => "已安装版本",
        "Target version" => "目标版本",
        "Source" => "来源",
        "Backup id" => "备份 ID",
        "Type" => "类型",
        "Recorded original target" => "原目标位置",
        "Backup status" => "备份状态",
        "Restore" => "恢复",
        "Installer file" => "安装包文件",
        "Source URL" => "来源 URL",
        "Final URL" => "最终 URL",
        "Size (bytes)" => "大小（字节）",
        "SHA256" => "SHA256",
        "Authenticode" => "Authenticode 签名",
        _ => label
    };

    public static string DescribeFactValue(string? value) => value switch
    {
        "Eligible; host revalidates original location and backup identity." => "可恢复；宿主会重新校验原位置与备份身份。",
        "Not restorable in this state." => "当前状态不可恢复。",
        _ => value ?? string.Empty
    };

    public static string DescribeHostUnavailable(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "当前不可用。";
        if (reason.StartsWith("The result projection could not be read: ", StringComparison.Ordinal))
            return "无法读取结果投影：" + reason["The result projection could not be read: ".Length..];
        return reason switch
        {
            "No host result projection is available yet." => "尚无宿主结果投影。",
            "The result projection is empty or unreadable." => "结果投影为空或无法读取。",
            "The result projection uses a newer schema; update the workbench to read it." => "结果投影使用了更新的架构版本；请更新工作台后再读取。",
            "The result projection schema is not supported." => "不支持该结果投影架构版本。",
            "The result projection is missing required fields or contains invalid values." => "结果投影缺少必填字段或包含无效值。",
            "The result projection JSON is malformed and was ignored." => "结果投影 JSON 格式损坏，已忽略。",
            _ => reason
        };
    }

    public static string DescribeReviewUnavailable(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "当前不可用。";
        return reason switch
        {
            "No display copy is available yet." => "尚无显示副本。",
            "The display copy is empty." => "显示副本为空。",
            "Audit view schema is not supported." => "不支持该审计视图架构版本。",
            "Backup list schema is not supported." => "不支持该备份列表架构版本。",
            "The display copy is missing required fields." => "显示副本缺少必填字段。",
            "The display copy is unreadable or corrupt." => "显示副本无法读取或已损坏。",
            _ => reason
        };
    }

    public static string DescribeSourceKind(string? kind) => kind switch
    {
        "github" => "GitHub（github）",
        "vendor" => "厂商官网（vendor）",
        null or "" => Unknown,
        _ => kind
    };

    public static string DescribeSignatureStatus(string? status) => status switch
    {
        "valid" => "签名有效（valid）",
        "invalid" => "签名无效（invalid）",
        "unsigned" => "未签名（unsigned）",
        "unknown" => "签名状态未知（unknown）",
        null or "" => Unknown,
        _ => status
    };

    public static string DescribeTrustDecision(string? decision) => decision switch
    {
        "accepted-valid-signature" => "已接受：发布者签名有效",
        "accepted-integrity-pin" => "已接受：以预期 SHA256 固定完整性（签名缺失或未验证）",
        "needs-explicit-approval" => "需要用户显式接受未签名/无固定值风险",
        "rejected-invalid-signature" => "已拒绝：发布者签名无效",
        null or "" => Unknown,
        _ => decision
    };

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

    /// <summary>
    /// Localizes the human-facing frame and common shared-plan lines while leaving raw Winget or
    /// inventory evidence values untouched. Unknown lines are kept verbatim as evidence.
    /// </summary>
    public static string FormatPlanText(ActionPlan plan)
    {
        var lines = new List<string>
        {
            "仅预览，不执行 — " + plan.Summary,
            "计划 ID：" + plan.Id,
            string.Empty
        };
        foreach (var raw in plan.PreviewLines)
        {
            var line = raw;
            if (line.StartsWith("Winget ID: ", StringComparison.Ordinal)) line = "Winget 包 ID：" + line["Winget ID: ".Length..];
            else if (line.StartsWith("Source: ", StringComparison.Ordinal)) line = "来源：" + line["Source: ".Length..];
            else if (line.StartsWith("Version: ", StringComparison.Ordinal)) line = "版本：" + line["Version: ".Length..];
            else if (line.StartsWith("Scope: ", StringComparison.Ordinal)) line = "作用域：" + line["Scope: ".Length..];
            else if (line.StartsWith("Quiet preference recorded for preview: ", StringComparison.Ordinal))
                line = "仅为预览记录静默偏好：" + line["Quiet preference recorded for preview: ".Length..];
            else if (line.StartsWith("Installer: ", StringComparison.Ordinal)) line = "安装包：" + line["Installer: ".Length..];
            else if (line.StartsWith("Final download URL: ", StringComparison.Ordinal)) line = "最终下载 URL：" + line["Final download URL: ".Length..];
            else if (line.StartsWith("Publisher metadata: ", StringComparison.Ordinal)) line = "发布者元数据：" + line["Publisher metadata: ".Length..];
            else if (line.StartsWith("Signature: ", StringComparison.Ordinal)) line = "签名：" + line["Signature: ".Length..];
            else if (line.StartsWith("Trust evidence: ", StringComparison.Ordinal)) line = "信任证据：" + line["Trust evidence: ".Length..];
            else if (line.StartsWith("Run mode: ", StringComparison.Ordinal)) line = "运行方式：" + line["Run mode: ".Length..];
            else if (line == "PREVIEW ONLY: no agreement is accepted and no package is installed by this build.")
                line = "仅预览：不接受任何协议，本构建不会安装任何软件包。";
            else if (line == "PREVIEW ONLY: this build has no executor; nothing will be installed by this command.")
                line = "仅预览：本构建没有执行器，此命令不会安装任何内容。";
            else if (line == "PREVIEW ONLY: this build has no executor; nothing will be uninstalled by this command.")
                line = "仅预览：本构建没有执行器，此命令不会卸载任何内容。";
            else if (line == "Custom Winget source: only its name was syntactically validated; this build does NOT verify the source repository's identity or trust.")
                line = "自定义 Winget 源：仅校验了名称语法；本构建不验证源仓库的身份或信任。";
            else if (line == "Unsigned risk acknowledged for this plan preview only.")
                line = "仅在本预览计划中记录了未签名风险接受，不代表执行授权。";
            else if (line == "No unsigned-risk acceptance is recorded.")
                line = "未记录任何未签名风险接受。";
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                line = line.Replace("publisher unknown", "发布者未知").Replace("location unknown", "安装位置未知");
            else if (line.StartsWith("  - ", StringComparison.Ordinal))
                line = "  - " + line[4..];
            lines.Add(line);
        }
        lines.Add(string.Empty);
        lines.Add("仅预览：当前构建没有执行器，不会安装、卸载或删除任何内容。实际变更只能由已部署且签名有效的独立受保护宿主，在重新核验并取得用户确认后执行。");
        return string.Join(Environment.NewLine, lines);
    }
}
