/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Host;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UninstallTools;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostExtendedUninstallTests
{
    [TestMethod]
    public void SdbInst_StrictCommandParsesAndBuildsFixedSystemToolArguments()
    {
        using var area = new TempArea();
        var windows = Path.Combine(area.Root, "Windows");
        var sdbDirectory = Path.Combine(windows, "AppPatch", "CustomSDB");
        Directory.CreateDirectory(sdbDirectory);
        var sdb = Path.Combine(sdbDirectory, "{22221111-1111-1111-1111-111111111111}.sdb");
        File.WriteAllBytes(sdb, new byte[] { 1, 2, 3 });
        var entry = new ApplicationUninstallerEntry
        {
            DisplayName = "Compatibility Fix Database",
            DisplayVersion = "1.0",
            UninstallerKind = UninstallerType.SdbInst,
            UninstallString = $"C:\\WINDOWS\\system32\\sdbinst.exe -u \"{sdb}\"",
            QuietUninstallString = $"C:\\WINDOWS\\system32\\sdbinst.exe -q -u \"{sdb}\""
        };

        Assert.IsTrue(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason, windows), reason);
        Assert.IsNotNull(mechanism);
        Assert.AreEqual(UninstallMechanismKind.SdbInst, mechanism!.Kind);
        Assert.AreEqual("sdbinst.exe", mechanism.ExecutablePath);
        CollectionAssert.AreEqual(new[] { "-u", sdb }, mechanism.Arguments.ToList());
        Assert.AreEqual(sdb, mechanism.TargetIdentifier);
        Assert.IsFalse(mechanism.MayRequireRestart);
        Assert.IsFalse(mechanism.Arguments.Any(x => x.Contains("cmd", StringComparison.OrdinalIgnoreCase)
                                                   || x.Contains("powershell", StringComparison.OrdinalIgnoreCase)));
        // QuietUninstallString is ignored; it is not passed through.
        Assert.IsFalse(mechanism.Arguments.Contains("-q"));
    }

    [TestMethod]
    public void SdbInst_RejectsShellInjectionExtraArgsMissingOrOutsideWindowsTargets()
    {
        using var area = new TempArea();
        var windows = Path.Combine(area.Root, "Windows");
        Directory.CreateDirectory(Path.Combine(windows, "AppPatch"));
        Directory.CreateDirectory(area.Outside);
        var outsideSdb = Path.Combine(area.Outside, "outside.sdb");
        File.WriteAllBytes(outsideSdb, new byte[] { 1 });
        var insideSdb = Path.Combine(windows, "AppPatch", "valid.sdb");
        File.WriteAllBytes(insideSdb, new byte[] { 1 });
        var missingSdb = Path.Combine(windows, "AppPatch", "missing.sdb");

        foreach (var bad in new[]
        {
            $"cmd.exe /c sdbinst.exe -u \"{insideSdb}\"",
            $"sdbinst.exe -u \"{insideSdb}\" & calc.exe",
            $"sdbinst.exe -u \"{insideSdb}\" -q",
            $"sdbinst.exe -u \"{outsideSdb}\"",
            $"sdbinst.exe -u \"{missingSdb}\"",
            $"sdbinst.exe -x \"{insideSdb}\"",
            $"\\\\server\\share\\x.sdb"
        })
        {
            var entry = new ApplicationUninstallerEntry
            {
                DisplayName = "Bad SDB", UninstallerKind = UninstallerType.SdbInst, UninstallString = bad
            };
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason, windows), bad);
            Assert.IsNull(mechanism);
            Assert.IsFalse(string.IsNullOrWhiteSpace(reason));
        }
    }

    [TestMethod]
    public void WindowsFeature_AllowListedFeatureGetsFixedDismArgumentsAndIgnoresRawCommand()
    {
        const string feature = "Printing-XPSServices-Features";
        var entry = Feature(feature);
        entry.UninstallString = "powershell -NoProfile -EncodedCommand ZABvAC0AbgBvAHQAaABpAG4AZwA=";

        Assert.IsTrue(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason), reason);
        Assert.AreEqual(UninstallMechanismKind.WindowsFeature, mechanism!.Kind);
        Assert.AreEqual("dism.exe", mechanism.ExecutablePath);
        CollectionAssert.AreEqual(new[] { "/Quiet", "/NoRestart", "/Online", "/Disable-Feature", "/FeatureName:" + feature }, mechanism.Arguments.ToList());
        Assert.AreEqual(feature, mechanism.TargetIdentifier);
        Assert.IsTrue(mechanism.MayRequireRestart);
        Assert.IsFalse(mechanism.Arguments.Any(x => x.Contains("powershell", StringComparison.OrdinalIgnoreCase)
                                                   || x.Contains("EncodedCommand", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void WindowsFeature_RejectsCoreUnknownMalformedAndProtectedEntries()
    {
        foreach (var badFeature in new[] { "NetFx3", "NetFx4-AdvSrvs", "SearchEngine-Client-Package", "Printing-Foundation-Features", "Unknown-Feature", "Has Space", "Bad:Feature", "" })
        {
            var entry = Feature(badFeature);
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason), badFeature);
            Assert.IsNull(mechanism);
            Assert.IsFalse(string.IsNullOrWhiteSpace(reason));
        }

        var missingRating = Feature("Printing-XPSServices-Features");
        missingRating.RatingId = string.Empty;
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(missingRating, out _, out _));
        var wrongPrefix = Feature("Printing-XPSServices-Features");
        wrongPrefix.RatingId = "Other_Printing-XPSServices-Features";
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(wrongPrefix, out _, out _));

        var protectedFeature = Feature("Printing-XPSServices-Features");
        protectedFeature.IsProtected = true;
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(protectedFeature, out _, out _));
        var systemFeature = Feature("Printing-XPSServices-Features");
        systemFeature.SystemComponent = true;
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(systemFeature, out _, out _));
    }

    [TestMethod]
    public async Task WindowsFeature_HostVerifiesFreshStateAndNeverOffersFileCleanup()
    {
        var before = Feature("Printing-PrintToPDFServices-Features");
        var justBefore = Feature("Printing-PrintToPDFServices-Features");
        var scanner = new QueuedScanner(new[] { before }, new[] { justBefore }, Array.Empty<ApplicationUninstallerEntry>());
        var launcher = new RecordingLauncher(m =>
        {
            Assert.AreEqual(UninstallMechanismKind.WindowsFeature, m.Kind);
            Assert.AreEqual("Printing-PrintToPDFServices-Features", m.TargetIdentifier);
            return new ChildProcessResult(0, false, "simulated DISM exit");
        });
        var host = new ProtectedHost(scanner, launcher, new ApproveAll(), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(before));

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.IsFalse(report.CleanupEligible);
        Assert.AreEqual(1, launcher.Calls);
        Assert.IsTrue(report.Facts.Any(x => x.Label == "Mechanism" && x.Value.Contains("optional feature")));
    }

    [TestMethod]
    public async Task WindowsFeature_ExitZeroWhileFreshInventoryStillListsFeatureIsNotSuccess()
    {
        var feature = Feature("Printing-PrintToPDFServices-Features");
        var scanner = new QueuedScanner(new[] { feature }, new[] { feature }, new[] { feature });
        var launcher = new RecordingLauncher(_ => new ChildProcessResult(0, false, "DISM said success"));
        var host = new ProtectedHost(scanner, launcher, new ApproveAll(), new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(feature));

        Assert.AreEqual(HostFinalStatus.Unverified, report.Status);
        Assert.IsFalse(report.CleanupEligible);
    }

    [TestMethod]
    public async Task UnsupportedFeature_DoesNotApproveOrLaunch()
    {
        var coreFeature = Feature("NetFx3");
        var scanner = new QueuedScanner(new[] { coreFeature });
        var approval = new CountingApproval();
        var launcher = new RecordingLauncher(_ => throw new AssertFailedException("must not run"));
        var host = new ProtectedHost(scanner, launcher, approval, new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(coreFeature));

        Assert.AreEqual(HostFinalStatus.Unsupported, report.Status);
        Assert.AreEqual(0, approval.Calls);
        Assert.AreEqual(0, launcher.Calls);
        StringAssert.Contains(report.Summary, "allow-list");
    }

    private static ApplicationUninstallerEntry Feature(string name)
    {
        var featureName = name.StartsWith("WindowsFeature_", StringComparison.Ordinal) ? name["WindowsFeature_".Length..] : name;
        return new ApplicationUninstallerEntry
        {
            DisplayName = "Feature display " + featureName,
            DisplayVersion = string.Empty,
            Publisher = "Microsoft Corporation",
            UninstallerKind = UninstallerType.WindowsFeature,
            RatingId = "WindowsFeature_" + featureName,
            UninstallString = $"Dism.exe /norestart /online /disable-feature /featurename=\"{featureName}\"",
            QuietUninstallString = $"Dism.exe /norestart /quiet /online /disable-feature /featurename=\"{featureName}\"",
            IsValid = true
        };
    }

    private sealed class TempArea : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "bcu-extended-uninstall-tests", Guid.NewGuid().ToString("N"));
        public string Outside => Path.Combine(Root, "outside");
        public TempArea() { Directory.CreateDirectory(Root); Directory.CreateDirectory(Outside); }
        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class QueuedScanner : IHostScanner
    {
        private readonly Queue<ApplicationUninstallerEntry[]> _scans;
        public QueuedScanner(params ApplicationUninstallerEntry[][] scans) => _scans = new Queue<ApplicationUninstallerEntry[]>(scans);
        public FreshScanResult ScanFresh() => new(_scans.Dequeue().ToList(), true);
    }

    private sealed class RecordingLauncher : IUninstallLauncher
    {
        private readonly Func<UninstallMechanism, ChildProcessResult> _callback;
        public RecordingLauncher(Func<UninstallMechanism, ChildProcessResult> callback) => _callback = callback;
        public int Calls { get; private set; }
        public Task<ChildProcessResult> LaunchAsync(UninstallMechanism mechanism, CancellationToken cancellationToken) { Calls++; return Task.FromResult(_callback(mechanism)); }
    }

    private sealed class ApproveAll : IHostApprovalUi
    {
        public int Calls { get; private set; }
        public bool Confirm(ActionProposal proposal) { Calls++; return true; }
    }

    private sealed class CountingApproval : IHostApprovalUi
    {
        public int Calls { get; private set; }
        public bool Confirm(ActionProposal proposal) { Calls++; return true; }
    }

    private sealed class MemoryAudit : IHostAudit
    {
        public List<string> Events { get; } = new();
        public void Begin(Guid attemptId, HostActionKind kind, string targetDigest) => Events.Add("begin:" + kind);
        public void Phase(Guid attemptId, string phase) => Events.Add("phase:" + phase);
        public void Finish(Guid attemptId, HostFinalStatus status, string detail) => Events.Add("finish:" + status);
    }
}
