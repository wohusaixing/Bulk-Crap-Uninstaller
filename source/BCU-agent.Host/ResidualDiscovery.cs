/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using UninstallTools;
using UninstallTools.Junk;
using UninstallTools.Junk.Containers;
using UninstallTools.Junk.Confidence;
using BCU_agent.Shared;

namespace BCU_agent.Host;

public sealed record ResidualScanResult(IReadOnlyList<CleanupCandidate> Candidates, IReadOnlyList<string> ScanErrors);

/// <summary>
/// Classifies upstream confidence records that indicate a shared/still-used or Store-managed
/// target. These are hard protection gates, not "low confidence" hints. Upstream adds the static
/// <see cref="ConfidenceRecords"/> instances directly to the collection, so identity is reliable;
/// we intentionally do not classify by localized reason text or by the numeric Change alone.
/// Weak-match/uncertainty records (ProductNameDodgyMatch, CompanyNameDidNotMatch,
/// QuestionableDirectoryName, ItemNameEqualsCompanyName, DirectlyInsideKnownFolder), heuristic
/// size warnings (ManyFilesArePresent) and informational FileArePresent remain ReviewRequired.
/// </summary>
public static class CleanupHardProtection
{
    public static bool TryGetCode(ConfidenceRecord record, out string code)
    {
        if (ReferenceEquals(record, ConfidenceRecords.DirectoryStillUsed)) { code = "DIRECTORY_STILL_USED"; return true; }
        if (ReferenceEquals(record, ConfidenceRecords.ExecutablesArePresent)) { code = "EXECUTABLES_PRESENT"; return true; }
        if (ReferenceEquals(record, ConfidenceRecords.ProgramNameIsStillUsed)) { code = "PROGRAM_NAME_STILL_USED"; return true; }
        if (ReferenceEquals(record, ConfidenceRecords.PublisherIsStillUsed)) { code = "PUBLISHER_STILL_USED"; return true; }
        if (ReferenceEquals(record, ConfidenceRecords.UsedBySimilarNamedApp)) { code = "USED_BY_SIMILAR_NAMED_APP"; return true; }
        if (ReferenceEquals(record, ConfidenceRecords.IsStoreApp)) { code = "STORE_APP_MANAGED"; return true; }
        code = string.Empty;
        return false;
    }
}

public interface IResidualScanner
{
    ResidualScanResult Scan(IReadOnlyList<ApplicationUninstallerEntry> originalTargets, IReadOnlyList<ApplicationUninstallerEntry> allCurrentlyInstalled);
}

/// <summary>
/// Host-side adapter over upstream junk discovery. It supplies the complete currently installed
/// list as allUninstallers and uses the non-interactive error overload. Production wiring still
/// needs the immutable captured scanner-input closure; this type does not itself freeze entries.
/// </summary>
public sealed class UpstreamResidualScanner : IResidualScanner
{
    private readonly FileQuarantineEngine? _quarantine;
    private readonly RegistryQuarantineEngine? _registry;

    public UpstreamResidualScanner(FileQuarantineEngine? quarantine = null, RegistryQuarantineEngine? registry = null)
    {
        _quarantine = quarantine;
        _registry = registry;
    }

    public ResidualScanResult Scan(IReadOnlyList<ApplicationUninstallerEntry> originalTargets, IReadOnlyList<ApplicationUninstallerEntry> allCurrentlyInstalled)
    {
        ArgumentNullException.ThrowIfNull(originalTargets);
        ArgumentNullException.ThrowIfNull(allCurrentlyInstalled);
        var errors = new List<string>();
        var results = JunkManager.FindJunk(originalTargets, allCurrentlyInstalled as ICollection<ApplicationUninstallerEntry> ?? allCurrentlyInstalled.ToList(),
            _ => { }, ex => errors.Add(ex.GetType().Name + ": " + ex.Message)).ToList();
        var candidates = results.Select(junk =>
        {
            var fs = junk as FileSystemJunk;
            var kind = fs?.Path switch
            {
                DirectoryInfo => CleanupKind.Directory,
                FileInfo => CleanupKind.File,
                _ => junk is RegistryKeyJunk or RegistryValueJunk ? (junk is RegistryValueJunk ? CleanupKind.RegistryValue : CleanupKind.RegistryKey) : CleanupKind.Other
            };
            // Files and conservatively eligible ordinary directories are supported. A directory
            // only becomes supported/default-eligible after a full tree identity capture succeeds
            // under the host's same allowed roots; everything else stays visible but unsupported.
            var supported = kind == CleanupKind.File;
            var targetPath = fs?.Path?.FullName;
            if (kind == CleanupKind.Directory && _quarantine != null && fs?.Path?.FullName is { } directoryPath)
            {
                try
                {
                    _quarantine.CaptureDirectory(directoryPath);
                    supported = true;
                }
                catch (Exception ex) when (ex is HostSecurityException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    supported = false;
                }
            }
            if (kind is CleanupKind.RegistryKey or CleanupKind.RegistryValue)
            {
                try
                {
                    if (junk is RegistryValueJunk registryValue)
                    {
                        targetPath = RegistryQuarantineEngine.CreateValueLocator(registryValue.FullRegKeyPath, registryValue.ValueName);
                        if (_registry != null)
                        {
                            _registry.Capture(RegistryTargetKind.Value, targetPath);
                            supported = true;
                        }
                    }
                    else if (junk is RegistryKeyJunk registryKey)
                    {
                        targetPath = RegistryQuarantineEngine.CreateKeyLocator(registryKey.FullRegKeyPath);
                        if (_registry != null)
                        {
                            _registry.Capture(RegistryTargetKind.Key, targetPath);
                            supported = true;
                        }
                    }
                }
                catch (Exception ex) when (ex is HostSecurityException or IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
                {
                    supported = false;
                }
            }
            var confidence = junk.Confidence.GetConfidence().ToString();
            var evidence = junk.Confidence.ConfidenceParts
                .Select(x =>
                {
                    var hard = CleanupHardProtection.TryGetCode(x, out var code);
                    return new CleanupEvidence(x.Change, x.Reason ?? string.Empty, hard, hard ? code : null);
                }).ToList();
            var review = CleanupCandidatePolicy.ReviewState(confidence, supported, evidence);
            var reason = review switch
            {
                CleanupReviewState.DefaultSelected => "Supported cleanup type; Good/VeryGood confidence with no negative evidence.",
                CleanupReviewState.Unsupported => "This cleanup type/capability is not implemented and verified in the protected host yet.",
                CleanupReviewState.Blocked => "Hard protection evidence is present (shared/still-used, executable files present, or Store-managed). This item cannot be selected or cleaned by the host.",
                _ when evidence.Any(x => x.Change < 0) => "Negative evidence is present; review required and unchecked by default.",
                _ => "Below default threshold (Good/VeryGood); review required and unchecked by default."
            };
            return new CleanupCandidate(
                junk.GetDisplayName(), junk.GetType().Name, kind, confidence, evidence, supported, review, reason,
                targetPath);
        }).ToList();
        return new ResidualScanResult(candidates, errors);
    }
}
