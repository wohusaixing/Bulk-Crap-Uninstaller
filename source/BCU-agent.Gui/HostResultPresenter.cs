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
            state = "No result: " + (latest.UnavailableReason ?? "unavailable");
        else if (isNew)
            state = "Newest host result: " + result!.Status;
        else if (requestedAt.HasValue && now - requestedAt.Value < WaitingTimeout)
            state = "Waiting for a new protected-host result (or UAC/host confirmation was not completed). This is not proof the host is running.";
        else if (requestedAt.HasValue)
            state = "No new result within 5 minutes; outcome is unknown. The old result below is not treated as completion of the requested action.";
        else
            state = "Latest recorded host result: " + result!.Status;

        var sb = new StringBuilder();
        sb.AppendLine("HOST STATE");
        sb.AppendLine("Deployment readiness: " + (hostReady ? "protected host executable and signature look valid" : "protected host is not ready/deployed"));
        sb.AppendLine("Display state: " + state);
        if (requestedAt.HasValue)
            sb.AppendLine("This workbench requested a host action at: " + requestedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " (local)");
        sb.AppendLine("Runtime status is inferred only from local request/result projections; precise process/lock state is not exposed to this unprivileged workbench.");
        sb.AppendLine();
        sb.AppendLine("RESULT PROJECTION (DISPLAY ONLY — MAY BE MODIFIED BY THIS USER)");
        sb.AppendLine("Not an approval, not authoritative audit, and never accepted by the host as permission.");
        sb.AppendLine();
        if (result != null)
        {
            sb.AppendLine("Status: " + result.Status);
            sb.AppendLine("Action: " + result.ActionKind);
            sb.AppendLine("Attempt: " + result.AttemptId);
            sb.AppendLine("Started: " + result.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " (local)");
            sb.AppendLine("Finished: " + result.FinishedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " (local)");
            sb.AppendLine("Summary: " + result.Summary);
            if (result.ProcessExitCode.HasValue) sb.AppendLine("Process exit code (diagnostic only): " + result.ProcessExitCode);
            if (!string.IsNullOrWhiteSpace(result.ErrorCode)) sb.AppendLine("Error code: " + result.ErrorCode);
            if (!isNew && requestedAt.HasValue)
                sb.AppendLine("NOTE: This is a previous result, not the result of the most recent request.");
            if (result.Facts.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("FACTS");
                foreach (var fact in result.Facts) sb.AppendLine("  " + fact.Label + ": " + fact.Value);
            }
            if (result.Cleanup != null)
            {
                sb.AppendLine();
                sb.AppendLine("CLEANUP: " + result.Cleanup.Status);
                sb.AppendLine(result.Cleanup.Summary);
                foreach (var item in result.Cleanup.Items)
                {
                    sb.AppendLine("  [" + item.Outcome + "] " + item.Kind + " | " + item.DisplayName);
                    sb.AppendLine("      confidence=" + item.Confidence + "; " + item.Message);
                    if (!string.IsNullOrWhiteSpace(item.QuarantineId))
                        sb.AppendLine("      quarantine id=" + item.QuarantineId);
                }
                foreach (var note in result.Cleanup.Notes) sb.AppendLine("  Note: " + note);
            }
            if (result.Notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("NOTES");
                foreach (var note in result.Notes) sb.AppendLine("  " + note);
            }
        }
        else
        {
            sb.AppendLine(latest.UnavailableReason ?? "No readable result projection.");
        }
        sb.AppendLine();
        sb.AppendLine("RECENT RESULTS (valid schema-v1 projections only)");
        if (history.Count == 0)
        {
            sb.AppendLine("  No result history is available.");
        }
        else
        {
            foreach (var item in history)
                sb.AppendLine("  " + item.FinishedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " | " + item.ActionKind + " | " + item.Status + " | " + item.AttemptId.ToString("N")[..8]);
        }
        return new HostResultView(isNew, state, sb.ToString());
    }
}
