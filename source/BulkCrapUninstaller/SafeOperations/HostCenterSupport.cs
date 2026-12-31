/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using BCU_agent.Shared;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Chinese presentation and safety helpers for the original BCU host-center dialog. Kept separate
/// from the legacy workbench and self-contained so the original application never depends on the
/// retired GUI executable.
/// </summary>
public static class OriginalHostText
{
    public const string Unknown = "未知";
    public const string Yes = "是";
    public const string No = "否";
    public const string DisplayOnlyNotice = "结果投影仅用于展示，可被当前用户修改，不是批准或权威审计；宿主也从不把它当作许可。";

    public static string YesNo(bool value) => value ? Yes : No;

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
            "The result projection uses a newer schema; update the workbench to read it." => "结果投影使用了更新的架构版本；请更新后再读取。",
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

    public static string DescribeBackupCategory(string? category) => category switch
    {
        "File" => "文件",
        "Directory" => "目录",
        "RegistryKey" => "注册表项",
        "RegistryValue" => "注册表值",
        null or "" => Unknown,
        _ => category
    };

    public static string DescribeBackupStatus(string? status) => status switch
    {
        "quarantined" => "已隔离（quarantined）",
        "restored" => "已恢复（restored）",
        null or "" => Unknown,
        _ => status
    };
}

public sealed record OriginalHostResultView(bool HasNewResult, string State, string Text);

/// <summary>
/// Pure presentation state for polling the user-writable result projection. It only formats
/// local evidence and never grants permission or reaches into the protected host.
/// </summary>
public static class OriginalHostResultPresenter
{
    public static readonly TimeSpan WaitingTimeout = TimeSpan.FromMinutes(5);

    public static OriginalHostResultView Build(
        HostResultLoad latest,
        IReadOnlyList<HostResultEnvelope> history,
        bool hostReady,
        DateTimeOffset? requestedAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(latest);
        history ??= Array.Empty<HostResultEnvelope>();
        var result = latest.Available ? latest.Result : null;
        var isNew = requestedAt.HasValue && result != null && result.FinishedAtUtc >= requestedAt.Value;
        string state;
        if (!latest.Available)
            state = "尚无结果：" + OriginalHostText.DescribeHostUnavailable(latest.UnavailableReason);
        else if (isNew)
            state = "最新宿主结果：" + OriginalHostText.DescribeHostStatus(result!.Status);
        else if (requestedAt.HasValue && now - requestedAt.Value < WaitingTimeout)
            state = "正在等待新的受保护宿主结果（也可能是 UAC 或宿主确认尚未完成）。这不能证明宿主正在运行。";
        else if (requestedAt.HasValue)
            state = "5 分钟内未收到新结果，结果未知。下方旧结果不会被当作本次请求的完成。";
        else
            state = "最近记录的宿主结果：" + OriginalHostText.DescribeHostStatus(result!.Status);

        var sb = new StringBuilder();
        sb.AppendLine("宿主状态");
        sb.AppendLine("部署就绪情况：" + (hostReady ? "受保护宿主可执行文件与签名证据有效" : "受保护宿主尚未就绪或尚未部署"));
        sb.AppendLine("显示状态：" + state);
        if (requestedAt.HasValue)
            sb.AppendLine("本次对话框请求恢复的时间：" + requestedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "（本地时间）");
        sb.AppendLine("运行状态只能根据本地请求/结果投影推断；本非特权界面无法获知精确的进程或锁状态。");
        sb.AppendLine();
        sb.AppendLine("结果投影（仅用于展示——可能被当前用户修改）");
        sb.AppendLine(OriginalHostText.DisplayOnlyNotice);
        sb.AppendLine();
        if (result != null)
        {
            sb.AppendLine("状态：" + OriginalHostText.DescribeHostStatus(result.Status));
            sb.AppendLine("动作：" + OriginalHostText.DescribeHostAction(result.ActionKind));
            sb.AppendLine("尝试 ID：" + result.AttemptId);
            sb.AppendLine("开始时间：" + result.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "（本地时间）");
            sb.AppendLine("结束时间：" + result.FinishedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "（本地时间）");
            sb.AppendLine("摘要（宿主原文）：" + result.Summary);
            if (result.ProcessExitCode.HasValue) sb.AppendLine("进程退出码（仅用于诊断）：" + result.ProcessExitCode.Value.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(result.ErrorCode)) sb.AppendLine("错误码：" + result.ErrorCode);
            if (!isNew && requestedAt.HasValue)
                sb.AppendLine("注意：这是先前结果，不是最近一次请求的结果。");
            if (result.Facts.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("事实");
                foreach (var fact in result.Facts)
                    sb.AppendLine("  " + OriginalHostText.DescribeFactLabel(fact.Label) + "：" + OriginalHostText.DescribeFactValue(fact.Value));
            }
            if (result.Cleanup != null)
            {
                sb.AppendLine();
                sb.AppendLine("清理结果：" + OriginalHostText.DescribeCleanupStatus(result.Cleanup.Status));
                sb.AppendLine(result.Cleanup.Summary);
                foreach (var item in result.Cleanup.Items)
                {
                    sb.AppendLine("  [" + OriginalHostText.DescribeCleanupOutcome(item.Outcome) + "] " + OriginalHostText.DescribeCleanupKind(item.Kind) + " | " + item.DisplayName);
                    sb.AppendLine("      置信度：" + item.Confidence + "；" + item.Message);
                    if (!string.IsNullOrWhiteSpace(item.QuarantineId))
                        sb.AppendLine("      隔离 ID：" + item.QuarantineId);
                }
                foreach (var note in result.Cleanup.Notes) sb.AppendLine("  说明：" + note);
            }
            if (result.Notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("说明");
                foreach (var note in result.Notes) sb.AppendLine("  " + note);
            }
        }
        else
        {
            sb.AppendLine(OriginalHostText.DescribeHostUnavailable(latest.UnavailableReason));
        }
        sb.AppendLine();
        sb.AppendLine("最近结果（仅限有效的 schema-v1 投影）");
        if (history.Count == 0)
        {
            sb.AppendLine("  尚无结果历史。");
        }
        else
        {
            foreach (var item in history)
                sb.AppendLine("  " + item.FinishedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + " | " + OriginalHostText.DescribeHostAction(item.ActionKind)
                    + " | " + OriginalHostText.DescribeHostStatus(item.Status)
                    + " | " + item.AttemptId.ToString("N")[..8]);
        }
        return new OriginalHostResultView(isNew, state, sb.ToString());
    }
}

