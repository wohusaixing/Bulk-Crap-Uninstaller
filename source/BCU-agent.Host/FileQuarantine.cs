/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BCU_agent.Host;

public sealed record FileIdentity(string Path, long Length, long LastWriteUtcTicks, string Sha256);

public sealed record QuarantineRecord(
    Guid AttemptId,
    string OriginalPath,
    string OriginalVolumeRoot,
    string QuarantinedPath,
    long Length,
    long LastWriteUtcTicks,
    string Sha256,
    string Status);

public enum QuarantineOutcome { Quarantined, Restored, Stale, Unsupported, Failed }

public sealed record QuarantineResult(QuarantineOutcome Outcome, string Message, QuarantineRecord? Record = null);

/// <summary>
/// Experimental cleanup primitive only: one ordinary file on the same volume is moved into the
/// protected quarantine and can be moved back. It does not discover candidates, does not handle
/// directories, reparse points, alternate streams or hard links, and is not wired into the host UI.
/// </summary>
public sealed partial class FileQuarantineEngine
{
    private readonly string _quarantineRoot;
    private readonly string[] _allowedRoots;
    private readonly string _sameVolumeRoot;
    public string QuarantineRoot => _quarantineRoot;

    public FileQuarantineEngine(string? quarantineRoot = null, IEnumerable<string>? allowedRootsForTests = null)
    {
        if (quarantineRoot == null)
        {
            _quarantineRoot = HostPaths.QuarantineRoot;
            Directory.CreateDirectory(_quarantineRoot);
            HostRuntimeGuard.EnsureOnlyTrustedWriters(_quarantineRoot);
            _sameVolumeRoot = Path.GetPathRoot(HostPaths.DataRoot)!;
        }
        else
        {
            _quarantineRoot = Path.GetFullPath(quarantineRoot);
            _sameVolumeRoot = Path.GetPathRoot(_quarantineRoot)!;
        }
        _allowedRoots = (allowedRootsForTests ?? new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        }).Where(x => !string.IsNullOrWhiteSpace(x)).Select(Path.GetFullPath).ToArray();
        Directory.CreateDirectory(_quarantineRoot);
    }

    public FileIdentity Capture(string path)
    {
        var full = ValidateSource(path);
        var identity = HashOrdinaryFile(full);
        if (!string.Equals(identity.Path, full, StringComparison.Ordinal))
            throw new HostSecurityException("UNTRUSTED_PATH", "File path did not normalize to the approved path.");
        return identity;
    }

    /// <summary>Quarantine exactly the captured ordinary file. Changed identity or existing backup is stale.</summary>
    public QuarantineResult Quarantine(FileIdentity approved, Guid attemptId)
    {
        if (attemptId == Guid.Empty)
            return Unsupported("A non-empty attempt id is required.");
        try
        {
            var source = ValidateSource(approved.Path, requireExistingFile: false);
            if (!string.Equals(source, approved.Path, StringComparison.OrdinalIgnoreCase))
                return Unsupported("Approved path was not canonical.");
            if (!string.Equals(Path.GetPathRoot(source), _sameVolumeRoot, StringComparison.OrdinalIgnoreCase))
                return Unsupported("Only files on the same NTFS volume as the protected quarantine are enabled.");
            if (File.Exists(source) == false)
                return new QuarantineResult(QuarantineOutcome.Stale, "The captured file no longer exists.");
            var now = HashOrdinaryFile(source);
            if (!Same(now, approved))
                return new QuarantineResult(QuarantineOutcome.Stale, "The file's length, timestamp or content changed after capture.");

            var attemptDir = Path.Combine(_quarantineRoot, attemptId.ToString("N"));
            if (Directory.Exists(attemptDir) || File.Exists(attemptDir))
                return Unsupported("The quarantine attempt already exists; refusing to overwrite a backup.");
            Directory.CreateDirectory(Path.Combine(attemptDir, "files"));
            var destination = Path.Combine(attemptDir, "files", Path.GetFileName(source));
            if (File.Exists(destination) || Directory.Exists(destination))
                return Unsupported("The quarantine destination already exists.");
            var record = new QuarantineRecord(attemptId, source, Path.GetPathRoot(source)!, destination,
                approved.Length, approved.LastWriteUtcTicks, approved.Sha256, "prepared");
            WriteRecord(attemptDir, record);

            try
            {
                File.Move(source, destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var failed = record with { Status = "failed-before-move" };
                TryWriteRecord(attemptDir, failed);
                return new QuarantineResult(QuarantineOutcome.Failed, "The atomic same-volume move failed; the original was not intentionally deleted.", failed);
            }
            var moved = record with { Status = "quarantined" };
            WriteRecord(attemptDir, moved);
            return new QuarantineResult(QuarantineOutcome.Quarantined, "Moved to the protected quarantine. Original path no longer exists.", moved);
        }
        catch (HostSecurityException ex)
        {
            return new QuarantineResult(QuarantineOutcome.Unsupported, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new QuarantineResult(QuarantineOutcome.Failed, "The quarantine engine could not complete the operation: " + ex.GetType().Name);
        }
    }

    /// <summary>Move the same verified bytes back, only if the original path is still absent.</summary>
    public QuarantineResult Restore(Guid attemptId)
    {
        try
        {
            var attemptDir = Path.Combine(_quarantineRoot, attemptId.ToString("N"));
            var record = ReadRecord(attemptDir);
            if (record.Status != "quarantined")
                return new QuarantineResult(QuarantineOutcome.Unsupported, "Only a quarantined record can be restored.");
            var original = ValidateSource(record.OriginalPath, requireExistingFile: false);
            if (!string.Equals(original, record.OriginalPath, StringComparison.OrdinalIgnoreCase))
                return new QuarantineResult(QuarantineOutcome.Unsupported, "The recorded original path is not canonical.");
            if (!PathSafety.IsWithin(record.QuarantinedPath, _quarantineRoot))
                return new QuarantineResult(QuarantineOutcome.Unsupported, "Recorded backup is outside the quarantine root.");
            if (File.Exists(original) || Directory.Exists(original))
                return new QuarantineResult(QuarantineOutcome.Stale, "Something now exists at the original path. Restore would overwrite new data.");
            if (!File.Exists(record.QuarantinedPath))
                return new QuarantineResult(QuarantineOutcome.Stale, "The quarantined file is missing.");
            var backedUp = HashOrdinaryFile(record.QuarantinedPath);
            if (backedUp.Length != record.Length || backedUp.LastWriteUtcTicks != record.LastWriteUtcTicks
                || !string.Equals(backedUp.Sha256, record.Sha256, StringComparison.Ordinal))
                return new QuarantineResult(QuarantineOutcome.Stale, "The quarantined bytes no longer match the recorded identity.");
            var parent = Path.GetDirectoryName(original);
            if (parent == null || !Directory.Exists(parent))
                return new QuarantineResult(QuarantineOutcome.Failed, "The original parent directory no longer exists; it is not recreated implicitly.");
            File.Move(record.QuarantinedPath, original);
            var restored = record with { Status = "restored" };
            WriteRecord(attemptDir, restored);
            return new QuarantineResult(QuarantineOutcome.Restored, "The quarantined file was moved back to its original path.", restored);
        }
        catch (HostSecurityException ex)
        {
            return new QuarantineResult(QuarantineOutcome.Unsupported, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new QuarantineResult(QuarantineOutcome.Failed, "Restore could not complete; the backup was not deleted: " + ex.GetType().Name);
        }
    }

    private string ValidateSource(string path, bool requireExistingFile = true)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new HostSecurityException("UNTRUSTED_PATH", "A single canonical file path is required.");
        if (!Path.IsPathFullyQualified(path))
            throw new HostSecurityException("UNTRUSTED_PATH", "The file path must be absolute.");
        var full = Path.GetFullPath(path);
        if (full.IndexOf(':', 2) >= 0)
            throw new HostSecurityException("UNSUPPORTED_STREAM", "Alternate data streams are not supported.");
        if (!_allowedRoots.Any(root => PathSafety.IsWithin(full, root)))
            throw new HostSecurityException("OUTSIDE_ALLOWED_ROOTS", "This cleanup primitive only accepts a file below an allowed per-user data root.");
        if (string.Equals(full, _quarantineRoot, StringComparison.OrdinalIgnoreCase) || PathSafety.IsWithin(full, _quarantineRoot))
            throw new HostSecurityException("UNTRUSTED_PATH", "Quarantine content cannot be used as a new cleanup source.");
        PathSafety.EnsureNoReparse(full, finalMustExist: requireExistingFile);
        if (!requireExistingFile)
            return full;
        var attributes = File.GetAttributes(full);
        if ((attributes & FileAttributes.Directory) != 0)
            throw new HostSecurityException("UNSUPPORTED_TYPE", "Only ordinary files are supported; directories are not enabled.");
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Device)) != 0)
            throw new HostSecurityException("UNSUPPORTED_TYPE", "Reparse points, device files and system files are not supported.");
        return full;
    }

    private static FileIdentity HashOrdinaryFile(string path)
    {
        EnsureSingleHardLink(path);
        AlternateStreamInspector.EnsureNoAlternateStreams(path);
        var info = new FileInfo(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var beforeLength = stream.Length;
        var beforeWrite = File.GetLastWriteTimeUtc(path).Ticks;
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        var afterWrite = File.GetLastWriteTimeUtc(path).Ticks;
        if (stream.Length != beforeLength || beforeWrite != afterWrite || info.Length != beforeLength)
            throw new HostSecurityException("FILE_CHANGED", "The file changed while its identity was being read.");
        return new FileIdentity(Path.GetFullPath(path), beforeLength, beforeWrite, hash);
    }

    /// <summary>A hard link shares the file object with other paths; moving one path is not cleanup of an isolated file.</summary>
    private static void EnsureSingleHardLink(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new HostSecurityException("UNSUPPORTED_OS", "The quarantine primitive is Windows-only.");
        using var handle = CreateFileW(path, 0x80 /* FILE_READ_ATTRIBUTES */, 7 /* read/write/delete share */,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS */, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new HostSecurityException("FILE_OPEN_FAILED", "Could not open the candidate to inspect its link count.");
        if (!GetFileInformationByHandle(handle, out var info))
            throw new HostSecurityException("FILE_IDENTITY_FAILED", "Could not read the candidate's file identity.");
        if (info.NumberOfLinks != 1)
            throw new HostSecurityException("UNSUPPORTED_HARDLINK", "Files with more than one hard link are not supported for cleanup.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    private static bool Same(FileIdentity a, FileIdentity b) =>
        a.Length == b.Length && a.LastWriteUtcTicks == b.LastWriteUtcTicks && string.Equals(a.Sha256, b.Sha256, StringComparison.Ordinal);

    private static QuarantineResult Unsupported(string message) => new(QuarantineOutcome.Unsupported, message);

    private static void WriteRecord(string attemptDir, QuarantineRecord record)
    {
        var path = Path.Combine(attemptDir, "manifest.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryWriteRecord(string attemptDir, QuarantineRecord record)
    {
        try { WriteRecord(attemptDir, record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static QuarantineRecord ReadRecord(string attemptDir)
    {
        var path = Path.Combine(attemptDir, "manifest.json");
        PathSafety.EnsureNoReparse(path);
        return JsonSerializer.Deserialize<QuarantineRecord>(File.ReadAllText(path))
               ?? throw new JsonException("Empty quarantine manifest.");
    }
}
