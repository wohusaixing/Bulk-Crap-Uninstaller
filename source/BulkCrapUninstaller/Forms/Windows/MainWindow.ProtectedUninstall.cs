/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Forms;
using BCU_agent.Shared;
using UninstallTools;

namespace BulkCrapUninstaller.Forms
{
    /// <summary>
    /// Original-main-window integration for the protected host. This is deliberately a thin UI shell:
    /// eligibility, argument construction, host inspection and the single runas launch all live in the
    /// shared protected-uninstall policy. Nothing here calls an uninstaller or deletes anything.
    /// </summary>
    internal sealed partial class MainWindow
    {
        private ToolStripMenuItem _protectedToolsMenu;
        private ToolStripMenuItem _protectedUninstallMenuItem;
        private ToolStripMenuItem _protectedSelectionStatusMenuItem;
        private ToolStripMenuItem _protectedHostStatusMenuItem;
        private ToolStripMenuItem _protectedSafetyNoteMenuItem;
        private ToolStripMenuItem _protectedContextMenuItem;

        private void InitializeProtectedUninstallIntegration()
        {
            _protectedUninstallMenuItem = new ToolStripMenuItem(ProtectedUninstallCopy.TopLevelCommandText)
            {
                Name = "protectedUninstallMenuItem",
                AutoToolTip = false
            };
            _protectedUninstallMenuItem.Click += ProtectedUninstallMenuItem_Click;

            _protectedSelectionStatusMenuItem = new ToolStripMenuItem
            {
                Name = "protectedSelectionStatusMenuItem",
                Enabled = false,
                AutoToolTip = false
            };
            _protectedHostStatusMenuItem = new ToolStripMenuItem
            {
                Name = "protectedHostStatusMenuItem",
                Enabled = false,
                AutoToolTip = false
            };
            _protectedSafetyNoteMenuItem = new ToolStripMenuItem(ProtectedUninstallCopy.SafetyNote)
            {
                Name = "protectedSafetyNoteMenuItem",
                Enabled = false,
                AutoToolTip = false
            };

            _protectedToolsMenu = new ToolStripMenuItem(ProtectedUninstallCopy.TopLevelMenuText)
            {
                Name = "protectedToolsMenu"
            };
            _protectedToolsMenu.DropDownItems.AddRange(new ToolStripItem[]
            {
                _protectedUninstallMenuItem,
                _protectedSelectionStatusMenuItem,
                new ToolStripSeparator(),
                _protectedHostStatusMenuItem,
                _protectedSafetyNoteMenuItem
            });
            _protectedToolsMenu.DropDownOpening += (_, _) => RefreshProtectedUninstallMenuState();

            // Place the new top-level menu next to the existing tools menus without touching the
            // resource-localized upstream items or their handlers.
            var menuIndex = menuStrip.Items.IndexOf(toolsToolStripMenuItem);
            if (menuIndex >= 0) menuStrip.Items.Insert(menuIndex, _protectedToolsMenu);
            else menuStrip.Items.Add(_protectedToolsMenu);
            menuStrip.ShowItemToolTips = true;

            _protectedContextMenuItem = new ToolStripMenuItem(ProtectedUninstallCopy.ContextCommandText)
            {
                Name = "protectedUninstallContextMenuItem",
                AutoToolTip = false
            };
            _protectedContextMenuItem.Click += ProtectedUninstallMenuItem_Click;

            // Keep the original list context menu intact. Insert only this additional protected entry
            // after the existing MSI entries and before the existing first separator.
            var contextIndex = uninstallListContextMenuStrip.Items.IndexOf(uninstallUsingMsiExecContextMenuStripItem);
            if (contextIndex >= 0) uninstallListContextMenuStrip.Items.Insert(contextIndex + 1, _protectedContextMenuItem);
            else uninstallListContextMenuStrip.Items.Add(_protectedContextMenuItem);
            uninstallListContextMenuStrip.Opening += ProtectedUninstallContextMenu_Opening;
            uninstallListContextMenuStrip.ShowItemToolTips = true;

            // Mirrors the upstream selection handler: normal row selection and checkbox selection.
            uninstallerObjectListView.SelectionChanged += (_, _) => RefreshProtectedUninstallMenuState();
            uninstallerObjectListView.ItemChecked += (_, _) => RefreshProtectedUninstallMenuState();
            RefreshProtectedUninstallMenuState();
        }

        private void ProtectedUninstallContextMenu_Opening(object sender, CancelEventArgs e)
        {
            RefreshProtectedUninstallMenuState();
        }

        private void RefreshProtectedUninstallMenuState()
        {
            if (_protectedToolsMenu == null || _protectedUninstallMenuItem == null)
                return;

            var selected = ReadProtectedUninstallSelection();
            HostReadiness readiness;
            try
            {
                readiness = HostLaunchPolicy.InspectProduction();
            }
            catch (Exception)
            {
                readiness = new HostReadiness(false, "无法检查受保护宿主状态。", null);
            }

            var state = ProtectedUninstallMenuPolicy.Build(selected, readiness);
            _protectedUninstallMenuItem.Enabled = state.CommandEnabled;
            _protectedUninstallMenuItem.ToolTipText = state.CommandTooltip;
            _protectedContextMenuItem.Enabled = state.CommandEnabled;
            _protectedContextMenuItem.ToolTipText = state.CommandTooltip;
            _protectedHostStatusMenuItem.Text = state.HostStatusText;
            _protectedSelectionStatusMenuItem.Text = state.SelectionStatusText;
        }

        private List<ApplicationUninstallerEntry> ReadProtectedUninstallSelection()
        {
            try
            {
                return _listView.SelectedUninstallers.Select(entry => (ApplicationUninstallerEntry)entry).ToList();
            }
            catch (Exception)
            {
                // An unreadable selection must never be treated as a valid single choice.
                return new List<ApplicationUninstallerEntry>();
            }
        }

        private void ProtectedUninstallMenuItem_Click(object sender, EventArgs e)
        {
            RequestProtectedUninstall();
        }

        /// <summary>
        /// Shared single-target request used by the security menu, toolbar normal/quiet uninstall,
        /// basic/context menus, hotkeys, double-click and the protected MSI-uninstall handler.
        /// It never falls back to the upstream in-process uninstall implementation.
        /// </summary>
        private void RequestProtectedUninstall()
        {
            ProtectedUninstallSubmitResult result;
            try
            {
                // Capture the real upstream selection once, then submit only its shared identity.
                var selected = ReadProtectedUninstallSelection();
                result = ProtectedUninstallLauncher.Submit(selected, HostLaunchPolicy.InspectProduction);
            }
            catch (Exception)
            {
                result = new ProtectedUninstallSubmitResult(
                    ProtectedUninstallSubmitStatus.LaunchFailed,
                    "提交受保护卸载请求时发生异常，无法确认请求是否已发出；请检查 UAC 与宿主状态，界面不会自动重试。",
                    null);
            }

            toolStripLabelStatus.Text = result.Message;
            RefreshProtectedUninstallMenuState();

            if (result.Submitted)
                return;

            var icon = result.Status == ProtectedUninstallSubmitStatus.LaunchFailed
                ? MessageBoxIcon.Warning
                : MessageBoxIcon.Information;
            MessageBox.Show(this, result.Message, "受保护卸载", MessageBoxButtons.OK, icon);
        }
    }
}
