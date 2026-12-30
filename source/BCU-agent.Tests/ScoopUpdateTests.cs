/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using BCU_agent.Gui;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class ScoopUpdateTests
{
    [TestMethod]
    public void NewerBucketVersion_ReturnsUpdateAvailableWithLocalEvidence()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: "main");
        area.AddBucketManifest("main", "demo", "1.4.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.2.3"));

        Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
        Assert.AreEqual("demo", result.AppName);
        Assert.AreEqual("main", result.Bucket);
        Assert.AreEqual("1.2.3", result.InstalledVersion);
        Assert.AreEqual("1.4.0", result.AvailableVersion);
        Assert.AreEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(area.Root)), result.ScoopRoot);
        Assert.AreEqual(area.InstalledManifestPath("demo"), result.InstalledManifestPath);
        Assert.AreEqual(area.BucketManifestPath("main", "demo"), result.AvailableManifestPath);
        StringAssert.Contains(result.Reason, "newer than installed version");
    }

    [DataTestMethod]
    [DataRow("1.2.3")]
    [DataRow("1.2.2")]
    [DataRow("1.0.0")]
    public void EqualOrOlderBucketVersion_ReturnsUpToDate(string availableVersion)
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: "main");
        area.AddBucketManifest("main", "demo", availableVersion);
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.2.3"));

        Assert.AreEqual(ScoopUpdateStatus.UpToDate, result.Status);
        Assert.AreEqual("1.2.3", result.InstalledVersion);
        Assert.AreEqual(availableVersion, result.AvailableVersion);
        StringAssert.Contains(result.Reason, "equal to or newer");
    }

    [TestMethod]
    public void MultipleBucketsWithoutRecordedBucket_ReturnsUnknownAmbiguous()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: null);
        area.AddBucketManifest("main", "demo", "2.0.0");
        area.AddBucketManifest("extras", "demo", "1.5.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.2.3"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.IsNull(result.Bucket);
        Assert.IsNull(result.AvailableVersion);
        Assert.IsNull(result.AvailableManifestPath);
        StringAssert.Contains(result.Reason, "Multiple Scoop buckets");
        StringAssert.Contains(result.Reason, "ambiguous");
    }

    [TestMethod]
    public void RecordedBucket_SelectsThatBucketEvenWhenOtherBucketHasSameApp()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: "extras");
        area.AddBucketManifest("main", "demo", "9.9.9");
        area.AddBucketManifest("extras", "demo", "1.6.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.2.3"));

        Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
        Assert.AreEqual("extras", result.Bucket);
        Assert.AreEqual("1.6.0", result.AvailableVersion);
        Assert.AreEqual(area.BucketManifestPath("extras", "demo"), result.AvailableManifestPath);
    }

    [TestMethod]
    public void InstallLocationOutsideScoopApps_ReturnsUnknownWithoutGuessingDisplayName()
    {
        using var area = new TempScoopRoot();
        area.AddBucketManifest("main", "demo", "2.0.0");
        area.AddBucketManifest("main", "Demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);
        var app = new AppRecord
        {
            Id = "app-0000000000000001",
            DisplayName = "demo",
            DisplayVersion = "1.0.0",
            InstallLocation = Path.Combine(area.Root, "not-apps", "demo", "current")
        };

        var result = service.Check(app);

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.IsNull(result.AppName);
        Assert.IsNull(result.AvailableManifestPath);
        StringAssert.Contains(result.Reason, "not under");
        StringAssert.Contains(result.Reason, "display name");
        Assert.IsFalse(service.TryMapApp(app, out var mapped, out _));
        Assert.IsNull(mapped);
    }

    [TestMethod]
    public void InstallLocationUnderAppsSiblingPrefix_DoesNotMapToWrongApp()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo-extra", "1.0.0", bucket: "main");
        area.AddBucketManifest("main", "demo-extra", "1.1.0");
        var service = new ScoopUpdateService(area.Root);
        var app = new AppRecord
        {
            Id = "app-0000000000000002",
            DisplayName = "demo",
            DisplayVersion = "1.0.0",
            InstallLocation = Path.Combine(area.Root, "apps", "demo-extra", "current")
        };

        Assert.IsTrue(service.TryMapApp(app, out var mapped, out _));
        Assert.AreEqual("demo-extra", mapped);
        var result = service.Check(app);
        Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
        Assert.AreEqual("demo-extra", result.AppName);
        Assert.AreEqual("1.1.0", result.AvailableVersion);
    }

    [TestMethod]
    public void MissingInstalledManifestAndFallbacks_ReturnsUnknown()
    {
        using var area = new TempScoopRoot();
        Directory.CreateDirectory(Path.Combine(area.Root, "apps", "demo", "current"));
        area.AddBucketManifest("main", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.IsNull(result.InstalledVersion);
        Assert.IsNull(result.InstalledManifestPath);
        StringAssert.Contains(result.Reason, "Installed Scoop version metadata is missing");
    }

    [TestMethod]
    public void MalformedInstalledManifest_ReturnsUnknown()
    {
        using var area = new TempScoopRoot();
        area.WriteFile(area.InstalledManifestPath("demo"), "{not valid json");
        area.AddBucketManifest("main", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        StringAssert.Contains(result.Reason, "not valid JSON");
        Assert.IsNull(result.AvailableVersion);
    }

    [TestMethod]
    public void MalformedBucketManifest_ReturnsUnknown()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: "main");
        area.WriteFile(area.BucketManifestPath("main", "demo"), "[1,2,3]");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.AreEqual("demo", result.AppName);
        Assert.AreEqual("main", result.Bucket);
        StringAssert.Contains(result.Reason, "bucket manifest");
        Assert.IsNull(result.AvailableVersion);
    }

    [TestMethod]
    public void InvalidInstalledVersion_ReturnsUnknownNotComparison()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "banana", bucket: "main");
        area.AddBucketManifest("main", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "banana"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        StringAssert.Contains(result.Reason, "not a supported comparable version");
        Assert.IsNull(result.AvailableVersion);
    }

    [TestMethod]
    public void InvalidAvailableVersion_ReturnsUnknownNotComparison()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: "main");
        area.AddBucketManifest("main", "demo", "latest");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.AreEqual("latest", result.AvailableVersion);
        StringAssert.Contains(result.Reason, "cannot be reliably compared");
    }

    [TestMethod]
    public void ConflictingInstalledVersionSources_ReturnUnknown()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: "main", installVersion: "1.1.0");
        area.AddBucketManifest("main", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        StringAssert.Contains(result.Reason, "disagree");
        Assert.IsNull(result.InstalledVersion);
        Assert.IsNull(result.AvailableVersion);
    }

    [TestMethod]
    public void PlainVersionFileFallback_WorksWhenManifestIsMissing()
    {
        using var area = new TempScoopRoot();
        area.WriteFile(Path.Combine(area.Root, "apps", "demo", "current", "version"), "2.0.0\r\n");
        area.AddBucketManifest("main", "demo", "2.1.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "0.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
        Assert.AreEqual("2.0.0", result.InstalledVersion);
        Assert.AreEqual(Path.Combine(area.Root, "apps", "demo", "current", "version"), result.InstalledManifestPath);
    }

    [TestMethod]
    public void InstallJsonVersionFallback_WorksWhenManifestAndVersionFileAreMissing()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", null, bucket: "main", installVersion: "3.0.0");
        area.AddBucketManifest("main", "demo", "3.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "0.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.UpToDate, result.Status);
        Assert.AreEqual("3.0.0", result.InstalledVersion);
        Assert.AreEqual(area.InstalledInstallMetadataPath("demo"), result.InstalledManifestPath);
    }

    [TestMethod]
    public void PrereleaseToStable_UsesSharedVersionComparer()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3-beta.1", bucket: "main");
        area.AddBucketManifest("main", "demo", "1.2.3");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.2.3-beta.1"));

        Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
    }

    [TestMethod]
    public void RecordedBucketPathTraversal_IsRejectedWithoutReadingOutsideBuckets()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: "../main");
        area.AddBucketManifest("main", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        StringAssert.Contains(result.Reason, "invalid bucket name");
        Assert.IsNull(result.Bucket);
    }

    [TestMethod]
    public void MalformedInstallJson_ReturnsUnknownEvenWhenManifestIsValid()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: null);
        area.WriteFile(area.InstalledInstallMetadataPath("demo"), "{broken");
        area.AddBucketManifest("main", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.AreEqual("1.0.0", result.InstalledVersion);
        StringAssert.Contains(result.Reason, "install.json");
        StringAssert.Contains(result.Reason, "not valid JSON");
        Assert.IsNull(result.AvailableVersion);
    }

    [TestMethod]
    public void RecordedBucketWithoutManifest_ReturnsUnknownInsteadOfTryingAnotherBucket()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: "main");
        area.AddBucketManifest("extras", "demo", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.AreEqual("main", result.Bucket);
        Assert.IsNull(result.AvailableVersion);
        Assert.IsNull(result.AvailableManifestPath);
        StringAssert.Contains(result.Reason, "recorded bucket 'main'");
    }

    [TestMethod]
    public void NoBucketContainsAppManifest_ReturnsUnknown()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.0.0", bucket: null);
        area.AddBucketManifest("main", "other-app", "2.0.0");
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.0.0"));

        Assert.AreEqual(ScoopUpdateStatus.Unknown, result.Status);
        Assert.IsNull(result.Bucket);
        Assert.IsNull(result.AvailableManifestPath);
        StringAssert.Contains(result.Reason, "No bucket manifest was found");
    }

    [TestMethod]
    public void MissingOrUnconfiguredScoopRoot_ReturnsUnknownWithoutThrowing()
    {
        using var area = new TempScoopRoot();
        var missingRoot = Path.Combine(area.Root, "missing-root");
        var app = new AppRecord
        {
            Id = "app-0000000000000003",
            DisplayName = "demo",
            DisplayVersion = "1.0.0",
            InstallLocation = Path.Combine(missingRoot, "apps", "demo", "current")
        };

        var missing = new ScoopUpdateService(missingRoot).Check(app);
        Assert.AreEqual(ScoopUpdateStatus.Unknown, missing.Status);
        StringAssert.Contains(missing.Reason, "does not exist");
        StringAssert.Contains(missing.Reason, "Scoop root");

        var unconfigured = new ScoopUpdateService("   ");
        Assert.IsNull(unconfigured.Root);
        var unconfiguredResult = unconfigured.Check(app);
        Assert.AreEqual(ScoopUpdateStatus.Unknown, unconfiguredResult.Status);
        Assert.AreEqual("Configured Scoop root is empty.", unconfiguredResult.Reason);
        Assert.IsFalse(unconfigured.TryMapApp(app, out _, out var reason));
        StringAssert.Contains(reason, "empty");
    }

    [TestMethod]
    public void Check_DoesNotWriteFilesUnderScoopRoot()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: "main");
        area.AddBucketManifest("main", "demo", "1.4.0");
        var before = area.Snapshot();
        var service = new ScoopUpdateService(area.Root);

        var result = service.Check(area.App("demo", "1.2.3"));

        Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
        var after = area.Snapshot();
        Assert.AreEqual(before.Count, after.Count);
        foreach (var pair in before)
            Assert.AreEqual(pair.Value, after[pair.Key], "Read-only check changed " + pair.Key);
    }

    [TestMethod]
    public void AgentRuntime_InjectsScoopRootAndReturnsSameReadOnlyResult()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: "main");
        area.AddBucketManifest("main", "demo", "1.4.0");
        var before = area.Snapshot();
        var dataDir = Path.Combine(Path.GetTempPath(), "bcu-scoop-runtime-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var runtime = AgentRuntime.Create(dataDir: dataDir, scoopRoot: area.Root);
            Assert.IsNotNull(runtime.ScoopUpdates);
            Assert.AreEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(area.Root)), runtime.ScoopUpdates.Root);

            var result = runtime.ScoopUpdates.Check(area.App("demo", "1.2.3"));

            Assert.AreEqual(ScoopUpdateStatus.UpdateAvailable, result.Status);
            Assert.AreEqual("1.4.0", result.AvailableVersion);
            var after = area.Snapshot();
            Assert.AreEqual(before.Count, after.Count);
            foreach (var pair in before)
                Assert.AreEqual(pair.Value, after[pair.Key]);
        }
        finally
        {
            try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public void GuiPolicy_EnablesOnlyForMappedSelectedApplicationWhenNotBusy()
    {
        using var area = new TempScoopRoot();
        area.AddInstalledApp("demo", "1.2.3", bucket: "main");
        area.AddBucketManifest("main", "demo", "1.4.0");
        var service = new ScoopUpdateService(area.Root);
        var mapped = area.App("demo", "1.2.3");

        Assert.IsTrue(ScoopUpdateUiPolicy.CanCheck(service, mapped, false, out var ready), ready);
        StringAssert.Contains(ready, "'demo'");
        StringAssert.Contains(ready, "reads local metadata only");

        Assert.IsFalse(ScoopUpdateUiPolicy.CanCheck(service, mapped, true, out var busy));
        StringAssert.Contains(busy, "in progress");
        Assert.IsFalse(ScoopUpdateUiPolicy.CanCheck(service, null, false, out var none));
        StringAssert.Contains(none, "Select an application");
        Assert.IsFalse(ScoopUpdateUiPolicy.CanCheck(null, mapped, false, out var noService));
        StringAssert.Contains(noService, "unavailable");

        var unmapped = new AppRecord
        {
            Id = "app-0000000000000004",
            DisplayName = "demo",
            DisplayVersion = "1.2.3",
            InstallLocation = Path.Combine(area.Root, "other", "demo")
        };
        Assert.IsFalse(ScoopUpdateUiPolicy.CanCheck(service, unmapped, false, out var reason));
        StringAssert.Contains(reason, "not under");
        Assert.IsFalse(ScoopUpdateUiPolicy.CanCheck(new ScoopUpdateService(" "), mapped, false, out var unconfigured));
        StringAssert.Contains(unconfigured, "empty");
    }

    private sealed class TempScoopRoot : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "bcu-scoop-tests", Guid.NewGuid().ToString("N"));

        public TempScoopRoot() => Directory.CreateDirectory(Root);

        public string InstalledManifestPath(string app) => Path.Combine(Root, "apps", app, "current", "manifest.json");
        public string InstalledInstallMetadataPath(string app) => Path.Combine(Root, "apps", app, "current", "install.json");
        public string BucketManifestPath(string bucket, string app) => Path.Combine(Root, "buckets", bucket, "bucket", app + ".json");

        public AppRecord App(string app, string? displayVersion) => new()
        {
            Id = "app-00000000000000aa",
            DisplayName = "Demo Application",
            DisplayVersion = displayVersion,
            InstallLocation = Path.Combine(Root, "apps", app, "current")
        };

        public void AddInstalledApp(string app, string? version, string? bucket = null, string? installVersion = null)
        {
            var current = Path.Combine(Root, "apps", app, "current");
            if (version != null)
            {
                WriteFile(InstalledManifestPath(app), "{\"version\":\"" + Escape(version) + "\"}");
            }
            else
            {
                Directory.CreateDirectory(current);
            }
            if (bucket != null || installVersion != null)
            {
                var properties = new List<string>();
                if (bucket != null) properties.Add("\"bucket\":\"" + Escape(bucket) + "\"");
                if (installVersion != null) properties.Add("\"version\":\"" + Escape(installVersion) + "\"");
                WriteFile(InstalledInstallMetadataPath(app), "{" + string.Join(",", properties) + "}");
            }
        }

        public void AddBucketManifest(string bucket, string app, string version) =>
            WriteFile(BucketManifestPath(bucket, app), "{\"version\":\"" + Escape(version) + "\"}");

        public void WriteFile(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public SortedDictionary<string, string> Snapshot()
        {
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Root, file);
                result[relative] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            }
            return result;
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
