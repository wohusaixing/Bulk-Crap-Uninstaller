/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Shared;

namespace BCU_agent.Host;

public sealed record CleanupReviewProposal(string ApplicationDisplayName, IReadOnlyList<CleanupCandidate> Candidates);

/// <summary>Host-owned review UI. It receives fresh candidates and returns only the user's final selection (null cancels).</summary>
public interface ICleanupReviewUi
{
    IReadOnlyList<CleanupCandidate>? Review(CleanupReviewProposal proposal);
}

public enum CleanupSessionStatus
{
    Cancelled,
    Rejected,
    NoCandidates,
    NoSelection,
    Completed,
    Partial,
    Failed
}

public sealed record CleanupItemResult(CleanupCandidate Candidate, QuarantineOutcome Outcome, string Message, QuarantineRecord? Record, RegistryQuarantineRecord? RegistryRecord = null);

public sealed record CleanupSessionResult(
    CleanupSessionStatus Status,
    string Summary,
    IReadOnlyList<CleanupItemResult> Items,
    IReadOnlyList<string> Notes,
    IReadOnlyList<CleanupCandidate> ReviewedCandidates);

public sealed partial class ProtectedHost
{
    private readonly IResidualScanner? _residualScanner;
    private readonly ICleanupReviewUi? _cleanupReviewUi;
    private readonly FileQuarantineEngine? _quarantine;
    private readonly RegistryQuarantineEngine? _registry;

