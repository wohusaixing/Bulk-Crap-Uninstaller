/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent.Shared;

/// <summary>
/// Display-only projection of one finished host action. It is written to the signed-in user's
/// local data directory and may be modified by that user. It is NOT an approval, not a protected
/// audit record, and must never be consumed as permission for another action.
/// </summary>
public sealed class HostResultEnvelope
{
    public const int CurrentSchemaVersion = 1;
    public const string ProjectionNotice = "Display-only projection written by the protected host. It can be modified by this local user and is not an approval or authoritative audit record.";

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public Guid AttemptId { get; init; }
    public string ActionKind { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset FinishedAtUtc { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<HostResultFact> Facts { get; init; } = Array.Empty<HostResultFact>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public string? ErrorCode { get; init; }
    public int? ProcessExitCode { get; init; }
    public HostResultCleanup? Cleanup { get; init; }
    public string ProjectionNote { get; init; } = ProjectionNotice;
}

public sealed record HostResultFact(string Label, string Value);

public sealed record HostResultCleanup(
    string Status,
    string Summary,
    IReadOnlyList<HostResultCleanupItem> Items,
    IReadOnlyList<string> Notes);

public sealed record HostResultCleanupItem(
    string DisplayName,
    string Kind,
    string Confidence,
    string Outcome,
    string? QuarantineId,
    string Message);

public sealed record HostResultLoad(bool Available, string? UnavailableReason, HostResultEnvelope? Result);

/// <summary>
/// Atomic JSON projection files in %LOCALAPPDATA%\BCU-Agent\host-results. The protected host audit
/// remains authoritative. A malformed/future-schema/missing result is reported as unavailable.
/// </summary>
public sealed class HostResultStore
{
    private const string LatestFileName = "latest.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _root;

    public HostResultStore(string? rootDirectory = null)
    {
        _root = Path.GetFullPath(rootDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BCU-Agent", "host-results"));
    }

    public string RootDirectory => _root;

    public static string FileNameFor(Guid attemptId) => "attempt-" + attemptId.ToString("N") + ".json";

    /// <summary>
    /// Writes the attempt file and then latest.json atomically. Callers must treat an exception as
    /// a projection-display failure only; the real action result is never changed by this method.
    /// </summary>
    public void Save(HostResultEnvelope envelope)
    {
        ValidateForWrite(envelope);
        Directory.CreateDirectory(_root);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        AtomicWrite(Path.Combine(_root, FileNameFor(envelope.AttemptId)), bytes);
        AtomicWrite(Path.Combine(_root, LatestFileName), bytes);
    }

    public HostResultLoad ReadLatest() => ReadFile(Path.Combine(_root, LatestFileName));

    public HostResultLoad Read(Guid attemptId) => ReadFile(Path.Combine(_root, FileNameFor(attemptId)));

    /// <summary>Returns valid schema-v1 results newest first; corrupt files are skipped.</summary>
    public IReadOnlyList<HostResultEnvelope> ListRecent(int limit = 20)
    {
        if (limit < 1) return Array.Empty<HostResultEnvelope>();
        try
        {
            if (!Directory.Exists(_root)) return Array.Empty<HostResultEnvelope>();
            var output = new List<HostResultEnvelope>();
            foreach (var file in Directory.EnumerateFiles(_root, "attempt-*.json", SearchOption.TopDirectoryOnly))
            {
                var load = ReadFile(file);
                if (load.Available && load.Result != null)
                    output.Add(load.Result);
            }
            return output.OrderByDescending(x => x.FinishedAtUtc).ThenByDescending(x => x.StartedAtUtc).Take(limit).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<HostResultEnvelope>();
        }
    }

    private HostResultLoad ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new HostResultLoad(false, "No host result projection is available yet.", null);
            var envelope = JsonSerializer.Deserialize<HostResultEnvelope>(File.ReadAllBytes(path), JsonOptions);
            if (envelope == null)
                return new HostResultLoad(false, "The result projection is empty or unreadable.", null);
            if (envelope.SchemaVersion != HostResultEnvelope.CurrentSchemaVersion)
                return new HostResultLoad(false, envelope.SchemaVersion > HostResultEnvelope.CurrentSchemaVersion
                    ? "The result projection uses a newer schema; update the workbench to read it."
                    : "The result projection schema is not supported.", null);
            if (!IsValid(envelope))
                return new HostResultLoad(false, "The result projection is missing required fields or contains invalid values.", null);
            return new HostResultLoad(true, null, envelope);
        }
        catch (JsonException)
        {
            return new HostResultLoad(false, "The result projection JSON is malformed and was ignored.", null);
        }
        catch (NotSupportedException)
        {
            return new HostResultLoad(false, "The result projection JSON is malformed and was ignored.", null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HostResultLoad(false, "The result projection could not be read: " + ex.GetType().Name, null);
        }
    }

    private static void ValidateForWrite(HostResultEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope.SchemaVersion != HostResultEnvelope.CurrentSchemaVersion || !IsValid(envelope))
            throw new InvalidOperationException("Refusing to write an invalid host result envelope.");
    }

    private static bool IsValid(HostResultEnvelope e)
    {
        if (e.AttemptId == Guid.Empty || string.IsNullOrWhiteSpace(e.ActionKind) || string.IsNullOrWhiteSpace(e.Status)
            || e.StartedAtUtc == default || e.FinishedAtUtc == default || e.FinishedAtUtc < e.StartedAtUtc
            || string.IsNullOrWhiteSpace(e.Summary) || e.Facts == null || e.Notes == null)
            return false;
        if (e.Facts.Any(x => x == null || string.IsNullOrWhiteSpace(x.Label) || x.Value == null))
            return false;
        if (e.Notes.Any(x => x == null))
            return false;
        if (e.Cleanup != null)
        {
            if (string.IsNullOrWhiteSpace(e.Cleanup.Status) || string.IsNullOrWhiteSpace(e.Cleanup.Summary)
                || e.Cleanup.Items == null || e.Cleanup.Notes == null)
                return false;
            if (e.Cleanup.Items.Any(x => x == null || string.IsNullOrWhiteSpace(x.DisplayName) || string.IsNullOrWhiteSpace(x.Outcome) || string.IsNullOrWhiteSpace(x.Message))
                || e.Cleanup.Notes.Any(x => x == null))
                return false;
        }
        return true;
    }

    private void AtomicWrite(string destination, byte[] bytes)
    {
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
