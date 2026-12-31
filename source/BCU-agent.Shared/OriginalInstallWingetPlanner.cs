/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Globalization;
using System.Text.RegularExpressions;
using BCU_agent;

namespace BCU_agent.Shared;

/// <summary>Pure result of deciding whether one original-BCU dialog action may submit a host intent.</summary>
public sealed record OriginalInstallGate(bool Allowed, string Arguments, string Reason);

/// <summary>
/// Pure submission gates for the original BCU "Install and Winget" dialog. This type only reads
/// values and constructs high-level host arguments through HostLaunchPolicy; it never downloads,
/// starts processes, calls Winget mutations, installs, uninstalls, upgrades or deletes anything.
/// </summary>
public static class OriginalInstallWingetPolicy
{
    private static readonly Regex Sha256Pattern = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

    public const string HostReadyStatus = "受保护宿主：已就绪（签名有效）";
    public const string HostNotReadyStatus = "受保护宿主：未就绪";

    public static string NormalizeSourceKind(string? sourceKind) =>
        (sourceKind ?? string.Empty).Trim().ToLowerInvariant();

    public static string DescribeHostStatus(HostReadiness? host)
    {
        if (host == null) return "受保护宿主状态未知：无法检查宿主是否可用。";
        if (!host.Ready)
        {
            var reason = string.IsNullOrWhiteSpace(host.Reason) ? "原因未知。" : host.Reason.Trim();
            return HostNotReadyStatus + "\n原因：" + reason + "\n签名主体：" + (host.Signer ?? "未知（签名缺失或无效）") +
                   "\n受保护安装、Winget 安装、卸载和升级按钮保持禁用；只读检验、搜索和预览仍可使用。";
        }
        return HostReadyStatus + "\n签名主体：" + (host.Signer ?? "未知") +
               "\n点击受保护操作只提交严格高阶意图；宿主会重新核验、展示自己的确认窗口并核验结果。";
    }

