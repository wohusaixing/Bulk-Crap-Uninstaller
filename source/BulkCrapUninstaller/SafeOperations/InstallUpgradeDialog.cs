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
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Shared;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Original-BCU owned Chinese dialog for verified file installers and Winget read-only
/// inspection/preview plus protected host intents. The dialog never downloads to execute, never
/// calls Winget install/uninstall/upgrade, never deletes or edits software; every real change is
/// submitted at most once through HostLaunchPolicy and the separately deployed signed host.
/// </summary>
public sealed class InstallUpgradeDialog : Form
{
    private readonly AgentRuntime _runtime;
    private readonly Func<HostReadiness> _inspectHost;
    private readonly Func<string, ProcessStartInfo> _createStartInfo;
    private readonly Func<ProcessStartInfo, bool> _startHost;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private readonly RichTextBox _installerOutput = new();
    private readonly RichTextBox _wingetOutput = new();
    private readonly Label _hostStatusLabel = new();
    private readonly Label _installerHint = new();
    private readonly Label _wingetInstallHint = new();
    private readonly Label _wingetUninstallHint = new();
    private readonly Label _wingetUpgradeHint = new();
    private readonly Label _statusLabel = new();

    private readonly TextBox _url = new();
    private readonly ComboBox _sourceKind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _expectedSha = new();
    private readonly Button _refreshHost = new();
    private readonly Button _inspectInstaller = new();
    private readonly Button _previewInstaller = new();
    private readonly Button _runInstall = new();

    private readonly ComboBox _wingetSource = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _refreshWingetSources = new();
    private readonly TextBox _wingetQuery = new();
    private readonly Button _searchWinget = new();
    private readonly TextBox _wingetId = new();
    private readonly Button _previewWinget = new();
    private readonly Button _runWingetInstall = new();
    private readonly Button _runWingetUninstall = new();
    private readonly TextBox _wingetTargetVersion = new();
    private readonly Button _runWingetUpgrade = new();
    private readonly Button _close = new();
    private readonly TabControl _tabs = new();

    private HostReadiness _host = new(false, "正在检查受保护宿主…", null);
    private InstallerArtifact? _inspected;
    private string? _inspectedUrl;
    private string? _inspectedSourceKind;
    private string? _wingetPreviewId;
    private string? _wingetPreviewVersion;
    private string? _wingetPreviewSource;
    private bool _busy;
    private bool _launching;
    private bool _suppressWingetInvalidation;

    /// <summary>Production constructor used by the original BCU main window's Security Tools menu.</summary>
    public InstallUpgradeDialog()
        : this(
            AgentRuntime.Create(),
            HostLaunchPolicy.InspectProduction,
            HostLaunchPolicy.CreateStartInfo,
            StartHostOnce)
    {
    }

    /// <summary>
    /// Dependency-injected constructor. Tests pass a temporary runtime with fake Winget runner,
    /// signature verifier and HTTP handler, plus fake inspect/starter delegates. No production
    /// network, Winget process, installer or UAC prompt is used by these tests.
    /// </summary>
    public InstallUpgradeDialog(
        AgentRuntime runtime,
        Func<HostReadiness> inspectHost,
        Func<string, ProcessStartInfo> createStartInfo,
        Func<ProcessStartInfo, bool> startHost)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _inspectHost = inspectHost ?? throw new ArgumentNullException(nameof(inspectHost));
        _createStartInfo = createStartInfo ?? throw new ArgumentNullException(nameof(createStartInfo));
        _startHost = startHost ?? throw new ArgumentNullException(nameof(startHost));