public static class OriginalReviewPresenter
{
    public static string Build(HostAuditView? auditView, string? auditError, HostBackupListView? backupView, string? backupError)
    {
        var sb = new StringBuilder();
        sb.AppendLine("用户可写的显示副本——不是权威记录，也不是执行批准");
        sb.AppendLine("受保护审计与备份仍保存在管理员保护的宿主存储中。");
        sb.AppendLine();
        sb.AppendLine("受保护审计显示副本");
        if (auditView == null)
        {
            sb.AppendLine("  " + OriginalHostText.DescribeReviewUnavailable(auditError));
        }
        else
        {
            sb.AppendLine("  生成时间：" + auditView.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " | 请求上限：" + auditView.RequestedLimit
                + " | 已截断：" + OriginalHostText.YesNo(auditView.Truncated)
                + " | 无法解析的行数：" + auditView.UnreadableLines);
            if (auditView.Events.Count == 0) sb.AppendLine("  尚无审计事件。");
            foreach (var e in auditView.Events)
            {
                var who = e.AttemptId != null && e.AttemptId.Length >= 8 ? e.AttemptId[..8] : "?";
                var action = e.Kind != null
                    ? OriginalHostText.DescribeHostAction(e.Kind)
                    : e.Phase != null
                        ? "阶段：" + e.Phase
                        : e.Status != null
                            ? OriginalHostText.DescribeHostStatus(e.Status)
                            : e.Type;
                var suffix = e.Detail != null
                    ? " | 详情：" + e.Detail
                    : e.Status != null ? " | 状态=" + OriginalHostText.DescribeHostStatus(e.Status) : string.Empty;
                sb.AppendLine("  " + e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + " | 事件=" + e.Type + " | 尝试=" + who + " | " + action + suffix);
            }
        }
        sb.AppendLine();
        sb.AppendLine("受保护备份显示副本");
        if (backupView == null)
        {
            sb.AppendLine("  " + OriginalHostText.DescribeReviewUnavailable(backupError));
        }
        else
        {
            sb.AppendLine("  生成时间：" + backupView.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " | 备份数：" + backupView.Backups.Count
                + " | 无法读取的记录数：" + backupView.UnreadableRecords);
            if (backupView.Backups.Count == 0) sb.AppendLine("  尚无备份记录。");
            foreach (var b in backupView.Backups)
            {
                var size = b.SizeBytes.HasValue ? b.SizeBytes.Value.ToString("N0", CultureInfo.InvariantCulture) + " 字节" : OriginalHostText.Unknown;
                sb.AppendLine("  " + b.RecordedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + " | 类别：" + OriginalHostText.DescribeBackupCategory(b.Category)
                    + " | 状态：" + OriginalHostText.DescribeBackupStatus(b.Status)
                    + " | 可恢复：" + OriginalHostText.YesNo(b.Restorable)
                    + " | 大小：" + size
                    + " | " + b.DisplayTarget
                    + " | ID：" + b.Id);
                if (!string.IsNullOrWhiteSpace(b.Reason)) sb.AppendLine("      原因：" + b.Reason);
            }
        }
        return sb.ToString();
    }
}

