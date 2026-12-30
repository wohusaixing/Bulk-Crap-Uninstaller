/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BCU_agent.Shared;

namespace BCU_agent.Host;

/// <summary>
/// Lists only manifests inside the administrator-protected quarantine roots and restores through
/// the existing engines after a fresh host-owned confirmation. A listing is display-only.
/// </summary>
public sealed class HostBackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly FileQuarantineEngine _files;
    private readonly RegistryQuarantineEngine? _registry;

    public HostBackupService(FileQuarantineEngine files, RegistryQuarantineEngine? registry = null)
    {
        _files = files;
        _registry = registry;
    }

    public HostBackupListView BuildListView(HostReviewStore? store = null)
    {
        var entries = new List<HostBackupEntryView>();
        var errors = 0;
        var seen = new HashSet<Guid>();
        ScanFileRoot(entries, ref errors, seen);
        if (_registry != null)
            ScanRegistryRoot(entries, ref errors, seen);
        var view = new HostBackupListView
        {
            SchemaVersion = HostBackupListView.CurrentSchemaVersion,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            UnreadableRecords = errors,
            Backups = entries.OrderByDescending(x => x.RecordedAtUtc).ToList()
        };
        (store ?? new HostReviewStore()).SaveBackups(view);
        return view;
    }

    private void ScanFileRoot(List<HostBackupEntryView> entries, ref int errors, HashSet<Guid> seen)
    {
        try
        {
            if (!Directory.Exists(_files.QuarantineRoot)) return;
            foreach (var directory in Directory.EnumerateDirectories(_files.QuarantineRoot, "*", SearchOption.TopDirectoryOnly))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) { errors++; continue; }
                var any = false;
                foreach (var (manifestName, category, quarantinedStatus) in new[]
                {
                    ("manifest.json", "File", "quarantined"),
                    ("directory-manifest.json", "Directory", "directory-quarantined")
                })
                {
                    var path = Path.Combine(directory, manifestName);
                    if (!File.Exists(path)) continue;
                    any = true;
                    try
                    {
                        var record = JsonSerializer.Deserialize<QuarantineRecord>(File.ReadAllBytes(path), JsonOptions);
                        if (record == null || record.AttemptId != id || string.IsNullOrWhiteSpace(record.OriginalPath))
                        {
                            errors++; continue;
                        }
                        var restorable = string.Equals(record.Status, quarantinedStatus, StringComparison.Ordinal);
                        var entry = new HostBackupEntryView
                        {
                            Id = id.ToString("N"),
                            Category = category,
                            DisplayTarget = Display(record.OriginalPath),
                            Status = Display(record.Status),
                            RecordedAtUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero),
                            SizeBytes = record.Length,
                            Restorable = restorable,
                            Reason = restorable ? "Stored in protected quarantine; original location is checked again before restore."
                                : record.Status == "restored" ? "Already restored." : "This record is not in a restorable state."
                        };
                        if (restorable && seen.Add(id)) entries.Add(entry);
                        else if (!restorable) entries.Add(entry);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
                    {
                        errors++;
                    }
                }
                if (!any) errors++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors++;
        }
    }

    private void ScanRegistryRoot(List<HostBackupEntryView> entries, ref int errors, HashSet<Guid> seen)
    {
        try
        {
            if (!Directory.Exists(_registry!.BackupRoot)) return;
            foreach (var directory in Directory.EnumerateDirectories(_registry.BackupRoot, "attempt-*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(directory);
                if (name.Length != "attempt-".Length + 32 || !Guid.TryParseExact(name["attempt-".Length..], "N", out var id))
                {
                    errors++; continue;
                }
                var path = Path.Combine(directory, "registry-manifest.json");
                if (!File.Exists(path)) { errors++; continue; }
                try
                {
                    var record = JsonSerializer.Deserialize<RegistryQuarantineRecord>(File.ReadAllBytes(path), JsonOptions);
                    if (record == null || record.AttemptId != id || record.Identity == null || record.Identity.Locator == null)
                    {
                        errors++; continue;
                    }
                    var restorable = string.Equals(record.Status, "registry-quarantined", StringComparison.Ordinal);
                    var entry = new HostBackupEntryView
                    {
                        Id = id.ToString("N"),
                        Category = record.Identity.Kind == RegistryTargetKind.Key ? "RegistryKey" : "RegistryValue",
                        DisplayTarget = Display(record.Identity.Locator),
                        Status = Display(record.Status),
                        RecordedAtUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero),
                        SizeBytes = null,
                        Restorable = restorable,
                        Reason = restorable ? "Protected registry backup. ACLs/security descriptors are not preserved; original location is checked before restore."
                            : record.Status == "restored" ? "Already restored." : "This record is not in a restorable state."
                    };
                    if (restorable && seen.Add(id)) entries.Add(entry);
                    else if (!restorable) entries.Add(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
                {
                    errors++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors++;
        }
    }

    /// <summary>Confirms and restores exactly one existing quarantine record. Never accepts a caller path.</summary>
    public HostReport Restore(Guid backupId, IHostApprovalUi approval, IHostAudit audit)
    {
        if (backupId == Guid.Empty)
            return Report(HostFinalStatus.Rejected, "A non-empty backup id is required.");

        Target? target = Locate(backupId);
        if (target == null)
            return Report(HostFinalStatus.Rejected, "The backup record was not found or is unreadable. Nothing was restored.");
        if (!target.Restorable)
            return Report(HostFinalStatus.Unsupported, "This backup is not in a restorable state: " + target.Status, target);

        var proposal = new ActionProposal
        {
            Kind = HostActionKind.RestoreBackup,
            Title = "Restore this quarantined item?",
            Facts = Facts(target, backupId),
            Consequences = new[]
            {
                "The protected host will move/copy the stored item back to its recorded original location and verify its identity.",
                "If anything now exists at the original location, restore is refused and the backup is kept.",
                "Restoration is a separate change, not an undo guarantee. NTFS ACLs/ADS and registry ACLs/security descriptors are not preserved by this backup."
            },
            Warnings = new[]
            {
                "The backup is not deleted. Check that restoring old data will not conflict with current software before confirming.",
                "Only the exact original location recorded by the host can be used; this window cannot choose arbitrary paths."
            }
        };
        if (!approval.Confirm(proposal))
            return Report(HostFinalStatus.Cancelled, "The user cancelled restore. Nothing was changed.", target);

        var attemptId = Guid.NewGuid();
        audit.Begin(attemptId, HostActionKind.RestoreBackup, Digest(backupId.ToString("N")));
        audit.Phase(attemptId, "restoring");
        QuarantineOutcome outcome;
        string message;
        try
        {
            if (target.Category == "File")
            {
                var result = _files.Restore(backupId);
                outcome = result.Outcome; message = result.Message;
            }
            else if (target.Category == "Directory")
            {
                var result = _files.RestoreDirectory(backupId);
                outcome = result.Outcome; message = result.Message;
            }
            else
            {
                if (_registry == null)
                {
                    outcome = QuarantineOutcome.Unsupported;
                    message = "Registry restore engine is not configured in this host.";
                }
                else
                {
                    var result = _registry.Restore(backupId);
                    outcome = result.Outcome; message = result.Message;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
        {
            outcome = QuarantineOutcome.Failed;
            message = "Restore failed; the backup is retained. " + ex.GetType().Name;
        }

        var status = outcome switch
        {
            QuarantineOutcome.Restored => HostFinalStatus.Verified,
            QuarantineOutcome.Stale => HostFinalStatus.Rejected,
            QuarantineOutcome.Unsupported => HostFinalStatus.Unsupported,
            _ => HostFinalStatus.Failed
        };
        var summary = outcome switch
        {
            QuarantineOutcome.Restored => "Restore verified at the recorded original location.",
            QuarantineOutcome.Stale => "Restore refused because the original location or backup identity is no longer valid; nothing was overwritten. " + message,
            QuarantineOutcome.Unsupported => "Restore unsupported: " + message,
            _ => "Restore failed; the backup was retained. " + message
        };
        audit.Finish(attemptId, status, summary);
        return new HostReport
        {
            Kind = HostActionKind.RestoreBackup,
            Status = status,
            Summary = summary,
            Facts = Facts(target, backupId),
            Notes = new[] { outcome.ToString(), message }
        };
    }

    private Target? Locate(Guid id)
    {
        var fileManifest = Path.Combine(_files.QuarantineRoot, id.ToString("N"), "manifest.json");
        var directoryManifest = Path.Combine(_files.QuarantineRoot, id.ToString("N"), "directory-manifest.json");
        var registryManifest = _registry == null ? null : Path.Combine(_registry.BackupRoot, "attempt-" + id.ToString("N"), "registry-manifest.json");
        if (File.Exists(fileManifest)) return ReadFileTarget(fileManifest, id, "File", "quarantined");
        if (File.Exists(directoryManifest)) return ReadFileTarget(directoryManifest, id, "Directory", "directory-quarantined");
        if (registryManifest != null && File.Exists(registryManifest)) return ReadRegistryTarget(registryManifest, id);
        return null;
    }

    private static Target? ReadFileTarget(string manifest, Guid id, string category, string quarantinedStatus)
    {
        try
        {
            var record = JsonSerializer.Deserialize<QuarantineRecord>(File.ReadAllBytes(manifest), JsonOptions);
            if (record == null || record.AttemptId != id || string.IsNullOrWhiteSpace(record.OriginalPath)) return null;
            return new Target(category, Display(record.OriginalPath), Display(record.Status), record.Length,
                string.Equals(record.Status, quarantinedStatus, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    private static Target? ReadRegistryTarget(string manifest, Guid id)
    {
        try
        {
            var record = JsonSerializer.Deserialize<RegistryQuarantineRecord>(File.ReadAllBytes(manifest), JsonOptions);
            if (record == null || record.AttemptId != id || record.Identity == null || string.IsNullOrWhiteSpace(record.Identity.Locator)) return null;
            return new Target(record.Identity.Kind == RegistryTargetKind.Key ? "RegistryKey" : "RegistryValue",
                Display(record.Identity.Locator), Display(record.Status), null,
                string.Equals(record.Status, "registry-quarantined", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    private static IReadOnlyList<HostFact> Facts(Target target, Guid id) => new[]
    {
        new HostFact("Backup id", id.ToString("N")),
        new HostFact("Type", target.Category),
        new HostFact("Recorded original target", target.DisplayTarget),
        new HostFact("Backup status", target.Status),
        new HostFact("Restore", target.Restorable ? "Eligible; host revalidates original location and backup identity." : "Not restorable in this state.")
    };

    private static HostReport Report(HostFinalStatus status, string summary, Target? target = null) => new()
    {
        Kind = HostActionKind.RestoreBackup,
        Status = status,
        Summary = summary,
        Facts = target == null ? Array.Empty<HostFact>() : new[] { new HostFact("Type", target.Category), new HostFact("Recorded original target", target.DisplayTarget), new HostFact("Backup status", target.Status) }
    };

    private static string Display(string value)
    {
        var text = value.Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ');
        return text.Length <= 500 ? text : text[..500] + "…";
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed record Target(string Category, string DisplayTarget, string Status, long? SizeBytes, bool Restorable);
}
