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

    public FileHostAudit(string? path = null)
    {
        _path = path ?? HostPaths.AuditFile;
        _hostVersion = typeof(FileHostAudit).Assembly.GetName().Version?.ToString() ?? "unknown";
        var dir = Path.GetDirectoryName(_path)!;
        if (!Directory.Exists(dir))
            throw new HostSecurityException("AUDIT_NOT_PROVISIONED", "The protected audit directory does not exist.");
    }

    public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) =>
        Append(new { type = "intent", attemptId, kind = kind.ToString(), targetDigest, hostVersion = _hostVersion, timestampUtc = DateTimeOffset.UtcNow });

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
