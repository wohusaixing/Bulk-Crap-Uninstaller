/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class OriginalBcuSafetyModeTests
{
    [TestMethod]
    public void SafetyMode_IsAlwaysOnImmutableAndCannotBeDisabled()
    {
        Assert.IsTrue(OriginalBcuSafetyMode.IsEnabled, "Safety mode must be enabled unconditionally.");
        var property = typeof(OriginalBcuSafetyMode).GetProperty(nameof(OriginalBcuSafetyMode.IsEnabled),
            BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(property);
        Assert.IsTrue(property!.CanRead);
        Assert.IsFalse(property.CanWrite, "There must be no writable safety-mode switch.");

        Assert.IsFalse(OriginalBcuSafetyMode.TryDisable(out var reason));
        StringAssert.Contains(reason, "固定开启");
        StringAssert.Contains(reason, "不能");
        StringAssert.Contains(OriginalBcuSafetyMode.ModeStatus, "安全模式：已开启");
        StringAssert.Contains(OriginalBcuSafetyMode.ModeStatus, "旧版直接写入已禁用");
        StringAssert.Contains(OriginalBcuSafetyMode.BlockedTitle, "安全模式");
        StringAssert.Contains(OriginalBcuSafetyMode.StartupManagerBlockedMessage, "/startupmanager");
        StringAssert.Contains(OriginalBcuSafetyMode.StartupManagerBlockedMessage, "未执行任何更改");
        Assert.IsTrue(HasChinese(OriginalBcuSafetyMode.BlockedSuffix));
    }

    [TestMethod]
    public void BlockedOperations_AreUniqueChineseAndCoverEveryLegacyWriteSurface()
    {
        var operations = OriginalBcuSafetyMode.Operations;
        Assert.IsTrue(operations.Count >= 20, "The safety-mode inventory should cover all known legacy write surfaces.");
        Assert.AreEqual(operations.Count, operations.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count(),
            "Every blocked operation key must be unique.");
        Assert.AreEqual(operations.Count, operations.Select(x => x.OriginalEntry).Distinct(StringComparer.Ordinal).Count());

        foreach (var operation in operations)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(operation.Key), "Operation key is missing.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(operation.OriginalEntry), "Source surface is missing for " + operation.Key);
            Assert.IsTrue(HasChinese(operation.Description), "Description should be Chinese for " + operation.Key);
            StringAssert.StartsWith(operation.Key, "legacy-");
            var message = OriginalBcuSafetyMode.GetBlockedMessage(operation.Key);
            StringAssert.Contains(message, "安全模式已阻止");
            StringAssert.Contains(message, operation.Description);
            StringAssert.Contains(message, OriginalBcuSafetyMode.BlockedSuffix);
            StringAssert.Contains(message, "未执行任何更改");
        }

        var inventory = string.Join("\n", operations.Select(x => x.OriginalEntry + " | " + x.Description));
        foreach (var expectedSurface in new[]
                 {
                     "AppUninstaller.RunUninstall", "AppUninstaller.AdvancedUninstall", "SearchForAndRemoveJunk",
                     "SearchForAndRemoveProgramFilesJunk", "UninstallUsingMsi", "UninstallFromDirectory",
                     "AppUninstaller.Modify", "AskToSelfUninstall", "DeleteRegistryEntries", "RenameEntries",
                     "disableAutostartToolStripMenuItem_Click", "OpenInRegedit", "runToolStripMenuItem",
                     "exportToABatchUninstallScriptToolStripMenuItem_Click", "exportStoreAppsToPowerShellRemoveScriptToolStripMenuItem_Click",
                     "OpenTargetWindow", "StartupManagerWindow", "TakeOwnership", "RunExternalCommands",
                     "openStartupManagerToolStripMenuItem", "/startupmanager", "DebugWindow"
                 })
        {
            StringAssert.Contains(inventory, expectedSurface, "Safety-mode inventory is missing: " + expectedSurface);
        }
    }

    [TestMethod]
    public void ManifestConfiguration_OriginalShellIsAsInvokerButSharedAndProtectedHostRemainAdministrator()
    {
        var root = FindRepoRoot();
        var projectManifestPath = Path.Combine(root, "source", "BulkCrapUninstaller", "app.manifest");
        var projectManifest = LoadManifest(projectManifestPath);
        Assert.AreEqual("asInvoker", ExecutionLevel(projectManifest), "Original BCU shell must be ordinary privilege.");

        var sharedManifest = LoadManifest(Path.Combine(root, "source", "app.manifest"));
        Assert.AreEqual("requireAdministrator", ExecutionLevel(sharedManifest),
            "The shared manifest used by other upstream tools must remain unchanged.");

        var hostManifestPath = Path.Combine(root, "source", "BCU-agent.Host", "host.manifest");
        var hostManifest = LoadManifest(hostManifestPath);
        Assert.AreEqual("requireAdministrator", ExecutionLevel(hostManifest),
            "The protected host must remain the only UAC-elevated executor.");

        var project = File.ReadAllText(Path.Combine(root, "source", "BulkCrapUninstaller", "BulkCrapUninstaller.csproj"));
        StringAssert.Contains(project, "<ApplicationManifest>app.manifest</ApplicationManifest>");
        var hostProject = File.ReadAllText(Path.Combine(root, "source", "BCU-agent.Host", "BCU-agent.Host.csproj"));
        StringAssert.Contains(hostProject, "<ApplicationManifest>host.manifest</ApplicationManifest>");
    }

    [TestMethod]
    public void EntryPoint_BlocksStartupManagerCommandLineBypassBeforeRun()
    {
        var root = FindRepoRoot();
        var entryPoint = ReadSource(root, "source/BulkCrapUninstaller/EntryPoint.cs");
        StringAssert.Contains(entryPoint, "OriginalBcuSafetyMode.GetStartupManagerBlockedMessage()");
        Assert.IsFalse(entryPoint.Contains("Application.Run(StartupManagerWindow.ShowManagerWindow())", StringComparison.Ordinal),
            "The /startupmanager direct-write startup path must not remain wired.");
        var blockedIndex = entryPoint.IndexOf("GetStartupManagerBlockedMessage()", StringComparison.Ordinal);
        var mainWindowIndex = entryPoint.IndexOf("Application.Run(new MainWindow())", blockedIndex, StringComparison.Ordinal);
        Assert.IsTrue(blockedIndex >= 0 && mainWindowIndex > blockedIndex,
            "The command-line gate must execute before the normal asInvoker main window path.");
    }

    [TestMethod]
    public void NormalQuietAndMsiUninstallHandlers_RerouteToProtectedRequestAndNeverLegacyRunUninstall()
    {
        var root = FindRepoRoot();
        var mainWindow = ReadSource(root, "source/BulkCrapUninstaller/Forms/Windows/MainWindow.cs");
        StringAssert.Contains(mainWindow, "InitializeProtectedUninstallIntegration();");
        StringAssert.Contains(mainWindow, "InitializeSafeModeIntegration();");

        foreach (var method in new[] { "RunLoudUninstall", "RunQuietUninstall" })
        {
            var match = Regex.Match(mainWindow, @"private void " + method + @"\([^)]*\)\s*\{([^{}]*)\}", RegexOptions.Singleline);
            Assert.IsTrue(match.Success, "Could not locate handler " + method);
            var body = match.Groups[1].Value;
            StringAssert.Contains(body, "RequestProtectedUninstall();");
            var codeOnly = Regex.Replace(body, @"//.*?$|/\*.*?\*/", string.Empty,
                RegexOptions.Singleline | RegexOptions.Multiline);
            Assert.IsFalse(codeOnly.Contains("_appUninstaller.RunUninstall", StringComparison.Ordinal),
                method + " must not call the legacy direct uninstall path.");
            Assert.IsFalse(codeOnly.Contains("UninstallManager", StringComparison.Ordinal));
            Assert.IsFalse(codeOnly.Contains("QuietUninstallString", StringComparison.Ordinal));
            Assert.IsFalse(codeOnly.Contains("UninstallString", StringComparison.Ordinal));
        }

        var msiUninstall = Regex.Match(mainWindow,
            @"private void msiUninstallContextMenuStripItem_Click\([^)]*\)\s*\{([^{}]*)\}", RegexOptions.Singleline);
        Assert.IsTrue(msiUninstall.Success);
        StringAssert.Contains(msiUninstall.Groups[1].Value, "RequestProtectedUninstall();");
        Assert.IsFalse(msiUninstall.Groups[1].Value.Contains("UninstallUsingMsi", StringComparison.Ordinal));

        var protectedPartial = ReadSource(root, "source/BulkCrapUninstaller/Forms/Windows/MainWindow.ProtectedUninstall.cs");
        StringAssert.Contains(protectedPartial, "private void RequestProtectedUninstall()");
        StringAssert.Contains(protectedPartial, "ProtectedUninstallLauncher.Submit(selected, HostLaunchPolicy.InspectProduction)");
        Assert.IsFalse(protectedPartial.Contains("_appUninstaller.", StringComparison.Ordinal));
        Assert.IsFalse(protectedPartial.Contains("UninstallManager", StringComparison.Ordinal));
        Assert.IsFalse(protectedPartial.Contains("Process.Start", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AppUninstaller_EveryLegacyDirectWriteMethodFailsClosedAtEntry()
    {
        var root = FindRepoRoot();
        var source = ReadSource(root, "source/BulkCrapUninstaller/Functions/AppUninstaller.cs");
        StringAssert.Contains(source, "BlockLegacyWrite(OriginalBcuSafetyMode.LegacyUninstallKey);");

        AssertEarlyGuarded(source, @"public void RunUninstall\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyUninstallKey", "return;");
        AssertEarlyGuarded(source, @"public void AdvancedUninstall\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyCleanupKey", "return;");
        AssertEarlyGuarded(source, @"private bool SearchForAndRemoveJunk\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyCleanupKey", "return false;");
        AssertEarlyGuarded(source, @"private bool ShowJunkWindow\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyCleanupKey", "return false;");
        AssertEarlyGuarded(source, @"public void SearchForAndRemoveProgramFilesJunk\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyProgramFilesCleanupKey", "return;");
        AssertEarlyGuarded(source, @"public void UninstallFromDirectory\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyUninstallFromDirectoryKey", "return;");
        AssertEarlyGuarded(source, @"internal void AskToSelfUninstall\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacySelfUninstallKey", "return;");
        AssertEarlyGuarded(source, @"public void Modify\([\s\S]*?\)\s*\{", "BlockLegacyWrite", "LegacyModifyKey", "return;");

        var msi = Regex.Match(source, @"public void UninstallUsingMsi\([\s\S]*?\)\s*\{(?<body>[\s\S]{0,700})");
        Assert.IsTrue(msi.Success);
        StringAssert.Contains(msi.Groups["body"].Value, "OriginalBcuSafetyMode.IsEnabled");
        StringAssert.Contains(msi.Groups["body"].Value, "LegacyMsiModifyKey");
        StringAssert.Contains(msi.Groups["body"].Value, "LegacyMsiQuietUninstallKey");
        StringAssert.Contains(msi.Groups["body"].Value, "LegacyMsiDirectUninstallKey");
        StringAssert.Contains(msi.Groups["body"].Value, "return;");

        var external = Regex.Match(source, @"private static void RunExternalCommands\([\s\S]*?\)\s*\{(?<body>[\s\S]{0,500})");
        Assert.IsTrue(external.Success);
        StringAssert.Contains(external.Groups["body"].Value, "OriginalBcuSafetyMode.IsEnabled");
        StringAssert.Contains(external.Groups["body"].Value, "LegacyExternalCommandsKey");
        StringAssert.Contains(external.Groups["body"].Value, "return;");
    }

    [TestMethod]
    public void SafeModeUi_LateDynamicHandlersLockAllLegacyItemsAndKeepProtectedUninstallReroutes()
    {
        var root = FindRepoRoot();
        var safetyUi = ReadSource(root, "source/BulkCrapUninstaller/Forms/Windows/MainWindow.SafeMode.cs");

        foreach (var lockedItem in new[]
                 {
                     "debugToolStripMenuItem", "toolStripButtonModify", "toolStripButtonTarget", "modifyToolStripMenuItem",
                     "manualUninstallToolStripMenuItem", "manualUninstallToolStripMenuItem1", "renameToolStripMenuItem",
                     "renameContextMenuStripItem", "disableAutostartToolStripMenuItem", "deleteToolStripMenuItem",
                     "deleteRegistryEntryContextMenuStripItem", "openKeyInRegeditToolStripMenuItem",
                     "takeOwnershipToolStripMenuItem", "toolStripMenuItem2", "toolStripMenuItem4",
                     "msiInstallContextMenuStripItem", "msiQuietUninstallContextMenuStripItem", "runToolStripMenuItem",
                     "exportToABatchUninstallScriptToolStripMenuItem", "exportStoreAppsToPowerShellRemoveScriptToolStripMenuItem",
                     "openStartupManagerToolStripMenuItem", "cleanUpProgramFilesToolStripMenuItem", "targetMenuItem",
                     "uninstallFromDirectoryToolStripMenuItem", "troubleshootUninstallProblemsToolStripMenuItem",
                     "startDiskCleanupToolStripMenuItem", "tryToInstallNETV35ToolStripMenuItem",
                     "createRestorePointToolStripMenuItem", "openProgramsAndFeaturesToolStripMenuItem",
                     "openSystemRestoreToolStripMenuItem", "uninstallBCUninstallToolstripMenuItem"
                 })
        {
            Assert.IsTrue(Regex.IsMatch(safetyUi, Regex.Escape(lockedItem) + @"\s*\.Enabled\s*=\s*false"),
                "Safety mode must disable legacy UI item " + lockedItem);
        }

        foreach (var reroutedItem in new[]
                 {
                     "uninstallToolStripMenuItem", "quietUninstallToolStripMenuItem", "toolStripButtonUninstall", "toolStripButton2"
                 })
        {
            Assert.IsFalse(Regex.IsMatch(safetyUi, Regex.Escape(reroutedItem) + @"\s*\.Enabled\s*=\s*false"),
                "Protected uninstall reroute must not be disabled: " + reroutedItem);
        }

        // Late subscriptions ensure the final state wins after the original dynamic dropdown handlers.
        foreach (var subscription in new[]
                 {
                     "basicOperationsToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;",
                     "advancedOperationsToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;",
                     "toolsToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;",
                     "fileToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;",
                     "helpToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;",
                     "uninstallListContextMenuStrip.Opening += OnSafeModeContextMenuOpening;",
                     "uninstallerObjectListView.SelectionChanged += (_, _) => EnforceSafeModeToolbarState();",
                     "uninstallerObjectListView.ItemChecked += (_, _) => EnforceSafeModeToolbarState();"
                 })
        {
            StringAssert.Contains(safetyUi, subscription);
        }
        StringAssert.Contains(safetyUi, "debugToolStripMenuItem.Visible = false;");
        StringAssert.Contains(safetyUi, "OriginalBcuSafetyMode.ModeStatus");
        StringAssert.Contains(safetyUi, "statusStrip1.Items.Add(_safeModeStatusLabel)");
        StringAssert.Contains(safetyUi, "ClearChildren(takeOwnershipToolStripMenuItem)");
        StringAssert.Contains(safetyUi, "ClearChildren(runToolStripMenuItem)");
        StringAssert.Contains(safetyUi, "private bool BlockLegacyAction(string operationKey)");
    }

    [TestMethod]
    public void MainWindowHandlers_AllLegacyWriteHandlersHaveFailClosedGuardsEvenIfEventsBypassDisabledState()
    {
        var root = FindRepoRoot();
        var mainWindow = ReadSource(root, "source/BulkCrapUninstaller/Forms/Windows/MainWindow.cs");
        foreach (var guardKey in new[]
                 {
                     "LegacyProgramFilesCleanupKey", "LegacyRegistryDeleteKey", "LegacyMsiModifyKey",
                     "LegacyMsiQuietUninstallKey", "LegacyDebugToolsKey", "LegacyOpenRegeditKey",
                     "LegacyRegistryRenameKey", "LegacyCleanupKey", "LegacySelfUninstallKey",
                     "LegacyStartupManagerKey", "LegacyDisableAutostartKey", "LegacyTargetWindowKey",
                     "LegacyUninstallFromDirectoryKey", "LegacyRunMenuKey", "LegacyModifyKey",
                     "LegacyPowerShellExportKey", "LegacyBatchExportKey", "LegacySystemToolsKey"
                 })
        {
            Assert.IsTrue(Regex.IsMatch(mainWindow,
                    @"BlockLegacyAction\(OriginalBcuSafetyMode\." + guardKey + @"\)"),
                "Missing handler guard for " + guardKey);
        }
        Assert.IsTrue(Regex.IsMatch(mainWindow, @"BlockLegacyAction\(OriginalBcuSafetyMode\.LegacySystemToolsKey\)"));
        var systemGuards = Regex.Matches(mainWindow, @"BlockLegacyAction\(OriginalBcuSafetyMode\.LegacySystemToolsKey\)").Count;
        Assert.IsTrue(systemGuards >= 6, "Every disabled system/repair tool handler needs its own fail-closed guard; found " + systemGuards);
        StringAssert.Contains(mainWindow, "OriginalBcuSafetyMode.GetBlockedMessage(OriginalBcuSafetyMode.LegacyTakeOwnershipKey)");
    }

    private static void AssertEarlyGuarded(string source, string signaturePattern, string guardMethod, string keyName, string returnStatement)
    {
        var declaration = Regex.Match(source, signaturePattern + @"(?<body>[\s\S]{0,700})");
        Assert.IsTrue(declaration.Success, "Method declaration not found: " + signaturePattern);
        var body = declaration.Groups["body"].Value;
        var guardIndex = body.IndexOf("if (OriginalBcuSafetyMode.IsEnabled)", StringComparison.Ordinal);
        Assert.IsTrue(guardIndex >= 0, "Missing safety-mode guard for " + keyName);
        var guard = body.Substring(guardIndex, Math.Min(320, body.Length - guardIndex));
        StringAssert.Contains(guard, guardMethod + "(OriginalBcuSafetyMode." + keyName + ")");
        StringAssert.Contains(guard, returnStatement);
    }

    private static bool HasChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var ch in text)
            if (ch >= '\u4e00' && ch <= '\u9fff') return true;
        return false;
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "source", "BulkCrapUninstaller", "BulkCrapUninstaller.csproj")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    private static string ReadSource(string root, string relativePath) =>
        File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static XDocument LoadManifest(string path) => XDocument.Load(path, LoadOptions.PreserveWhitespace);

    private static string? ExecutionLevel(XDocument manifest) =>
        manifest.Descendants().FirstOrDefault(x => x.Name.LocalName == "requestedExecutionLevel")?.Attribute("level")?.Value;
}
