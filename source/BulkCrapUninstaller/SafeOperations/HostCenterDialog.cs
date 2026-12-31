/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BCU_agent.Shared;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Original-BCU owned dialog for the protected host's read-only status, result projection,
/// audit/backup display copies and host-mediated restore. Everything that can start a host
/// process is disabled unless a freshly inspected host is ready, and every launch is delegated
/// to the shared strict launch policy exactly once. This dialog never uninstalls, installs,
/// deletes, writes files/registry, or treats a user-writable projection as authorization.
/// </summary>
public sealed class HostCenterDialog : Form
{
    private readonly Func<HostReadiness> _inspectHost;
    private readonly Func<string, ProcessStartInfo> _createStartInfo;
    private readonly Func<ProcessStartInfo, bool> _startHost;
    private readonly HostResultStore _resultStore;
    private readonly HostReviewStore _reviewStore;
    private readonly Func<DateTimeOffset> _clock;
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 2_000 };

    private readonly RichTextBox _hostStatus = new();
    private readonly RichTextBox _resultOutput = new();
    private readonly RichTextBox _reviewOutput = new();
    private readonly Button _refreshHost = new();
    private readonly Button _refreshResult = new();
    private readonly Button _refreshReview = new();
    private readonly Button _exportAudit = new();
    private readonly Button _listBackups = new();
    private readonly Button _restoreBackup = new();
    private readonly Button _close = new();
    private readonly ComboBox _backupChoices = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _resultHint = new();
    private readonly Label _reviewHint = new();
    private readonly Label _statusLabel = new();

    private HostReadiness _host = new(false, "正在检查受保护宿主…", null);
    private DateTimeOffset? _requestedAt;
    private bool _launching;
    private bool _snapScheduled;
    private bool _snapApplying;
    private TableLayoutPanel? _root;

    /// <summary>Production constructor used by the original BCU main window.</summary>
    public HostCenterDialog()
        : this(
            HostLaunchPolicy.InspectProduction,
            HostLaunchPolicy.CreateStartInfo,
            StartHostOnce,
            new HostResultStore(),
            new HostReviewStore(),
            () => DateTimeOffset.UtcNow)
    {
    }

    /// <summary>
    /// Dependency-injected constructor. Tests must pass fake inspect/starter delegates and stores
    /// rooted in a temporary directory; no production inspection or process launch is needed.
    /// </summary>
    public HostCenterDialog(
        Func<HostReadiness> inspectHost,
        Func<string, ProcessStartInfo> createStartInfo,
        Func<ProcessStartInfo, bool> startHost,
        HostResultStore resultStore,
        HostReviewStore reviewStore,
        Func<DateTimeOffset> clock)
    {
        _inspectHost = inspectHost ?? throw new ArgumentNullException(nameof(inspectHost));
        _createStartInfo = createStartInfo ?? throw new ArgumentNullException(nameof(createStartInfo));
        _startHost = startHost ?? throw new ArgumentNullException(nameof(startHost));
        _resultStore = resultStore ?? throw new ArgumentNullException(nameof(resultStore));
        _reviewStore = reviewStore ?? throw new ArgumentNullException(nameof(reviewStore));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        BuildUi();
        RefreshHostState();
        RefreshResultView();
        RefreshReviewViews();
    }

    private static bool StartHostOnce(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
        return process != null;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _pollTimer.Start();
        ScheduleWholeLineLayout();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (IsHandleCreated) ScheduleWholeLineLayout();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _pollTimer.Stop();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private void BuildUi()
    {
        SuspendLayout();
        Text = "受保护宿主 — 结果、审计与恢复";
        // Programmatic dialog: all fixed sizes/margins are scaled from logical 96-DPI units by
        // OriginalDialogLayout so the same layout fits at 100%, 200% and higher device DPI.
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = true;
        BackColor = SystemColors.Control;
        ClientSize = OriginalDialogLayout.ScaledSize(740, 550);
        MinimumSize = OriginalDialogLayout.ScaledSize(700, 510);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = OriginalDialogLayout.ScaledPadding(12, 10, 12, 10),
            Margin = new Padding(0),
            BackColor = SystemColors.Control
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Host status: fixed-height read-only evidence with a manual refresh action.
        var hostGroup = new GroupBox
        {
            Text = "受保护宿主状态",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 8),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        var hostLayout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        hostLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        hostLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hostLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        ConfigureReadOnlyBox(_hostStatus);
        _hostStatus.Dock = DockStyle.Fill;
        // Reserve enough physical height for path, signer, readiness, reason (including wrapping)
        // and the short safety note without requiring the user to scroll the top status box.
        var hostStatusHeight = OriginalDialogLayout.BoxHeightForLines(Font, 8);
        _hostStatus.Font = Font;
        _hostStatus.MinimumSize = new Size(OriginalDialogLayout.Scale(420), hostStatusHeight);
        _hostStatus.MaximumSize = new Size(0, hostStatusHeight);
        _hostStatus.AccessibleName = "受保护宿主状态详情";
        StyleButton(_refreshHost, "刷新宿主状态", (_, _) => RefreshHostState());
        _refreshHost.Margin = OriginalDialogLayout.ScaledPadding(10, 0, 0, 0);
        _refreshHost.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        hostLayout.Controls.Add(_hostStatus, 0, 0);
        hostLayout.Controls.Add(_refreshHost, 1, 0);
        hostGroup.Controls.Add(hostLayout);
        root.Controls.Add(hostGroup, 0, 0);

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Point(OriginalDialogLayout.Scale(10), OriginalDialogLayout.Scale(5))
        };
        tabs.TabPages.Add(BuildResultsPage());
        tabs.TabPages.Add(BuildReviewPage());
        tabs.SelectedIndexChanged += (_, _) => ScheduleWholeLineLayout();
        root.Controls.Add(tabs, 0, 1);

        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(2, 8, 0, 0),
            Padding = new Padding(0)
        };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _statusLabel.AutoSize = true;
        _statusLabel.ForeColor = SystemColors.ControlText;
        _statusLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 7, 10, 2);
        _statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.Text = "正在读取受保护宿主状态与显示副本…";
        StyleButton(_close, "关闭", (_, _) => Close());
        _close.Margin = new Padding(0);
        CancelButton = _close;
        bottom.Controls.Add(_statusLabel, 0, 0);
        bottom.Controls.Add(_close, 1, 0);
        root.Controls.Add(bottom, 0, 2);

        _root = root;
        Controls.Add(root);
        FitWrappedLabel(root, OriginalDialogLayout.Scale(110), _statusLabel);

        _pollTimer.Tick += (_, _) =>
        {
            RefreshResultView();
            RefreshReviewViews();
        };
        ResumeLayout(performLayout: true);
    }

    private TabPage BuildResultsPage()
    {
        var page = new TabPage("结果与状态")
        {
            Padding = OriginalDialogLayout.ScaledPadding(10, 8, 10, 10),
            BackColor = SystemColors.Control,
            UseVisualStyleBackColor = true
        };
        var layout = NewPageLayout(3);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        StyleButton(_refreshResult, "刷新结果显示", (_, _) => RefreshResultView());
        _refreshResult.Margin = OriginalDialogLayout.ScaledPadding(0, 0, 8, 4);
        var bar = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        bar.Controls.Add(_refreshResult);
        _resultHint.Text = "每 2 秒刷新只读显示投影；用户可写，不是批准或权威审计；旧结果不当作本次请求完成。";
        _resultHint.AutoSize = true;
        _resultHint.ForeColor = SystemColors.GrayText;
        _resultHint.Margin = OriginalDialogLayout.ScaledPadding(2, 3, 2, 6);
        ConfigureReadOnlyBox(_resultOutput);
        _resultOutput.AccessibleName = "宿主结果投影与历史";
        _resultOutput.Text = "正在读取仅用于显示的宿主结果投影…";

        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(_resultHint, 0, 1);
        layout.Controls.Add(_resultOutput, 0, 2);
        page.Controls.Add(layout);
        FitWrappedLabel(page, OriginalDialogLayout.Scale(22), _resultHint);
        return page;
    }

    private TabPage BuildReviewPage()
    {
        var page = new TabPage("审计与备份")
        {
            Padding = OriginalDialogLayout.ScaledPadding(10, 8, 10, 10),
            BackColor = SystemColors.Control,
            UseVisualStyleBackColor = true
        };
        var layout = NewPageLayout(4);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        StyleButton(_refreshReview, "刷新显示副本", (_, _) => RefreshReviewViews());
        StyleButton(_exportAudit, "导出受保护审计…", (_, _) => LaunchAuditExport());
        StyleButton(_listBackups, "列出受保护备份…", (_, _) => LaunchBackupList());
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
        bar.Controls.Add(_refreshReview);
        bar.Controls.Add(_exportAudit);
        bar.Controls.Add(_listBackups);

        var backupRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 4),
            Padding = new Padding(0)
        };
        backupRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        backupRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        backupRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        backupRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var backupLabel = new Label
        {
            Text = "可恢复备份：",
            AutoSize = true,
            Margin = OriginalDialogLayout.ScaledPadding(2, 8, 6, 0)
        };
        _backupChoices.Dock = DockStyle.Fill;
        _backupChoices.Margin = OriginalDialogLayout.ScaledPadding(0, 2, 8, 2);
        _backupChoices.MaxDropDownItems = 12;
        _backupChoices.DropDownWidth = OriginalDialogLayout.Scale(480);
        _backupChoices.AccessibleName = "可恢复备份下拉列表";
        _backupChoices.SelectedIndexChanged += (_, _) => UpdateButtons();
        StyleButton(_restoreBackup, "恢复所选备份…", (_, _) => LaunchRestoreBackup());
        backupRow.Controls.Add(backupLabel, 0, 0);
        backupRow.Controls.Add(_backupChoices, 1, 0);
        backupRow.Controls.Add(_restoreBackup, 2, 0);

        _reviewHint.Text = "显示副本可被用户修改，不是权威审计或执行批准；导出、列表、恢复均由宿主重新核验并确认。";
        _reviewHint.AutoSize = true;
        _reviewHint.ForeColor = SystemColors.GrayText;
        _reviewHint.Margin = OriginalDialogLayout.ScaledPadding(2, 3, 2, 6);
        ConfigureReadOnlyBox(_reviewOutput);
        _reviewOutput.AccessibleName = "审计与备份显示副本";
        _reviewOutput.Text = "尚未读取审计或备份显示副本。";

        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(backupRow, 0, 1);
        layout.Controls.Add(_reviewHint, 0, 2);
        layout.Controls.Add(_reviewOutput, 0, 3);
        page.Controls.Add(layout);
        FitWrappedLabel(page, OriginalDialogLayout.Scale(20), _reviewHint);
        return page;
    }

    private static TableLayoutPanel NewPageLayout(int rows)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = rows,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        return layout;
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

    /// <summary>
    /// Restricts the read-only result/review boxes to a whole number of RichEdit lines so the
    /// last visible line is never sliced horizontally. The layout is recomputed on every resize
    /// and tab switch; scrolling remains available for longer evidence.
    /// </summary>
    private void ApplyWholeLineLayout()
    {
        if (_snapApplying || _root == null || IsDisposed || Disposing || !IsHandleCreated) return;
        _snapApplying = true;
        try
        {
            var boxes = new[] { _resultOutput, _reviewOutput };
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

    /// <summary>Re-inspects the deployed host and refreshes every control that depends on readiness.</summary>
    private void RefreshHostState()
    {
        try
        {
            _host = _inspectHost() ?? new HostReadiness(false, "无法检查受保护宿主状态。", null);
        }
        catch (Exception ex)
        {
            _host = new HostReadiness(false, "无法检查受保护宿主状态（" + ex.GetType().Name + "）。", null);
        }
        _hostStatus.Text = OriginalHostCenterPolicy.DescribeHostDetails(_host);
        _statusLabel.Text = _host.Ready
            ? "受保护宿主已就绪；本对话框只提交高阶请求并读取显示副本。"
            : "受保护宿主未就绪：" + _host.Reason + " 可刷新显示副本，但所有会启动宿主的按钮保持禁用。";
        UpdateButtons();
        RefreshResultView();
    }

    private void RefreshResultView()
    {
        try
        {
            var load = _resultStore.ReadLatest();
            var history = _resultStore.ListRecent(20);
            var view = OriginalHostResultPresenter.Build(load, history, _host.Ready, _requestedAt, _clock());
            _resultOutput.Text = view.Text;
        }
        catch (Exception ex)
        {
            _resultOutput.Text = "宿主结果投影当前不可用：" + ex.GetType().Name + "。这是只读显示区域，未执行任何操作。";
        }
    }

    private void RefreshReviewViews()
    {
        try
        {
            var audit = _reviewStore.ReadAudit();
            var backups = _reviewStore.ReadBackups();
            _reviewOutput.Text = OriginalReviewPresenter.Build(audit.View, audit.Error, backups.View, backups.Error);

            var selectedId = (_backupChoices.SelectedItem as OriginalBackupChoice)?.Entry.Id;
            var choices = OriginalHostCenterPolicy.BuildBackupChoices(backups.View);
            var existing = _backupChoices.Items.Cast<OriginalBackupChoice>().ToList();
            var unchanged = existing.Count == choices.Count
                && existing.Zip(choices).All(pair => string.Equals(pair.First.Entry.Id, pair.Second.Entry.Id, StringComparison.Ordinal)
                    && string.Equals(pair.First.ToString(), pair.Second.ToString(), StringComparison.Ordinal));
            if (!unchanged)
            {
                _backupChoices.BeginUpdate();
                try
                {
                    _backupChoices.Items.Clear();
                    foreach (var choice in choices) _backupChoices.Items.Add(choice);
                    if (!string.IsNullOrEmpty(selectedId))
                    {
                        for (var i = 0; i < _backupChoices.Items.Count; i++)
                        {
                            if (_backupChoices.Items[i] is OriginalBackupChoice current
                                && string.Equals(current.Entry.Id, selectedId, StringComparison.Ordinal))
                            {
                                _backupChoices.SelectedIndex = i;
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    _backupChoices.EndUpdate();
                }
            }
            UpdateButtons();
        }
        catch (Exception ex)
        {
            _reviewOutput.Text = "审计/备份显示投影当前不可用：" + ex.GetType().Name + "。这是只读显示区域，未执行任何操作。";
            _backupChoices.Items.Clear();
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        _refreshHost.Enabled = true;
        _refreshResult.Enabled = true;
        _refreshReview.Enabled = true;
        var canReview = OriginalHostCenterPolicy.CanLaunchReview(_host, out _) && !_launching;
        _exportAudit.Enabled = canReview;
        _listBackups.Enabled = canReview;
        _backupChoices.Enabled = _backupChoices.Items.Count > 0 && !_launching;
        var choice = _backupChoices.SelectedItem as OriginalBackupChoice;
        _restoreBackup.Enabled = OriginalHostCenterPolicy.CanRestore(_host, choice, out _) && !_launching;
    }

    private void LaunchAuditExport()
    {
        if (!RefreshHostBeforeLaunch()) return;
        if (!OriginalHostCenterPolicy.CanLaunchReview(_host, out var reason))
        {
            _statusLabel.Text = reason;
            UpdateButtons();
            return;
        }
        try
        {
            LaunchHost(HostLaunchPolicy.BuildAuditArguments(), "审计导出", expectNewResult: false, requestedAt: null);
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "审计导出请求无法准备：" + ex.GetType().Name + "。未启动任何进程，也不会自动重试。";
        }
    }

    private void LaunchBackupList()
    {
        if (!RefreshHostBeforeLaunch()) return;
        if (!OriginalHostCenterPolicy.CanLaunchReview(_host, out var reason))
        {
            _statusLabel.Text = reason;
            UpdateButtons();
            return;
        }
        LaunchHost(HostLaunchPolicy.BuildListBackupsArguments(), "备份列表", expectNewResult: false, requestedAt: null);
    }

    private void LaunchRestoreBackup()
    {
        if (!RefreshHostBeforeLaunch()) return;
        var choice = _backupChoices.SelectedItem as OriginalBackupChoice;
        if (!OriginalHostCenterPolicy.CanRestore(_host, choice, out var reason))
        {
            _statusLabel.Text = reason;
            UpdateButtons();
            return;
        }
        string arguments;
        try
        {
            arguments = HostLaunchPolicy.BuildRestoreBackupArguments(choice!.Entry.Id);
        }
        catch (ArgumentException)
        {
            _statusLabel.Text = "备份 ID 无效，未提交恢复请求。";
            UpdateButtons();
            return;
        }
        // Capture the local request time before launching so a new result that finishes after this
        // point can be distinguished from earlier (possibly forged) display-only results.
        LaunchHost(arguments, "恢复所选备份", expectNewResult: true, requestedAt: _clock());
    }

    private bool RefreshHostBeforeLaunch()
    {
        // Readiness can change while this dialog is open (for example the host is removed or its
        // signature stops validating). Re-inspect immediately before constructing any launch.
        RefreshHostState();
        if (_host.Ready) return true;
        _statusLabel.Text = "受保护宿主未就绪：" + _host.Reason + " 未启动任何宿主操作。";
        UpdateButtons();
        return false;
    }

    private void LaunchHost(string arguments, string kind, bool expectNewResult, DateTimeOffset? requestedAt)
    {
        if (_launching) return;
        _launching = true;
        UpdateButtons();
        try
        {
            var result = OriginalHostActionLauncher.Submit(arguments, kind, _host, _createStartInfo, _startHost);
            if (result.Submitted && expectNewResult)
                _requestedAt = requestedAt ?? _clock();
            _statusLabel.Text = result.Message;
            if (expectNewResult)
                RefreshResultView();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "提交受保护宿主请求时发生异常（" + ex.GetType().Name + "），无法确认请求是否已发出；界面不会自动重试。";
        }
        finally
        {
            _launching = false;
            UpdateButtons();
        }
    }
}
