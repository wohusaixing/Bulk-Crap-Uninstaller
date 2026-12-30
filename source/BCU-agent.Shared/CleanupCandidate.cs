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
    Unsupported,
    /// <summary>
    /// Hard protection evidence (shared/still-used/executable-present/store-managed) is present.
    /// Listed for visibility only; a user cannot override this by checking it.
    /// </summary>
    Blocked
}

/// <param name="IsHardProtection">
/// True only for recognized structural/shared-use safety evidence. Low-confidence or weak-match
/// evidence remains selectable after review; do not use this flag as a generic negative bucket.
/// </param>
public sealed record CleanupEvidence(int Change, string Reason, bool IsHardProtection = false, string? ProtectionCode = null);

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
/// stricter gates: the cleanup type must be supported, hard protection evidence blocks selection
/// entirely, and other negative evidence keeps the item unchecked for review. Neither a default
/// check nor explicit selection deletes data.
/// </summary>
public static class CleanupCandidatePolicy
{
    public static bool DefaultSelected(string confidence, bool supportedCleanupType, IEnumerable<CleanupEvidence>? evidence = null) =>
        supportedCleanupType
        && (evidence == null || !evidence.Any(x => x.IsHardProtection))
        && (string.Equals(confidence, "VeryGood", StringComparison.Ordinal)
            || string.Equals(confidence, "Good", StringComparison.Ordinal))
        && (evidence == null || evidence.All(x => x.Change >= 0));

    public static CleanupReviewState ReviewState(string confidence, bool supportedCleanupType, IReadOnlyList<CleanupEvidence> evidence)
    {
        if (!supportedCleanupType)
            return CleanupReviewState.Unsupported;
        if (evidence.Any(x => x.IsHardProtection))
            return CleanupReviewState.Blocked;
        if (evidence.Any(x => x.Change < 0))
            return CleanupReviewState.ReviewRequired;
        return DefaultSelected(confidence, true, evidence) ? CleanupReviewState.DefaultSelected : CleanupReviewState.ReviewRequired;
    }

    /// <summary>Only supported items without hard protection may be selected explicitly by the user.</summary>
    public static bool CanUserSelect(CleanupReviewState state) => state is not (CleanupReviewState.Unsupported or CleanupReviewState.Blocked);
}
