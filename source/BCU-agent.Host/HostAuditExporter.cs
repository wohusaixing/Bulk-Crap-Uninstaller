/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text;
using System.Text.Json;
using BCU_agent.Shared;

namespace BCU_agent.Host;

/// <summary>Exports only an allow-listed, bounded display copy from the protected audit written by the host.</summary>
public static class HostAuditExporter
{
    public const int DefaultLimit = 100;
    public const int MaximumLimit = 500;

    public static HostAuditView Export(FileHostAudit audit, int limit, HostReviewStore? store = null)
    {
        if (limit is < 1 or > MaximumLimit)
            throw new ArgumentOutOfRangeException(nameof(limit), "Audit limit must be between 1 and 500.");
        var valid = new List<HostAuditEventView>();
        var unreadable = 0;
        try
        {
            if (File.Exists(audit.AuditPath))
            {
                using var stream = new FileStream(audit.AuditPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    var parsed = ParseEvent(line);
                    if (parsed == null) unreadable++;
                    else valid.Add(parsed);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            unreadable++;
        }

        var events = valid.Count > limit ? valid.Skip(valid.Count - limit).ToList() : valid;
        var view = new HostAuditView
        {
            SchemaVersion = HostAuditView.CurrentSchemaVersion,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            RequestedLimit = limit,
            Truncated = valid.Count > limit,
            UnreadableLines = unreadable,
            Events = events
        };
        (store ?? new HostReviewStore()).SaveAudit(view);
        return view;
    }

    private static HostAuditEventView? ParseEvent(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var type = String(root, "type", 20);
            if (type is not ("intent" or "phase" or "finish")) return null;
            if (!TryGuid(root, "attemptId", out var attemptId)) return null;
            if (!TryTimestamp(root, "timestampUtc", out var timestamp)) return null;
            return new HostAuditEventView
            {
                TimestampUtc = timestamp,
                Type = type,
                AttemptId = attemptId.ToString("N"),
                Kind = type == "intent" ? String(root, "kind", 40) : null,
                Status = type == "finish" ? String(root, "status", 40) : null,
                Phase = type == "phase" ? String(root, "phase", 80) : null,
                Detail = type == "finish" ? String(root, "detail", 500) : null,
                HostVersion = type == "intent" ? String(root, "hostVersion", 40) : null,
                TargetDigest = type == "intent" ? Digest(root, "targetDigest") : null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? String(JsonElement root, string name, int maxLength)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString();
        if (text == null) return null;
        var sanitized = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var c in text)
        {
            if (sanitized.Length >= maxLength) break;
            sanitized.Append(char.IsControl(c) ? ' ' : c);
        }
        return sanitized.ToString();
    }

    private static bool TryGuid(JsonElement root, string name, out Guid value)
    {
        value = Guid.Empty;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;
        return Guid.TryParse(element.GetString(), out value) && value != Guid.Empty;
    }

    private static bool TryTimestamp(JsonElement root, string name, out DateTimeOffset value)
    {
        value = default;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;
        return DateTimeOffset.TryParse(element.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out value);
    }

    private static string? Digest(JsonElement root, string name)
    {
        var value = String(root, name, 128);
        if (string.IsNullOrEmpty(value)) return null;
        foreach (var c in value) if (!Uri.IsHexDigit(c)) return null;
        return value;
    }
}
