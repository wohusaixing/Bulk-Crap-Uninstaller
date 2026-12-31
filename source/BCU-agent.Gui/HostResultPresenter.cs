/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text;
using BCU_agent.Shared;

namespace BCU_agent.Gui;

public sealed record HostResultView(bool HasNewResult, string State, string Text);

/// <summary>Pure presentation state for polling the user-writable projection. It never grants permission.</summary>
public static class HostResultPresenter
{
    public static readonly TimeSpan WaitingTimeout = TimeSpan.FromMinutes(5);

    public static HostResultView Build(HostResultLoad latest, IReadOnlyList<HostResultEnvelope> history, bool hostReady, DateTimeOffset? requestedAt, DateTimeOffset now)
    {
        var result = latest.Available ? latest.Result : null;
        bool isNew = requestedAt.HasValue && result != null && result.FinishedAtUtc >= requestedAt.Value;
        string state;
        if (!latest.Available)
            state = "尚无结果：" + UiText.DescribeHostUnavailable(latest.UnavailableReason);
        else if (isNew)
            state = "最新宿主结果：" + UiText.DescribeHostStatus(result!.Status);
        else if (requestedAt.HasValue && now - requestedAt.Value < WaitingTimeout)
            state = "正在等待新的受保护宿主结果（也可能是 UAC 或宿主确认尚未完成）。这不能证明宿主正在运行。";
        else if (requestedAt.HasValue)
            state = "5 分钟内未收到新结果，结果未知。下方旧结果不会被当作本次请求的完成。";
        else
            state = "最近记录的宿主结果：" + UiText.DescribeHostStatus(result!.Status);

        var sb = new StringBuilder();
        sb.AppendLine("宿主状态");
        sb.AppendLine("部署就绪情况：" + (hostReady ? "受保护宿主可执行文件与签名证据有效" : "受保护宿主尚未就绪或尚未部署"));
        sb.AppendLine("显示状态：" + state);
        if (requestedAt.HasValue)
            sb.AppendLine("本次工作台请求宿主操作的时间：" + requestedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + "（本地时间）");
        sb.AppendLine("运行状态只能根据本地请求/结果投影推断；本非特权工作台无法获知精确的进程或锁状态。");
        sb.AppendLine();
        sb.AppendLine("结果投影（仅用于显示——可能被当前用户修改）");
        sb.AppendLine("这不是批准，不是权威审计，宿主也从不把它当作许可。");
        sb.AppendLine();
        if (result != null)
        {
            sb.AppendLine("状态：" + UiText.DescribeHostStatus(result.Status));
            sb.AppendLine("动作：" + UiText.DescribeHostAction(result.ActionKind));
            sb.AppendLine("尝试 ID：" + result.AttemptId);
            sb.AppendLine("开始时间：" + result.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + "（本地时间）");
            sb.AppendLine("结束时间：" + result.FinishedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + "（本地时间）");
            sb.AppendLine("摘要（宿主原文）：" + result.Summary);
            if (result.ProcessExitCode.HasValue) sb.AppendLine("进程退出码（仅用于诊断）：" + result.ProcessExitCode);
            if (!string.IsNullOrWhiteSpace(result.ErrorCode)) sb.AppendLine("错误码：" + result.ErrorCode);
            if (!isNew && requestedAt.HasValue)
                sb.AppendLine("注意：这是先前结果，不是最近一次请求的结果。");
            if (result.Facts.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("事实");
                foreach (var fact in result.Facts)
                    sb.AppendLine("  " + UiText.DescribeFactLabel(fact.Label) + "：" + UiText.DescribeFactValue(fact.Value));
            }
            if (result.Cleanup != null)
            {
                sb.AppendLine();
                sb.AppendLine("清理结果：" + UiText.DescribeCleanupStatus(result.Cleanup.Status));
                sb.AppendLine(result.Cleanup.Summary);
                foreach (var item in result.Cleanup.Items)
                {
                    sb.AppendLine("  [" + UiText.DescribeCleanupOutcome(item.Outcome) + "] " + UiText.DescribeCleanupKind(item.Kind) + " | " + item.DisplayName);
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
            sb.AppendLine(UiText.DescribeHostUnavailable(latest.UnavailableReason));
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
                sb.AppendLine("  " + item.FinishedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " | " + UiText.DescribeHostAction(item.ActionKind) + " | " + UiText.DescribeHostStatus(item.Status) + " | " + item.AttemptId.ToString("N")[..8]);
        }
        return new HostResultView(isNew, state, sb.ToString());
    }
}
