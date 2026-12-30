/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BCU_agent.Host;

public sealed record DirectoryEntryIdentity(string RelativePath, bool IsDirectory, long Length, long LastWriteUtcTicks, string? Sha256);

public sealed record DirectoryIdentity(string Path, long RootLastWriteUtcTicks, IReadOnlyList<DirectoryEntryIdentity> Entries, long TotalBytes, string TreeSha256);

/// <summary>
/// Conservative directory quarantine: one ordinary directory already under an allowed per-user
/// root, on the same volume as the protected quarantine. The whole subtree is captured and then
/// moved as one directory (same-volume atomic rename). Reparse points/mount points, encrypted or
/// sparse/offline/device/system entries and multiply-linked files are rejected. It is not a
/// general backup of NTFS metadata and cannot prevent same-user concurrent writes; capture is
/// repeated and pre-move identity must match, otherwise the operation fails stale.
/// </summary>
public sealed partial class FileQuarantineEngine
{
    public DirectoryIdentity CaptureDirectory(string path)
    {
        var full = ValidateDirectorySource(path);
        var first = HashOrdinaryDirectory(full);
        var second = HashOrdinaryDirectory(full);
        if (!SameDirectory(first, second))
            throw new HostSecurityException("DIRECTORY_CHANGED", "The directory tree changed while its identity was being captured.");
        return first;
    }

