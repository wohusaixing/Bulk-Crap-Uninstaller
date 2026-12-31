/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BCU_agent.Shared;

namespace BulkCrapUninstaller.Forms
{
    /// <summary>
    /// Mandatory safety mode for the original BCU shell. Legacy direct-write commands are disabled
    /// after the upstream dynamic menu handlers have run, and their handlers also fail closed before
    /// touching system state. Normal/quiet uninstall entries are rerouted to the protected host in
    /// MainWindow.ProtectedUninstall.cs; AppUninstaller repeats the guard as a last line of defense.
    /// </summary>
    internal sealed partial class MainWindow
    {
        private ToolStripStatusLabel _safeModeStatusLabel;
        private ToolStripMenuItem _safetyModeMenuNote;
        private bool _safeModeUiInitialized;

        private void InitializeSafeModeIntegration()
        {
            if (_safeModeUiInitialized)
                return;
            _safeModeUiInitialized = true;

            _safetyModeMenuNote = new ToolStripMenuItem(OriginalBcuSafetyMode.ModeStatus)
            {
                Name = "safetyModeStatusMenuItem",
                Enabled = false,
                AutoToolTip = false
            };
            if (_protectedToolsMenu != null)
            {
                _protectedToolsMenu.DropDownItems.Insert(0, _safetyModeMenuNote);
                _protectedToolsMenu.DropDownItems.Insert(1, new ToolStripSeparator());
            }

            _safeModeStatusLabel = new ToolStripStatusLabel(OriginalBcuSafetyMode.ModeStatus)
            {
                Name = "safeModeStatusLabel",
                BorderSides = ToolStripStatusLabelBorderSides.All,
                BorderStyle = Border3DStyle.Sunken,
                ForeColor = Color.FromArgb(146, 64, 14),
                ToolTipText = OriginalBcuSafetyMode.ImmutableReason
            };
            statusStrip1.Items.Add(_safeModeStatusLabel);

            SetSafeTooltip(toolStripButtonUninstall, "安全模式：提交受保护宿主卸载所选软件（一次一个目标），不会直接运行原版卸载器。");
            SetSafeTooltip(uninstallToolStripMenuItem, "安全模式：提交受保护宿主卸载所选软件（一次一个目标），不会直接运行原版卸载器。");
            SetSafeTooltip(uninstallContextMenuStripItem, "安全模式：提交受保护宿主卸载所选软件（一次一个目标），不会直接运行原版卸载器。");
            // The old quiet action is deliberately no longer a silent guarantee: it is the same
            // protected uninstall request and the host owns confirmation and actual execution.
            SetSafeTooltip(toolStripButton2, "安全模式：“安静卸载”已改接为受保护卸载；实际确认与卸载方式由宿主负责，不再直接运行原版 quiet 命令。");
            SetSafeTooltip(quietUninstallToolStripMenuItem, "安全模式：“安静卸载”已改接为受保护卸载；实际确认与卸载方式由宿主负责，不再直接运行原版 quiet 命令。");
            SetSafeTooltip(quietUninstallContextMenuStripItem, "安全模式：“安静卸载”已改接为受保护卸载；实际确认与卸载方式由宿主负责，不再直接运行原版 quiet 命令。");

            // These subscriptions intentionally come after the upstream handlers registered in
            // InitializeComponent. The upstream handlers may re-enable dynamic items on every open;
            // our late handler restores the fail-closed state after them.
            basicOperationsToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;
            advancedOperationsToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;
            toolsToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;
            fileToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;
            helpToolStripMenuItem.DropDownOpening += OnSafeModeMenuOpening;
            uninstallListContextMenuStrip.Opening += OnSafeModeContextMenuOpening;
            uninstallerObjectListView.SelectionChanged += (_, _) => EnforceSafeModeToolbarState();
            uninstallerObjectListView.ItemChecked += (_, _) => EnforceSafeModeToolbarState();

            ApplySafeModeLockdown();
        }

        private static void SetSafeTooltip(ToolStripItem item, string tooltip)
        {
            if (item == null) return;
            item.AutoToolTip = false;
            item.ToolTipText = tooltip;
        }

        private void OnSafeModeMenuOpening(object sender, EventArgs e)
        {
            ApplySafeModeLockdown();
        }

        private void OnSafeModeContextMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ApplySafeModeLockdown();
        }