        BuildUi();
        RefreshHostReadiness();
        UpdateButtons();
        if (_host.Ready)
            _statusLabel.Text = "受保护宿主已就绪。可先执行只读检验、Winget 搜索或预览；只有通过严格校验的受保护操作才会提交给宿主确认。";
        else
            _statusLabel.Text = "受保护宿主未就绪。只读检验、搜索和预览仍可使用；受保护的安装、卸载与升级按钮保持禁用。";
    }

    private static bool StartHostOnce(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
        return process != null;
    }

    private bool IsAlive => !IsDisposed && !Disposing && !_lifetimeCts.IsCancellationRequested;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = LoadWingetSourcesAsync();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (IsAlive && !_busy && !_launching) RefreshHostReadiness();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { _lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
            _lifetimeCts.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---------- UI construction ----------

    private void BuildUi()
    {
        SuspendLayout();
        Text = "安装与 Winget — 受保护操作";
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = true;
        BackColor = SystemColors.Control;
        ClientSize = OriginalDialogLayout.ScaledSize(980, 720);
        MinimumSize = OriginalDialogLayout.ScaledSize(900, 650);
        AccessibleName = "安装与 Winget 受保护操作对话框";

        _sourceKind.Items.AddRange(new object[] { "厂商官网（vendor）", "GitHub（github）" });
        _sourceKind.SelectedIndex = 0;
        _sourceKind.Width = OriginalDialogLayout.Scale(180);
        _sourceKind.DropDownWidth = OriginalDialogLayout.Scale(260);
        _sourceKind.AccessibleName = "安装包来源类型";

        _url.PlaceholderText = "例如：https://vendor.example/setup.exe";
        _url.AccessibleName = "HTTPS 安装包 URL";
        _expectedSha.PlaceholderText = "可选：64 位十六进制 SHA256";
        _expectedSha.AccessibleName = "预期 SHA256（可选）";
        _wingetQuery.PlaceholderText = "例如：Notepad++";
        _wingetQuery.AccessibleName = "Winget 只读搜索关键词";
        _wingetId.PlaceholderText = "例如：Notepad++.Notepad++";
        _wingetId.AccessibleName = "Winget 精确包 ID";
        _wingetTargetVersion.PlaceholderText = "例如：2.0.0（不自动取最新）";
        _wingetTargetVersion.AccessibleName = "Winget 显式升级目标版本";

        ConfigureReadOnlyBox(_installerOutput);
        _installerOutput.AccessibleName = "安装包检验与预览只读证据";
        _installerOutput.Text =
            "“下载并仅检验”只把 .exe/.msi 下载到普通用户隔离区并读取签名、SHA256 与来源证据，绝不执行安装程序。\r\n" +
            "“生成安装预览”只生成计划文本，不是执行许可。\r\n" +
            "本对话框不会直接安装或删除；只有有效签名、URL/来源一致、SHA256 有效、宿主已就绪且严格参数校验通过后，才可提交受保护宿主重新核验并确认。\r\n";
        ConfigureReadOnlyBox(_wingetOutput);
        _wingetOutput.AccessibleName = "Winget 只读搜索、预览与风险证据";
        _wingetOutput.Text =
            "Winget 搜索、源列表和安装预览均为只读；本对话框不直接调用 Winget 变更命令，只向受保护宿主提交严格意图。\r\n" +
            "安装先取得精确版本预览（不会隐式升级）；卸载由宿主解析已装版本；升级必须输入明确目标版本（不自动取最新）。\r\n" +
            "宿主未部署、未有效签名或未就绪时受保护按钮保持禁用；下载检验、预览和实际确认/核验由宿主各自完成。\r\n";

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
        root.Controls.Add(BuildHostGroup(), 0, 0);
        root.Controls.Add(BuildTabs(), 0, 1);
        root.Controls.Add(BuildBottomRow(), 0, 2);
        Controls.Add(root);
        FitWrappedLabel(root, OriginalDialogLayout.Scale(140), _statusLabel);
        ResumeLayout(performLayout: true);
    }

    private GroupBox BuildHostGroup()
    {
        var group = new GroupBox
        {
            Text = "受保护宿主状态",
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
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _hostStatusLabel.AutoSize = true;
        _hostStatusLabel.BackColor = Color.Transparent;
        _hostStatusLabel.ForeColor = Color.FromArgb(146, 64, 14);
        _hostStatusLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 4, 10, 2);
        _hostStatusLabel.Text = "受保护宿主：正在检查…";
        _hostStatusLabel.AccessibleName = "受保护宿主状态与原因";
        StyleButton(_refreshHost, "刷新宿主状态", (_, _) => RefreshHostReadiness());
        _refreshHost.Margin = OriginalDialogLayout.ScaledPadding(10, 0, 0, 0);
        _refreshHost.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        layout.Controls.Add(_hostStatusLabel, 0, 0);
        layout.Controls.Add(_refreshHost, 1, 0);
        group.Controls.Add(layout);
        FitWrappedLabel(layout, OriginalDialogLayout.Scale(180), _hostStatusLabel);
        return group;
    }

    private TabControl BuildTabs()
    {
        _tabs.Dock = DockStyle.Fill;
        _tabs.Margin = new Padding(0);
        _tabs.Padding = new Point(OriginalDialogLayout.Scale(14), OriginalDialogLayout.Scale(6));
        _tabs.Font = new Font("Microsoft YaHei UI", 9.5f);
        _tabs.AccessibleName = "安装与 Winget 操作页签";
        _tabs.TabPages.Add(BuildInstallerTab());
        _tabs.TabPages.Add(BuildWingetTab());
        return _tabs;
    }

    private TabPage BuildInstallerTab()
    {
        var page = CreatePage("已验证安装包");
        var root = FillRoot(3);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Section contents must participate in AutoSize measurement; a plain Dock=Fill child with
        // AutoSize=false collapses an AutoSize GroupBox to its title bar at high DPI.
        var fieldContent = AutoSizeRoot(3);
        fieldContent.Controls.Add(CreateFieldRow("HTTPS 安装包 URL：", _url), 0, 0);
        fieldContent.Controls.Add(CreateFieldRow("来源类型：", _sourceKind, stretchInput: false), 0, 1);
        fieldContent.Controls.Add(CreateFieldRow("预期 SHA256（可选）：", _expectedSha), 0, 2);
        var fields = CreateSection("1. 安装包地址、来源与预期哈希", fieldContent);
        root.Controls.Add(fields, 0, 0);

        StyleButton(_inspectInstaller, "下载并仅检验", async (_, _) => await InspectInstallerAsync());
        StyleButton(_previewInstaller, "生成安装预览", async (_, _) => await PreviewInstallerAsync());
        StyleButton(_runInstall, "受保护安装…", (_, _) => LaunchFileInstall());
        var actions = CreateActionRow(_inspectInstaller, _previewInstaller, _runInstall);
        ConfigureHintLabel(_installerHint, "下载并仅检验后，这里会显示当前检验结果是否可用于受保护安装及原因。");
        var actionContent = AutoSizeRoot(2);
        actionContent.Controls.Add(actions, 0, 0);
        actionContent.Controls.Add(_installerHint, 0, 1);
        var actionGroup = CreateSection("2. 下载检验、安装预览与受保护安装", actionContent);
        FitWrappedLabel(actionGroup, OriginalDialogLayout.Scale(34), _installerHint);
        root.Controls.Add(actionGroup, 0, 1);

        var outputGroup = CreateFillSection("检验证据与预览输出（只读）", _installerOutput);
        root.Controls.Add(outputGroup, 0, 2);

        _url.TextChanged += (_, _) => InvalidateInspected("安装包 URL 已修改，之前的检验证据已失效；请重新点击“下载并仅检验”。");
        _sourceKind.SelectedIndexChanged += (_, _) => InvalidateInspected("来源类型已修改，之前的检验证据已失效；请重新点击“下载并仅检验”。");
        _expectedSha.TextChanged += (_, _) => InvalidateInspected("预期 SHA256 已修改，之前的检验证据已失效；请重新点击“下载并仅检验”。");
        page.Controls.Add(root);
        return page;
    }

    private TabPage BuildWingetTab()
    {
        var page = CreatePage("Winget 安装 / 卸载 / 显式升级");
        var root = FillRoot(4);
        for (var i = 0; i < 3; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(BuildWingetSourceGroup(), 0, 0);
        root.Controls.Add(BuildWingetInstallGroup(), 0, 1);
        root.Controls.Add(BuildWingetUninstallUpgradeGroup(), 0, 2);
        root.Controls.Add(CreateFillSection("Winget 证据与预览输出（只读）", _wingetOutput), 0, 3);
        page.Controls.Add(root);
        return page;
    }

    private GroupBox BuildWingetSourceGroup()
    {
        var group = new GroupBox
        {
            Text = "1. 来源选择与只读搜索",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 6),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        var layout = AutoSizeRoot(3);
        _wingetSource.AccessibleName = "已注册 Winget 源下拉列表";
        StyleButton(_refreshWingetSources, "刷新已注册源（只读）", async (_, _) => await LoadWingetSourcesAsync());
        layout.Controls.Add(CreateFieldRow("已注册源：", _wingetSource, _refreshWingetSources), 0, 0);
        StyleButton(_searchWinget, "搜索 Winget（只读）", async (_, _) => await SearchWingetAsync());
        layout.Controls.Add(CreateFieldRow("搜索关键词：", _wingetQuery, _searchWinget), 0, 1);
        var hint = new Label
        {
            Text = "支持任意已注册源（包括自定义或第三方源）。来源元数据、多安装器以及缺失哈希的风险会在预览中明确展示，而不是一律拒绝。",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = OriginalDialogLayout.ScaledPadding(2, 2, 2, 0)
        };
        layout.Controls.Add(hint, 0, 2);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(34), hint);
        _wingetSource.SelectedIndexChanged += (_, _) =>
        {
            if (!_suppressWingetInvalidation)
                InvalidateWingetPreview("已注册源选择已更改，之前的安装预览已失效；请重新生成安装预览。");
            UpdateButtons();
        };
        return group;
    }

    private GroupBox BuildWingetInstallGroup()
    {
        var group = new GroupBox
        {
            Text = "2. 精确版本预览与受保护 Winget 安装",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 6),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        var layout = AutoSizeRoot(2);
        StyleButton(_previewWinget, "生成安装预览（不执行）", async (_, _) => await PreviewWingetAsync());
        StyleButton(_runWingetInstall, "受保护 Winget 安装…", (_, _) => LaunchWingetInstall());
        layout.Controls.Add(CreateFieldRow("精确包 ID：", _wingetId, _previewWinget, _runWingetInstall), 0, 0);
        ConfigureHintLabel(_wingetInstallHint, "尚未生成精确版本预览；安装不会隐式升级或重装已安装包。");
        layout.Controls.Add(_wingetInstallHint, 0, 1);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(34), _wingetInstallHint);
        _wingetId.TextChanged += (_, _) =>
        {
            InvalidateWingetPreview("精确包 ID 已修改，之前的安装预览已失效；请重新生成安装预览。");
            UpdateButtons();
        };
        return group;
    }

    private GroupBox BuildWingetUninstallUpgradeGroup()
    {
        var group = new GroupBox
        {
            Text = "3. 受保护 Winget 卸载与显式升级（使用上方精确包 ID 与已注册源）",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 6),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        var layout = AutoSizeRoot(3);
        var actionRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 2),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        StyleButton(_runWingetUninstall, "受保护 Winget 卸载…", (_, _) => LaunchWingetUninstall());
        var targetLabel = new Label
        {
            Text = "显式升级目标版本：",
            AutoSize = true,
            Margin = OriginalDialogLayout.ScaledPadding(14, 9, 4, 0)
        };
        _wingetTargetVersion.Width = OriginalDialogLayout.Scale(220);
        _wingetTargetVersion.Margin = OriginalDialogLayout.ScaledPadding(0, 3, 8, 0);
        StyleButton(_runWingetUpgrade, "受保护 Winget 升级…", (_, _) => LaunchWingetUpgrade());
        actionRow.Controls.Add(_runWingetUninstall);
        actionRow.Controls.Add(targetLabel);
        actionRow.Controls.Add(_wingetTargetVersion);
        actionRow.Controls.Add(_runWingetUpgrade);
        ConfigureHintLabel(_wingetUninstallHint, "卸载：请输入精确包 ID 并选择已注册源；宿主会解析当前已装版本。");
        ConfigureHintLabel(_wingetUpgradeHint, "升级：必须输入明确的显式目标版本；不会自动取最新版本。");
        layout.Controls.Add(actionRow, 0, 0);
        layout.Controls.Add(_wingetUninstallHint, 0, 1);
        layout.Controls.Add(_wingetUpgradeHint, 0, 2);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(34), _wingetUninstallHint, _wingetUpgradeHint);
        _wingetTargetVersion.TextChanged += (_, _) => UpdateButtons();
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
        _statusLabel.AccessibleName = "操作状态与结果说明";
        StyleButton(_close, "关闭", (_, _) => Close());
        _close.Margin = new Padding(0);
        CancelButton = _close;
        bottom.Controls.Add(_statusLabel, 0, 0);
        bottom.Controls.Add(_close, 1, 0);
        return bottom;
    }

    private static TabPage CreatePage(string title) => new(title)
    {
        BackColor = SystemColors.Control,
        Padding = OriginalDialogLayout.ScaledPadding(8, 8, 8, 8),
        UseVisualStyleBackColor = true
    };

    private static TableLayoutPanel FillRoot(int rows)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = rows,
            Margin = new Padding(0),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (var i = 0; i < rows; i++) panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return panel;
    }

    private static TableLayoutPanel AutoSizeRoot(int rows)
    {
        var panel = FillRoot(rows);
        panel.AutoSize = true;
        panel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        return panel;
    }

    private static TableLayoutPanel CreateFieldRow(string label, Control input, params Control[] trailing) =>
        CreateFieldRow(label, input, stretchInput: true, trailing);

    private static TableLayoutPanel CreateFieldRow(string label, Control input, bool stretchInput, params Control[] trailing)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2 + trailing.Length,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 4, 0, 4),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(stretchInput ? new ColumnStyle(SizeType.Percent, 100f) : new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = OriginalDialogLayout.ScaledPadding(2, 0, 8, 0),
            ForeColor = SystemColors.ControlText
        }, 0, 0);
        if (stretchInput)
        {
            input.Dock = DockStyle.Fill;
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            input.Margin = OriginalDialogLayout.ScaledPadding(0, 2, trailing.Length > 0 ? 8 : 0, 2);
        }
        else
        {
            input.Dock = DockStyle.None;
            input.Anchor = AnchorStyles.Left;
            input.Margin = OriginalDialogLayout.ScaledPadding(0, 2, trailing.Length > 0 ? 8 : 0, 2);
        }
        row.Controls.Add(input, 1, 0);
        for (var i = 0; i < trailing.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var control = trailing[i];
            control.Anchor = AnchorStyles.Left;
            control.Margin = OriginalDialogLayout.ScaledPadding(0, 0, i == trailing.Length - 1 ? 0 : 8, 0);
            row.Controls.Add(control, 2 + i, 0);
        }
        return row;
    }

    private static FlowLayoutPanel CreateActionRow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0),
            Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 4),
            BackColor = SystemColors.Control
        };
        foreach (var control in controls)
        {
            control.Margin = OriginalDialogLayout.ScaledPadding(0, 0, 8, 4);
            flow.Controls.Add(control);
        }
        return flow;
    }

    private static GroupBox CreateSection(string title, Control content)
    {
        var box = new GroupBox
        {
            Text = title,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8),
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 6),
            BackColor = SystemColors.Control,
            ForeColor = SystemColors.ControlText
        };
        content.Dock = DockStyle.Fill;
        content.Margin = new Padding(0);
        box.Controls.Add(content);
        return box;
    }

    private static GroupBox CreateFillSection(string title, Control content)
    {
        var box = new GroupBox
        {
            Text = title,
            Dock = DockStyle.Fill,
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8),
            Margin = new Padding(0),
            BackColor = SystemColors.Control,
            ForeColor = SystemColors.ControlText
        };
        content.Dock = DockStyle.Fill;
        content.Margin = new Padding(0);
        box.Controls.Add(content);
        return box;
    }

    private static void StyleButton(Button button, string text, EventHandler click)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.MinimumSize = OriginalDialogLayout.ScaledSize(96, 32);
        button.Padding = OriginalDialogLayout.ScaledPadding(8, 2, 8, 2);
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

    private static void ConfigureHintLabel(Label label, string initial)
    {
        label.AutoSize = true;
        label.ForeColor = SystemColors.GrayText;
        label.BackColor = Color.Transparent;
        label.Margin = OriginalDialogLayout.ScaledPadding(2, 2, 2, 4);
        label.Text = initial;
    }

    private static void FitWrappedLabel(Control container, int reservedWidth, params Label[] labels)
    {
        void Apply()
        {
            var available = container.ClientSize.Width - reservedWidth;
            var width = Math.Max(OriginalDialogLayout.Scale(160), available);
            foreach (var label in labels) label.MaximumSize = new Size(width, 0);
        }
        container.Resize += (_, _) => Apply();
        Apply();
    }

    // ---------- State, input changes and readiness ----------

    private string SelectedSourceKind() => _sourceKind.SelectedIndex == 1 ? "github" : "vendor";

    private string CurrentWingetSource() => _wingetSource.SelectedItem?.ToString() ?? string.Empty;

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
        if (!IsAlive) return;
        _hostStatusLabel.Text = OriginalInstallWingetPolicy.DescribeHostStatus(_host);
        _hostStatusLabel.ForeColor = _host.Ready ? Color.FromArgb(22, 101, 52) : Color.FromArgb(146, 64, 14);
        UpdateButtons();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (IsAlive) UpdateButtons();
    }

    private void InvalidateInspected(string message)
    {
        if (_inspected == null && _inspectedUrl == null && _inspectedSourceKind == null)
        {
            if (IsAlive) UpdateButtons();
            return;
        }
        _inspected = null;
        _inspectedUrl = null;
        _inspectedSourceKind = null;
        if (IsAlive)
        {
            _installerOutput.Text = message;
            UpdateButtons();
        }
    }

    private void InvalidateWingetPreview(string message)
    {
        if (_wingetPreviewId == null && _wingetPreviewVersion == null && _wingetPreviewSource == null)
        {
            if (IsAlive) UpdateButtons();
            return;
        }
        _wingetPreviewId = null;
        _wingetPreviewVersion = null;
        _wingetPreviewSource = null;
        if (IsAlive)
        {
            _wingetOutput.Text = message + "\r\n不会执行任何操作；请重新点击“生成安装预览（不执行）”。";
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        var blocked = _busy || _launching;
        var fileGate = OriginalInstallWingetPolicy.EvaluateFileInstall(_url.Text, SelectedSourceKind(), _inspected, _host);
        var installGate = OriginalInstallWingetPolicy.EvaluateWingetInstall(
            _wingetId.Text, CurrentWingetSource(), _wingetPreviewId, _wingetPreviewVersion, _wingetPreviewSource, _host);
        var uninstallGate = OriginalInstallWingetPolicy.EvaluateWingetUninstall(_wingetId.Text, CurrentWingetSource(), _host);
        var upgradeGate = OriginalInstallWingetPolicy.EvaluateWingetUpgrade(
            _wingetId.Text, CurrentWingetSource(), _wingetTargetVersion.Text, _host);
        var hasSource = _wingetSource.SelectedItem != null && _wingetSource.Items.Count > 0;

        _refreshHost.Enabled = !blocked;
        _url.Enabled = !blocked;
        _sourceKind.Enabled = !blocked;
        _expectedSha.Enabled = !blocked;
        _inspectInstaller.Enabled = !blocked;
        _previewInstaller.Enabled = !blocked && _inspected != null;
        _runInstall.Enabled = !blocked && fileGate.Allowed;
        _installerHint.Text = blocked
            ? "正在处理，请稍候…相关操作已临时禁用，避免重复提交或并发更改。"
            : fileGate.Reason;

        _refreshWingetSources.Enabled = !blocked;
        _wingetSource.Enabled = !blocked && _wingetSource.Items.Count > 0;
        _wingetQuery.Enabled = !blocked;
        _searchWinget.Enabled = !blocked && hasSource;
        _wingetId.Enabled = !blocked;
        _previewWinget.Enabled = !blocked && hasSource && !string.IsNullOrWhiteSpace(_wingetId.Text);
        _wingetTargetVersion.Enabled = !blocked;
        _runWingetInstall.Enabled = !blocked && installGate.Allowed;
        _runWingetUninstall.Enabled = !blocked && uninstallGate.Allowed;
        _runWingetUpgrade.Enabled = !blocked && upgradeGate.Allowed;
        _wingetInstallHint.Text = blocked
            ? "正在处理，请稍候…受保护安装按钮已临时禁用，避免重复提交。"
            : installGate.Reason;
        _wingetUninstallHint.Text = blocked
            ? "正在处理，请稍候…受保护卸载按钮已临时禁用，避免重复提交。"
            : "卸载：" + uninstallGate.Reason;
        _wingetUpgradeHint.Text = blocked
            ? "正在处理，请稍候…受保护升级按钮已临时禁用，避免重复提交。"
            : "升级：" + upgradeGate.Reason;
    }

    // ---------- Read-only operations ----------

    public async Task LoadWingetSourcesAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        var previous = CurrentWingetSource();
        SetBusy(true);
        try
        {
            var output = await _runtime.Winget.ListSourcesAsync(_lifetimeCts.Token);
            if (!IsAlive) return;
            var names = output.ExitCode == 0
                ? WingetSourceListParser.ParseNames(output.Combined)
                : Array.Empty<string>();

            _suppressWingetInvalidation = true;
            try
            {
                _wingetSource.BeginUpdate();
                try
                {
                    _wingetSource.Items.Clear();
                    foreach (var name in names) _wingetSource.Items.Add(name);
                    if (names.Count > 0)
                    {
                        var target = names.FirstOrDefault(x => x.Equals(previous, StringComparison.OrdinalIgnoreCase))
                                     ?? names.FirstOrDefault(x => x.Equals("winget", StringComparison.OrdinalIgnoreCase))
                                     ?? names[0];
                        _wingetSource.SelectedItem = _wingetSource.Items.Cast<string>()
                            .First(x => x.Equals(target, StringComparison.OrdinalIgnoreCase));
                    }
                }
                finally { _wingetSource.EndUpdate(); }
            }
            finally { _suppressWingetInvalidation = false; }

            if (names.Count == 0)
            {
                _wingetOutput.Text =
                    "已注册的 Winget 源不可用：只读源列表读取失败，或没有返回任何已注册源。\r\n" +
                    "依赖来源的搜索、安装预览、卸载和升级按钮保持禁用；没有执行任何更改。\r\n\r\n" +
                    OriginalInstallWingetText.Clip(output.Combined, 12000);
                _statusLabel.Text = "无法加载已注册 Winget 源；没有执行任何更改。";
                return;
            }

            var selected = CurrentWingetSource();
            if (!string.IsNullOrEmpty(previous) && !string.Equals(previous, selected, StringComparison.OrdinalIgnoreCase))
                InvalidateWingetPreview("已注册源列表刷新后当前源已改变，之前的安装预览已失效；请重新生成安装预览。");
            _statusLabel.Text = $"已加载 {names.Count} 个已注册 Winget 源（只读）。来源元数据与自定义源风险会在预览中展示，执行仍只走受保护宿主。";
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels in-flight read-only work; no UI update is needed.
        }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                var message = OriginalInstallWingetText.DescribeFailure(ex);
                _wingetOutput.Text =
                    "已注册 Winget 源读取失败：" + message + "\r\n没有执行任何更改。\r\n\r\n" +
                    (_wingetSource.Items.Count == 0
                        ? "当前没有可选的已注册源；依赖来源的搜索、预览与受保护操作保持禁用。"
                        : "保留上次成功读取的已注册源列表；如来源已变化，请稍后重新刷新。");
                _statusLabel.Text = "已注册 Winget 源读取失败：" + message;
            }
        }
        finally { SetBusy(false); }
    }

    public async Task SearchWingetAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        var source = CurrentWingetSource();
        if (string.IsNullOrWhiteSpace(source))
        {
            _statusLabel.Text = "尚未加载已注册 Winget 源；请先点击“刷新已注册源（只读）”。未执行任何搜索。";
            return;
        }
        var query = _wingetQuery.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            _statusLabel.Text = "请输入搜索关键词；未执行任何搜索。";
            return;
        }
        SetBusy(true);
        _wingetOutput.Text = $"正在从已注册源“{source}”搜索 Winget（只读）…";
        try
        {
            var output = await _runtime.Winget.SearchAsync(query, source, _lifetimeCts.Token);
            if (!IsAlive) return;
            _wingetOutput.Text =
                $"Winget 只读搜索 | 源={source} | 退出码={output.ExitCode}\r\n\r\n" +
                OriginalInstallWingetText.Clip(output.Combined, 200000) +
                "\r\n\r\n原始输出只作为证据，不等于已解析的安装状态或执行许可。本界面没有执行任何更改。";
            _statusLabel.Text = "Winget 只读搜索完成，没有执行任何更改。";
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels read-only work.
        }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                var message = OriginalInstallWingetText.DescribeFailure(ex);
                _wingetOutput.Text = "Winget 只读搜索不可用：" + message + "\r\n没有执行任何更改。";
                _statusLabel.Text = "Winget 只读搜索未完成：" + message;
            }
        }
        finally { SetBusy(false); }
    }

    public async Task InspectInstallerAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        _inspected = null;
        _inspectedUrl = null;
        _inspectedSourceKind = null;
        var urlText = _url.Text.Trim();
        var source = SelectedSourceKind();
        var rawExpected = _expectedSha.Text.Trim();
        if (!OriginalInstallWingetPolicy.TryValidateHttpsUrl(urlText, out _, out var urlReason))
        {
            _installerOutput.Text = "无法检验：" + urlReason + "\r\n没有下载或执行任何内容。";
            _statusLabel.Text = "安装包检验未开始：" + urlReason;
            UpdateButtons();
            return;
        }
        string? expected = null;
        if (!string.IsNullOrEmpty(rawExpected))
        {
            try { expected = InstallerService.NormalizeSha256(rawExpected); }
            catch (Exception ex)
            {
                var message = OriginalInstallWingetText.DescribeFailure(ex);
                _installerOutput.Text = "无法检验：" + message + "\r\n没有下载或执行任何内容。";
                _statusLabel.Text = "安装包检验未开始：" + message;
                UpdateButtons();
                return;
            }
        }

        SetBusy(true);
        _installerOutput.Text = "正在下载到普通用户隔离区并进行检验，不会执行任何内容…";
        try
        {
            var artifact = await _runtime.Installers.InspectAsync(
                url: urlText, localPath: null, sourceKind: source, expectedSha256: expected,
                cancellationToken: _lifetimeCts.Token);
            if (!IsAlive) return;
            _inspected = artifact;
            _inspectedUrl = urlText;
            _inspectedSourceKind = source;
            _installerOutput.Text = OriginalInstallWingetText.FormatArtifact(artifact);
            if (string.Equals(artifact.SignatureStatus, "valid", StringComparison.OrdinalIgnoreCase))
                _statusLabel.Text = "安装包已下载并检验，签名证据有效；没有执行任何内容。受保护安装仍需宿主就绪并另行确认。";
            else
                _statusLabel.Text = "安装包已下载并检验，但没有有效发布者签名；受保护安装保持禁用，没有执行任何内容。";
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels the request; the service removes any temporary file.
        }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                _inspected = null;
                _inspectedUrl = null;
                _inspectedSourceKind = null;
                var message = OriginalInstallWingetText.DescribeFailure(ex);
                _installerOutput.Text = "检验不可用：" + message + "\r\n未执行安装或任何其他系统变更。";
                _statusLabel.Text = "安装包检验未完成：" + message;
            }
        }
        finally { SetBusy(false); }
    }

    public async Task PreviewInstallerAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        if (_inspected == null)
        {
            _statusLabel.Text = "尚未检验安装包；请先点击“下载并仅检验”。没有生成预览。";
            UpdateButtons();
            return;
        }
        var artifactId = _inspected.Id;
        SetBusy(true);
        try
        {
            var plan = await _runtime.Plans.CreateFileInstallPlanAsync(artifactId, null, allowUnsigned: false, cancellationToken: _lifetimeCts.Token);
            if (!IsAlive) return;
            _installerOutput.Text = OriginalInstallWingetText.FormatPlan(plan) +
                                    "\r\n\r\n这只是预览，不是执行许可。只有有效签名、匹配来源与受保护宿主自己的确认后才可能安装。";
            _statusLabel.Text = "文件安装预览已生成；仅预览，没有执行任何操作。";
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels read-only preview work.
        }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                var message = OriginalInstallWingetText.DescribeFailure(ex);
                _installerOutput.Text = "安装预览不可用：" + message + "\r\n没有执行任何更改。";
                _statusLabel.Text = "安装预览未完成：" + message;
            }
        }
        finally { SetBusy(false); }
    }

    public async Task PreviewWingetAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        _wingetPreviewId = null;
        _wingetPreviewVersion = null;
        _wingetPreviewSource = null;
        var source = CurrentWingetSource();
        if (string.IsNullOrWhiteSpace(source))
        {
            _statusLabel.Text = "尚未加载已注册 Winget 源；请先刷新源列表。没有生成预览。";
            UpdateButtons();
            return;
        }
        var id = _wingetId.Text.Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            _statusLabel.Text = "请输入精确的 Winget 包 ID。没有生成预览。";
            UpdateButtons();
            return;
        }
        SetBusy(true);
        _wingetOutput.Text = $"正在从已注册源“{source}”生成 Winget 安装预览（只读，不会执行任何更改）…";
        try
        {
            var plan = await _runtime.Plans.CreateWingetInstallPlanAsync(id, source, null, null, false, _lifetimeCts.Token);
            if (!IsAlive) return;
            var payload = JsonSerializer.Deserialize<WingetInstallPayload>(plan.Payload, JsonDefaults.Options);
            var exactVersion = payload?.Version ?? payload?.DisplayVersion;
            var planText = OriginalInstallWingetText.FormatPlan(plan);
            if (plan.Kind == PlanKinds.WingetInstall && payload != null && !string.IsNullOrWhiteSpace(exactVersion) &&
                HostLaunchPolicy.TryBuildWingetInstallArguments(payload.PackageId, exactVersion, source, out _))
            {
                string? structured = null;
                try
                {
                    var show = await _runtime.Winget.ShowExactAsync(payload.PackageId, source, exactVersion!, _lifetimeCts.Token);
                    if (!IsAlive) return;
                    var sourceOutput = await _runtime.Winget.GetSourceAsync(source, _lifetimeCts.Token);
                    if (!IsAlive) return;
                    if (show.ExitCode == 0 &&
                        WingetShowParser.TryParse(show.StdOut, payload.PackageId, exactVersion!, out var evidence, out _) &&
                        evidence != null)
                    {
                        var sourceInfo = sourceOutput.ExitCode == 0 ? WingetSourceParser.Parse(sourceOutput.StdOut, source) : null;
                        structured = OriginalInstallWingetText.FormatWingetEvidence(source, sourceInfo, evidence);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    structured = null;
                }
                if (!IsAlive) return;
                _wingetPreviewId = payload.PackageId;
                _wingetPreviewVersion = exactVersion;
                _wingetPreviewSource = source;
                _wingetOutput.Text = planText + "\r\n\r\n" +
                    (structured ?? "结构化 Manifest/源证据不可用；上方原始预览行是当前可见证据。缺少结构化哈希/多安装器信息时不能视为风险已核清；宿主会在自己的确认窗口重新获取源/Manifest 证据并复核。") +
                    "\r\n\r\n已取得精确包 ID、精确版本与来源用于受保护执行意图；没有执行任何内容。受保护安装仍要求宿主已部署且签名有效，只通过严格启动策略提交一次，并等待宿主自己的确认与核验。";
                _statusLabel.Text = "Winget 安装预览已生成，包含精确版本证据；没有执行任何操作。";
            }
            else
            {
                _wingetOutput.Text = planText +
                    "\r\n\r\n仅预览。受保护 Winget 安装保持禁用，因为预览没有确定有效的精确包 ID、精确版本与来源。上方仍可按精确包 ID 请求卸载或显式升级；宿主会确认并核验。";
                _statusLabel.Text = "Winget 预览已生成，但没有可提交的精确版本定位；没有执行任何操作。";
            }
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels read-only preview work.
        }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                var message = OriginalInstallWingetText.DescribeFailure(ex);
                _wingetOutput.Text = "Winget 安装预览不可用：" + message + "\r\n没有执行任何更改；原版旧执行器也不会被调用。";
                _statusLabel.Text = "Winget 安装预览未完成：" + message;
            }
        }
        finally { SetBusy(false); }
    }

    // ---------- Protected host submissions ----------

    private void LaunchFileInstall()
    {
        if (_busy || _launching || !IsAlive) return;
        RefreshHostReadiness();
        var gate = OriginalInstallWingetPolicy.EvaluateFileInstall(_url.Text, SelectedSourceKind(), _inspected, _host);
        if (!gate.Allowed)
        {
            _statusLabel.Text = "受保护安装未提交：" + gate.Reason;
            UpdateButtons();
            return;
        }
        SubmitHostIntent(gate.Arguments, "文件安装");
    }

    private void LaunchWingetInstall()
    {
        if (_busy || _launching || !IsAlive) return;
        RefreshHostReadiness();
        var gate = OriginalInstallWingetPolicy.EvaluateWingetInstall(
            _wingetId.Text, CurrentWingetSource(), _wingetPreviewId, _wingetPreviewVersion, _wingetPreviewSource, _host);
        if (!gate.Allowed)
        {
            _statusLabel.Text = "受保护 Winget 安装未提交：" + gate.Reason;
            UpdateButtons();
            return;
        }
        SubmitHostIntent(gate.Arguments, "Winget 安装");
    }

    private void LaunchWingetUninstall()
    {
        if (_busy || _launching || !IsAlive) return;
        RefreshHostReadiness();
        var gate = OriginalInstallWingetPolicy.EvaluateWingetUninstall(_wingetId.Text, CurrentWingetSource(), _host);
        if (!gate.Allowed)
        {
            _statusLabel.Text = "受保护 Winget 卸载未提交：" + gate.Reason;
            UpdateButtons();
            return;
        }
        SubmitHostIntent(gate.Arguments, "Winget 卸载");
    }

    private void LaunchWingetUpgrade()
    {
        if (_busy || _launching || !IsAlive) return;
        RefreshHostReadiness();
        var gate = OriginalInstallWingetPolicy.EvaluateWingetUpgrade(
            _wingetId.Text, CurrentWingetSource(), _wingetTargetVersion.Text, _host);
        if (!gate.Allowed)
        {
            _statusLabel.Text = "受保护 Winget 升级未提交：" + gate.Reason;
            UpdateButtons();
            return;
        }
        SubmitHostIntent(gate.Arguments, "Winget 升级");
    }

    private void SubmitHostIntent(string arguments, string kind)
    {
        if (_launching || _busy || !IsAlive) return;
        _launching = true;
        UpdateButtons();
        try
        {
            var result = OriginalHostActionLauncher.Submit(arguments, kind, _host, _createStartInfo, _startHost);
            if (IsAlive) _statusLabel.Text = result.Message;
        }
        catch (Exception ex)
        {
            if (IsAlive)
                _statusLabel.Text = "提交受保护宿主请求时发生异常（" + ex.GetType().Name + "），无法确认请求是否已发出；界面不会自动重试，请检查 UAC 与宿主状态。";
        }
        finally
        {
            _launching = false;
            if (IsAlive) UpdateButtons();
        }
    }
}
