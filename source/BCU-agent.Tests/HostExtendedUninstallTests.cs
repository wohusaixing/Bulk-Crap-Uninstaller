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

    [TestMethod]
    public void DirectExecutable_FourGenericKindsAreAcceptedWithEmptyArgumentsAndIgnoreRawCommands()
    {
        using var area = new TempArea();
        var windows = Path.Combine(area.Root, "Windows");
        Directory.CreateDirectory(windows);
        var signer = new ScriptedSignatureVerifier("valid");
        foreach (var kind in new[] { UninstallerType.InnoSetup, UninstallerType.Nsis, UninstallerType.InstallShield, UninstallerType.Unknown })
        {
            var exe = Path.Combine(area.Outside, kind + "-uninstall.exe");
            File.WriteAllBytes(exe, new byte[] { 1, 2, 3 });
            var entry = DirectEntry(kind, exe);
            entry.UninstallString = "cmd.exe /c powershell -EncodedCommand injected";
            entry.QuietUninstallString = "https://evil.invalid/payload.exe --force";
            entry.UninstallerFullFilename = exe; // upstream setter re-extracts from raw strings; keep the already resolved executable explicit

            Assert.IsTrue(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason, windows, signer), kind + ": " + reason);
            Assert.IsNotNull(mechanism);
            Assert.AreEqual(UninstallMechanismKind.DirectExecutable, mechanism!.Kind);
            Assert.AreEqual(Path.GetFullPath(exe), mechanism.ExecutablePath);
            Assert.AreEqual(0, mechanism.Arguments.Count, "Raw registry arguments must never be forwarded.");
            Assert.AreEqual("valid", mechanism.SignatureStatus);
            Assert.AreEqual("CN=Fixture Vendor", mechanism.SignerSubject);
        }
    }

    [TestMethod]
    public void DirectExecutable_RejectsRelativeNonExeMissingUncAdsAndWindowsTreePaths()
    {
        using var area = new TempArea();
        var windows = Path.Combine(area.Root, "Windows");
        Directory.CreateDirectory(windows);
        var signer = new ScriptedSignatureVerifier("valid");
        var txt = Path.Combine(area.Outside, "not-an-exe.txt");
        File.WriteAllText(txt, "fixture");
        var insideWindows = Path.Combine(windows, "vendor-uninstaller.exe");
        File.WriteAllBytes(insideWindows, new byte[] { 1 });
        var cases = new[]
        {
            ("relative", "fixture\\uninstall.exe", "drive-rooted"),
            ("non-exe", txt, "not an .exe"),
            ("missing", Path.Combine(area.Outside, "missing.exe"), "does not exist"),
            ("unc", @"\\server\share\uninstall.exe", "drive-rooted"),
            ("device", @"\\?\C:\outside\device.exe", "invalid characters"),
            ("ads", Path.Combine(area.Outside, "vendor.exe") + ":hidden", "colon"),
            ("windows-tree", insideWindows, "Windows installation directory")
        };
        foreach (var (name, path, expectedReason) in cases)
        {
            var entry = DirectEntry(UninstallerType.Unknown, path);
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(entry, out var mechanism, out var reason, windows, signer), name);
            Assert.IsNull(mechanism, name);
            StringAssert.Contains(reason, expectedReason, name);
        }
    }

    [TestMethod]
    public void DirectExecutable_RejectsGenericShellInterpretersAndSpecialUninstallerKinds()
    {
        using var area = new TempArea();
        var windows = Path.Combine(area.Root, "Windows");
        Directory.CreateDirectory(windows);
        var signer = new ScriptedSignatureVerifier("valid");
        foreach (var unsafeName in new[] { "cmd.exe", "powershell.exe", "pwsh.exe", "rundll32.exe", "regsvr32.exe", "mshta.exe", "python.exe", "node.exe" })
        {
            var exe = Path.Combine(area.Outside, unsafeName);
            File.WriteAllBytes(exe, new byte[] { 1 });
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(DirectEntry(UninstallerType.Unknown, exe), out _, out var reason, windows, signer), unsafeName);
            StringAssert.Contains(reason, "generic command hosts", unsafeName);
        }

        var safe = Path.Combine(area.Outside, "safe-vendor-uninstaller.exe");
        File.WriteAllBytes(safe, new byte[] { 1 });
        foreach (var kind in new[] { UninstallerType.Steam, UninstallerType.Chocolatey, UninstallerType.Oculus, UninstallerType.PowerShell, UninstallerType.SimpleDelete, UninstallerType.WindowsUpdate })
        {
            Assert.IsFalse(UninstallMechanismSelector.TrySelect(DirectEntry(kind, safe), out _, out var reason, windows, signer), kind.ToString());
            StringAssert.Contains(reason, "not enabled", kind.ToString());
        }
        // StoreApp now has its own typed API branch; an entry without a strict package full name identity is refused there, never as a direct executable.
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(DirectEntry(UninstallerType.StoreApp, safe), out _, out var storeReason, windows, signer));
        StringAssert.Contains(storeReason, "StoreApp");
        var msiWithoutProduct = DirectEntry(UninstallerType.Msiexec, safe);
        msiWithoutProduct.BundleProviderKey = Guid.Empty;
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(msiWithoutProduct, out _, out _, windows, signer));
    }

    [TestMethod]
    public void DirectExecutable_InvalidSignatureRejectedWhileUnsignedIsDisplayedButNotTrustedAsValid()
    {
        using var area = new TempArea();
        var windows = Path.Combine(area.Root, "Windows");
        Directory.CreateDirectory(windows);
        var exe = Path.Combine(area.Outside, "vendor-uninstaller.exe");
        File.WriteAllBytes(exe, new byte[] { 1, 2, 3 });

        var invalid = new ScriptedSignatureVerifier("invalid");
        Assert.IsFalse(UninstallMechanismSelector.TrySelect(DirectEntry(UninstallerType.InstallShield, exe), out _, out var reason, windows, invalid));
        StringAssert.Contains(reason, "invalid signature");

        var unsigned = new ScriptedSignatureVerifier("unsigned");
        Assert.IsTrue(UninstallMechanismSelector.TrySelect(DirectEntry(UninstallerType.InstallShield, exe), out var mechanism, out reason, windows, unsigned), reason);
        Assert.AreEqual("unsigned", mechanism!.SignatureStatus);
        Assert.IsNull(mechanism.SignerSubject);
        Assert.AreEqual(0, mechanism.Arguments.Count);
    }

    [TestMethod]
    public async Task DirectExecutable_ProposalShowsKindSignatureAndLimitsThenLaunchesOnlyEmptyArgExecutable()
    {
        using var area = new TempArea();
        var signedSource = Path.Combine(Environment.SystemDirectory, "where.exe");
        Assert.IsTrue(File.Exists(signedSource), "Windows where.exe fixture is required.");
        var exe = Path.Combine(area.Outside, "vendor-uninstaller.exe");
        File.Copy(signedSource, exe);
        var target = DirectEntry(UninstallerType.InstallShield, exe);
        target.UninstallString = "powershell.exe -EncodedCommand malicious";
        target.QuietUninstallString = "cmd.exe /c del /s /q C:\\";
        target.UninstallerFullFilename = exe;
        var scanner = new QueuedScanner(new[] { target }, new[] { target }, Array.Empty<ApplicationUninstallerEntry>());
        var approval = new ApproveAll();
        UninstallMechanism? observed = null;
        var launcher = new RecordingLauncher(m => { observed = m; return new ChildProcessResult(0, false, "fixture removal"); });
        var host = new ProtectedHost(scanner, launcher, approval, new MemoryAudit());

        var report = await host.UninstallAsync(AppIdentity.Create(target));

        Assert.AreEqual(HostFinalStatus.Verified, report.Status, report.Summary);
        Assert.IsNotNull(observed);
        Assert.AreEqual(UninstallMechanismKind.DirectExecutable, observed!.Kind);
        Assert.AreEqual(Path.GetFullPath(exe), observed.ExecutablePath);
        Assert.AreEqual(0, observed.Arguments.Count);
        CollectionAssert.Contains(report.Facts.Select(x => x.Label).ToList(), "Uninstaller kind");
        Assert.IsTrue(report.Facts.Any(x => x.Label == "Uninstaller kind" && x.Value == nameof(UninstallerType.InstallShield)));
        var copiedSignature = new AuthenticodeVerifier().Inspect(exe);
        Assert.AreNotEqual("invalid", copiedSignature.Status);
        Assert.IsTrue(report.Facts.Any(x => x.Label == "Executable signature" && x.Value.StartsWith(copiedSignature.Status + ":", StringComparison.Ordinal)));
        Assert.IsNotNull(approval.LastProposal);
        Assert.IsTrue(approval.LastProposal!.Facts.Any(x => x.Label == "Arguments" && x.Value == "(none)"));
        Assert.IsTrue(approval.LastProposal.Warnings.Any(x => x.Contains("Direct uninstaller coverage includes InnoSetup, Nsis, InstallShield and Unknown", StringComparison.Ordinal)));
        Assert.IsTrue(approval.LastProposal.Warnings.Any(x => x.Contains("raw UninstallString/QuietUninstallString is never executed", StringComparison.Ordinal)));
        Assert.IsFalse(approval.LastProposal.Warnings.Any(x => x.Contains("EncodedCommand malicious", StringComparison.OrdinalIgnoreCase)));
    }

    private static ApplicationUninstallerEntry DirectEntry(UninstallerType kind, string path)
    {
        var entry = new ApplicationUninstallerEntry
        {
            DisplayName = "Direct fixture " + kind,
            DisplayVersion = "1.0",
            Publisher = "Fixture",
            RegistryKeyName = "DirectFixture-" + kind,
            RegistryPath = @"HKCU\Software\Fixture\" + kind,
            UninstallerKind = kind,
            UninstallString = "raw registry command is not used",
            QuietUninstallString = "raw quiet command is not used",
            UninstallerLocation = Path.GetDirectoryName(path) ?? string.Empty,
            InstallLocation = Path.Combine(Path.GetTempPath(), "bcu-direct-fixture")
        };
        entry.UninstallerFullFilename = path; // must be last: raw string setters also recompute it upstream
        return entry;
    }

    private sealed class ScriptedSignatureVerifier : ISignatureVerifier
    {
        private readonly string _status;
        public ScriptedSignatureVerifier(string status) => _status = status;
        public SignatureEvidence Inspect(string filePath) => new(_status, _status == "unsigned" ? null : "CN=Fixture Vendor", "scripted evidence");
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
        public ActionProposal? LastProposal { get; private set; }
        public bool Confirm(ActionProposal proposal) { Calls++; LastProposal = proposal; return true; }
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