        private void EnforceSafeModeToolbarState()
        {
            if (!OriginalBcuSafetyMode.IsEnabled) return;
            // The upstream selection handler re-enables Modify; Target is a legacy direct path.
            toolStripButtonModify.Enabled = false;
            toolStripButtonTarget.Enabled = false;
        }

        /// <summary>
        /// Final word on every legacy direct-write command. Normal/quiet uninstall are intentionally
        /// not listed here: they are rerouted to the protected host, not disabled.
        /// </summary>
        private void ApplySafeModeLockdown()
        {
            if (!OriginalBcuSafetyMode.IsEnabled) return;

            EnforceSafeModeToolbarState();
            debugToolStripMenuItem.Enabled = false;
            debugToolStripMenuItem.Visible = false;

            // Basic operations: Modify is a legacy direct ModifyPath launch. Uninstall/Quiet are
            // rerouted in RunLoudUninstall/RunQuietUninstall and stay enabled by upstream selection.
            modifyToolStripMenuItem.Enabled = false;

            // Advanced operations and right-click menu.
            manualUninstallToolStripMenuItem.Enabled = false;
            manualUninstallToolStripMenuItem1.Enabled = false;
            renameToolStripMenuItem.Enabled = false;
            renameContextMenuStripItem.Enabled = false;
            disableAutostartToolStripMenuItem.Enabled = false;
            deleteToolStripMenuItem.Enabled = false;
            deleteRegistryEntryContextMenuStripItem.Enabled = false;
            openKeyInRegeditToolStripMenuItem.Enabled = false;
            takeOwnershipToolStripMenuItem.Enabled = false;
            ClearChildren(takeOwnershipToolStripMenuItem);

            // MSI submenus: only direct Uninstall is kept, and its handler now submits a protected
            // uninstall request. Install/Modify and quiet modes have no protected equivalent.
            toolStripMenuItem2.Enabled = false;
            toolStripMenuItem4.Enabled = false;
            msiInstallContextMenuStripItem.Enabled = false;
            msiQuietUninstallContextMenuStripItem.Enabled = false;
            // toolStripMenuItem3 / msiUninstallContextMenuStripItem remain routed to the host.

            // Right-click Run submenu can launch executables/uninstallers directly.
            runToolStripMenuItem.Enabled = false;
            ClearChildren(runToolStripMenuItem);

            // File: executable uninstall scripts bypass the host. Plain data export stays available.
            exportToABatchUninstallScriptToolStripMenuItem.Enabled = false;
            exportStoreAppsToPowerShellRemoveScriptToolStripMenuItem.Enabled = false;

            // Tools: all legacy writes or external system repair/mutating utilities are disabled in
            // safety mode. Settings remains available (it cannot disable safety mode).
            openStartupManagerToolStripMenuItem.Enabled = false;
            cleanUpProgramFilesToolStripMenuItem.Enabled = false;
            targetMenuItem.Enabled = false;
            uninstallFromDirectoryToolStripMenuItem.Enabled = false;
            troubleshootUninstallProblemsToolStripMenuItem.Enabled = false;
            startDiskCleanupToolStripMenuItem.Enabled = false;
            tryToInstallNETV35ToolStripMenuItem.Enabled = false;
            createRestorePointToolStripMenuItem.Enabled = false;
            openProgramsAndFeaturesToolStripMenuItem.Enabled = false;
            openSystemRestoreToolStripMenuItem.Enabled = false;

            // Help: BCU self-uninstall is a legacy direct launcher; other help/about/read-only update
            // checks and browser links remain available.
            uninstallBCUninstallToolstripMenuItem.Enabled = false;
        }

        private static void ClearChildren(ToolStripDropDownItem parent)
        {
            if (parent == null || parent.DropDownItems.Count == 0) return;
            var children = parent.DropDownItems.Cast<ToolStripItem>().ToList();
            parent.DropDownItems.Clear();
            foreach (var child in children) child.Dispose();
        }

        /// <summary>
        /// UI-level fail-closed guard used by handlers that could still be invoked by a shortcut,
        /// debug helper, automation or unexpected event ordering.
        /// </summary>
        private bool BlockLegacyAction(string operationKey)
        {
            if (!OriginalBcuSafetyMode.IsEnabled) return false;
            var message = OriginalBcuSafetyMode.GetBlockedMessage(operationKey);
            toolStripLabelStatus.Text = "安全模式已阻止旧版直接操作。";
            MessageBox.Show(this, message, OriginalBcuSafetyMode.BlockedTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
    }
}
