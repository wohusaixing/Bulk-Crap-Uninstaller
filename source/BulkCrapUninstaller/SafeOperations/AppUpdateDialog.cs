/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Shared;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Original-BCU owned modal dialog for read-only update checks on exactly one selected application.
/// GitHub uses the official Releases API through Shared, with no download or execution. Scoop reads
/// local metadata only and has no upgrade action. An explicit protected GitHub upgrade is possible
/// only after a successful read-only result, strict HostLaunchPolicy validation and a ready host;
/// this dialog only submits the high-level intent once via runas and never downloads the asset.
/// </summary>
public sealed class AppUpdateDialog : Form
{
    private readonly AppRecord? _app;
    private readonly GitHubUpdateService? _gitHub;
    private readonly ScoopUpdateService? _scoop;
    private readonly Func<HostReadiness> _inspectHost;
    private readonly Func<string, ProcessStartInfo> _createStartInfo;
    private readonly Func<ProcessStartInfo, bool> _startHost;

    private readonly Label _appSummary = new();
    private readonly RichTextBox _gitHubOutput = new();
    private readonly RichTextBox _scoopOutput = new();
    private readonly Button _checkGitHub = new();
    private readonly Button _checkScoop = new();
    private readonly Button _runGitHubUpgrade = new();
    private readonly Button _close = new();
    private readonly ComboBox _asset = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _gitHubHint = new();
    private readonly Label _scoopHint = new();
    private readonly Label _statusLabel = new();

    private HostReadiness _host = new(false, "正在检查受保护宿主…", null);
    private bool _busy;
    private bool _launching;
    private bool _snapScheduled;
    private bool _snapApplying;
    private TableLayoutPanel? _root;
    private string? _gitHubCheckedAppId;
    private GitHubUpdateResult? _gitHubResult;
    private ScoopUpdateResult? _scoopResult;

    /// <summary>Production constructor when no valid application is available.</summary>
    public AppUpdateDialog() : this(null)
    {
    }

    /// <summary>Production constructor used by the original BCU main window with the selected app mapped to AppRecord.</summary>
    public AppUpdateDialog(AppRecord? app)
        : this(
            app,
            new GitHubUpdateService(),
            new ScoopUpdateService(),
            HostLaunchPolicy.InspectProduction,
            HostLaunchPolicy.CreateStartInfo,
            StartHostOnce)
    {
    }

    /// <summary>
    /// Dependency-injected constructor. Tests use fake HTTP handlers/starter/inspect delegates and
    /// must not call the production constructor for host readiness or process launch.
    /// </summary>
    public AppUpdateDialog(
        AppRecord? app,
        GitHubUpdateService? gitHub,
        ScoopUpdateService? scoop,
        Func<HostReadiness> inspectHost,
        Func<string, ProcessStartInfo> createStartInfo,
        Func<ProcessStartInfo, bool> startHost)
    {
        _app = app;
        _gitHub = gitHub;
        _scoop = scoop;
        _inspectHost = inspectHost ?? throw new ArgumentNullException(nameof(inspectHost));
        _createStartInfo = createStartInfo ?? throw new ArgumentNullException(nameof(createStartInfo));
        _startHost = startHost ?? throw new ArgumentNullException(nameof(startHost));

        BuildUi();
        RefreshHostReadiness();
        UpdateButtons();
        _statusLabel.Text = _host.Ready
            ? "受保护宿主已就绪。可先执行只读更新检查；只有符合全部条件的 GitHub 升级才会提交给宿主确认。"
            : "受保护宿主未就绪：" + _host.Reason + " 只读检查仍可使用，受保护 GitHub 升级按钮保持禁用。";
    }

    private static bool StartHostOnce(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
        return process != null;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // If the host is deployed/removed while this modal dialog is open, refresh readiness when
        // the user returns to the dialog. This is read-only and never launches anything by itself.
        if (!_busy && !_launching && !IsDisposed && !Disposing)
            RefreshHostReadiness();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ScheduleWholeLineLayout();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (IsHandleCreated) ScheduleWholeLineLayout();
    }