    public QuarantineResult QuarantineDirectory(DirectoryIdentity approved, Guid attemptId)
    {
        if (attemptId == Guid.Empty)
            return Unsupported("A non-empty attempt id is required.");
        try
        {
            var source = ValidateDirectorySource(approved.Path, requireExisting: false);
            if (!string.Equals(source, approved.Path, StringComparison.OrdinalIgnoreCase))
                return Unsupported("Approved directory path was not canonical.");
            if (!string.Equals(Path.GetPathRoot(source), _sameVolumeRoot, StringComparison.OrdinalIgnoreCase))
                return Unsupported("Only directories on the same volume as the protected quarantine are enabled.");
            if (!Directory.Exists(source))
                return new QuarantineResult(QuarantineOutcome.Stale, "The captured directory no longer exists.");
            var now = CaptureDirectory(source);
            if (!SameDirectory(now, approved))
                return new QuarantineResult(QuarantineOutcome.Stale, "The directory tree identity changed after capture.");
            if (!SameDirectory(now, CaptureDirectory(source)))
                return new QuarantineResult(QuarantineOutcome.Stale, "The directory tree changed just before the move.");

            var attemptDir = Path.Combine(_quarantineRoot, attemptId.ToString("N"));
            if (Directory.Exists(attemptDir) || File.Exists(attemptDir))
                return Unsupported("The quarantine attempt already exists; refusing to overwrite a backup.");
            Directory.CreateDirectory(attemptDir);
            var container = Path.Combine(attemptDir, "directories");
            Directory.CreateDirectory(container);
            var destination = Path.Combine(container, Path.GetFileName(source));
            if (File.Exists(destination) || Directory.Exists(destination))
                return Unsupported("The quarantine destination already exists.");
            var record = new QuarantineRecord(attemptId, source, Path.GetPathRoot(source)!, destination,
                approved.TotalBytes, approved.RootLastWriteUtcTicks, approved.TreeSha256, "directory-prepared");
            WriteDirectoryRecord(attemptDir, record);
            try
            {
                Directory.Move(source, destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var failed = record with { Status = "directory-failed-before-move" };
                TryWriteDirectoryRecord(attemptDir, failed);
                return new QuarantineResult(QuarantineOutcome.Failed, "The atomic same-volume directory move failed; the original was not intentionally deleted.", failed);
            }
            var moved = record with { Status = "directory-quarantined" };
            WriteDirectoryRecord(attemptDir, moved);
            return new QuarantineResult(QuarantineOutcome.Quarantined, "Moved the verified ordinary directory tree to the protected quarantine. Original path no longer exists.", moved);
        }
        catch (HostSecurityException ex)
        {
            return new QuarantineResult(QuarantineOutcome.Unsupported, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new QuarantineResult(QuarantineOutcome.Failed, "The directory quarantine engine could not complete the operation: " + ex.GetType().Name);
        }
    }

    public QuarantineResult RestoreDirectory(Guid attemptId)
    {
        try
        {
            var attemptDir = Path.Combine(_quarantineRoot, attemptId.ToString("N"));
            var record = ReadDirectoryRecord(attemptDir);
            if (record.Status != "directory-quarantined")
                return new QuarantineResult(QuarantineOutcome.Unsupported, "Only a quarantined directory record can be restored.");
            var original = ValidateDirectorySource(record.OriginalPath, requireExisting: false);
            if (!string.Equals(original, record.OriginalPath, StringComparison.OrdinalIgnoreCase))
                return new QuarantineResult(QuarantineOutcome.Unsupported, "The recorded original directory path is not canonical.");
            if (!PathSafety.IsWithin(record.QuarantinedPath, _quarantineRoot))
                return new QuarantineResult(QuarantineOutcome.Unsupported, "Recorded directory backup is outside the quarantine root.");
            if (File.Exists(original) || Directory.Exists(original))
                return new QuarantineResult(QuarantineOutcome.Stale, "Something now exists at the original path. Restore would overwrite new data.");
            if (!Directory.Exists(record.QuarantinedPath))
                return new QuarantineResult(QuarantineOutcome.Stale, "The quarantined directory is missing.");
            var backedUp = HashOrdinaryDirectory(record.QuarantinedPath);
            if (backedUp.TotalBytes != record.Length
                || !string.Equals(backedUp.TreeSha256, record.Sha256, StringComparison.Ordinal)
                || !SameDirectory(backedUp, HashOrdinaryDirectory(record.QuarantinedPath)))
                return new QuarantineResult(QuarantineOutcome.Stale, "The quarantined directory tree no longer matches the recorded identity.");
            var parent = Path.GetDirectoryName(original);
            if (parent == null || !Directory.Exists(parent))
                return new QuarantineResult(QuarantineOutcome.Failed, "The original parent directory no longer exists; it is not recreated implicitly.");
            Directory.Move(record.QuarantinedPath, original);
            var restored = record with { Status = "directory-restored" };
            WriteDirectoryRecord(attemptDir, restored);
            return new QuarantineResult(QuarantineOutcome.Restored, "The quarantined directory tree was moved back to its original path.", restored);
        }
        catch (HostSecurityException ex)
        {
            return new QuarantineResult(QuarantineOutcome.Unsupported, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new QuarantineResult(QuarantineOutcome.Failed, "Directory restore could not complete; the backup was not deleted: " + ex.GetType().Name);
        }
    }

    private string ValidateDirectorySource(string path, bool requireExisting = true)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new HostSecurityException("UNTRUSTED_PATH", "A single canonical directory path is required.");
        if (!Path.IsPathFullyQualified(path))
            throw new HostSecurityException("UNTRUSTED_PATH", "The directory path must be absolute.");
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.IndexOf(':', 2) >= 0)
            throw new HostSecurityException("UNSUPPORTED_STREAM", "Alternate data streams are not supported.");
        if (!_allowedRoots.Any(root => PathSafety.IsWithin(full, root)))
            throw new HostSecurityException("OUTSIDE_ALLOWED_ROOTS", "Directory cleanup only accepts a directory below an allowed per-user data root.");
        if (string.Equals(full, _quarantineRoot, StringComparison.OrdinalIgnoreCase) || PathSafety.IsWithin(full, _quarantineRoot))
            throw new HostSecurityException("UNTRUSTED_PATH", "Quarantine content cannot be used as a cleanup source.");
        PathSafety.EnsureNoReparse(full, finalMustExist: requireExisting);
        if (!requireExisting)
            return full;
        if (!Directory.Exists(full))
            throw new HostSecurityException("UNSUPPORTED_TYPE", "The captured path is not an existing directory.");
        EnsureSafeDirectoryAttributes(File.GetAttributes(full));
        return full;
    }

    private static void EnsureSafeDirectoryAttributes(FileAttributes attributes)
    {
        const FileAttributes rejectedFile = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Device
            | FileAttributes.Encrypted | FileAttributes.SparseFile | FileAttributes.Offline;
        const FileAttributes rejectedDirectory = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Device
            | FileAttributes.Encrypted | FileAttributes.SparseFile | FileAttributes.Offline;
        var directory = (attributes & FileAttributes.Directory) != 0;
        var rejected = directory ? rejectedDirectory : rejectedFile;
        if ((attributes & rejected) != 0)
            throw new HostSecurityException("UNSUPPORTED_TYPE", "The directory tree contains a reparse point/mount point or an encrypted, sparse, offline, device or system entry.");
    }

    private static DirectoryIdentity HashOrdinaryDirectory(string root)
    {
        AlternateStreamInspector.EnsureNoAlternateStreams(root);
        var entries = new List<DirectoryEntryIdentity>();
        var stack = new Stack<string>();
        stack.Push(root);
        long total = 0;
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            var children = Directory.GetFileSystemEntries(dir, "*", SearchOption.TopDirectoryOnly);
            Array.Sort(children, StringComparer.OrdinalIgnoreCase);
            foreach (var child in children)
            {
                var attributes = File.GetAttributes(child);
                EnsureSafeDirectoryAttributes(attributes);
                var relative = Path.GetRelativePath(root, child).Replace('\\', '/');
                if (string.IsNullOrWhiteSpace(relative) || relative == "." || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                    throw new HostSecurityException("UNTRUSTED_PATH", "Directory child escaped the captured root.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    AlternateStreamInspector.EnsureNoAlternateStreams(child);
                    entries.Add(new DirectoryEntryIdentity(relative, true, 0, Directory.GetLastWriteTimeUtc(child).Ticks, null));
                    stack.Push(child);
                }
                else
                {
                    var identity = HashOrdinaryFile(child);
                    total = checked(total + identity.Length);
                    entries.Add(new DirectoryEntryIdentity(relative, false, identity.Length, identity.LastWriteUtcTicks, identity.Sha256));
                }
            }
        }
        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        var rootTicks = Directory.GetLastWriteTimeUtc(root).Ticks;
        var builder = new StringBuilder();
        builder.Append(rootTicks).Append('\n');
        foreach (var e in entries)
            builder.Append(e.IsDirectory ? 'D' : 'F').Append('\u001f').Append(e.RelativePath).Append('\u001f')
                .Append(e.Length).Append('\u001f').Append(e.LastWriteUtcTicks).Append('\u001f').Append(e.Sha256).Append('\n');
        var treeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
        return new DirectoryIdentity(Path.GetFullPath(root), rootTicks, entries, total, treeHash);
    }

    private static bool SameDirectory(DirectoryIdentity a, DirectoryIdentity b)
    {
        if (!string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)
            || a.RootLastWriteUtcTicks != b.RootLastWriteUtcTicks
            || a.TotalBytes != b.TotalBytes
            || !string.Equals(a.TreeSha256, b.TreeSha256, StringComparison.Ordinal)
            || a.Entries.Count != b.Entries.Count)
            return false;
        for (var i = 0; i < a.Entries.Count; i++)
        {
            var x = a.Entries[i];
            var y = b.Entries[i];
            if (x != y)
                return false;
        }
        return true;
    }

    private static void WriteDirectoryRecord(string attemptDir, QuarantineRecord record)
    {
        var path = Path.Combine(attemptDir, "directory-manifest.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryWriteDirectoryRecord(string attemptDir, QuarantineRecord record)
    {
        try { WriteDirectoryRecord(attemptDir, record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static QuarantineRecord ReadDirectoryRecord(string attemptDir)
    {
        var path = Path.Combine(attemptDir, "directory-manifest.json");
        PathSafety.EnsureNoReparse(path);
        return JsonSerializer.Deserialize<QuarantineRecord>(File.ReadAllText(path))
               ?? throw new JsonException("Empty directory quarantine manifest.");
    }
}
