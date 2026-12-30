/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text;
using System.Text.Json;

namespace BCU_agent.Host;

/// <summary>Writes only to the administrator-provisioned audit directory.</summary>
public sealed class FileHostAudit : IHostAudit
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _hostVersion;
    private Guid? _primaryAttemptId;

    public FileHostAudit(string? path = null)
    {
        _path = path ?? HostPaths.AuditFile;
        _hostVersion = typeof(FileHostAudit).Assembly.GetName().Version?.ToString() ?? "unknown";
        var dir = Path.GetDirectoryName(_path)!;
        if (!Directory.Exists(dir))
            throw new HostSecurityException("AUDIT_NOT_PROVISIONED", "The protected audit directory does not exist.");
    }

    /// <summary>The first audited attempt belongs to the primary action; nested cleanup attempts do not replace it.</summary>
    public Guid? PrimaryAttemptId { get { lock (_gate) return _primaryAttemptId; } }
    public string AuditPath => _path;

    public void Begin(Guid attemptId, HostActionKind kind, string targetDigest)
    {
        lock (_gate)
        {
            if (_primaryAttemptId == null)
                _primaryAttemptId = attemptId;
        }
        Append(new { type = "intent", attemptId, kind = kind.ToString(), targetDigest, hostVersion = _hostVersion, timestampUtc = DateTimeOffset.UtcNow });
    }

    public void Phase(Guid attemptId, string phase) =>
        Append(new { type = "phase", attemptId, phase, timestampUtc = DateTimeOffset.UtcNow });

    public void Finish(Guid attemptId, HostFinalStatus status, string detail) =>
        Append(new { type = "finish", attemptId, status = status.ToString(), detail, timestampUtc = DateTimeOffset.UtcNow });

    private void Append(object value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\n");
        lock (_gate)
        {
            using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }
}
