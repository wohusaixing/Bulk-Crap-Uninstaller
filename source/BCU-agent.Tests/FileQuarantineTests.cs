/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Host;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Runtime.InteropServices;

namespace BCU_agent.Tests;

[TestClass]
public sealed class FileQuarantineTests
{
    [TestMethod]
    public void OrdinaryFile_CanBeQuarantinedAndRestoredWithoutChangingBytes()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var bytes = new byte[] { 1, 5, 9, 42, 255 };
        var approved = engine.Capture(area.WriteUserFile("cache.dat", bytes));
        var attempt = Guid.NewGuid();

        var moved = engine.Quarantine(approved, attempt);

        Assert.AreEqual(QuarantineOutcome.Quarantined, moved.Outcome);
        Assert.IsFalse(File.Exists(approved.Path));
        Assert.IsNotNull(moved.Record);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(moved.Record!.QuarantinedPath));
        Assert.IsTrue(PathSafety.IsWithin(moved.Record.QuarantinedPath, area.Quarantine));

        var restored = engine.Restore(attempt);
        Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome);
        Assert.IsTrue(File.Exists(approved.Path));
        Assert.IsFalse(File.Exists(moved.Record.QuarantinedPath));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(approved.Path));
    }

    [TestMethod]
    public void ChangedFile_AfterCapture_IsStaleAndNotMoved()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var path = area.WriteUserFile("changing.dat", new byte[] { 1, 2, 3 });
        var approved = engine.Capture(path);
        File.WriteAllBytes(path, new byte[] { 9, 9, 9 });

        var result = engine.Quarantine(approved, Guid.NewGuid());

        Assert.AreEqual(QuarantineOutcome.Stale, result.Outcome);
        Assert.IsTrue(File.Exists(path));
        CollectionAssert.AreEqual(new byte[] { 9, 9, 9 }, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void Restore_NeverOverwritesNewFileAtOriginalPath()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var path = area.WriteUserFile("reinstalled.dat", new byte[] { 1, 2, 3 });
        var approved = engine.Capture(path);
        var attempt = Guid.NewGuid();
        var moved = engine.Quarantine(approved, attempt);
        Assert.AreEqual(QuarantineOutcome.Quarantined, moved.Outcome);
        File.WriteAllBytes(path, new byte[] { 7, 7 });

        var restored = engine.Restore(attempt);

        Assert.AreEqual(QuarantineOutcome.Stale, restored.Outcome);
        CollectionAssert.AreEqual(new byte[] { 7, 7 }, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(moved.Record!.QuarantinedPath));
    }

    [TestMethod]
    public void Directories_OutsideAllowedRoots_AndExistingAttemptAreUnsupported()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var dir = Path.Combine(area.Allowed, "directory-candidate");
        Directory.CreateDirectory(dir);
        Assert.ThrowsExactly<HostSecurityException>(() => engine.Capture(dir));
        var outside = Path.Combine(Path.GetTempPath(), "bcu-outside-" + Guid.NewGuid().ToString("N") + ".dat");
        File.WriteAllText(outside, "not approved");
        try { Assert.ThrowsExactly<HostSecurityException>(() => engine.Capture(outside)); }
        finally { File.Delete(outside); }

        var approved = engine.Capture(area.WriteUserFile("once.dat", new byte[] { 1 }));
        var attempt = Guid.NewGuid();
        Assert.AreEqual(QuarantineOutcome.Quarantined, engine.Quarantine(approved, attempt).Outcome);
        var again = engine.Quarantine(approved, attempt);
        Assert.AreEqual(QuarantineOutcome.Stale, again.Outcome);
    }

    [TestMethod]
    public void HardLinkedFile_IsRejectedAsSharedObject()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var path = area.WriteUserFile("shared.dat", new byte[] { 1, 2, 3 });
        var second = Path.Combine(area.Allowed, "shared-second.dat");
        Assert.IsTrue(CreateHardLinkW(second, path, IntPtr.Zero), "Fixture could not create a hard link.");
        var ex = Assert.ThrowsExactly<HostSecurityException>(() => engine.Capture(path));
        Assert.AreEqual("UNSUPPORTED_HARDLINK", ex.Code);
    }

    [TestMethod]
    public void Restore_RejectsQuarantinedFileWhoseBytesWereChanged()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var path = area.WriteUserFile("tamper.dat", new byte[] { 1, 2, 3, 4 });
        var approved = engine.Capture(path);
        var attempt = Guid.NewGuid();
        var moved = engine.Quarantine(approved, attempt);
        Assert.AreEqual(QuarantineOutcome.Quarantined, moved.Outcome);
        File.WriteAllBytes(moved.Record!.QuarantinedPath, new byte[] { 8, 8, 8, 8 });

        var restored = engine.Restore(attempt);

        Assert.AreEqual(QuarantineOutcome.Stale, restored.Outcome);
        Assert.IsFalse(File.Exists(path), "Tampered backup must not be restored over the original location.");
        CollectionAssert.AreEqual(new byte[] { 8, 8, 8, 8 }, File.ReadAllBytes(moved.Record.QuarantinedPath));
    }

    [TestMethod]
    public void FileWithHiddenAlternateDataStream_IsRejectedAndNotMoved()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var path = area.WriteUserFile("with-hidden-ads.dat", new byte[] { 1, 2, 3 });
        File.WriteAllText(path + ":hidden", "must not be silently lost");
        Assert.IsTrue(File.Exists(path + ":hidden"), "Fixture did not create an NTFS alternate stream.");

        var ex = Assert.ThrowsExactly<HostSecurityException>(() => engine.Capture(path));

        Assert.AreEqual("UNSUPPORTED_STREAM", ex.Code);
        Assert.IsTrue(File.Exists(path));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.AreEqual("must not be silently lost", File.ReadAllText(path + ":hidden"));
    }

    [TestMethod]
    public void DirectoryTreeContainingAlternateDataStream_IsRejectedAndNotMoved()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var directory = Path.Combine(area.Allowed, "tree-with-ads");
        var nested = Path.Combine(directory, "nested");
        Directory.CreateDirectory(nested);
        var ordinary = Path.Combine(directory, "plain.dat");
        File.WriteAllText(ordinary, "plain");
        var withAds = Path.Combine(nested, "hidden-ads.dat");
        File.WriteAllText(withAds, "main");
        File.WriteAllText(withAds + ":hidden", "secret stream");
        Assert.IsTrue(File.Exists(withAds + ":hidden"), "Fixture did not create an NTFS alternate stream.");

        var ex = Assert.ThrowsExactly<HostSecurityException>(() => engine.CaptureDirectory(directory));

        Assert.AreEqual("UNSUPPORTED_STREAM", ex.Code);
        Assert.IsTrue(Directory.Exists(directory));
        Assert.IsTrue(File.Exists(ordinary));
        Assert.AreEqual("main", File.ReadAllText(withAds));
        Assert.AreEqual("secret stream", File.ReadAllText(withAds + ":hidden"));
    }

    [TestMethod]
    public void DirectoryWithoutAlternateStreams_StillCapturesAndRestores()
    {
        using var area = new TempArea();
        var engine = area.Engine();
        var directory = Path.Combine(area.Allowed, "clean-tree");
        Directory.CreateDirectory(Path.Combine(directory, "sub"));
        File.WriteAllText(Path.Combine(directory, "one.txt"), "one");
        File.WriteAllText(Path.Combine(directory, "sub", "two.txt"), "two");
        var identity = engine.CaptureDirectory(directory);
        var move = engine.QuarantineDirectory(identity, Guid.NewGuid());

        Assert.AreEqual(QuarantineOutcome.Quarantined, move.Outcome, move.Message);
        Assert.IsFalse(Directory.Exists(directory));
        var restored = engine.RestoreDirectory(move.Record!.AttemptId);
        Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome, restored.Message);
        Assert.AreEqual("one", File.ReadAllText(Path.Combine(directory, "one.txt")));
        Assert.AreEqual("two", File.ReadAllText(Path.Combine(directory, "sub", "two.txt")));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string fileName, string existingFileName, IntPtr securityAttributes);

    private sealed class TempArea : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bcu-quarantine-tests", Guid.NewGuid().ToString("N"));
        public string Allowed => Path.Combine(_root, "allowed");
        public string Quarantine => Path.Combine(_root, "quarantine");
        public TempArea() { Directory.CreateDirectory(Allowed); Directory.CreateDirectory(Quarantine); }
        public FileQuarantineEngine Engine() => new(Quarantine, new[] { Allowed });
        public string WriteUserFile(string name, byte[] bytes)
        {
            var path = Path.Combine(Allowed, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }
        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
