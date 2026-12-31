/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Shared;
using BulkCrapUninstaller.SafeOperations;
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
        private ToolStripMenuItem _appUpdateMenuItem;
        private ToolStripMenuItem _installUpgradeMenuItem;
        private ToolStripMenuItem _hostCenterMenuItem;
        private ToolStripMenuItem _gitHubSearchMenuItem;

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

            _appUpdateMenuItem = new ToolStripMenuItem("检查所选应用更新（只读）…")
            {
                Name = "appUpdateMenuItem",
                AutoToolTip = false,
                ToolTipText = "只读检查当前选择的单个应用的 GitHub 发布或 Scoop 本地清单；符合条件的 GitHub 发布可由宿主确认后显式升级。"
            };
            _appUpdateMenuItem.Click += (_, _) => OpenAppUpdateDialog();

            _installUpgradeMenuItem = new ToolStripMenuItem("安装与升级…")
            {
                Name = "installUpgradeMenuItem",
                AutoToolTip = false,
                ToolTipText = "通过共享只读服务检验安装包、发现 Winget 包，并只向受保护宿主提交安装、卸载、升级或显式 GitHub 升级意图。"
            };
            _installUpgradeMenuItem.Click += (_, _) => OpenInstallUpgradeDialog();

            _hostCenterMenuItem = new ToolStripMenuItem("结果、审计与恢复…")
            {
                Name = "hostCenterMenuItem",
                AutoToolTip = false,
                ToolTipText = "查看受保护宿主状态、结果投影、审计/备份显示副本，并请求宿主执行审计导出、备份列表或恢复。"
            };
            _hostCenterMenuItem.Click += (_, _) => OpenHostCenterDialog();

            _gitHubSearchMenuItem = new ToolStripMenuItem("GitHub 仓库搜索（Octokit，只读）…")
            {
                Name = "gitHubSearchMenuItem",
                AutoToolTip = false,
                ToolTipText = "使用 Octokit.NET 只读搜索 GitHub 仓库元数据；不下载、不安装、不自动升级。"
            };
            _gitHubSearchMenuItem.Click += (_, _) => OpenGitHubSearchDialog();

            _protectedToolsMenu = new ToolStripMenuItem(ProtectedUninstallCopy.TopLevelMenuText)
            {
                Name = "protectedToolsMenu"
            };
            _protectedToolsMenu.DropDownItems.AddRange(new ToolStripItem[]
            {
                _protectedUninstallMenuItem,
                _appUpdateMenuItem,
                _installUpgradeMenuItem,
                _hostCenterMenuItem,
                _gitHubSearchMenuItem,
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
            _appUpdateMenuItem.Enabled = selected.Count == 1;
            _appUpdateMenuItem.ToolTipText = selected.Count == 1
                ? "只读检查当前应用“" + selected[0].DisplayName + "”的 GitHub 发布或 Scoop 本地清单；不会下载或执行。"
                : "请先在原版软件列表中恰好选择一个应用，再检查更新。";
            _protectedHostStatusMenuItem.Text = state.HostStatusText;
            _protectedSelectionStatusMenuItem.Text = state.SelectionStatusText;
        }

        private void OpenAppUpdateDialog()
        {
            var selected = ReadProtectedUninstallSelection();
            if (selected.Count != 1)
            {
                MessageBox.Show(this, "请先在原版软件列表中恰好选择一个应用，再检查更新。",
                    "检查所选应用更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Read-only update checks only need the shared app projection. Any later GitHub upgrade
            // is submitted to the host by AppRecord Id and is re-discovered/revalidated there.
            var app = AppRecord.FromEntry(selected[0]);
            using var dialog = new AppUpdateDialog(app);
            dialog.ShowDialog(this);
            RefreshProtectedUninstallMenuState();
        }

        private void OpenHostCenterDialog()
        {
            using var dialog = new HostCenterDialog();
            dialog.ShowDialog(this);
            RefreshProtectedUninstallMenuState();
        }

        private void OpenInstallUpgradeDialog()
        {
            using var dialog = new InstallUpgradeDialog();
            dialog.ShowDialog(this);
            RefreshProtectedUninstallMenuState();
        }

        private void OpenGitHubSearchDialog()
        {
            using var dialog = new GitHubSearchDialog();
            dialog.ShowDialog(this);
            RefreshProtectedUninstallMenuState();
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