    private async Task<HostReport> RunCleanupReviewAsync(
        HostReport uninstallReport,
        string appId,
        string targetDisplayName,
        IReadOnlyList<UninstallTools.ApplicationUninstallerEntry> frozenTargets,
        IReadOnlyList<UninstallTools.ApplicationUninstallerEntry> allAfter,
        CancellationToken cancellationToken)
    {
        if (_residualScanner == null || _cleanupReviewUi == null || _quarantine == null)
            return uninstallReport;
        await Task.CompletedTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        ResidualScanResult scan;
        try { scan = _residualScanner.Scan(frozenTargets, allAfter); }
        catch (Exception ex)
        {
            var failed = Session(CleanupSessionStatus.Failed, "Residual discovery failed; no cleanup was offered or performed.", Array.Empty<CleanupItemResult>(), new[] { ex.GetType().Name }, Array.Empty<CleanupCandidate>());
            return WithCleanup(uninstallReport, failed);
        }
        if (scan.ScanErrors.Count > 0)
        {
            var failed = Session(CleanupSessionStatus.Failed, "Residual discovery was incomplete; no cleanup was offered. Scan errors are listed for diagnosis.", Array.Empty<CleanupItemResult>(), scan.ScanErrors, scan.Candidates);
            return WithCleanup(uninstallReport, failed);
        }
        var candidates = scan.Candidates.ToList();
        if (candidates.Count == 0)
        {
            var none = Session(CleanupSessionStatus.NoCandidates, "Residual discovery returned no candidates. Nothing was moved.", Array.Empty<CleanupItemResult>(), Array.Empty<string>(), candidates);
            return WithCleanup(uninstallReport, none);
        }

        IReadOnlyList<CleanupCandidate>? selected;
        try { selected = _cleanupReviewUi.Review(new CleanupReviewProposal(targetDisplayName, candidates)); }
        catch (Exception ex)
        {
            var failed = Session(CleanupSessionStatus.Failed, "The cleanup review failed; nothing was moved.", Array.Empty<CleanupItemResult>(), new[] { ex.GetType().Name }, candidates);
            return WithCleanup(uninstallReport, failed);
        }
        if (selected == null)
        {
            var cancelled = Session(CleanupSessionStatus.Cancelled, "The user cancelled cleanup. Nothing was moved.", Array.Empty<CleanupItemResult>(), Array.Empty<string>(), candidates);
            return WithCleanup(uninstallReport, cancelled);
        }

        // A UI may only return objects from this proposal. Anything else or any unsupported item
        // rejects the whole cleanup before the first file is touched (fail closed, no partial guess).
        var distinct = new List<CleanupCandidate>();
        foreach (var item in selected)
        {
            if (!candidates.Any(c => ReferenceEquals(c, item)))
            {
                var rejected = Session(CleanupSessionStatus.Rejected, "Cleanup selection contained an item that was not in the host proposal. Nothing was moved.", Array.Empty<CleanupItemResult>(), Array.Empty<string>(), candidates);
                return WithCleanup(uninstallReport, rejected);
            }
            if (!distinct.Any(c => ReferenceEquals(c, item)))
                distinct.Add(item);
        }
        if (distinct.Count == 0)
        {
            var none = Session(CleanupSessionStatus.NoSelection, "No cleanup candidates were selected. Nothing was moved.", Array.Empty<CleanupItemResult>(), Array.Empty<string>(), candidates);
            return WithCleanup(uninstallReport, none);
        }
        var unsupported = distinct.Where(c => !c.SupportedCleanupType || !CleanupCandidatePolicy.CanUserSelect(c.ReviewState)
            || c.ReviewState == CleanupReviewState.Unsupported || c.ReviewState == CleanupReviewState.Blocked
            || c.Evidence.Any(x => x.IsHardProtection)
            || c.Kind is not (CleanupKind.File or CleanupKind.Directory or CleanupKind.RegistryKey or CleanupKind.RegistryValue)
            || string.IsNullOrWhiteSpace(c.TargetPath)
            || (c.Kind is CleanupKind.RegistryKey or CleanupKind.RegistryValue && _registry == null)).ToList();
        if (unsupported.Count > 0)
        {
            var rejected = Session(CleanupSessionStatus.Rejected,
                "The selection contained unsupported, hard-protected/blocked cleanup items or an unavailable engine. The whole cleanup was rejected before any move; unsupported and blocked items are never passed to a quarantine engine.",
                Array.Empty<CleanupItemResult>(), unsupported.Select(c => c.DisplayName).ToArray(), candidates);
            return WithCleanup(uninstallReport, rejected);
        }

        // Preflight every selected item before starting the cleanup audit or moving anything.
        // A forged/unreadable/changed directory or a special file rejects the whole selection.
        var planned = new List<(CleanupCandidate Candidate, FileIdentity? File, DirectoryIdentity? Directory, RegistryTargetIdentity? Registry)>();
        try
        {
            foreach (var candidate in distinct)
            {
                if (candidate.Kind is CleanupKind.File or CleanupKind.Directory)
                {
                    var path = Path.GetFullPath(candidate.TargetPath!);
                    if (!string.Equals(path, candidate.TargetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        var rejectedPath = Session(CleanupSessionStatus.Rejected, "A selected candidate path was not canonical. Nothing was moved.", Array.Empty<CleanupItemResult>(), Array.Empty<string>(), candidates);
                        return WithCleanup(uninstallReport, rejectedPath);
                    }
                    if (candidate.Kind == CleanupKind.File)
                    {
                        var identity = _quarantine.Capture(path);
                        if (!string.Equals(identity.Path, path, StringComparison.OrdinalIgnoreCase))
                            throw new HostSecurityException("UNTRUSTED_PATH", "Captured file path did not match the presented candidate path.");
                        planned.Add((candidate, identity, null, null));
                    }
                    else
                    {
                        var identity = _quarantine.CaptureDirectory(path);
                        if (!string.Equals(identity.Path, path, StringComparison.OrdinalIgnoreCase))
                            throw new HostSecurityException("UNTRUSTED_PATH", "Captured directory path did not match the presented candidate path.");
                        planned.Add((candidate, null, identity, null));
                    }
                }
                else
                {
                    var registryKind = candidate.Kind == CleanupKind.RegistryKey ? RegistryTargetKind.Key : RegistryTargetKind.Value;
                    var identity = _registry!.Capture(registryKind, candidate.TargetPath!);
                    if (!string.Equals(identity.Locator, candidate.TargetPath, StringComparison.OrdinalIgnoreCase))
                        throw new HostSecurityException("UNTRUSTED_REGISTRY_PATH", "Captured registry locator did not match the presented candidate.");
                    planned.Add((candidate, null, null, identity));
                }
            }
        }
        catch (HostSecurityException ex)
        {
            var rejectedItem = Session(CleanupSessionStatus.Rejected,
                "A selected cleanup item failed host identity/eligibility checks before any move: " + ex.Message,
                Array.Empty<CleanupItemResult>(), distinct.Select(c => c.DisplayName).ToArray(), candidates);
            return WithCleanup(uninstallReport, rejectedItem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or InvalidOperationException or System.Text.Json.JsonException)
        {
            var failedItem = Session(CleanupSessionStatus.Failed,
                "A selected cleanup item could not be captured before any move: " + ex.GetType().Name,
                Array.Empty<CleanupItemResult>(), distinct.Select(c => c.DisplayName).ToArray(), candidates);
            return WithCleanup(uninstallReport, failedItem);
        }

        var attemptId = Guid.NewGuid();
        _audit.Begin(attemptId, HostActionKind.CleanupFiles, Digest(appId + "\ncleanup"));
        _audit.Phase(attemptId, "quarantining");
        var results = new List<CleanupItemResult>();
        foreach (var plan in planned)
        {
            if (plan.Candidate.Kind == CleanupKind.File)
            {
                var q = _quarantine.Quarantine(plan.File!, Guid.NewGuid());
                results.Add(new CleanupItemResult(plan.Candidate, q.Outcome, q.Message, q.Record));
            }
            else if (plan.Candidate.Kind == CleanupKind.Directory)
            {
                var q = _quarantine.QuarantineDirectory(plan.Directory!, Guid.NewGuid());
                results.Add(new CleanupItemResult(plan.Candidate, q.Outcome, q.Message, q.Record));
            }
            else
            {
                var q = _registry!.Quarantine(plan.Registry!, Guid.NewGuid());
                results.Add(new CleanupItemResult(plan.Candidate, q.Outcome, q.Message, null, q.Record));
            }
        }
        var succeeded = results.Count(x => x.Outcome == QuarantineOutcome.Quarantined);
        CleanupSessionStatus status;
        HostFinalStatus auditStatus;
        if (succeeded == 0)
        {
            status = CleanupSessionStatus.Failed;
            auditStatus = HostFinalStatus.Failed;
        }
        else if (succeeded == results.Count)
        {
            status = CleanupSessionStatus.Completed;
            auditStatus = HostFinalStatus.Verified;
        }
        else
        {
            status = CleanupSessionStatus.Partial;
            auditStatus = HostFinalStatus.Partial;
        }
        var summary = $"{succeeded} of {results.Count} selected item(s) were quarantined (files/directories moved to protected quarantine; registry targets backed up, verified and deleted). Only explicitly selected supported items were attempted; restore requires a separate user action.";
        _audit.Finish(attemptId, auditStatus, summary);
        return WithCleanup(uninstallReport, Session(status, summary, results, Array.Empty<string>(), candidates));
    }

    private static CleanupSessionResult Session(CleanupSessionStatus status, string summary, IReadOnlyList<CleanupItemResult> items, IReadOnlyList<string> notes, IReadOnlyList<CleanupCandidate> candidates) =>
        new(status, summary, items, notes, candidates);

    private static HostReport WithCleanup(HostReport report, CleanupSessionResult cleanup) => new()
    {
        Kind = report.Kind,
        Status = report.Status,
        Summary = report.Summary,
        ProcessExitCode = report.ProcessExitCode,
        CleanupEligible = report.CleanupEligible,
        Facts = report.Facts,
        Notes = report.Notes,
        Cleanup = cleanup
    };
}