    private void BuildUi()
    {
        SuspendLayout();
        Text = "检查所选应用更新（只读）";
        // Fixed measurements are scaled explicitly from 96-DPI logical units by
        // OriginalDialogLayout; AutoScaleMode.None prevents a second, partial autoscale.
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = true;
        BackColor = SystemColors.Control;
        ClientSize = OriginalDialogLayout.ScaledSize(740, 580);
        MinimumSize = OriginalDialogLayout.ScaledSize(700, 540);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = OriginalDialogLayout.ScaledPadding(12, 10, 12, 10),
            Margin = new Padding(0),
            BackColor = SystemColors.Control
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 55f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 45f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildAppSummaryGroup(), 0, 0);
        root.Controls.Add(BuildGitHubGroup(), 0, 1);
        root.Controls.Add(BuildScoopGroup(), 0, 2);
        root.Controls.Add(BuildBottomRow(), 0, 3);
        _root = root;
        Controls.Add(root);
        FitWrappedLabel(root, OriginalDialogLayout.Scale(110), _statusLabel);
        ResumeLayout(performLayout: true);
    }

    private GroupBox BuildAppSummaryGroup()
    {
        var group = new GroupBox
        {
            Text = "当前所选应用",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 8),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        // A wrapping label rather than a fixed-height text box guarantees the full name, version
        // and publisher are visible; auto-sized group height grows instead of clipping a line.
        _appSummary.AutoSize = true;
        _appSummary.ForeColor = SystemColors.ControlText;
        _appSummary.BackColor = Color.Transparent;
        _appSummary.Margin = new Padding(0, 0, 0, 0);
        _appSummary.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _appSummary.AccessibleName = "当前所选应用信息";
        _appSummary.Text = OriginalUpdateText.DescribeAppSummary(_app);
        layout.Controls.Add(_appSummary, 0, 0);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(28), _appSummary);
        return group;
    }

    private GroupBox BuildGitHubGroup()
    {
        var group = new GroupBox
        {
            Text = "GitHub 发布更新（只读检查）",
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 8),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 10)
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        StyleButton(_checkGitHub, "检查 GitHub 更新（只读）", async (_, _) => await CheckGitHubAsync());
        var bar = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 2),
            Padding = new Padding(0)
        };
        bar.Controls.Add(_checkGitHub);

        var assetRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 2),
            Padding = new Padding(0)
        };
        assetRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        assetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        assetRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        assetRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var assetLabel = new Label
        {
            Text = "发布资产：",
            AutoSize = true,
            Margin = OriginalDialogLayout.ScaledPadding(2, 8, 6, 0)
        };
        _asset.Dock = DockStyle.Fill;
        _asset.Margin = OriginalDialogLayout.ScaledPadding(0, 2, 8, 2);
        _asset.MaxDropDownItems = 14;
        _asset.AccessibleName = "GitHub 发布资产下拉列表";
        _asset.SelectedIndexChanged += (_, _) => RefreshHostReadiness();
        StyleButton(_runGitHubUpgrade, "受保护 GitHub 升级…", (_, _) => LaunchGitHubUpgrade());
        assetRow.Controls.Add(assetLabel, 0, 0);
        assetRow.Controls.Add(_asset, 1, 0);
        assetRow.Controls.Add(_runGitHubUpgrade, 2, 0);

        _gitHubHint.AutoSize = true;
        _gitHubHint.ForeColor = SystemColors.GrayText;
        _gitHubHint.Margin = OriginalDialogLayout.ScaledPadding(2, 0, 2, 2);
        _gitHubHint.Text = "尚未检查。";
        ConfigureReadOnlyBox(_gitHubOutput);
        _gitHubOutput.AccessibleName = "GitHub 只读更新检查证据";
        _gitHubOutput.Text = InitialGitHubOutput();

        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(assetRow, 0, 1);
        layout.Controls.Add(_gitHubHint, 0, 2);
        layout.Controls.Add(_gitHubOutput, 0, 3);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(30), _gitHubHint);
        return group;
    }

    private GroupBox BuildScoopGroup()
    {
        var group = new GroupBox
        {
            Text = "Scoop 更新（只读本地检查）",
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 10)
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        StyleButton(_checkScoop, "检查 Scoop 更新（只读）", (_, _) => CheckScoopUpdate());
        var bar = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 4),
            Padding = new Padding(0)
        };
        bar.Controls.Add(_checkScoop);

        _scoopHint.AutoSize = true;
        _scoopHint.ForeColor = SystemColors.GrayText;
        _scoopHint.Margin = OriginalDialogLayout.ScaledPadding(2, 0, 2, 2);
        _scoopHint.Text = "尚未检查。";
        ConfigureReadOnlyBox(_scoopOutput);
        _scoopOutput.AccessibleName = "Scoop 只读更新检查证据";
        _scoopOutput.Text = InitialScoopOutput();

        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(_scoopHint, 0, 1);
        layout.Controls.Add(_scoopOutput, 0, 2);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(30), _scoopHint);
        return group;
    }

    private TableLayoutPanel BuildBottomRow()
    {
        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 8, 0, 0),
            Padding = new Padding(0)
        };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _statusLabel.AutoSize = true;
        _statusLabel.ForeColor = SystemColors.ControlText;
        _statusLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 7, 10, 2);
        _statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.Text = "正在检查受保护宿主状态…";
        StyleButton(_close, "关闭", (_, _) => Close());
        _close.Margin = new Padding(0);
        CancelButton = _close;
        bottom.Controls.Add(_statusLabel, 0, 0);
        bottom.Controls.Add(_close, 1, 0);
        return bottom;
    }

    private string InitialGitHubOutput()
    {
        if (_gitHub == null) return "GitHub 更新检查服务不可用，尚未检查。";
        if (!OriginalGitHubUpdatePolicy.CanCheck(_gitHub, _app, false, out var reason))
            return "尚未执行检查。" + reason;
        return OriginalUpdateText.DescribeGitHubUpdate(_app, null);
    }

    private string InitialScoopOutput()
    {
        if (_scoop == null) return "Scoop 更新检查服务不可用，尚未检查。";
        if (!OriginalScoopUpdatePolicy.CanCheck(_scoop, _app, false, out var reason))
            return "尚未执行检查。" + reason;
        return OriginalUpdateText.DescribeScoopUpdate(_app, null);
    }

    private static void StyleButton(Button button, string text, EventHandler click)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.MinimumSize = OriginalDialogLayout.ScaledSize(64, 24);
        button.Padding = OriginalDialogLayout.ScaledPadding(8, 0, 8, 0);
        button.Margin = OriginalDialogLayout.ScaledPadding(0, 0, 8, 0);
        button.UseVisualStyleBackColor = true;
        button.FlatStyle = FlatStyle.Standard;
        button.Click += click;
    }

    private static void ConfigureReadOnlyBox(RichTextBox box)
    {
        box.Dock = DockStyle.Fill;
        box.Margin = new Padding(0);
        box.ReadOnly = true;
        box.BorderStyle = BorderStyle.FixedSingle;
        box.BackColor = SystemColors.Window;
        box.ForeColor = SystemColors.WindowText;
        box.WordWrap = true;
        box.DetectUrls = false;
        box.ScrollBars = RichTextBoxScrollBars.Vertical;
        box.HideSelection = false;
        box.TabStop = false;
    }

    private static void FitWrappedLabel(Control container, int reservedWidth, Label label)
    {
        void Apply()
        {
            var available = container.ClientSize.Width - reservedWidth;
            label.MaximumSize = new Size(Math.Max(OriginalDialogLayout.Scale(160), available), 0);
        }
        container.Resize += (_, _) => Apply();
        Apply();
    }

    private void RefreshHostReadiness()
    {
        try
        {
            _host = _inspectHost() ?? new HostReadiness(false, "无法检查受保护宿主状态。", null);
        }
        catch (Exception ex)
        {
            _host = new HostReadiness(false, "无法检查受保护宿主状态（" + ex.GetType().Name + "）。", null);
        }
        UpdateButtons();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (!IsDisposed && !Disposing) UpdateButtons();
    }

    private static string ShortHostReason(string? reason)
    {
        var text = (reason ?? string.Empty).Trim();
        if (text.Length <= 26) return text;
        var stop = text.IndexOf('。');
        if (stop > 0 && stop <= 40) return text[..(stop + 1)];
        return text[..Math.Min(25, text.Length)] + "…";
    }

    private void ScheduleWholeLineLayout()
    {
        if (!IsHandleCreated || IsDisposed || Disposing || _snapScheduled || _snapApplying) return;
        _snapScheduled = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _snapScheduled = false;
                ApplyWholeLineLayout();
            }));
        }
        catch (InvalidOperationException)
        {
            _snapScheduled = false;
        }
    }

    private void ApplyWholeLineLayout()
    {
        if (_snapApplying || _root == null || IsDisposed || Disposing || !IsHandleCreated) return;
        _snapApplying = true;
        try
        {
            var boxes = new[] { _gitHubOutput, _scoopOutput };
            foreach (var box in boxes) box.MaximumSize = Size.Empty;
            OriginalDialogLayout.PerformLayoutRecursive(_root);
            foreach (var box in boxes)
            {
                var target = OriginalDialogLayout.SnapRichTextBoxHeightToWholeLines(box.Height, box.Font);
                if (target < box.Height) box.MaximumSize = new Size(0, target);
            }
            OriginalDialogLayout.PerformLayoutRecursive(_root);
        }
        finally
        {
            _snapApplying = false;
        }
    }

    private void PopulateGitHubAssets(GitHubUpdateResult? result)
    {
        _asset.BeginUpdate();
        try
        {
            _asset.Items.Clear();
            _asset.SelectedIndex = -1;
            if (result == null || result.Status != GitHubUpdateStatus.UpdateAvailable)
                return;
            foreach (var asset in result.Assets ?? Array.Empty<GitHubReleaseAsset>())
            {
                if (asset != null && !string.IsNullOrWhiteSpace(asset.Name))
                    _asset.Items.Add(asset.Name);
            }
            var preferred = OriginalGitHubUpdatePolicy.PreferredAssetName(result.Assets);
            if (!string.IsNullOrEmpty(preferred) && _asset.Items.Contains(preferred))
                _asset.SelectedItem = preferred;
            else if (_asset.Items.Count > 0)
                _asset.SelectedIndex = 0;
        }
        finally
        {
            _asset.EndUpdate();
        }
    }

    /// <summary>Runs the GitHub read-only check. Buttons are disabled while awaiting, and stale/failed results cannot enable upgrade.</summary>
    public async Task CheckGitHubAsync()
    {
        if (_busy) return;
        var app = _app;
        if (app == null || _gitHub == null)
        {
            UpdateButtons();
            return;
        }
        if (!OriginalGitHubUpdatePolicy.CanCheck(_gitHub, app, _busy, out var reason))
        {
            _statusLabel.Text = reason;
            UpdateButtons();
            return;
        }

        // Drop all old GitHub eligibility before starting a new check; a failed or timed-out check
        // must not leave an earlier UpdateAvailable result selectable.
        _gitHubCheckedAppId = null;
        _gitHubResult = null;
        PopulateGitHubAssets(null);
        _gitHubOutput.Text = "正在检查 GitHub 发布（只读）…\r\n未下载或执行任何文件。";
        SetBusy(true);
        _statusLabel.Text = "正在检查 GitHub 发布（" + (OriginalGitHubUpdatePolicy.CanCheck(_gitHub, app, false, out var checking) ? checking : "只读") + "）…";
        try
        {
            var result = await _gitHub.CheckAsync(app);
            if (IsDisposed || Disposing) return;
            _gitHubCheckedAppId = app.Id;
            _gitHubResult = result;
            PopulateGitHubAssets(result);
            _gitHubOutput.Text = OriginalUpdateText.DescribeGitHubUpdate(app, result);
            _statusLabel.Text = result.Status switch
            {
                GitHubUpdateStatus.UpdateAvailable => "GitHub 更新检查发现更新的稳定发布标签。没有下载或升级任何内容；是否可提交受保护升级见下方提示。",
                GitHubUpdateStatus.UpToDate => "GitHub 更新检查：已安装版本等于或新于最新稳定发布标签。没有更改任何内容。",
                _ => "GitHub 更新检查返回“未知”。没有下载或升级任何内容。"
            };
            RefreshHostReadiness();
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                _gitHubCheckedAppId = null;
                _gitHubResult = null;
                PopulateGitHubAssets(null);
                _gitHubOutput.Text = "GitHub 更新检查不可用（" + ex.GetType().Name + "）。没有下载或执行任何内容。";
                _statusLabel.Text = "GitHub 更新检查不可用。没有下载或执行任何内容。";
                UpdateButtons();
            }
        }
        finally
        {
            if (!IsDisposed && !Disposing) SetBusy(false);
        }
    }

    /// <summary>Runs the local read-only Scoop check. No Scoop/PowerShell process is launched and no upgrade is offered.</summary>
    public void CheckScoopUpdate()
    {
        if (_busy) return;
        var app = _app;
        if (!OriginalScoopUpdatePolicy.CanCheck(_scoop, app, _busy, out var reason))
        {
            _statusLabel.Text = reason;
            UpdateButtons();
            return;
        }
        _scoopResult = null;
        _scoopOutput.Text = "正在读取本地 Scoop 元数据（只读）…\r\n未调用 Scoop/PowerShell，未写入任何文件。";
        SetBusy(true);
        _statusLabel.Text = "正在读取本地 Scoop 元数据（只读）…";
        try
        {
            var result = _scoop!.Check(app!);
            if (IsDisposed || Disposing) return;
            _scoopResult = result;
            _scoopOutput.Text = OriginalUpdateText.DescribeScoopUpdate(app, result);
            _statusLabel.Text = result.Status switch
            {
                ScoopUpdateStatus.UpdateAvailable => "Scoop 更新检查：本地桶清单报告的版本高于已安装版本。没有运行 scoop 命令，也没有下载或升级任何内容；Scoop 实际升级尚未实现。",
                ScoopUpdateStatus.UpToDate => "Scoop 更新检查：已安装版本等于或新于本地桶清单版本。没有更改任何内容。",
                _ => "Scoop 更新检查返回“未知”。没有运行 scoop 命令，也没有下载或升级任何内容。"
            };
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                _scoopResult = null;
                _scoopOutput.Text = "Scoop 更新检查不可用（" + ex.GetType().Name + "）。没有运行 scoop 命令，也没有更改任何内容。";
                _statusLabel.Text = "Scoop 更新检查不可用。没有更改任何内容。";
            }
        }
        finally
        {
            if (!IsDisposed && !Disposing) SetBusy(false);
        }
    }

    private void UpdateButtons()
    {
        var app = _app;
        var gitHubCheckReason = string.Empty;
        var scoopCheckReason = string.Empty;
        var canCheckGitHub = false;
        var canCheckScoop = false;
        if (!_busy)
        {
            canCheckGitHub = OriginalGitHubUpdatePolicy.CanCheck(_gitHub, app, _busy, out gitHubCheckReason);
            canCheckScoop = OriginalScoopUpdatePolicy.CanCheck(_scoop, app, _busy, out scoopCheckReason);
        }
        _checkGitHub.Enabled = canCheckGitHub;
        _checkScoop.Enabled = canCheckScoop;

        var hasUpdateAssets = app != null && _gitHubResult?.Status == GitHubUpdateStatus.UpdateAvailable && _asset.Items.Count > 0;
        _asset.Enabled = !_busy && !_launching && hasUpdateAssets;

        var argumentsValid = OriginalGitHubUpdatePolicy.TryBuildArguments(
            app, _gitHubCheckedAppId, _gitHubResult, _asset.SelectedItem as string, out _, out var gitHubReason);
        _runGitHubUpgrade.Enabled = !_busy && !_launching && _host.Ready && argumentsValid;

        if (_busy)
        {
            _gitHubHint.Text = "正在检查更新，请稍候…（只读按钮已临时禁用，防重入）";
            _scoopHint.Text = "正在检查更新，请稍候…（只读按钮已临时禁用，防重入）";
            ScheduleWholeLineLayout();
            return;
        }

        if (!canCheckGitHub)
            _gitHubHint.Text = gitHubCheckReason;
        else if (!argumentsValid)
            _gitHubHint.Text = gitHubReason;
        else if (!_host.Ready)
            _gitHubHint.Text = "受保护宿主未就绪：" + ShortHostReason(_host.Reason) + " 升级按钮禁用；资产核验要求见下方输出。";
        else
            _gitHubHint.Text = gitHubReason;

        if (!canCheckScoop)
            _scoopHint.Text = scoopCheckReason;
        else if (_scoopResult != null)
            _scoopHint.Text = "只读检查结果：" + OriginalUpdateText.DescribeScoopStatus(_scoopResult.Status) + "；Scoop 实际升级尚未实现。";
        else
            _scoopHint.Text = scoopCheckReason;
        ScheduleWholeLineLayout();
    }

    private void LaunchGitHubUpgrade()
    {
        if (_busy || _launching) return;
        var app = _app;
        if (app == null)
        {
            _statusLabel.Text = "未提供有效应用，不能提交受保护 GitHub 升级。";
            UpdateButtons();
            return;
        }
        if (!OriginalGitHubUpdatePolicy.TryBuildArguments(
                app, _gitHubCheckedAppId, _gitHubResult, _asset.SelectedItem as string, out var arguments, out var reason))
        {
            _statusLabel.Text = "受保护 GitHub 升级当前不可用：" + reason;
            UpdateButtons();
            return;
        }

        // Check readiness again at click time; the host itself revalidates everything after UAC.
        RefreshHostReadiness();
        if (!_host.Ready)
        {
            _statusLabel.Text = "受保护宿主未就绪：" + _host.Reason + " 未提交升级请求。";
            UpdateButtons();
            return;
        }
        if (!_runGitHubUpgrade.Enabled)
            return;

        _launching = true;
        UpdateButtons();
        try
        {
            var result = OriginalHostActionLauncher.Submit(arguments, "GitHub 升级", _host, _createStartInfo, _startHost);
            _statusLabel.Text = result.Message;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "提交受保护 GitHub 升级时发生异常（" + ex.GetType().Name + "），无法确认请求是否已发出；不会自动重试。";
        }
        finally
        {
            _launching = false;
            if (!IsDisposed && !Disposing) UpdateButtons();
        }
    }
}
