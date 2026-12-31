/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

namespace BCU_agent.Shared;

/// <summary>One original BCU capability that performed a direct system mutation.</summary>
public sealed record LegacyWriteOperation(string Key, string OriginalEntry, string Description);

/// <summary>
/// Mandatory safety mode for the original BulkCrapUninstaller shell. Legacy in-process write
/// capabilities are refused in the UI, in their handlers and again in AppUninstaller. There is no
/// user-facing or persisted off switch in this build; all real changes go through the protected host.
/// </summary>
public static class OriginalBcuSafetyMode
{
    public const string ModeStatus = "安全模式：已开启（旧版直接写入已禁用）";
    public const string BlockedTitle = "安全模式已阻止旧版直接操作";
    public const string BlockedSuffix = "未执行任何更改。软件安装、卸载、升级与恢复请使用“安全工具”并通过受保护宿主完成。";
    public const string StartupManagerBlockedMessage =
        "安全模式已阻止通过 /startupmanager 或 /sm 打开旧版启动项管理器。该界面会直接删除或修改启动项、服务、计划任务与注册表；本版本只能使用受保护宿主路径。未执行任何更改。";
    public const string ImmutableReason = "安全模式在此版本中固定开启，不能由设置、命令参数或界面关闭。";

    public const string LegacyUninstallKey = "legacy-uninstall";
    public const string LegacyCleanupKey = "legacy-cleanup";
    public const string LegacyProgramFilesCleanupKey = "legacy-program-files-cleanup";
    public const string LegacyMsiModifyKey = "legacy-msi-modify";
    public const string LegacyMsiQuietUninstallKey = "legacy-msi-quiet-uninstall";
    public const string LegacyMsiDirectUninstallKey = "legacy-msi-direct-uninstall";
    public const string LegacyUninstallFromDirectoryKey = "legacy-uninstall-from-directory";
    public const string LegacyModifyKey = "legacy-modify";
    public const string LegacySelfUninstallKey = "legacy-self-uninstall";
    public const string LegacyRegistryDeleteKey = "legacy-registry-delete";
    public const string LegacyRegistryRenameKey = "legacy-registry-rename";
    public const string LegacyDisableAutostartKey = "legacy-disable-autostart";
    public const string LegacyOpenRegeditKey = "legacy-open-regedit";
    public const string LegacyRunMenuKey = "legacy-run-menu";
    public const string LegacyBatchExportKey = "legacy-batch-export";
    public const string LegacyPowerShellExportKey = "legacy-powershell-export";
    public const string LegacyTargetWindowKey = "legacy-target-window";
    public const string LegacyStartupManagerKey = "legacy-startup-manager";
    public const string LegacyTakeOwnershipKey = "legacy-take-ownership";
    public const string LegacySystemToolsKey = "legacy-system-tools";
    public const string LegacyExternalCommandsKey = "legacy-external-commands";
    public const string LegacyDebugToolsKey = "legacy-debug-tools";

    /// <summary>Fixed open: no setting, environment variable or argument can disable it.</summary>
    public static bool IsEnabled => true;

