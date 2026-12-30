/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BCU_agent.Host;

public enum RegistryTargetKind { Key, Value }

public sealed record RegistryValueSnapshot(string Name, int ValueType, string DataBase64);

public sealed record RegistryKeySnapshot(string Name, IReadOnlyList<RegistryValueSnapshot> Values, IReadOnlyList<RegistryKeySnapshot> SubKeys);

/// <summary>Host-owned immutable backup of exactly one registry key subtree or one value.</summary>
public sealed record RegistryTargetIdentity(
    RegistryTargetKind Kind,
    string Hive,
    string KeyPath,
    string? ValueName,
    RegistryKeySnapshot? KeySnapshot,
    RegistryValueSnapshot? ValueSnapshot,
    string Digest,
    string Locator);

public sealed record RegistryQuarantineRecord(Guid AttemptId, RegistryTargetIdentity Identity, string BackupPath, string Status);

public sealed record RegistryQuarantineResult(QuarantineOutcome Outcome, string Message, RegistryQuarantineRecord? Record = null);

/// <summary>
/// Conservative raw registry backup/delete/restore engine. It preserves structure, value names,
/// registry value types and raw data bytes for a supported type allowlist. It does not preserve or
/// back up ACLs/security descriptors/owner information; callers must not claim that it does.
/// Deletion and restoration use only RegistryKey/advapi32 APIs in-process, not regedit/reg.exe.
/// </summary>
public sealed class RegistryQuarantineEngine
{
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorMoreData = 234;
    private const int MaximumDepth = 32;
    private const int MaximumNodes = 20000;
    private const int MaximumValueBytes = 64 * 1024 * 1024;
    private static readonly HashSet<int> SupportedTypes = new() { 0, 1, 2, 3, 4, 5, 7, 11 };
    private static readonly IReadOnlyDictionary<string, (RegistryHive Hive, string Canonical)> Hives =
        new Dictionary<string, (RegistryHive, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["HKCU"] = (RegistryHive.CurrentUser, "HKEY_CURRENT_USER"),
            ["HKEY_CURRENT_USER"] = (RegistryHive.CurrentUser, "HKEY_CURRENT_USER"),
            ["HKLM"] = (RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE"),
            ["HKEY_LOCAL_MACHINE"] = (RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE"),
            ["HKCR"] = (RegistryHive.ClassesRoot, "HKEY_CLASSES_ROOT"),
            ["HKEY_CLASSES_ROOT"] = (RegistryHive.ClassesRoot, "HKEY_CLASSES_ROOT"),
            ["HKU"] = (RegistryHive.Users, "HKEY_USERS"),
            ["HKEY_USERS"] = (RegistryHive.Users, "HKEY_USERS"),
            ["HKCC"] = (RegistryHive.CurrentConfig, "HKEY_CURRENT_CONFIG"),
            ["HKEY_CURRENT_CONFIG"] = (RegistryHive.CurrentConfig, "HKEY_CURRENT_CONFIG")
        };

    private readonly string _backupRoot;
    private readonly string? _testAllowedPrefix;
    public string BackupRoot => _backupRoot;
    private int _nodeCount;

    /// <summary>
    /// Production uses the admin-protected HostPaths.RegistryQuarantineRoot with HKCU/HKLM/HKCR/HKU/HKCC
    /// keys of reasonable scope. Tests pass a temp backup root and the exact HKCU test prefix.
    /// </summary>
    public RegistryQuarantineEngine(string? backupRoot = null, string? testAllowedPrefix = null)
    {
        if (backupRoot == null)
        {
            _backupRoot = HostPaths.RegistryQuarantineRoot;
            Directory.CreateDirectory(_backupRoot);
            HostRuntimeGuard.EnsureOnlyTrustedWriters(_backupRoot);
        }
        else
        {
            _backupRoot = Path.GetFullPath(backupRoot);
            Directory.CreateDirectory(_backupRoot);
        }
        _testAllowedPrefix = testAllowedPrefix;
    }

    public static string CreateKeyLocator(string keyPath) => NormalizePath(keyPath);

    public static string CreateValueLocator(string keyPath, string valueName)
    {
        if (valueName.Contains('\0', StringComparison.Ordinal))
            throw new HostSecurityException("INVALID_REGISTRY_VALUE", "A registry value name cannot contain NUL.");
        return NormalizePath(keyPath) + "\0" + valueName;
    }

    public RegistryTargetIdentity Capture(RegistryTargetKind kind, string locator)
    {
        var parsed = ParseLocator(kind, locator);
        _nodeCount = 0;
        if (kind == RegistryTargetKind.Key)
        {
            using var key = Open(parsed, writable: false) ?? throw new HostSecurityException("REGISTRY_KEY_MISSING", "The approved registry key no longer exists.");
            var snapshot = ReadKeyTree(key, parsed.Parts[^1], 0);
            var digest = Digest(kind, parsed.HiveName, parsed.KeyPath, null, snapshot, null);
            return new RegistryTargetIdentity(kind, parsed.HiveName, parsed.KeyPath, null, snapshot, null, digest, parsed.HiveName + "\\" + parsed.KeyPath);
        }
        else
        {
            using var key = Open(parsed, writable: false) ?? throw new HostSecurityException("REGISTRY_KEY_MISSING", "The containing registry key no longer exists.");
            var value = ReadRawValue(key, parsed.ValueName!);
            if (value == null)
                throw new HostSecurityException("REGISTRY_VALUE_MISSING", "The approved registry value no longer exists.");
            ValidateValueType(value.ValueType);
            var digest = Digest(kind, parsed.HiveName, parsed.KeyPath, parsed.ValueName, null, value);
            return new RegistryTargetIdentity(kind, parsed.HiveName, parsed.KeyPath, parsed.ValueName, null, value, digest, parsed.HiveName + "\\" + parsed.KeyPath + "\0" + parsed.ValueName);
        }
    }

    /// <summary>Back up/read back, then delete only the captured key or value. No ACL backup is claimed.</summary>
    public RegistryQuarantineResult Quarantine(RegistryTargetIdentity approved, Guid attemptId)
    {
        if (attemptId == Guid.Empty)
            return new RegistryQuarantineResult(QuarantineOutcome.Unsupported, "A non-empty attempt id is required.");
        try
        {
            var current = Capture(approved.Kind, approved.Locator);
            if (!string.Equals(current.Digest, approved.Digest, StringComparison.Ordinal)
                || current.Kind != approved.Kind || !string.Equals(current.Locator, approved.Locator, StringComparison.OrdinalIgnoreCase))
                return new RegistryQuarantineResult(QuarantineOutcome.Stale, "The registry key/value identity changed after capture.");

            var attemptDir = Path.Combine(_backupRoot, "attempt-" + attemptId.ToString("N"));
            if (Directory.Exists(attemptDir) || File.Exists(attemptDir))
                return new RegistryQuarantineResult(QuarantineOutcome.Unsupported, "The registry backup attempt already exists; refusing overwrite.");
            Directory.CreateDirectory(attemptDir);
            var manifestPath = Path.Combine(attemptDir, "registry-manifest.json");
            var prepared = new RegistryQuarantineRecord(attemptId, approved, manifestPath, "prepared");
            WriteManifest(manifestPath, prepared);
            var readBack = ReadManifest(manifestPath);
            if (!SameIdentity(readBack.Identity, approved) || readBack.Status != "prepared")
                return new RegistryQuarantineResult(QuarantineOutcome.Failed, "The registry backup manifest could not be verified; the original was not deleted.", readBack);

            try
            {
                // Last identity check immediately before deleting.
                var immediately = Capture(approved.Kind, approved.Locator);
                if (!string.Equals(immediately.Digest, approved.Digest, StringComparison.Ordinal))
                    return new RegistryQuarantineResult(QuarantineOutcome.Stale, "The registry target changed immediately before deletion; nothing was deleted.");
                DeleteCaptured(approved);
                if (TargetExists(approved))
                    return new RegistryQuarantineResult(QuarantineOutcome.Failed, "Deletion returned but the original registry target still exists.", readBack);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                var failed = readBack with { Status = "failed-after-backup" };
                TryWriteManifest(manifestPath, failed);
                return new RegistryQuarantineResult(QuarantineOutcome.Failed, "Registry deletion failed; the backup was retained. " + ex.Message, failed);
            }

            var quarantined = readBack with { Status = "registry-quarantined" };
            OverwriteManifest(manifestPath, quarantined);
            return new RegistryQuarantineResult(QuarantineOutcome.Quarantined, "Registry target backed up, read back, deleted and verified absent. ACLs/security descriptors are not part of this backup.", quarantined);
        }
        catch (HostSecurityException ex)
        {
            return new RegistryQuarantineResult(QuarantineOutcome.Unsupported, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
        {
            return new RegistryQuarantineResult(QuarantineOutcome.Failed, "Registry quarantine could not complete: " + ex.GetType().Name);
        }
    }

    /// <summary>Restore only into the exact original location, and only when nothing exists there now.</summary>
    public RegistryQuarantineResult Restore(Guid attemptId)
    {
        try
        {
            var manifestPath = Path.Combine(_backupRoot, "attempt-" + attemptId.ToString("N"), "registry-manifest.json");
            var record = ReadManifest(manifestPath);
            if (record.Status != "registry-quarantined")
                return new RegistryQuarantineResult(QuarantineOutcome.Unsupported, "Only a verified quarantined registry record can be restored.", record);
            ValidateIdentityRecord(record.Identity);
            if (TargetExists(record.Identity))
                return new RegistryQuarantineResult(QuarantineOutcome.Stale, "The original registry key/value now exists; refusing to overwrite it.", record);

            var parsed = ParseLocator(record.Identity.Kind, record.Identity.Locator);
            using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, RegistryView.Default);
            if (record.Identity.Kind == RegistryTargetKind.Key)
            {
                RestoreKeyTree(baseKey, parsed, record.Identity.KeySnapshot!);
            }
            else
            {
                using var key = baseKey.CreateSubKey(parsed.KeyPath, writable: true) ?? throw new InvalidOperationException("Could not recreate containing key.");
                WriteRawValue(key, record.Identity.ValueSnapshot!);
            }
            var checkedBack = Capture(record.Identity.Kind, record.Identity.Locator);
            if (!string.Equals(checkedBack.Digest, record.Identity.Digest, StringComparison.Ordinal))
                return new RegistryQuarantineResult(QuarantineOutcome.Failed, "Restore wrote data but readback did not match the original backup; backup retained.", record);
            var restored = record with { Status = "restored" };
            OverwriteManifest(manifestPath, restored);
            return new RegistryQuarantineResult(QuarantineOutcome.Restored, "Registry data restored at its original location and verified against the backup.", restored);
        }
        catch (HostSecurityException ex)
        {
            return new RegistryQuarantineResult(QuarantineOutcome.Unsupported, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException or JsonException)
        {
            return new RegistryQuarantineResult(QuarantineOutcome.Failed, "Registry restore failed; backup retained: " + ex.GetType().Name);
        }
    }

    private RegistryKeySnapshot ReadKeyTree(RegistryKey key, string name, int depth)
    {
        if (depth > MaximumDepth || ++_nodeCount > MaximumNodes)
            throw new HostSecurityException("REGISTRY_TOO_LARGE", "The registry key exceeds the backup depth/node limit.");
        var values = new List<RegistryValueSnapshot>();
        foreach (var valueName in key.GetValueNames().OrderBy(x => x, StringComparer.Ordinal))
        {
            var raw = ReadRawValue(key, valueName) ?? throw new HostSecurityException("REGISTRY_CHANGED", "A registry value disappeared during capture.");
            ValidateValueType(raw.ValueType);
            values.Add(raw);
        }
        var children = new List<RegistryKeySnapshot>();
        foreach (var childName in key.GetSubKeyNames().OrderBy(x => x, StringComparer.Ordinal))
        {
            using var child = key.OpenSubKey(childName, writable: false) ?? throw new HostSecurityException("REGISTRY_CHANGED", "A registry subkey disappeared during capture.");
            children.Add(ReadKeyTree(child, childName, depth + 1));
        }
        return new RegistryKeySnapshot(name, values, children);
    }

    private static RegistryValueSnapshot? ReadRawValue(RegistryKey key, string valueName)
    {
        int length = 0;
        var rc = RegQueryValueExW(key.Handle, valueName, IntPtr.Zero, out var type, null, ref length);
        if (rc == ErrorFileNotFound)
            return null;
        if (rc != ErrorSuccess && rc != ErrorMoreData)
            throw new HostSecurityException("REGISTRY_READ_FAILED", "Could not read raw registry value; Win32 error " + rc + ".");
        if (length < 0 || length > MaximumValueBytes)
            throw new HostSecurityException("REGISTRY_VALUE_TOO_LARGE", "Registry value data exceeds the safety limit.");
        var data = new byte[length];
        if (length > 0)
        {
            rc = RegQueryValueExW(key.Handle, valueName, IntPtr.Zero, out type, data, ref length);
            if (rc == ErrorFileNotFound)
                return null;
            if (rc != ErrorSuccess)
                throw new HostSecurityException("REGISTRY_READ_FAILED", "Could not read raw registry value data; Win32 error " + rc + ".");
            if (length != data.Length)
                Array.Resize(ref data, length);
        }
        return new RegistryValueSnapshot(valueName, type, Convert.ToBase64String(data));
    }

    private static void ValidateValueType(int type)
    {
        if (!SupportedTypes.Contains(type))
            throw new HostSecurityException("UNSUPPORTED_REGISTRY_TYPE", "Registry value type " + type + " is not in the lossless raw backup allowlist.");
    }

    private void DeleteCaptured(RegistryTargetIdentity identity)
    {
        var parsed = ParseLocator(identity.Kind, identity.Locator);
        using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, RegistryView.Default);
        if (identity.Kind == RegistryTargetKind.Value)
        {
            using var key = baseKey.OpenSubKey(parsed.KeyPath, writable: true) ?? throw new InvalidOperationException("Containing registry key is missing.");
            key.DeleteValue(parsed.ValueName!, throwOnMissingValue: true);
            return;
        }
        var parts = parsed.KeyPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            throw new HostSecurityException("UNSUPPORTED_REGISTRY_SCOPE", "Refusing to delete a registry root or broad top-level key.");
        var parentPath = string.Join('\\', parts[..^1]);
        using var parent = baseKey.OpenSubKey(parentPath, writable: true) ?? throw new InvalidOperationException("Parent registry key is missing.");
        parent.DeleteSubKeyTree(parts[^1], throwOnMissingSubKey: true);
    }

    private static void RestoreKeyTree(RegistryKey baseKey, ParsedLocator parsed, RegistryKeySnapshot snapshot)
    {
        using var root = baseKey.CreateSubKey(parsed.KeyPath, writable: true) ?? throw new InvalidOperationException("Could not recreate registry key.");
        RestoreSnapshot(root, snapshot);
    }

    private static void RestoreSnapshot(RegistryKey key, RegistryKeySnapshot snapshot)
    {
        foreach (var value in snapshot.Values)
            WriteRawValue(key, value);
        foreach (var child in snapshot.SubKeys)
        {
            using var childKey = key.CreateSubKey(child.Name, writable: true) ?? throw new InvalidOperationException("Could not recreate registry subkey.");
            RestoreSnapshot(childKey, child);
        }
    }

    private static void WriteRawValue(RegistryKey key, RegistryValueSnapshot value)
    {
        ValidateValueType(value.ValueType);
        var bytes = Convert.FromBase64String(value.DataBase64);
        var rc = RegSetValueExW(key.Handle, value.Name, 0, (uint)value.ValueType, bytes, (uint)bytes.Length);
        if (rc != ErrorSuccess)
            throw new InvalidOperationException("RegSetValueExW failed with Win32 error " + rc + ".");
    }

    private bool TargetExists(RegistryTargetIdentity identity)
    {
        try
        {
            var parsed = ParseLocator(identity.Kind, identity.Locator);
            using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, RegistryView.Default);
            using var key = baseKey.OpenSubKey(parsed.KeyPath, writable: false);
            if (key == null)
                return false;
            return identity.Kind == RegistryTargetKind.Key || ReadRawValue(key, parsed.ValueName!) != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return true; // uncertain => treat as existing, never overwrite
        }
    }

    private static RegistryKey? Open(ParsedLocator parsed, bool writable)
    {
        var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, RegistryView.Default);
        try { return baseKey.OpenSubKey(parsed.KeyPath, writable); }
        finally { baseKey.Dispose(); }
    }

    private ParsedLocator ParseLocator(RegistryTargetKind kind, string locator)
    {
        if (string.IsNullOrWhiteSpace(locator))
            throw new HostSecurityException("INVALID_REGISTRY_PATH", "Registry locator is empty.");
        var rawKey = locator;
        string? valueName = null;
        if (kind == RegistryTargetKind.Value)
        {
            var separator = locator.IndexOf('\0');
            if (separator <= 0)
                throw new HostSecurityException("INVALID_REGISTRY_LOCATOR", "A registry value locator must contain its key and value name.");
            rawKey = locator[..separator];
            valueName = locator[(separator + 1)..];
            if (valueName.Any(c => c == '\r' || c == '\n'))
                throw new HostSecurityException("INVALID_REGISTRY_VALUE", "Invalid registry value name.");
        }
        else if (locator.Contains('\0', StringComparison.Ordinal))
        {
            throw new HostSecurityException("INVALID_REGISTRY_LOCATOR", "A registry key locator cannot contain a value name.");
        }
        var normalized = NormalizePath(rawKey);
        var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            throw new HostSecurityException("UNSUPPORTED_REGISTRY_SCOPE", "Registry root/broad key is not an eligible cleanup target.");
        var hive = parts[0];
        var hiveInfo = Hives[hive];
        var keyPath = string.Join('\\', parts.Skip(1));
        if (_testAllowedPrefix != null)
        {
            var prefix = _testAllowedPrefix.TrimEnd('\\');
            if (!normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                && !normalized.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
                throw new HostSecurityException("OUTSIDE_TEST_REGISTRY_ROOT", "Tests may only operate below the dedicated HKCU test prefix.");
        }
        else if (parts.Length < 3)
        {
            throw new HostSecurityException("UNSUPPORTED_REGISTRY_SCOPE", "Refusing a registry root or broad first-level key as a cleanup target.");
        }
        return new ParsedLocator(hiveInfo.Hive, hiveInfo.Canonical, keyPath, valueName, parts);
    }

    private static string NormalizePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.IndexOfAny(new[] { '\r', '\n', '/', '\0' }) >= 0)
            throw new HostSecurityException("INVALID_REGISTRY_PATH", "Invalid registry key path.");
        var parts = raw.Trim().TrimEnd('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !Hives.TryGetValue(parts[0], out var root))
            throw new HostSecurityException("UNSUPPORTED_REGISTRY_HIVE", "Only explicit HKCU/HKLM/HKCR/HKU/HKCC registry roots are accepted.");
        if (parts.Skip(1).Any(p => p is "." or ".." || string.IsNullOrWhiteSpace(p)))
            throw new HostSecurityException("INVALID_REGISTRY_PATH", "Registry path has an empty or relative segment.");
        return string.Join('\\', new[] { root.Canonical }.Concat(parts.Skip(1)));
    }

    private static void ValidateIdentityRecord(RegistryTargetIdentity identity)
    {
        var actual = Digest(identity.Kind, identity.Hive, identity.KeyPath, identity.ValueName, identity.KeySnapshot, identity.ValueSnapshot);
        if (!string.Equals(actual, identity.Digest, StringComparison.Ordinal))
            throw new HostSecurityException("CORRUPT_REGISTRY_BACKUP", "Registry backup digest does not match its content.");
    }

    private static string Digest(RegistryTargetKind kind, string hive, string keyPath, string? valueName, RegistryKeySnapshot? key, RegistryValueSnapshot? value)
    {
        var json = JsonSerializer.Serialize(new { kind, hive, keyPath, valueName, key, value });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static bool SameIdentity(RegistryTargetIdentity a, RegistryTargetIdentity b) =>
        a.Kind == b.Kind && a.Locator == b.Locator && a.Digest == b.Digest;

    private static void WriteManifest(string path, RegistryQuarantineRecord record)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static void TryWriteManifest(string path, RegistryQuarantineRecord record)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(record));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void OverwriteManifest(string path, RegistryQuarantineRecord record)
    {
        var tmp = path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(JsonSerializer.SerializeToUtf8Bytes(record));
            stream.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static RegistryQuarantineRecord ReadManifest(string path)
    {
        var record = JsonSerializer.Deserialize<RegistryQuarantineRecord>(File.ReadAllBytes(path)) ?? throw new JsonException("Empty registry manifest.");
        ValidateIdentityRecord(record.Identity);
        return record;
    }

    private sealed record ParsedLocator(RegistryHive Hive, string HiveName, string KeyPath, string? ValueName, string[] Parts);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegQueryValueExW", SetLastError = false)]
    private static extern int RegQueryValueExW(SafeRegistryHandle hKey, string? valueName, IntPtr reserved, out int type, byte[]? data, ref int dataLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegSetValueExW", SetLastError = false)]
    private static extern int RegSetValueExW(SafeRegistryHandle hKey, string? valueName, uint reserved, uint type, byte[] data, uint dataLength);
}
