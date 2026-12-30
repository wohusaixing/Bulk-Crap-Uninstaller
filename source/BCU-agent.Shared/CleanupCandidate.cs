/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

namespace BCU_agent.Shared;

public enum CleanupKind
{
    File,
    Directory,
    RegistryKey,
    RegistryValue,
    Other
}

/// <summary>Default check is a UX hint, not permission. Execution has separate capability/protection gates.</summary>
public enum CleanupReviewState
{
    DefaultSelected,
    ReviewRequired,
    Unsupported
}

public sealed record CleanupEvidence(int Change, string Reason);

public sealed record CleanupCandidate(
    string DisplayName,
    string KindName,
    CleanupKind Kind,
    string Confidence,
    IReadOnlyList<CleanupEvidence> Evidence,
    bool SupportedCleanupType,
    CleanupReviewState ReviewState,
    string ReviewReason,
    string? TargetPath = null);

/// <summary>
/// Shared presentation policy for AI and human entries, aligned with upstream JunkRemoveWindow's
/// initial SelectUpTo(Good): Good and VeryGood default-checked, lower/unknown not. This host adds
/// two stricter gates: the cleanup type must be supported, and any negative evidence keeps the
/// item unchecked for review. Neither a default check nor explicit selection deletes data.
/// </summary>
public static class CleanupCandidatePolicy
{
    public static bool DefaultSelected(string confidence, bool supportedCleanupType, IEnumerable<CleanupEvidence>? evidence = null) =>
        supportedCleanupType
        && (string.Equals(confidence, "VeryGood", StringComparison.Ordinal)
            || string.Equals(confidence, "Good", StringComparison.Ordinal))
        && (evidence == null || evidence.All(x => x.Change >= 0));

    public static CleanupReviewState ReviewState(string confidence, bool supportedCleanupType, IReadOnlyList<CleanupEvidence> evidence)
    {
        if (!supportedCleanupType)
            return CleanupReviewState.Unsupported;
        if (evidence.Any(x => x.Change < 0))
            return CleanupReviewState.ReviewRequired;
        return DefaultSelected(confidence, true, evidence) ? CleanupReviewState.DefaultSelected : CleanupReviewState.ReviewRequired;
    }
}