/// <summary>ComboBox item for a backup display-copy record. Only Restorable entries are offered.</summary>
public sealed class OriginalBackupChoice
{
    public OriginalBackupChoice(HostBackupEntryView entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public HostBackupEntryView Entry { get; }

    public override string ToString()
    {
        var target = Entry.DisplayTarget;
        if (target.Length > 96) target = target[..95] + "…";
        return "类别：" + OriginalHostText.DescribeBackupCategory(Entry.Category)
            + " | 状态：" + OriginalHostText.DescribeBackupStatus(Entry.Status)
            + " | 目标：" + target
            + " | ID：" + Entry.Id;
    }
}

public static class OriginalHostCenterPolicy
{
    public static string DescribeHostDetails(HostReadiness? host, string? executablePath = null)
    {
        var path = string.IsNullOrWhiteSpace(executablePath) ? HostLaunchPolicy.ProtectedHostExecutable : executablePath;
        var sb = new StringBuilder();
        sb.AppendLine("受保护执行宿主");
        sb.AppendLine("预期路径：" + path);
        sb.AppendLine("签名主体：" + (string.IsNullOrWhiteSpace(host?.Signer) ? "未知（签名缺失或无效）" : host!.Signer));
        sb.AppendLine("是否就绪：" + OriginalHostText.YesNo(host is { Ready: true }));
        sb.AppendLine("原因：" + (host?.Reason ?? "尚未检查受保护宿主状态。"));
        sb.AppendLine("未就绪时所有会启动宿主的按钮保持禁用；本对话框不会直接修改系统。");
        return sb.ToString();
    }

    /// <summary>
    /// The drop-down offers only editable display-copy backups marked Restorable with a valid host
    /// backup ID. Non-restorable records remain visible in the read-only list for human review.
    /// </summary>
    public static IReadOnlyList<OriginalBackupChoice> BuildBackupChoices(HostBackupListView? view)
    {
        if (view == null || view.Backups == null || view.Backups.Count == 0)
            return Array.Empty<OriginalBackupChoice>();
        var choices = new List<OriginalBackupChoice>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in view.Backups)
        {
            if (entry == null || !entry.Restorable || string.IsNullOrWhiteSpace(entry.Id) || !seenIds.Add(entry.Id))
                continue;
            try
            {
                HostLaunchPolicy.BuildRestoreBackupArguments(entry.Id);
            }
            catch (ArgumentException)
            {
                continue;
            }
            choices.Add(new OriginalBackupChoice(entry));
        }
        return choices;
    }

    public static bool CanLaunchReview(HostReadiness? host, out string reason)
    {
        if (host is null || !host.Ready)
        {
            reason = "受保护宿主未就绪：" + (host?.Reason ?? "无法检查受保护宿主状态。") + " 暂不能提交审计或备份列表请求。";
            return false;
        }
        reason = "受保护宿主已就绪；可提交审计导出或备份列表请求。";
        return true;
    }

