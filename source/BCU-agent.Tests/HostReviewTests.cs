/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Gui;
using BCU_agent.Host;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostReviewTests
{
    [TestMethod]
    public void AuditExport_IsBoundedAllowListedAndExplicitlyDisplayOnly()
    {
        using var area = new ReviewTempArea();
        var audit = new FileHostAudit(Path.Combine(area.AuditDirectory, "host-events.jsonl"));
        var attempt = Guid.NewGuid();
        audit.Begin(attempt, HostActionKind.Uninstall, new string('a', 64));
        audit.Phase(attempt, "launching");
        audit.Finish(attempt, HostFinalStatus.Verified, "finished\r\nsecond line " + new string('x', 700));
        File.AppendAllText(audit.AuditPath, "{broken-json}\n{\"type\":\"hidden\",\"password\":\"hunter2\"}\n");

        var view = HostAuditExporter.Export(audit, 2, area.ReviewStore);

        Assert.IsTrue(view.Truncated);
        Assert.AreEqual(2, view.UnreadableLines);
        Assert.AreEqual(2, view.Events.Count);
        Assert.AreEqual("phase", view.Events[0].Type);
        Assert.AreEqual("finish", view.Events[1].Type);
        Assert.AreEqual(HostFinalStatus.Verified.ToString(), view.Events[1].Status);
        Assert.IsFalse(view.Events[1].Detail!.Contains('\n') || view.Events[1].Detail!.Contains('\r'));
        Assert.IsTrue(view.Events[1].Detail!.Length <= 500);
        StringAssert.Contains(view.Notice, "Display-only");
        var stored = File.ReadAllText(area.ReviewStore.AuditPath);
        Assert.IsFalse(stored.Contains("hunter2"));
        Assert.IsFalse(stored.Contains("password"));
        var read = area.ReviewStore.ReadAudit();
        Assert.IsNull(read.Error);
        Assert.AreEqual(2, read.View!.Events.Count);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostAuditExporter.Export(audit, 0, area.ReviewStore));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostAuditExporter.Export(audit, 501, area.ReviewStore));
    }

    [TestMethod]
    public void BackupList_ShowsFileDirectoryAndRegistryBackupsAsDisplayOnly()
    {
        using var area = new ReviewTempArea();
        var files = area.FileEngine;
        var fileBytes = new byte[] { 1, 5, 9 };
        var originalFile = area.WriteAllowedFile("cache.bin", fileBytes);
        var fileId = Guid.NewGuid();
        Assert.AreEqual(QuarantineOutcome.Quarantined, files.Quarantine(files.Capture(originalFile), fileId).Outcome);
        var originalDirectory = Path.Combine(area.Allowed, "cache-dir");
        Directory.CreateDirectory(Path.Combine(originalDirectory, "nested"));
        File.WriteAllText(Path.Combine(originalDirectory, "nested", "item.txt"), "nested value");
        var dirId = Guid.NewGuid();
        Assert.AreEqual(QuarantineOutcome.Quarantined, files.QuarantineDirectory(files.CaptureDirectory(originalDirectory), dirId).Outcome);
        var registryId = Guid.NewGuid();
        using (var key = area.CreateRegistryKey()) key.SetValue("keep", "registry value", RegistryValueKind.String);
        var registry = area.RegistryEngine;
        var regIdentity = registry.Capture(RegistryTargetKind.Value, RegistryQuarantineEngine.CreateValueLocator(area.RegistryKeyPath, "keep"));
        Assert.AreEqual(QuarantineOutcome.Quarantined, registry.Quarantine(regIdentity, registryId).Outcome);

        var list = area.Backups.BuildListView(area.ReviewStore);

        Assert.AreEqual(3, list.Backups.Count);
        Assert.AreEqual(0, list.UnreadableRecords);
        CollectionAssert.AreEqual(new[] { "Directory", "File", "RegistryValue" }, list.Backups.Select(x => x.Category).OrderBy(x => x).ToArray());
        Assert.IsTrue(list.Backups.All(x => x.Restorable));
        Assert.AreEqual(fileBytes.LongLength, list.Backups.Single(x => x.Id == fileId.ToString("N")).SizeBytes);
        StringAssert.Contains(list.Notice, "Display-only");
        var read = area.ReviewStore.ReadBackups();
        Assert.IsNull(read.Error);
        Assert.AreEqual(3, read.View!.Backups.Count);
    }

    [TestMethod]
    public void RestoreFile_RequiresHostApproval_AuditsAndRefusesOverwrite()
    {
        using var area = new ReviewTempArea();
        var original = area.WriteAllowedFile("restore.dat", new byte[] { 1, 2, 3, 4 });
        var id = Guid.NewGuid();
        Assert.AreEqual(QuarantineOutcome.Quarantined, area.FileEngine.Quarantine(area.FileEngine.Capture(original), id).Outcome);
        var audit = new FileHostAudit(Path.Combine(area.AuditDirectory, "host-events.jsonl"));

        var cancelled = area.Backups.Restore(id, new FixedApproval(false), audit);
        Assert.AreEqual(HostFinalStatus.Cancelled, cancelled.Status);
        Assert.IsFalse(File.Exists(original));
        Assert.IsFalse(audit.PrimaryAttemptId.HasValue);

        var restored = area.Backups.Restore(id, new FixedApproval(true), audit);
        Assert.AreEqual(HostFinalStatus.Verified, restored.Status);
        Assert.AreEqual(HostActionKind.RestoreBackup, restored.Kind);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(original));
        Assert.IsTrue(audit.PrimaryAttemptId.HasValue);
        StringAssert.Contains(File.ReadAllText(audit.AuditPath), "RestoreBackup");

        var secondId = Guid.NewGuid();
        var quarantined = area.FileEngine.Quarantine(area.FileEngine.Capture(original), secondId);
        Assert.AreEqual(QuarantineOutcome.Quarantined, quarantined.Outcome);
        File.WriteAllBytes(original, new byte[] { 9, 9 });

        var stale = area.Backups.Restore(secondId, new FixedApproval(true), audit);

        Assert.AreEqual(HostFinalStatus.Rejected, stale.Status);
        CollectionAssert.AreEqual(new byte[] { 9, 9 }, File.ReadAllBytes(original));
        Assert.IsTrue(File.Exists(quarantined.Record!.QuarantinedPath));
    }

    [TestMethod]
    public void RestoreDirectoryAndRegistry_DispatchThroughExistingEngines()
    {
        using var area = new ReviewTempArea();
        var directory = Path.Combine(area.Allowed, "restore-dir");
        Directory.CreateDirectory(Path.Combine(directory, "child"));
        File.WriteAllText(Path.Combine(directory, "child", "data.txt"), "tree bytes");
        var dirId = Guid.NewGuid();
        Assert.AreEqual(QuarantineOutcome.Quarantined, area.FileEngine.QuarantineDirectory(area.FileEngine.CaptureDirectory(directory), dirId).Outcome);
        var audit = new FileHostAudit(Path.Combine(area.AuditDirectory, "host-events.jsonl"));

        var dirResult = area.Backups.Restore(dirId, new FixedApproval(true), audit);

        Assert.AreEqual(HostFinalStatus.Verified, dirResult.Status, dirResult.Summary);
        Assert.AreEqual("tree bytes", File.ReadAllText(Path.Combine(directory, "child", "data.txt")));

        var registryId = Guid.NewGuid();
        using (var key = area.CreateRegistryKey()) key.SetValue("restore", "original registry value", RegistryValueKind.String);
        var identity = area.RegistryEngine.Capture(RegistryTargetKind.Value, RegistryQuarantineEngine.CreateValueLocator(area.RegistryKeyPath, "restore"));
        Assert.AreEqual(QuarantineOutcome.Quarantined, area.RegistryEngine.Quarantine(identity, registryId).Outcome);
        var registryResult = area.Backups.Restore(registryId, new FixedApproval(true), audit);

        Assert.AreEqual(HostFinalStatus.Verified, registryResult.Status, registryResult.Summary);
        using var check = Registry.CurrentUser.OpenSubKey(area.RegistryRelativePath)!;
        Assert.AreEqual("original registry value", check.GetValue("restore"));
    }

    [TestMethod]
    public void HostReviewLaunchPolicy_AllowsOnlyCheckedInspectionAndRestoreIntents()
    {
        Assert.AreEqual("host-audit --limit 100", HostLaunchPolicy.BuildAuditArguments());
        Assert.AreEqual("host-audit --limit 500", HostLaunchPolicy.BuildAuditArguments(500));
        Assert.AreEqual("list-backups", HostLaunchPolicy.BuildListBackupsArguments());
        var id = new string('a', 32);
        Assert.AreEqual("restore-backup --id " + id, HostLaunchPolicy.BuildRestoreBackupArguments(id));
        foreach (var args in new[] { "host-audit --limit 100", "list-backups", "restore-backup --id " + id })
        {
            var psi = HostLaunchPolicy.CreateStartInfo(args);
            Assert.AreEqual("runas", psi.Verb);
            Assert.IsTrue(psi.UseShellExecute);
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostLaunchPolicy.BuildAuditArguments(0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostLaunchPolicy.BuildAuditArguments(501));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildRestoreBackupArguments("C:\\Windows"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildRestoreBackupArguments(id[..31]));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("host-audit --limit 501"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("restore-backup --id " + id + " --force"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("list-backups --all"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("restore-backup --path C:\\Windows"));
    }

    private sealed class FixedApproval : IHostApprovalUi
    {
        private readonly bool _result;
        public FixedApproval(bool result) => _result = result;
        public int Calls { get; private set; }
        public bool Confirm(ActionProposal proposal) { Calls++; return _result; }
    }

    private sealed class ReviewTempArea : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bcu-review-tests", Guid.NewGuid().ToString("N"));
        public string Allowed { get; }
        public string AuditDirectory { get; }
        public string ReviewStorePath { get; }
        public string RegistryRelativePath { get; }
        public string RegistryKeyPath => @"HKEY_CURRENT_USER\" + RegistryRelativePath;
        public HostReviewStore ReviewStore { get; }
        public FileQuarantineEngine FileEngine { get; }
        public RegistryQuarantineEngine RegistryEngine { get; }
        public HostBackupService Backups { get; }

        public ReviewTempArea()
        {
            Allowed = Path.Combine(_root, "allowed");
            AuditDirectory = Path.Combine(_root, "audit");
            ReviewStorePath = Path.Combine(_root, "review");
            Directory.CreateDirectory(Allowed);
            Directory.CreateDirectory(AuditDirectory);
            ReviewStore = new HostReviewStore(ReviewStorePath);
            FileEngine = new FileQuarantineEngine(Path.Combine(_root, "quarantine"), new[] { Allowed });
            RegistryRelativePath = @"Software\BCU-agent-tests\" + Guid.NewGuid().ToString("N");
            RegistryEngine = new RegistryQuarantineEngine(Path.Combine(_root, "registry-backup"), RegistryKeyPath);
            Backups = new HostBackupService(FileEngine, RegistryEngine);
            Directory.CreateDirectory(Allowed);
            Directory.CreateDirectory(AuditDirectory);
        }

        public string WriteAllowedFile(string name, byte[] bytes)
        {
            var path = Path.Combine(Allowed, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        public RegistryKey CreateRegistryKey() => Registry.CurrentUser.CreateSubKey(RegistryRelativePath, writable: true)!;

        public void Dispose()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(RegistryRelativePath, throwOnMissingSubKey: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
