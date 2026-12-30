/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent.Shared;

/// <summary>Display-only copy of recent protected audit events. The user can modify it; the protected audit remains authoritative.</summary>
public sealed class HostAuditEventView
{
    public DateTimeOffset TimestampUtc { get; init; }
    public string Type { get; init; } = string.Empty;
    public string? AttemptId { get; init; }
    public string? Kind { get; init; }
    public string? Status { get; init; }
    public string? Phase { get; init; }
    public string? Detail { get; init; }
    public string? HostVersion { get; init; }
    public string? TargetDigest { get; init; }
}

public sealed class HostAuditView
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public DateTimeOffset GeneratedAtUtc { get; init; }
    public int RequestedLimit { get; init; }
    public bool Truncated { get; init; }
    public int UnreadableLines { get; init; }
    public string Notice { get; init; } = "Display-only copy exported by the protected host. This local file can be modified and is not the authoritative audit or an approval.";
    public IReadOnlyList<HostAuditEventView> Events { get; init; } = Array.Empty<HostAuditEventView>();
}

public sealed class HostBackupEntryView
{
    public string Id { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string DisplayTarget { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset RecordedAtUtc { get; init; }
    public long? SizeBytes { get; init; }
    public bool Restorable { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public sealed class HostBackupListView
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public DateTimeOffset GeneratedAtUtc { get; init; }
    public string Notice { get; init; } = "Display-only backup list produced by the protected host. It is not permission to write; restore is revalidated and confirmed by the host. Records that cannot be read are not listed as restorable.";
    public int UnreadableRecords { get; init; }
    public IReadOnlyList<HostBackupEntryView> Backups { get; init; } = Array.Empty<HostBackupEntryView>();
}

/// <summary>Atomic user-readable review projections under %LOCALAPPDATA%\BCU-Agent\host-review.</summary>
public sealed class HostReviewStore
{
    private const string AuditFileName = "audit-latest.json";
    private const string BackupsFileName = "backups-latest.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _root;

    public HostReviewStore(string? rootDirectory = null)
    {
        _root = Path.GetFullPath(rootDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BCU-Agent", "host-review"));
    }

    public string AuditPath => Path.Combine(_root, AuditFileName);
    public string BackupsPath => Path.Combine(_root, BackupsFileName);

    public void SaveAudit(HostAuditView view) => Save(AuditPath, view);
    public void SaveBackups(HostBackupListView view) => Save(BackupsPath, view);

    public (HostAuditView? View, string? Error) ReadAudit() => Read<HostAuditView>(AuditPath, v => v.SchemaVersion == HostAuditView.CurrentSchemaVersion ? null : "Audit view schema is not supported.", v => v.Events != null);
    public (HostBackupListView? View, string? Error) ReadBackups() => Read<HostBackupListView>(BackupsPath, v => v.SchemaVersion == HostBackupListView.CurrentSchemaVersion ? null : "Backup list schema is not supported.", v => v.Backups != null);

    private static (T? View, string? Error) Read<T>(string path, Func<T, string?> schemaCheck, Func<T, bool> shapeCheck) where T : class
    {
        try
        {
            if (!File.Exists(path)) return (null, "No display copy is available yet.");
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var value = document.Deserialize<T>(JsonOptions);
            if (value == null) return (null, "The display copy is empty.");
            var schemaError = schemaCheck(value);
            if (schemaError != null) return (null, schemaError);
            return shapeCheck(value) ? (value, null) : (null, "The display copy is missing required fields.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return (null, "The display copy is unreadable or corrupt.");
        }
    }

    private void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(_root);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