    public static IReadOnlyList<LegacyWriteOperation> Operations { get; } = new[]
    {
        new LegacyWriteOperation(LegacyUninstallKey, "AppUninstaller.RunUninstall / UninstallManager",
            "原版批量或安静卸载（自行解析并执行原始卸载命令）"),
        new LegacyWriteOperation(LegacyCleanupKey, "AppUninstaller.AdvancedUninstall / SearchForAndRemoveJunk / ShowJunkWindow",
            "原版手动残留清理（在提权进程内直接 Delete 候选或执行其命令）"),
        new LegacyWriteOperation(LegacyProgramFilesCleanupKey, "AppUninstaller.SearchForAndRemoveProgramFilesJunk",
            "原版 Program Files 残留清理"),
        new LegacyWriteOperation(LegacyMsiModifyKey, "AppUninstaller.UninstallUsingMsi(InstallModify) / ModifyPath",
            "MSI 安装/修改模式"),
        new LegacyWriteOperation(LegacyMsiQuietUninstallKey, "AppUninstaller.UninstallUsingMsi(QuietUninstall)",
            "MSI 安静卸载模式"),
        new LegacyWriteOperation(LegacyMsiDirectUninstallKey, "AppUninstaller.UninstallUsingMsi(Uninstall)",
            "直接调用 MSI 卸载器（不再允许，普通卸载请走受保护宿主）"),
        new LegacyWriteOperation(LegacyUninstallFromDirectoryKey, "AppUninstaller.UninstallFromDirectory",
            "从目录扫描并直接运行卸载器"),
        new LegacyWriteOperation(LegacyModifyKey, "AppUninstaller.Modify",
            "修改或修复程序（直接执行 ModifyPath）"),
        new LegacyWriteOperation(LegacySelfUninstallKey, "AppUninstaller.AskToSelfUninstall / uninstallBCUninstallToolstripMenuItem",
            "卸载 BCU 自身（旧版直接启动 unins000.exe）"),
        new LegacyWriteOperation(LegacyRegistryDeleteKey, "DeleteRegistryEntries / deleteRegistryEntryContextMenuStripItem / deleteToolStripMenuItem",
            "直接删除注册表卸载项"),
        new LegacyWriteOperation(LegacyRegistryRenameKey, "RenameEntries / renameToolStripMenuItem / renameContextMenuStripItem",
            "直接改写注册表显示名称"),
        new LegacyWriteOperation(LegacyDisableAutostartKey, "disableAutostartToolStripMenuItem_Click",
            "直接禁用应用自启动项"),
        new LegacyWriteOperation(LegacyOpenRegeditKey, "OpenInRegedit / openKeyInRegeditToolStripMenuItem",
            "打开 Regedit 跳转到卸载注册表项（可能绕过 BCU 的受保护路径修改系统）"),
        new LegacyWriteOperation(LegacyRunMenuKey, "runToolStripMenuItem_DropDownItemClicked / runToolStripMenuItem",
            "右键 Run 子菜单直接启动应用或卸载器"),
        new LegacyWriteOperation(LegacyBatchExportKey, "exportToABatchUninstallScriptToolStripMenuItem_Click",
            "导出 .bat 可执行卸载脚本（内含原始卸载命令，会绕过受保护宿主）"),
        new LegacyWriteOperation(LegacyPowerShellExportKey, "exportStoreAppsToPowerShellRemoveScriptToolStripMenuItem_Click",
            "导出 .ps1 可执行卸载脚本（内含 Remove-AppxPackage，会绕过受保护宿主）"),
        new LegacyWriteOperation(LegacyTargetWindowKey, "OpenTargetWindow / toolStripButtonTarget / targetMenuItem",
            "拖放目标窗口直接扫描目录并卸载"),
        new LegacyWriteOperation(LegacyStartupManagerKey, "StartupManagerWindow / openStartupManagerToolStripMenuItem / /startupmanager",
            "启动项管理器写入界面（可删除启动项、服务、计划任务或修改注册表）"),
        new LegacyWriteOperation(LegacyTakeOwnershipKey, "TakeOwnership / takeOwnershipToolStripMenuItem",
            "接管目录所有权（直接执行 cmd/takeown/icacls）"),
        new LegacyWriteOperation(LegacySystemToolsKey, "Tools: StartupManager, ProgramFiles cleanup, Target, UninstallFromDirectory, DiagCab, DiskCleanup, NetFx3, RestorePoint, ProgramsAndFeatures, Recovery",
            "原版工具菜单中的系统写入或外部修复工具"),
        new LegacyWriteOperation(LegacyExternalCommandsKey, "AppUninstaller.RunExternalCommands / ExternalPreCommands / ExternalPostCommands",
            "原版外部前置或后置命令"),
        new LegacyWriteOperation(LegacyDebugToolsKey, "DebugWindow / debugToolStripMenuItem",
            "调试窗口中的旧版执行入口")
    };

    private static readonly IReadOnlyDictionary<string, LegacyWriteOperation> OperationsByKey =
        Operations.ToDictionary(x => x.Key, StringComparer.Ordinal);

    /// <summary>Kept intentionally immutable: the safety mode cannot be turned off from UI or config.</summary>
    public static bool TryDisable(out string reason)
    {
        reason = ImmutableReason;
        return false;
    }

    public static string GetBlockedMessage(string operationKey)
    {
        var description = OperationsByKey.TryGetValue(operationKey, out var operation)
            ? operation.Description
            : "旧版直接写入操作";
        return "安全模式已阻止：" + description + "。" + BlockedSuffix;
    }

    public static string GetStartupManagerBlockedMessage() => StartupManagerBlockedMessage;
}
