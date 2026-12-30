/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Host;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Runtime.InteropServices;
using UninstallTools;
using UninstallTools.Junk.Confidence;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostCleanupTests
{
    [TestMethod]
    public async Task VerifiedUninstall_DefaultSelectedFileIsReviewedAndQuarantinedUsingFrozenInputs()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var file = area.File("cache.dat", new byte[] { 1, 2, 3, 4 });
        var candidate = Candidate(file, "Good", CleanupReviewState.DefaultSelected);
        var scanner = new FakeResidualScanner(candidate);
        var ui = new FakeCleanupReview(p => p.Candidates.Where(x => x.ReviewState == CleanupReviewState.DefaultSelected).ToList());
        var launcher = new FakeUninstaller(_ => { target.DisplayName = "MUTATED-AFTER-CAPTURE"; return new ChildProcessResult(0, false, "removed"); });
        var host = Host(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()), launcher, scanner, ui, area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Verified, report.Status);
        Assert.AreEqual(CleanupSessionStatus.Completed, report.Cleanup?.Status, report.Cleanup?.Summary);
        var item = report.Cleanup!.Items.Single();
        Assert.AreEqual(QuarantineOutcome.Quarantined, item.Outcome);
        Assert.IsFalse(File.Exists(file));
        Assert.IsTrue(File.Exists(item.Record!.QuarantinedPath));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(item.Record.QuarantinedPath));
        // The closure was captured before the third-party launcher changed the original object.
        Assert.AreEqual("Fixture App", scanner.ReceivedTargets!.Single().DisplayName);
        Assert.AreEqual(1, scanner.Calls);
        Assert.AreEqual(1, ui.Calls);
    }

    [TestMethod]
    public async Task DefaultSelectedCandidate_IsNotMovedWhenUserSelectsNothing()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var file = area.File("keep.dat", new byte[] { 7, 8 });
        var candidate = Candidate(file, "VeryGood", CleanupReviewState.DefaultSelected);
        var scanner = new FakeResidualScanner(candidate);
        var ui = new FakeCleanupReview(_ => Array.Empty<CleanupCandidate>());
        var host = Host(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()), new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), scanner, ui, area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.NoSelection, report.Cleanup?.Status, report.Cleanup?.Summary);
        Assert.AreEqual(0, report.Cleanup!.Items.Count);
        Assert.IsTrue(File.Exists(file));
        Assert.IsTrue(candidate.ReviewState == CleanupReviewState.DefaultSelected);
    }

    [TestMethod]
    public async Task OnlyExplicitlySelectedSupportedFileIsMoved_DefaultFileRemains()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var defaultFile = area.File("default.dat", new byte[] { 1 });
        var reviewFile = area.File("review.dat", new byte[] { 2 });
        var evidence = new[] { new CleanupEvidence(4, "connection"), new CleanupEvidence(-2, "weak signal") };
        var defaultCandidate = Candidate(defaultFile, "Good", CleanupReviewState.DefaultSelected);
        var reviewCandidate = new CleanupCandidate(reviewFile, "FileSystemJunk", CleanupKind.File, "Good", evidence, true, CleanupReviewState.ReviewRequired, "Negative evidence; review required", reviewFile);
        var scanner = new FakeResidualScanner(defaultCandidate, reviewCandidate);
        var ui = new FakeCleanupReview(_ => new[] { reviewCandidate });
        var host = Host(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()), new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), scanner, ui, area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Completed, report.Cleanup?.Status, report.Cleanup?.Summary);
        Assert.AreEqual(reviewFile, report.Cleanup!.Items.Single().Candidate.TargetPath);
        Assert.IsFalse(File.Exists(reviewFile));
        Assert.IsTrue(File.Exists(defaultFile), "A default-checked candidate the user deselected must not be moved.");
    }

    [TestMethod]
    public async Task SelectedUnsupportedDirectory_RejectsWholeCleanupBeforeAnyFileMove()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var file = area.File("good.dat", new byte[] { 5 });
        var directory = Path.Combine(area.Allowed, "residual-dir");
        Directory.CreateDirectory(directory);
        var good = Candidate(file, "Good", CleanupReviewState.DefaultSelected);
        var unsupported = new CleanupCandidate(directory, "FileSystemJunk", CleanupKind.Directory, "VeryGood",
            Array.Empty<CleanupEvidence>(), false, CleanupReviewState.Unsupported, "Directory cleanup not implemented", directory);
        var scanner = new FakeResidualScanner(good, unsupported);
        var ui = new FakeCleanupReview(_ => new[] { good, unsupported });
        var audit = new CleanupAudit();
        var host = new ProtectedHost(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()),
            new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), new FixedApproval(true), audit,
            residualScanner: scanner, cleanupReviewUi: ui, quarantine: area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Rejected, report.Cleanup?.Status, report.Cleanup?.Summary);
        Assert.AreEqual(0, report.Cleanup!.Items.Count);
        Assert.IsTrue(File.Exists(file), "Unsupported selection must reject the whole cleanup before moving supported files.");
        Assert.IsTrue(Directory.Exists(directory));
        Assert.IsFalse(audit.Events.Any(x => x.Contains("CleanupFiles")), "No cleanup attempt may start before selection validation.");
    }

    [TestMethod]
    public async Task CleanupUi_IsNeverCalledWhenUninstallIsCancelledUnverifiedOrConfounded()
    {
        // Cancellation.
        using var area1 = new TempCleanupArea();
        var target1 = area1.TargetApp();
        var scanner1 = new FakeResidualScanner(Candidate(area1.File("x.dat", new byte[] { 1 }), "Good", CleanupReviewState.DefaultSelected));
        var ui1 = new FakeCleanupReview(_ => throw new AssertFailedException("No cleanup UI after cancel"));
        var host1 = new ProtectedHost(new QueuedScanner(new[] { target1 }), new FakeUninstaller(_ => throw new AssertFailedException("no launch")), new FixedApproval(false), new CleanupAudit(), residualScanner: scanner1, cleanupReviewUi: ui1, quarantine: area1.Engine);
        var cancelled = await host1.UninstallAsync(AppIdentity.Create(target1));
        Assert.AreEqual(HostFinalStatus.Cancelled, cancelled.Status);
        Assert.IsNull(cancelled.Cleanup);
        Assert.AreEqual(0, ui1.Calls);

        // Exit 0 but target remains -> unverified.
        using var area2 = new TempCleanupArea();
        var target2 = area2.TargetApp();
        var scanner2 = new FakeResidualScanner(Candidate(area2.File("y.dat", new byte[] { 2 }), "Good", CleanupReviewState.DefaultSelected));
        var ui2 = new FakeCleanupReview(_ => throw new AssertFailedException("No cleanup UI after unverified"));
        var host2 = Host(new QueuedScanner(new[] { target2 }, new[] { target2 }, new[] { target2 }), new FakeUninstaller(_ => new ChildProcessResult(0, false, "noop")), scanner2, ui2, area2.Engine);
        var unverified = await host2.UninstallAsync(AppIdentity.Create(target2));
        Assert.AreEqual(HostFinalStatus.Unverified, unverified.Status);
        Assert.IsFalse(unverified.CleanupEligible);
        Assert.IsNull(unverified.Cleanup);
        Assert.AreEqual(0, ui2.Calls);

        // Unrelated app appeared during uninstall -> attribution confounded, no cleanup UI.
        using var area3 = new TempCleanupArea();
        var target3 = area3.TargetApp();
        var unrelated = MsiApp("Unrelated Appearing", "9.0");
        var scanner3 = new FakeResidualScanner(Candidate(area3.File("z.dat", new byte[] { 3 }), "Good", CleanupReviewState.DefaultSelected));
        var ui3 = new FakeCleanupReview(_ => throw new AssertFailedException("No cleanup UI after confounded uninstall"));
        var host3 = Host(new QueuedScanner(new[] { target3 }, new[] { target3 }, new[] { unrelated }), new FakeUninstaller(_ => new ChildProcessResult(0, false, "target removed")), scanner3, ui3, area3.Engine);
        var confounded = await host3.UninstallAsync(AppIdentity.Create(target3));
        Assert.AreEqual(HostFinalStatus.Unverified, confounded.Status);
        Assert.IsFalse(confounded.CleanupEligible);
        Assert.IsNull(confounded.Cleanup);
        Assert.AreEqual(0, ui3.Calls);
    }

    [TestMethod]
    public async Task SupportedDirectory_IsReviewedQuarantinedAtomicallyAndRestoredWithIdenticalBytes()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var tree = Path.Combine(area.Allowed, "residual-tree");
        Directory.CreateDirectory(Path.Combine(tree, "nested", "deeper"));
        var rootBytes = new byte[] { 1, 3, 5, 7 };
        var nestedBytes = new byte[] { 9, 8, 7 };
        File.WriteAllBytes(Path.Combine(tree, "root.bin"), rootBytes);
        File.WriteAllBytes(Path.Combine(tree, "nested", "deeper", "cache.bin"), nestedBytes);
        var candidate = new CleanupCandidate(tree, "FileSystemJunk", CleanupKind.Directory, "VeryGood",
            Array.Empty<CleanupEvidence>(), true, CleanupReviewState.DefaultSelected, "Supported eligible directory", tree);
        var scanner = new FakeResidualScanner(candidate);
        var ui = new FakeCleanupReview(p => p.Candidates.Where(x => x.ReviewState == CleanupReviewState.DefaultSelected).ToList());
        var host = Host(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()),
            new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), scanner, ui, area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Completed, report.Cleanup?.Status, report.Cleanup?.Summary);
        var item = report.Cleanup!.Items.Single();
        Assert.AreEqual(QuarantineOutcome.Quarantined, item.Outcome, item.Message);
        Assert.AreEqual(CleanupKind.Directory, item.Candidate.Kind);
        Assert.IsFalse(Directory.Exists(tree), "The approved directory must no longer exist at its original path.");
        var backup = item.Record!.QuarantinedPath;
        Assert.IsTrue(Directory.Exists(backup));
        Assert.AreEqual("directory-quarantined", item.Record.Status);
        CollectionAssert.AreEqual(rootBytes, File.ReadAllBytes(Path.Combine(backup, "root.bin")));
        CollectionAssert.AreEqual(nestedBytes, File.ReadAllBytes(Path.Combine(backup, "nested", "deeper", "cache.bin")));

        var restored = area.Engine.RestoreDirectory(item.Record.AttemptId);
        Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome, restored.Message);
        Assert.IsTrue(Directory.Exists(tree));
        Assert.IsFalse(Directory.Exists(backup));
        CollectionAssert.AreEqual(rootBytes, File.ReadAllBytes(Path.Combine(tree, "root.bin")));
        CollectionAssert.AreEqual(nestedBytes, File.ReadAllBytes(Path.Combine(tree, "nested", "deeper", "cache.bin")));
    }

    [TestMethod]
    public async Task SelectedSupportedDirectory_OnlyChosenDirectoryMoves_DefaultUnchosenDirectoryRemains()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var chosen = Path.Combine(area.Allowed, "chosen-dir");
        var defaultUnchosen = Path.Combine(area.Allowed, "default-dir");
        Directory.CreateDirectory(chosen);
        Directory.CreateDirectory(defaultUnchosen);
        File.WriteAllText(Path.Combine(chosen, "x.txt"), "chosen");
        File.WriteAllText(Path.Combine(defaultUnchosen, "y.txt"), "keep");
        var chosenCandidate = new CleanupCandidate(chosen, "FileSystemJunk", CleanupKind.Directory, "Good",
            Array.Empty<CleanupEvidence>(), true, CleanupReviewState.DefaultSelected, "Supported eligible directory", chosen);
        var defaultCandidate = new CleanupCandidate(defaultUnchosen, "FileSystemJunk", CleanupKind.Directory, "VeryGood",
            Array.Empty<CleanupEvidence>(), true, CleanupReviewState.DefaultSelected, "Supported eligible directory", defaultUnchosen);
        var scanner = new FakeResidualScanner(chosenCandidate, defaultCandidate);
        var ui = new FakeCleanupReview(_ => new[] { chosenCandidate });
        var host = Host(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()),
            new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), scanner, ui, area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Completed, report.Cleanup?.Status, report.Cleanup?.Summary);
        Assert.AreEqual(chosen, report.Cleanup!.Items.Single().Candidate.TargetPath);
        Assert.IsFalse(Directory.Exists(chosen));
        Assert.IsTrue(Directory.Exists(defaultUnchosen), "A default directory the user unchecked must remain untouched.");
        Assert.AreEqual("keep", File.ReadAllText(Path.Combine(defaultUnchosen, "y.txt")));
    }

    [TestMethod]
    public void DirectoryEligibility_RejectsDirectoryContainingHardLinkOrReparsePoint()
    {
        using var area = new TempCleanupArea();
        var hardLinkedDir = Path.Combine(area.Allowed, "hardlink-dir");
        Directory.CreateDirectory(hardLinkedDir);
        var original = Path.Combine(hardLinkedDir, "shared.bin");
        File.WriteAllBytes(original, new byte[] { 4, 5, 6 });
        Assert.IsTrue(CreateHardLinkW(original + ".second", original, IntPtr.Zero));
        var engine = area.Engine;
        var ex = Assert.ThrowsExactly<HostSecurityException>(() => engine.CaptureDirectory(hardLinkedDir));
        Assert.AreEqual("UNSUPPORTED_HARDLINK", ex.Code);

        var reparseDir = Path.Combine(area.Allowed, "reparse-dir");
        Directory.CreateDirectory(reparseDir);
        var junction = Path.Combine(reparseDir, "junction");
        var target = Path.Combine(area.Allowed, "junction-target");
        Directory.CreateDirectory(target);
        // mklink /J creates a reparse point without requiring elevation; only test fixture paths are touched.
        using var maker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        Assert.IsNotNull(maker);
        maker.WaitForExit();
        if (maker.ExitCode == 0 && Directory.Exists(junction))
        {
            var reparse = Assert.ThrowsExactly<HostSecurityException>(() => engine.CaptureDirectory(reparseDir));
            Assert.IsTrue(reparse.Code is "UNSUPPORTED_TYPE" or "REPARSE_POINT", "Unexpected code: " + reparse.Code);
        }
    }

    [TestMethod]
    public void DirectoryCapability_DefaultsFollowConfidenceEvidenceAndSupportGates()
    {
        var noEvidence = Array.Empty<CleanupEvidence>();
        Assert.IsTrue(CleanupCandidatePolicy.DefaultSelected("VeryGood", true, noEvidence));
        Assert.IsTrue(CleanupCandidatePolicy.DefaultSelected("Good", true, noEvidence));
        var negative = new[] { new CleanupEvidence(4, "explicit connection"), new CleanupEvidence(-2, "weak match") };
        Assert.AreEqual(CleanupReviewState.ReviewRequired, CleanupCandidatePolicy.ReviewState("Good", true, negative));
        Assert.IsTrue(CleanupCandidatePolicy.CanUserSelect(CleanupReviewState.ReviewRequired));
        var protectedByUse = new[] { new CleanupEvidence(4, "explicit connection"), new CleanupEvidence(-7, "directory still used", true, "DIRECTORY_STILL_USED") };
        Assert.AreEqual(CleanupReviewState.Blocked, CleanupCandidatePolicy.ReviewState("VeryGood", true, protectedByUse));
        Assert.IsFalse(CleanupCandidatePolicy.DefaultSelected("VeryGood", true, protectedByUse));
        Assert.IsFalse(CleanupCandidatePolicy.CanUserSelect(CleanupReviewState.Blocked));
        Assert.AreEqual(CleanupReviewState.Unsupported, CleanupCandidatePolicy.ReviewState("VeryGood", false, noEvidence));
    }

    [TestMethod]
    public void UpstreamHardProtectionClassifier_UsesRecordIdentityNotLocalizedTextOrScore()
    {
        var hard = new[]
        {
            ConfidenceRecords.DirectoryStillUsed,
            ConfidenceRecords.ExecutablesArePresent,
            ConfidenceRecords.ProgramNameIsStillUsed,
            ConfidenceRecords.PublisherIsStillUsed,
            ConfidenceRecords.UsedBySimilarNamedApp,
            ConfidenceRecords.IsStoreApp
        };
        foreach (var record in hard)
        {
            Assert.IsTrue(CleanupHardProtection.TryGetCode(record, out var code), record.Reason);
            Assert.IsFalse(string.IsNullOrWhiteSpace(code));
        }
        var reviewOnly = new[]
        {
            ConfidenceRecords.ManyFilesArePresent,
            ConfidenceRecords.ProductNameDodgyMatch,
            ConfidenceRecords.CompanyNameDidNotMatch,
            ConfidenceRecords.QuestionableDirectoryName,
            ConfidenceRecords.ItemNameEqualsCompanyName,
            ConfidenceRecords.DirectlyInsideKnownFolder,
            ConfidenceRecords.FilesArePresent
        };
        foreach (var record in reviewOnly)
            Assert.IsFalse(CleanupHardProtection.TryGetCode(record, out _), record.Reason);
        // Same score and localized reason text, different instance: not mistakenly hard-protected.
        var equalButDifferent = new ConfidenceRecord(-7, ConfidenceRecords.DirectoryStillUsed.Reason);
        Assert.IsFalse(CleanupHardProtection.TryGetCode(equalButDifferent, out _));
    }

    [TestMethod]
    public async Task SelectedBlockedHardProtectedFile_RejectsWholeCleanupBeforeAnyMoveOrCleanupAudit()
    {
        using var area = new TempCleanupArea();
        var target = area.TargetApp();
        var goodFile = area.File("good.dat", new byte[] { 5, 6 });
        var protectedFile = area.File("still-in-use.dat", new byte[] { 7, 8 });
        var good = Candidate(goodFile, "Good", CleanupReviewState.DefaultSelected);
        var blocked = new CleanupCandidate(protectedFile, "FileSystemJunk", CleanupKind.File, "VeryGood",
            new[] { new CleanupEvidence(20, "explicit connection"), new CleanupEvidence(-7, "directory still used", true, "DIRECTORY_STILL_USED") },
            true, CleanupReviewState.Blocked, "Hard protection evidence is present.", protectedFile);
        var scanner = new FakeResidualScanner(good, blocked);
        // Simulate a compromised/over-broad UI that returns the blocked item anyway.
        var ui = new FakeCleanupReview(_ => new[] { good, blocked });
        var audit = new CleanupAudit();
        var host = new ProtectedHost(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()),
            new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), new FixedApproval(true), audit,
            residualScanner: scanner, cleanupReviewUi: ui, quarantine: area.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Rejected, report.Cleanup?.Status, report.Cleanup?.Summary);
        Assert.AreEqual(0, report.Cleanup!.Items.Count);
        Assert.IsTrue(File.Exists(goodFile), "Forged blocked selection must reject before moving a supported file.");
        Assert.IsTrue(File.Exists(protectedFile), "Blocked hard-protected file must never be moved.");
        Assert.IsFalse(audit.Events.Any(x => x == "begin:CleanupFiles"), "No cleanup audit/move may begin after a forged blocked selection.");
    }

    [TestMethod]
    public async Task SelectedSupportedRegistryKey_IsBackedUpDeletedAndRestoredThroughHost()
    {
        using var area = new TempCleanupArea();
        using var registryArea = new RegistryTestArea();
        using (var key = registryArea.CreateKey())
        {
            key.SetValue("Setting", "value", Microsoft.Win32.RegistryValueKind.String);
            using var child = key.CreateSubKey("Child", writable: true)!;
            child.SetValue("Number", 77, Microsoft.Win32.RegistryValueKind.DWord);
        }
        var target = area.TargetApp();
        var registryEngine = registryArea.Engine;
        var candidate = new CleanupCandidate(registryArea.KeyUnderTest, "RegistryKeyJunk", CleanupKind.RegistryKey, "VeryGood",
            Array.Empty<CleanupEvidence>(), true, CleanupReviewState.DefaultSelected, "Supported registry key candidate", registryArea.KeyLocator);
        var scanner = new FakeResidualScanner(candidate);
        var ui = new FakeCleanupReview(p => p.Candidates.Where(x => x.ReviewState == CleanupReviewState.DefaultSelected).ToList());
        var host = Host(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()),
            new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), scanner, ui, area.Engine, registryEngine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Completed, report.Cleanup?.Status, report.Cleanup?.Summary);
        var item = report.Cleanup!.Items.Single();
        Assert.AreEqual(QuarantineOutcome.Quarantined, item.Outcome, item.Message);
        Assert.IsNotNull(item.RegistryRecord);
        Assert.IsNull(Microsoft.Win32.Registry.CurrentUser.OpenSubKey(registryArea.RelativeKey));

        var restored = registryEngine.Restore(item.RegistryRecord!.AttemptId);
        Assert.AreEqual(QuarantineOutcome.Restored, restored.Outcome, restored.Message);
        using var check = registryArea.OpenKey();
        Assert.AreEqual("value", check.GetValue("Setting"));
        using var childCheck = check.OpenSubKey("Child")!;
        Assert.AreEqual(77, childCheck.GetValue("Number"));
    }

    [TestMethod]
    public async Task SelectedForgedRegistryCandidate_RejectsWholeCleanupBeforeAnyFileMove()
    {
        using var area = new TempCleanupArea();
        using var registryArea = new RegistryTestArea();
        var target = area.TargetApp();
        var file = area.File("would-have-moved.dat", new byte[] { 1, 2, 3 });
        var fileCandidate = Candidate(file, "Good", CleanupReviewState.DefaultSelected);
        var forged = new CleanupCandidate(@"HKEY_CURRENT_USER\Software\SomeOtherKeyForTest", "RegistryKeyJunk", CleanupKind.RegistryKey,
            "VeryGood", Array.Empty<CleanupEvidence>(), true, CleanupReviewState.DefaultSelected, "forged candidate", @"HKEY_CURRENT_USER\Software\SomeOtherKeyForTest");
        var scanner = new FakeResidualScanner(fileCandidate, forged);
        var ui = new FakeCleanupReview(_ => new[] { fileCandidate, forged });
        var audit = new CleanupAudit();
        var host = new ProtectedHost(new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>()),
            new FakeUninstaller(_ => new ChildProcessResult(0, false, "removed")), new FixedApproval(true), audit,
            residualScanner: scanner, cleanupReviewUi: ui, quarantine: area.Engine, registry: registryArea.Engine);

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(CleanupSessionStatus.Rejected, report.Cleanup?.Status, report.Cleanup?.Summary);
        Assert.AreEqual(0, report.Cleanup!.Items.Count);
        Assert.IsTrue(File.Exists(file), "A forged registry item must reject the whole selection before moving any supported file.");
        Assert.IsFalse(audit.Events.Any(x => x.Contains("CleanupFiles")));
    }

    private static ProtectedHost Host(IHostScanner scanner, IUninstallLauncher launcher, IResidualScanner residual, ICleanupReviewUi ui, FileQuarantineEngine engine, RegistryQuarantineEngine? registry = null) =>
        new(scanner, launcher, new FixedApproval(true), new CleanupAudit(), residualScanner: residual, cleanupReviewUi: ui, quarantine: engine, registry: registry);

    private static CleanupCandidate Candidate(string path, string confidence, CleanupReviewState state) =>
        new(path, "FileSystemJunk", CleanupKind.File, confidence, Array.Empty<CleanupEvidence>(), true, state, "supported file candidate", path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string fileName, string existingFileName, IntPtr securityAttributes);

    private static ApplicationUninstallerEntry MsiApp(string name, string version) => new()
    {
        DisplayName = name,
        DisplayVersion = version,
        Publisher = "Fixture Publisher",
        RegistryKeyName = name + "-" + version,
        RegistryPath = @"HKLM\Software\Fixture\" + name,
        UninstallerKind = UninstallerType.Msiexec,
        BundleProviderKey = Guid.NewGuid(),
        UninstallString = "MsiExec.exe /X{GUID}"
    };

    private sealed class TempCleanupArea : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bcu-host-cleanup-tests", Guid.NewGuid().ToString("N"));
        public string Allowed { get; }
        private string Quarantine { get; }
        public TempCleanupArea()
        {
            Allowed = Path.Combine(_root, "allowed");
            Quarantine = Path.Combine(_root, "quarantine");
            Directory.CreateDirectory(Allowed);
            Directory.CreateDirectory(Quarantine);
        }
        public FileQuarantineEngine Engine => new(Quarantine, new[] { Allowed });
        public string File(string name, byte[] bytes)
        {
            var path = Path.Combine(Allowed, name);
            System.IO.File.WriteAllBytes(path, bytes);
            return path;
        }
        public ApplicationUninstallerEntry TargetApp()
        {
            var app = MsiApp("Fixture App", "1.0");
            app.InstallLocation = Allowed;
            return app;
        }
        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class QueuedScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueuedScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue(), true);
    }

    private sealed class FakeUninstaller : IUninstallLauncher
    {
        private readonly Func<UninstallMechanism, ChildProcessResult> _onLaunch;
        public FakeUninstaller(Func<UninstallMechanism, ChildProcessResult> onLaunch) => _onLaunch = onLaunch;
        public Task<ChildProcessResult> LaunchAsync(UninstallMechanism mechanism, CancellationToken cancellationToken) => Task.FromResult(_onLaunch(mechanism));
    }

    private sealed class FixedApproval : IHostApprovalUi
    {
        private readonly bool _result;
        public FixedApproval(bool result) => _result = result;
        public bool Confirm(ActionProposal proposal) => _result;
    }

    private sealed class FakeResidualScanner : IResidualScanner
    {
        private readonly CleanupCandidate[] _candidates;
        public FakeResidualScanner(params CleanupCandidate[] candidates) => _candidates = candidates;
        public int Calls { get; private set; }
        public IReadOnlyList<ApplicationUninstallerEntry>? ReceivedTargets { get; private set; }
        public ResidualScanResult Scan(IReadOnlyList<ApplicationUninstallerEntry> originalTargets, IReadOnlyList<ApplicationUninstallerEntry> allCurrentlyInstalled)
        {
            Calls++;
            ReceivedTargets = originalTargets;
            return new ResidualScanResult(_candidates, Array.Empty<string>());
        }
    }

    private sealed class FakeCleanupReview : ICleanupReviewUi
    {
        private readonly Func<CleanupReviewProposal, IReadOnlyList<CleanupCandidate>?> _choose;
        public FakeCleanupReview(Func<CleanupReviewProposal, IReadOnlyList<CleanupCandidate>?> choose) => _choose = choose;
        public int Calls { get; private set; }
        public IReadOnlyList<CleanupCandidate>? Review(CleanupReviewProposal proposal) { Calls++; return _choose(proposal); }
    }

    private sealed class CleanupAudit : IHostAudit
    {
        public List<string> Events { get; } = new();
        public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) => Events.Add("begin:" + kind);
        public void Phase(Guid attemptId, string phase) => Events.Add("phase:" + phase);
        public void Finish(Guid attemptId, HostFinalStatus status, string detail) => Events.Add("finish:" + status);
    }
}
