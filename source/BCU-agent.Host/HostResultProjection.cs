/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Shared;

namespace BCU_agent.Host;

/// <summary>
/// Converts an in-process HostReport to the display-only user projection. This never changes the
/// real report, exit code, protected audit or permissions. Callers catch projection write errors.
/// </summary>
public static class HostResultProjection
{
    public static HostResultEnvelope Create(HostReport report, Guid attemptId, DateTimeOffset startedAtUtc, DateTimeOffset finishedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (attemptId == Guid.Empty) attemptId = Guid.NewGuid();
        if (finishedAtUtc < startedAtUtc) finishedAtUtc = startedAtUtc;
        var cleanup = report.Cleanup == null ? null : new HostResultCleanup(
            report.Cleanup.Status.ToString(),
            report.Cleanup.Summary,
            report.Cleanup.Items.Select(item => new HostResultCleanupItem(
                item.Candidate.DisplayName,
                item.Candidate.Kind.ToString(),
                item.Candidate.Confidence,
                item.Outcome.ToString(),
                item.Record?.AttemptId.ToString("N") ?? item.RegistryRecord?.AttemptId.ToString("N"),
                item.Message)).ToList(),
            report.Cleanup.Notes.ToList());
        return new HostResultEnvelope
        {
            SchemaVersion = HostResultEnvelope.CurrentSchemaVersion,
            AttemptId = attemptId,
            ActionKind = report.Kind.ToString(),
            Status = report.Status.ToString(),
            StartedAtUtc = startedAtUtc,
            FinishedAtUtc = finishedAtUtc,
            Summary = string.IsNullOrWhiteSpace(report.Summary) ? "(no summary)" : report.Summary,
            Facts = report.Facts.Select(x => new HostResultFact(x.Label, x.Value)).ToList(),
            Notes = report.Notes.ToList(),
            ErrorCode = report.Notes.FirstOrDefault(IsErrorCode),
            ProcessExitCode = report.ProcessExitCode,
            Cleanup = cleanup
        };
    }

    public static bool TryWrite(HostResultStore store, HostReport report, FileHostAudit audit, DateTimeOffset startedAtUtc, out string? warning)
    {
        warning = null;
        try
        {
            var attemptId = audit.PrimaryAttemptId ?? Guid.NewGuid();
            var envelope = Create(report, attemptId, startedAtUtc, DateTimeOffset.UtcNow);
            store.Save(envelope);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            warning = "The display-only result projection could not be written (" + ex.GetType().Name + "). The protected audit and action result are unchanged.";
            return false;
        }
    }

    private static bool IsErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 3 || value.Length > 80)
            return false;
        foreach (var c in value)
            if (!(char.IsUpper(c) || char.IsDigit(c) || c == '_'))
                return false;
        return value.Any(char.IsLetter);
    }
}