    /// <summary>Validates that a URL is an absolute credential-free HTTPS URL; no network access.</summary>
    public static bool TryValidateHttpsUrl(string? urlText, out Uri? uri, out string reason)
    {
        uri = null;
        reason = string.Empty;
        var text = urlText?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var parsed) ||
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(parsed.Host) ||
            !string.IsNullOrEmpty(parsed.UserInfo))
        {
            reason = "请输入不含凭据的绝对 HTTPS 安装包 URL。";
            return false;
        }
        uri = parsed;
        return true;
    }

    public static OriginalInstallGate EvaluateFileInstall(
        string? urlText,
        string? selectedSourceKind,
        InstallerArtifact? inspected,
        HostReadiness? host)
    {
        if (inspected == null)
            return Deny("尚未检验安装包；请先点击“下载并仅检验”。检验只把文件保存到普通用户隔离区并读取证据，不会执行安装程序。");

        var selectedKind = NormalizeSourceKind(selectedSourceKind);
        if (selectedKind is not ("github" or "vendor"))
            return Deny("来源类型必须是“厂商官网（vendor）”或“GitHub（github）”。");

        var artifactKind = NormalizeSourceKind(inspected.SourceKind);
        if (artifactKind is not ("github" or "vendor"))
            return Deny("当前检验结果的来源类型不是受支持的 GitHub 或厂商官网；不能提交受保护安装。");
        if (!string.Equals(selectedKind, artifactKind, StringComparison.Ordinal))
            return Deny("来源类型在检验后已更改，当前检验结果不再匹配；请重新点击“下载并仅检验”。");

        if (!TryValidateHttpsUrl(urlText, out var uri, out var urlReason))
            return Deny(urlReason);
        var currentUrl = urlText!.Trim();
        if (!string.Equals(inspected.SourceUrl?.Trim(), currentUrl, StringComparison.Ordinal))
            return Deny("安装包 URL 在检验后已修改，当前检验结果已失效；请重新点击“下载并仅检验”。");
        if (artifactKind == "github" && !IsGitHubHost(uri!.Host))
            return Deny("来源类型为 GitHub 时，安装包 URL 必须位于 github.com 或 githubusercontent.com 的 HTTPS 主机上。");

        var extension = Path.GetExtension(inspected.FileName ?? string.Empty);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            return Deny("当前检验结果不是受支持的 .exe 或 .msi 安装包，不能启用受保护安装。");
        if (!Sha256Pattern.IsMatch(inspected.Sha256 ?? string.Empty))
            return Deny("当前检验结果缺少有效的 64 位 SHA256 摘要；请重新检验安装包。");
        if (!string.Equals(inspected.SignatureStatus, "valid", StringComparison.OrdinalIgnoreCase))
            return Deny("当前安装包没有有效的 Authenticode 发布者签名（签名状态：" +
                        (string.IsNullOrWhiteSpace(inspected.SignatureStatus) ? "未知" : inspected.SignatureStatus) +
                        "）。即使已有哈希或来源说明，本受保护安装入口仍要求有效签名；请重新检验或改走不提供此入口。");

        string arguments;
        try
        {
            arguments = HostLaunchPolicy.BuildInstallArguments(uri, artifactKind, inspected.Sha256);
            // Also reject anything the strict launcher whitelist would refuse (for example a URL
            // containing characters that cannot be carried safely inside the fixed argument shape).
            _ = HostLaunchPolicy.CreateStartInfo(arguments);
        }
        catch (ArgumentException)
        {
            return Deny("安装包 URL、来源类型或 SHA256 未通过严格宿主启动策略校验，未启用受保护安装。");
        }

        if (!RequireReadyHost(host, out var hostReason))
            return Deny(hostReason);
        return Allow(arguments,
            "安装包已通过有效签名、HTTPS URL/来源一致性与 SHA256 校验，且受保护宿主已就绪。点击只提交受保护安装意图；宿主会重新下载到受保护暂存区、核验并展示自己的确认窗口。");
    }

    public static OriginalInstallGate EvaluateWingetInstall(
        string? currentPackageId,
        string? currentSource,
        string? previewId,
        string? previewVersion,
        string? previewSource,
        HostReadiness? host)
    {
        var id = currentPackageId?.Trim() ?? string.Empty;
        var source = currentSource?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(previewId) ||
            string.IsNullOrWhiteSpace(previewVersion) ||
            string.IsNullOrWhiteSpace(previewSource))
            return Deny("尚未取得精确版本预览；请选择已注册源、输入精确包 ID 并点击“生成安装预览（不执行）”。");
        if (string.IsNullOrWhiteSpace(id))
            return Deny("请输入精确的 Winget 包 ID。");
        if (!string.Equals(id, previewId, StringComparison.OrdinalIgnoreCase))
            return Deny("精确包 ID 在预览后已修改，之前预览已失效；请重新生成安装预览。");
        if (!string.Equals(source, previewSource, StringComparison.OrdinalIgnoreCase))
            return Deny("已注册源在预览后已更改，之前预览已失效；请重新生成安装预览。");
        if (!HostLaunchPolicy.TryBuildWingetInstallArguments(id, previewVersion, source, out var arguments))
            return Deny("包 ID、精确版本或来源未通过严格宿主启动策略校验；只接受固定参数，不允许附加任何选项。");
        if (!RequireReadyHost(host, out var hostReason))
            return Deny(hostReason);
        return Allow(arguments,
            "已取得精确包 ID、精确版本与来源的安装预览，且受保护宿主已就绪。点击只提交受保护安装意图，不会隐式升级或重装；宿主会重新核验并请求确认。");
    }

    public static OriginalInstallGate EvaluateWingetUninstall(
        string? currentPackageId,
        string? currentSource,
        HostReadiness? host)
    {
        var id = currentPackageId?.Trim() ?? string.Empty;
        var source = currentSource?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            return Deny("请输入精确的 Winget 包 ID；宿主会按该 ID 与当前已注册源解析当前已装版本。");
        if (string.IsNullOrWhiteSpace(source))
            return Deny("尚未选择已注册的 Winget 源；请先刷新源列表并选择来源。");
        if (!HostLaunchPolicy.TryBuildWingetUninstallArguments(id, source, out var arguments))
            return Deny("包 ID 或已注册源未通过严格宿主启动策略校验；只接受精确 ID 与来源，不允许附加任何选项。");
        if (!RequireReadyHost(host, out var hostReason))
            return Deny(hostReason);
        return Allow(arguments,
            "将请求受保护宿主卸载该精确包；宿主会解析当前已装版本、展示自己的确认窗口并核验结果。不会附加 force、purge 或任意选项。");
    }

    public static OriginalInstallGate EvaluateWingetUpgrade(
        string? currentPackageId,
        string? currentSource,
        string? targetVersion,
        HostReadiness? host)
    {
        var id = currentPackageId?.Trim() ?? string.Empty;
        var source = currentSource?.Trim() ?? string.Empty;
        var target = targetVersion?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            return Deny("请输入精确的 Winget 包 ID。");
        if (string.IsNullOrWhiteSpace(source))
            return Deny("尚未选择已注册的 Winget 源；请先刷新源列表并选择来源。");
        if (string.IsNullOrWhiteSpace(target))
            return Deny("请输入明确的升级目标版本；不会自动取最新版本，也不会隐式升级。");
        if (target.Equals("latest", StringComparison.OrdinalIgnoreCase) || target.Equals("newest", StringComparison.OrdinalIgnoreCase))
            return Deny("请输入明确的版本号（例如 3.0.0）；“latest/newest”不是明确的升级目标版本，不会自动取最新。");
        if (!HostLaunchPolicy.TryBuildWingetUpgradeArguments(id, source, target, out var arguments))
            return Deny("包 ID、已注册源或目标版本未通过严格宿主启动策略校验；不接受额外选项或非法字符。");
        if (!RequireReadyHost(host, out var hostReason))
            return Deny(hostReason);
        return Allow(arguments,
            "将请求受保护宿主显式升级到该目标版本；宿主会确认“当前版本 → 目标版本”，并在完成后核验 Winget 与新鲜盘点。不会自动重启或清理。");
    }

    private static bool RequireReadyHost(HostReadiness? host, out string reason)
    {
        if (host == null)
        {
            reason = "受保护宿主状态未知：无法检查宿主是否已部署且签名有效，未启用受保护操作。";
            return false;
        }
        if (!host.Ready)
        {
            reason = "受保护宿主未就绪：" +
                     (string.IsNullOrWhiteSpace(host.Reason) ? "原因未知。" : host.Reason.Trim()) +
                     " 受保护操作保持禁用。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private static bool IsGitHubHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private static OriginalInstallGate Deny(string reason) => new(false, string.Empty, reason);
    private static OriginalInstallGate Allow(string arguments, string reason) => new(true, arguments, reason);
}

/// <summary>Chinese evidence/copy formatting for the original BCU install dialog; no execution.</summary>
public static class OriginalInstallWingetText
{
    public static string DescribeSourceKind(string? kind) => NormalizeKind(kind) switch
    {
        "github" => "GitHub（github）",
        "vendor" => "厂商官网（vendor）",
        "local" => "本地文件（local）",
        _ => string.IsNullOrWhiteSpace(kind) ? "未知" : kind!
    };

    public static string DescribeSignatureStatus(string? status) => (status ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "valid" => "有效（valid）",
        "invalid" => "无效（invalid）",
        "unsigned" => "未签名（unsigned）",
        "unknown" or "" => "未知（unknown）",
        _ => status!
    };

    public static string DescribeTrustDecision(string? decision) => (decision ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "accepted-valid-signature" => "已接受：发布者签名有效",
        "accepted-integrity-pin" => "已接受：仅 SHA256 完整性固定（无有效发布者签名）",
        "needs-explicit-approval" => "需要明确风险确认：未签名且无独立哈希",
        "rejected" or "" => "拒绝",
        _ => decision!
    };

    public static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max] + "\r\n… 显示内容已截断 …";
    }

    public static string FormatArtifact(InstallerArtifact artifact)
    {
        var lines = new List<string>
        {
            "隔离区中的安装包证据 — 已下载并仅检验，尚未执行",
            "隔离区 ID：" + artifact.Id,
            "文件名：" + artifact.FileName,
            "大小（字节）：" + artifact.SizeBytes.ToString(CultureInfo.InvariantCulture),
            "来源类型：" + DescribeSourceKind(artifact.SourceKind),
            "来源 URL：" + artifact.SourceUrl,
            "最终 URL：" + (artifact.FinalUrl ?? "（无重定向）"),
            "实际 SHA256：" + artifact.Sha256,
            "预期哈希：" + (artifact.ExpectedSha256 ?? "（未固定）"),
            "Authenticode 签名：" + DescribeSignatureStatus(artifact.SignatureStatus),
            "签名主体：" + (artifact.SignerSubject ?? "未知"),
            "公司 / 产品：" + (artifact.CompanyName ?? "未知") + " / " + (artifact.ProductName ?? "未知"),
            "信任结论：" + DescribeTrustDecision(artifact.TrustDecision)
        };
        if (string.Equals(artifact.SignatureStatus, "valid", StringComparison.OrdinalIgnoreCase))
            lines.Add("安装条件：签名有效；受保护安装按钮仍需受保护宿主已部署且签名有效后才可用。");
        else
            lines.Add("风险：当前证据没有有效发布者签名；即使可能存在哈希，本对话框的受保护安装入口也不会启用。");
        lines.Add("信任说明（共享核心原始证据）：");
        if (artifact.TrustReasons == null || artifact.TrustReasons.Count == 0)
            lines.Add("  （无附加说明）");
        else
            foreach (var reason in artifact.TrustReasons) lines.Add("  - " + reason);
        lines.Add(string.Empty);
        lines.Add("未执行安装或任何其他系统变更。检验只把文件保存到普通用户隔离区并读取证据；受保护安装需另行提交宿主并由宿主重新核验与确认。");
        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatWingetEvidence(string requestedSource, WingetSourceInfo? source, WingetPackageEvidence evidence)
    {
        var lines = new List<string>
        {
            "Winget 结构化证据 — 只读，不是执行许可",
            "请求的已注册源：" + requestedSource,
            $"包名：{evidence.Name} [{evidence.Id}]  版本 {evidence.Version}",
            "发布者：" + evidence.Publisher,
            "Manifest 安装器条目数：" + evidence.Installers.Count.ToString(CultureInfo.InvariantCulture)
        };
        if (source == null)
            lines.Add("源元数据：不可用（源列表读取失败）；宿主必须在展示自己的确认窗口前重新核验。");
        else
        {
            lines.Add($"Winget 报告的源元数据：名称={source.Name}；类型={source.Type}；参数={source.Argument}");
            lines.Add("源数据/标识：" + (source.Data ?? "（无）") + " / " + (source.Identifier ?? "（无）"));
            lines.Add("源信任元数据：" + (source.TrustLevel ?? "（未报告）") +
                      (source.IsOfficialMicrosoftStable ? " — 与 Microsoft 官方稳定源元数据匹配" : " — 未独立验证；自定义/第三方源存在风险"));
        }
        for (var i = 0; i < evidence.Installers.Count; i++)
        {
            var item = evidence.Installers[i];
            lines.Add($"  安装器 #{i + 1}：类型={item.Type}；架构={item.Architecture ?? "未指定"}；作用域={item.Scope ?? "未指定"}；区域设置={item.Locale ?? "未指定"}");
            lines.Add("    URL：" + item.Url);
            lines.Add("    SHA256：" + (item.Sha256 ?? "缺失 — Manifest 未提供哈希；完整性依赖来源、TLS 与 Winget 信任策略"));
        }
        if (evidence.Installers.Count == 0)
            lines.Add("风险：未解析到任何安装器条目；不能据此启用受保护安装。");
        else if (evidence.Installers.Any(x => string.IsNullOrWhiteSpace(x.Sha256)))
            lines.Add("风险：一个或多个安装器缺少 Manifest SHA256；这里明确展示供你知情决策，而不是一律拒绝。");
        else
            lines.Add("哈希：显示的是 Manifest 提供的值；本界面不下载，也不独立验证安装器。");
        if (evidence.Installers.Count > 1)
            lines.Add("风险：存在多个安装器；Winget 会选择其平台默认安装器。宿主不会传递 installer-index/architecture/scope 等参数；实际选中的安装器可能不同。");
        lines.Add("受保护宿主会在展示自己的确认窗口前重新获取源/Manifest 证据，并在执行前再次复核。");
        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatPlan(ActionPlan plan)
    {
        var lines = new List<string>
        {
            "仅预览，不执行 — " + plan.Summary,
            "计划 ID：" + plan.Id,
            string.Empty
        };
        foreach (var raw in plan.PreviewLines ?? new List<string>())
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
            lines.Add(line);
        }
        lines.Add(string.Empty);
        lines.Add("仅预览：旧的原版执行器不会运行；本对话框也不会直接安装或卸载。实际变更只能由已部署且签名有效的受保护宿主，在重新核验并取得用户确认后执行。");
        return string.Join(Environment.NewLine, lines);
    }

    public static string DescribeFailure(Exception ex)
    {
        if (ex is OperationCanceledException)
            return "操作已取消、超时或窗口已关闭，未执行任何更改。";
        if (ex is AgentException agent)
        {
            var mapped = agent.Code switch
            {
                "ALREADY_INSTALLED" => "Winget 报告该包已安装。普通安装不会隐式升级或重装；如需升级，请输入明确目标版本并使用“受保护 Winget 升级…”。",
                "WINGET_PACKAGE_NOT_FOUND" => "Winget 无法从所选已注册源解析该精确包 ID；请核对包 ID 与来源后重试。",
                "INVALID_WINGET_ID" => "Winget 包 ID 格式无效；只允许字母、数字、点、下划线、加号或连字符。",
                "INVALID_WINGET_SOURCE" => "Winget 源名称格式无效。",
                "INVALID_VERSION" => "版本号包含不支持的字符。",
                "INVALID_QUERY" => "搜索关键词必须是非空单行文本（最多 200 字符，且不能以连字符开头）。",
                "INVALID_SOURCE_KIND" => "安装包来源类型无效；只支持厂商官网（vendor）或 GitHub（github）。",
                "INVALID_SHA256" => "预期 SHA256 必须恰好为 64 位十六进制字符。",
                "UNTRUSTED_URL" => "安装包 URL 必须是不含凭据的绝对 HTTPS 地址。",
                "UNTRUSTED_GITHUB_HOST" or "UNTRUSTED_DOWNLOAD_REDIRECT" => "下载主机或重定向不符合来源的 HTTPS/GitHub 主机安全要求，已拒绝。",
                "INVALID_SIGNATURE" => "安装包的 Authenticode 签名无效；不会被执行、预览或提交安装。",
                "SHA256_MISMATCH" => "下载安装包的实际 SHA256 与预期值不匹配，未接受为安装包。",
                "DOWNLOAD_TIMEOUT" => "安装包下载超时，未完成检验。",
                "DOWNLOAD_FAILED" => "无法从来源下载安装包；请检查网络、代理与来源 URL 后重试。",
                "INSTALLER_TOO_LARGE" or "INSTALLER_SIZE_INVALID" or "UNSUPPORTED_INSTALLER_TYPE" => "安装包为空、过大或不是受支持的 .exe/.msi 类型。",
                "ARTIFACT_FILE_MISSING" or "ARTIFACT_CHANGED" => "隔离区安装包或其哈希/签名证据已变化；请重新点击“下载并仅检验”。",
                "UNSIGNED_NOT_ALLOWED" or "ARTIFACT_NOT_TRUSTED" => "当前安装包没有有效的发布者签名，不能生成此受保护安装预览。",
                "INVALID_ARGUMENT" or "INVALID_SCOPE" => "参数格式无效。",
                _ => "共享服务拒绝了该操作（" + agent.Code + "）：" + agent.Message
            };
            return mapped;
        }
        return "共享服务暂时不可用（" + ex.GetType().Name + "）：" + ex.Message;
    }

    private static string NormalizeKind(string? kind) => (kind ?? string.Empty).Trim().ToLowerInvariant();
}