    public static bool CanRestore(HostReadiness? host, OriginalBackupChoice? choice, out string reason)
    {
        if (host is null || !host.Ready)
        {
            reason = "受保护宿主未就绪：" + (host?.Reason ?? "无法检查受保护宿主状态。") + " 暂不能提交恢复请求。";
            return false;
        }
        if (choice == null)
        {
            reason = "请从下拉框选择一个可恢复的备份。";
            return false;
        }
        if (!choice.Entry.Restorable)
        {
            reason = "该备份当前状态不可恢复，宿主不会接受恢复请求。";
            return false;
        }
        try
        {
            HostLaunchPolicy.BuildRestoreBackupArguments(choice.Entry.Id);
        }
        catch (ArgumentException)
        {
            reason = "备份 ID 不是有效的 32 位十六进制标识，不能提交恢复请求。";
            return false;
        }
        reason = "将请求受保护宿主恢复所选备份；宿主会重新校验原位置与备份身份，并在自己的窗口再次请求确认。";
        return true;
    }
}

public enum OriginalHostActionStatus
{
    Submitted,
    HostNotReady,
    StrategyRejected,
    LaunchCancelled,
    LaunchFailed
}

public sealed record OriginalHostActionResult(OriginalHostActionStatus Status, string Message)
{
    public bool Submitted => Status == OriginalHostActionStatus.Submitted;
    public bool Cancelled => Status == OriginalHostActionStatus.LaunchCancelled;
}

/// <summary>
/// Thin shared launcher for host-center actions. It never executes a host command itself: it
/// validates an already-constructed strict argument string through HostLaunchPolicy, requests a
/// single runas ProcessStartInfo and invokes the injected starter at most once.
/// </summary>
public static class OriginalHostActionLauncher
{
    public const string CancelledMessage = "已取消 UAC，未执行，不重试。";

    public static OriginalHostActionResult Submit(
        string? checkedArguments,
        string? kind,
        HostReadiness? host,
        Func<string, ProcessStartInfo>? createStartInfo = null,
        Func<ProcessStartInfo, bool>? startHost = null)
    {
        var actionName = string.IsNullOrWhiteSpace(kind) ? "宿主操作" : kind!.Trim();
        if (host is null || !host.Ready)
            return new(OriginalHostActionStatus.HostNotReady,
                "受保护宿主未就绪：" + (host?.Reason ?? "无法检查受保护宿主状态。") + " 未启动任何宿主操作。");

        createStartInfo ??= HostLaunchPolicy.CreateStartInfo;
        ProcessStartInfo startInfo;
        try
        {
            if (string.IsNullOrWhiteSpace(checkedArguments))
                return new(OriginalHostActionStatus.StrategyRejected, "受保护启动策略拒绝了该请求，未启动任何进程。");
            startInfo = createStartInfo(checkedArguments!);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return new(OriginalHostActionStatus.StrategyRejected, "受保护启动策略拒绝了该请求，未启动任何进程。");
        }
        if (startInfo == null)
            return new(OriginalHostActionStatus.StrategyRejected, "受保护启动策略未生成有效的启动信息，未启动任何进程。");

        startHost ??= info => Process.Start(info) is not null;
        try
        {
            var started = startHost(startInfo);
            return started
                ? new(OriginalHostActionStatus.Submitted,
                    "已请求受保护宿主执行“" + actionName + "”。请完成 UAC 与宿主自己的确认；界面只读取显示副本，旧结果不会被当作本次请求的完成。")
                : new(OriginalHostActionStatus.LaunchFailed, "未能启动受保护宿主，未确认请求已发出；不会自动重试。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(OriginalHostActionStatus.LaunchCancelled, CancelledMessage);
        }
        catch (Win32Exception ex)
        {
            return new(OriginalHostActionStatus.LaunchFailed,
                "启动受保护宿主失败（系统错误 " + ex.NativeErrorCode.ToString(CultureInfo.InvariantCulture) + "），未执行，也不会自动重试。");
        }
        catch (InvalidOperationException)
        {
            return new(OriginalHostActionStatus.LaunchFailed, "无法启动受保护宿主，未执行，也不会自动重试。");
        }
        catch (Exception ex)
        {
            return new(OriginalHostActionStatus.LaunchFailed,
                "启动受保护宿主失败（" + ex.GetType().Name + "），未执行，也不会自动重试。");
        }
    }
}
