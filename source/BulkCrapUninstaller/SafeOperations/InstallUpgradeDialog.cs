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
    private readonly UniGetUiService _unigetUi;
    private readonly UniGetUiSessionManager _unigetSession;
    private readonly Func<string, string, bool> _confirmUniGetUiAction;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private readonly RichTextBox _unigetOutput = new();
    private readonly Label _unigetStatusLabel = new();
    private readonly Label _unigetHint = new();
    private readonly Button _unigetConnect = new();
    private readonly ComboBox _unigetManager = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _unigetQuery = new();
    private readonly Button _unigetSearch = new();
    private readonly Button _unigetCheckUpdates = new();
    private readonly ComboBox _unigetPackage = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _unigetUpdateTarget = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _unigetInstall = new();
    private readonly Button _unigetUpdateSelected = new();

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
    private UniGetUiSessionResult _unigetSessionState;
    private List<UniGetUiManagerInfo> _unigetManagers = new();
    private List<UniGetUiPackageInfo> _unigetSearchResults = new();
    private List<UniGetUiPackageInfo> _unigetUpdates = new();
    private List<UniGetUiPackageInfo> _unigetUpgradeCandidates = new();
    private bool _suppressUniGetUiInvalidation;

    /// <summary>Production constructor used by the original BCU main window's Security Tools menu.</summary>
    public InstallUpgradeDialog()
        : this(
            AgentRuntime.Create(),
            HostLaunchPolicy.InspectProduction,
            HostLaunchPolicy.CreateStartInfo,
            StartHostOnce,
            new UniGetUiService(),
            unigetSession: null,
            confirmUniGetUiAction: ConfirmWithMessageBox)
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
        : this(runtime, inspectHost, createStartInfo, startHost, new UniGetUiService(), null, ConfirmWithMessageBox)
    {
    }

    /// <summary>
    /// Full dependency-injected constructor used by hidden tests. The UniGetUI backend is only
    /// ever called through UniGetUiService/official CLI; process creation is limited to the
    /// bundled UniGetUI --headless starter in UniGetUiSessionManager.
    /// </summary>
    public InstallUpgradeDialog(
        AgentRuntime runtime,
        Func<HostReadiness> inspectHost,
        Func<string, ProcessStartInfo> createStartInfo,
        Func<ProcessStartInfo, bool> startHost,
        UniGetUiService unigetUi,
        UniGetUiSessionManager unigetSession,
        Func<string, string, bool> confirmUniGetUiAction)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _inspectHost = inspectHost ?? throw new ArgumentNullException(nameof(inspectHost));
        _createStartInfo = createStartInfo ?? throw new ArgumentNullException(nameof(createStartInfo));
        _startHost = startHost ?? throw new ArgumentNullException(nameof(startHost));
        _unigetUi = unigetUi ?? throw new ArgumentNullException(nameof(unigetUi));
        _unigetSession = unigetSession ?? new UniGetUiSessionManager(_unigetUi);
        _confirmUniGetUiAction = confirmUniGetUiAction ?? ConfirmWithMessageBox;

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

    private static bool ConfirmWithMessageBox(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private bool IsAlive => !IsDisposed && !Disposing && !_lifetimeCts.IsCancellationRequested;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = InitializeOnShowAsync();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (IsAlive && !_busy && !_launching) RefreshHostReadiness();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { _lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
        _unigetUpdates = new List<UniGetUiPackageInfo>();
        ClearUniGetuiUpdateChoices();
        _unigetSession.Dispose();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
            _unigetUpdates = new List<UniGetUiPackageInfo>();
            _unigetUpgradeCandidates = new List<UniGetUiPackageInfo>();
            _unigetSession.Dispose();
            _lifetimeCts.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---------- UI construction ----------

    private void BuildUi()
    {
        SuspendLayout();
        Text = "安装与升级 — UniGetUI 聚合与受保护选项";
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
        AccessibleName = "安装与升级操作对话框";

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
        _unigetQuery.PlaceholderText = "例如：7zip 或 Obsidian";
        _unigetQuery.AccessibleName = "UniGetUI 只读搜索关键词";
        _unigetManager.AccessibleName = "UniGetUI 包管理器";
        _unigetPackage.AccessibleName = "UniGetUI 搜索结果";
        _unigetUpdateTarget.AccessibleName = "UniGetUI 可升级包";
        _unigetManager.DropDownStyle = ComboBoxStyle.DropDownList;
        _unigetPackage.DropDownStyle = ComboBoxStyle.DropDownList;
        _unigetUpdateTarget.DropDownStyle = ComboBoxStyle.DropDownList;

        ConfigureReadOnlyBox(_unigetOutput);
        _unigetOutput.AccessibleName = "UniGetUI 聚合后端状态、搜索结果与升级结果";
        _unigetOutput.Text =
            "此页调用随 BCU 内置的官方 UniGetUI headless 后端（uniget CLI），统一驱动 Winget、Scoop、Chocolatey 等已安装的包管理器。\r\n" +
            "它不经过 BCU 受保护宿主，也不使用原版旧直接写入路径；安装/升级由 UniGetUI 和对应官方包管理器执行，必要时由它们自己请求 UAC。\r\n" +
            "只读搜索和更新检查不会修改软件；安装与单包升级必须由你确认后才会提交，每次只升级你选中的一项，不会一次升级该管理器的多项；完成后会回读核验，不自动重启或清理。";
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
        _tabs.AccessibleName = "安装与升级操作页签";
        _tabs.TabPages.Add(BuildUniGetuiTab());
        _tabs.TabPages.Add(BuildInstallerTab());
        _tabs.TabPages.Add(BuildWingetTab());
        _tabs.SelectedIndex = 0;
        return _tabs;
    }

    private TabPage BuildUniGetuiTab()
    {
        var page = CreatePage("UniGetUI 安装与升级（推荐）");
        var root = FillRoot(3);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        root.Controls.Add(BuildUniGetuiBackendGroup(), 0, 0);
        root.Controls.Add(BuildUniGetuiWorkGroup(), 0, 1);
        root.Controls.Add(CreateFillSection("UniGetUI 证据与操作结果（只读）", _unigetOutput), 0, 2);
        page.Controls.Add(root);
        return page;
    }

    private GroupBox BuildUniGetuiBackendGroup()
    {
        var group = new GroupBox
        {
            Text = "1. UniGetUI 聚合后端（官方开源，隐藏运行；不需要受保护宿主）",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 6),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        _unigetStatusLabel.AutoSize = true;
        _unigetStatusLabel.BackColor = Color.Transparent;
        _unigetStatusLabel.ForeColor = SystemColors.GrayText;
        _unigetStatusLabel.Text = _unigetSession.IsBundlePresent
            ? "尚未连接内置 UniGetUI 后端；点击“启动 / 连接 UniGetUI 后端”。"
            : "未找到内置 UniGetUI 后端（unigetui\\uniget.exe 与 UniGetUI.exe）；安装完整包后可用。";
        StyleButton(_unigetConnect, "启动 / 连接 UniGetUI 后端", async (_, _) => await EnsureUniGetuiBackendAsync());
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
        _unigetStatusLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 8, 10, 4);
        _unigetStatusLabel.MaximumSize = new Size(OriginalDialogLayout.Scale(640), 0);
        layout.Controls.Add(_unigetStatusLabel, 0, 0);
        layout.Controls.Add(_unigetConnect, 1, 0);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(230), _unigetStatusLabel);
        return group;
    }

    private GroupBox BuildUniGetuiWorkGroup()
    {
        var group = new GroupBox
        {
            Text = "2. 搜索、安装与单包升级（只读操作不更改软件）",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = OriginalDialogLayout.ScaledPadding(0, 0, 0, 6),
            Padding = OriginalDialogLayout.ScaledPadding(10, 6, 10, 8)
        };
        var layout = AutoSizeRoot(5);
        StyleButton(_unigetSearch, "搜索（只读）", async (_, _) => await SearchUniGetuiPackagesAsync());
        StyleButton(_unigetCheckUpdates, "检查可用更新（只读）", async (_, _) => await CheckUniGetuiUpdatesAsync());
        StyleButton(_unigetInstall, "通过 UniGetUI 安装所选包…", async (_, _) => await InstallSelectedUniGetuiPackageAsync());
        StyleButton(_unigetUpdateSelected, "升级所选更新（单包）…", async (_, _) => await UpdateSelectedUniGetuiPackageAsync());
        _unigetManager.Width = OriginalDialogLayout.Scale(220);
        _unigetPackage.Width = OriginalDialogLayout.Scale(460);
        _unigetUpdateTarget.Width = OriginalDialogLayout.Scale(460);

        _unigetManager.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUniGetUiInvalidation) return;
            ClearUniGetuiPackageSelection();
            _unigetUpdates = new List<UniGetUiPackageInfo>();
            ClearUniGetuiUpdateChoices();
            if (IsAlive) UpdateButtons();
        };
        _unigetQuery.TextChanged += (_, _) =>
        {
            if (_suppressUniGetUiInvalidation) return;
            ClearUniGetuiPackageSelection();
            _unigetUpdates = new List<UniGetUiPackageInfo>();
            ClearUniGetuiUpdateChoices();
            if (IsAlive) UpdateButtons();
        };
        _unigetPackage.SelectedIndexChanged += (_, _) => { if (IsAlive) UpdateButtons(); };
        _unigetUpdateTarget.SelectedIndexChanged += (_, _) => { if (IsAlive) UpdateButtons(); };

        layout.Controls.Add(CreateFieldRow("包管理器：", _unigetManager, false, _unigetCheckUpdates), 0, 0);
        layout.Controls.Add(CreateFieldRow("搜索关键词：", _unigetQuery, _unigetSearch), 0, 1);
        layout.Controls.Add(CreateFieldRow("搜索结果：", _unigetPackage, false, _unigetInstall), 0, 2);
        layout.Controls.Add(CreateFieldRow("可升级项：", _unigetUpdateTarget, false, _unigetUpdateSelected), 0, 3);
        ConfigureHintLabel(_unigetHint, "选择已就绪的包管理器后搜索或检查更新；安装或单包升级前会再次要求确认。");
        layout.Controls.Add(_unigetHint, 0, 4);
        group.Controls.Add(layout);
        FitWrappedLabel(group, OriginalDialogLayout.Scale(34), _unigetHint);
        return group;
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
        var unigetReady = _unigetSessionState?.Ready == true;
        var unigetManagerId = CurrentUniGetuiManager();
        var unigetManagerReady = unigetReady && !string.IsNullOrEmpty(unigetManagerId)
            && _unigetManagers.Any(m => m.Enabled && m.Ready && string.Equals(m.Name, unigetManagerId, StringComparison.Ordinal));
        var selectedPackage = SelectedUniGetuiPackage();
        var canInstallPackage = unigetManagerReady && selectedPackage != null
            && string.Equals(selectedPackage.Manager, unigetManagerId, StringComparison.OrdinalIgnoreCase)
            && UniGetUiService.TryValidatePackageId(selectedPackage.Id, out _)
            && UniGetUiService.TryValidateVersion(selectedPackage.Version, out _);
        var selectedUpdate = SelectedUniGetuiUpdate();
        var canUpdatePackage = unigetManagerReady && selectedUpdate != null
            && IsUniGetuiUpdateEligible(selectedUpdate, unigetManagerId);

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

        _unigetConnect.Enabled = !blocked && _unigetSession.IsBundlePresent;
        _unigetManager.Enabled = !blocked && unigetReady && _unigetManager.Items.Count > 0;
        _unigetQuery.Enabled = !blocked && unigetReady;
        _unigetSearch.Enabled = !blocked && unigetManagerReady;
        _unigetCheckUpdates.Enabled = !blocked && unigetManagerReady;
        _unigetPackage.Enabled = !blocked && unigetReady && _unigetSearchResults.Count > 0;
        _unigetUpdateTarget.Enabled = !blocked && unigetManagerReady && _unigetUpdateTarget.Items.Count > 0;
        _unigetInstall.Enabled = !blocked && canInstallPackage;
        _unigetUpdateSelected.Enabled = !blocked && canUpdatePackage;
        _unigetHint.Text = blocked
            ? "正在处理，请稍候…UniGetUI 操作已临时禁用，避免重复提交。"
            : !_unigetSession.IsBundlePresent
                ? "未找到内置 UniGetUI 后端；不会回退运行 PATH 上的其他程序。"
                : !unigetReady
                    ? "请先点击“启动 / 连接 UniGetUI 后端”；未连接前不会执行任何搜索或变更。"
                    : _unigetManager.Items.Count == 0
                        ? "当前没有已启用且就绪的包管理器；请先安装并启用对应的官方包管理器（本页不会自动安装它们）。"
                        : !unigetManagerReady
                            ? "请选择一个已启用且就绪的包管理器。"
                            : selectedUpdate != null && !canUpdatePackage
                                ? "所选可升级项的包 ID 或目标新版本不能通过校验，无法升级；未调用 UniGetUI。"
                                : selectedUpdate != null
                                    ? $"将仅通过 UniGetUI 升级单包：{unigetManagerId} → {DisplayName(selectedUpdate)}（{selectedUpdate.Id}）：{DisplayVersion(selectedUpdate.Version)} → {selectedUpdate.NewVersion.Trim()}。不会升级其他项；点击后仍需确认。"
                                    : selectedPackage != null && !canInstallPackage
                                        ? "所选包 ID 或版本不能通过校验，无法安装；请重新搜索选择。"
                                        : selectedPackage != null
                                            ? $"将调用 UniGetUI：{unigetManagerId} → {selectedPackage.Name}（{selectedPackage.Id}，{selectedPackage.Version}）。点击后仍需确认。"
                                            : _unigetUpdateTarget.Items.Count > 0
                                                ? $"发现 {_unigetUpdateTarget.Items.Count} 个可核对目标版本的可升级项；请选择一个；点击升级后只升级所选单包并再次确认。"
                                                : _unigetUpdates.Count > 0
                                                    ? "发现可升级项，但没有目标新版本可校验、管理器匹配的单包升级项；不会提供升级。"
                                                    : "可搜索并安装包；单包升级前请先点击“检查可用更新（只读）”。";
    }

    // ---------- UniGetUI official headless backend ----------

    private async Task InitializeOnShowAsync()
    {
        await EnsureUniGetuiBackendAsync();
        if (IsAlive)
            await LoadWingetSourcesAsync();
    }

    public async Task EnsureUniGetuiBackendAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        if (!_unigetSession.IsBundlePresent)
        {
            _unigetSessionState = null;
            _unigetStatusLabel.ForeColor = Color.FromArgb(146, 64, 14);
            _unigetStatusLabel.Text =
                "未找到内置 UniGetUI 后端（unigetui\\uniget.exe 与 UniGetUI.exe）；不会从 PATH 运行其他程序，也不会自动下载。";
            _unigetManagers = new List<UniGetUiManagerInfo>();
            ClearUniGetuiManagerChoices();
            _unigetOutput.Text =
                "未找到内置 UniGetUI 聚合后端，尚未执行任何搜索或变更。\r\n" +
                "请使用包含 unigetui 便携后端的完整安装包；本页不会回退到 PATH 上的任意程序。";
            _statusLabel.Text = "内置 UniGetUI 后端缺失；只读保护和其它页签不受影响。";
            UpdateButtons();
            return;
        }

        SetBusy(true);
        _unigetStatusLabel.ForeColor = Color.FromArgb(146, 64, 14);
        _unigetStatusLabel.Text = "正在启动 / 连接内置 UniGetUI 聚合后端，请稍候…";
        _unigetOutput.Text = "正在检查内置 UniGetUI 后端状态；此过程不会安装、升级或卸载任何软件。";
        try
        {
            var session = await _unigetSession.EnsureRunningAsync(_lifetimeCts.Token);
            if (!IsAlive) return;
            _unigetSessionState = session;
            if (!session.Ready)
            {
                _unigetManagers = new List<UniGetUiManagerInfo>();
                ClearUniGetuiManagerChoices();
                _unigetStatusLabel.Text = "UniGetUI 后端未就绪：" + session.Error;
                _unigetOutput.Text =
                    "UniGetUI 聚合后端未就绪：" + session.Error + "\r\n\r\n没有执行任何安装、升级或卸载；也不会回退到任意 PATH 可执行文件。";
                _statusLabel.Text = "UniGetUI 聚合后端未就绪；没有执行任何更改。";
                return;
            }
            var mode = session.ReusedExternal ? "复用已有会话，退出时不会关闭它"
                : session.StartedByUs ? "已启动内置 headless 会话" : "已连接";
            _unigetStatusLabel.Text =
                $"UniGetUI {session.Version} 已就绪（{mode}）。此官方后端不经过 BCU 受保护宿主。";
            _unigetStatusLabel.ForeColor = Color.FromArgb(22, 101, 52);
            _statusLabel.Text = "UniGetUI 后端已就绪；只读操作不会更改软件，安装/升级需再次确认。";
            await LoadUniGetuiManagersCoreAsync();
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels startup; owned process cleanup happens in Dispose.
        }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                _unigetStatusLabel.ForeColor = Color.FromArgb(146, 64, 14);
                _unigetStatusLabel.Text = "UniGetUI 后端连接异常：" + ex.Message;
                _unigetOutput.Text = "UniGetUI 后端连接异常：" + ex.Message + "\r\n没有执行任何更改。";
                _statusLabel.Text = "UniGetUI 后端连接异常；没有执行任何更改。";
            }
        }
        finally { SetBusy(false); }
    }

    private async Task LoadUniGetuiManagersCoreAsync()
    {
        var previous = CurrentUniGetuiManager();
        var result = await _unigetUi.GetManagersAsync(_lifetimeCts.Token);
        if (!IsAlive) return;
        if (!result.Success || result.Data == null)
        {
            _unigetManagers = new List<UniGetUiManagerInfo>();
            ClearUniGetuiManagerChoices();
            _unigetOutput.Text =
                "无法读取 UniGetUI 管理器列表：" + (result.Error ?? "未知错误") +
                "\r\n没有执行任何搜索、安装或升级。" + RawBlock(result.RawOutput);
            _statusLabel.Text = "UniGetUI 管理器列表不可用；没有执行任何更改。";
            return;
        }

        _unigetManagers = result.Data.ToList();
        _suppressUniGetUiInvalidation = true;
        try
        {
            _unigetManager.BeginUpdate();
            try
            {
                _unigetManager.Items.Clear();
                foreach (var manager in _unigetManagers.Where(m => m.Enabled && m.Ready
                             && UniGetUiService.IsSupportedManagerId(m.Name)))
                {
                    _unigetManager.Items.Add(manager.Name);
                }
                if (_unigetManager.Items.Count > 0)
                {
                    var target = !string.IsNullOrEmpty(previous) && _unigetManager.Items.Contains(previous)
                        ? previous
                        : _unigetManager.Items.Contains("winget") ? "winget" : _unigetManager.Items[0]!.ToString()!;
                    _unigetManager.SelectedItem = target;
                }
            }
            finally { _unigetManager.EndUpdate(); }
        }
        finally { _suppressUniGetUiInvalidation = false; }
        _unigetUpdates = new List<UniGetUiPackageInfo>();
        ClearUniGetuiUpdateChoices();
        ClearUniGetuiPackageSelection();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("UniGetUI 聚合后端 — 包管理器状态（只读）");
        foreach (var manager in _unigetManagers)
        {
            var state = !manager.Enabled ? "未启用"
                : manager.Ready ? "已启用 / 就绪"
                : "已启用 / 不可用";
            sb.Append("- ").Append(manager.DisplayName).Append("（").Append(manager.Name).Append("）：").Append(state);
            if (!string.IsNullOrWhiteSpace(manager.HealthReason))
                sb.Append(" — ").Append(manager.HealthReason);
            sb.AppendLine();
        }
        sb.AppendLine();
        sb.AppendLine(_unigetManager.Items.Count > 0
            ? "可用于本页操作的选择：" + string.Join("、", _unigetManager.Items.Cast<string>())
            : "当前没有已启用且就绪的管理器。");
        sb.AppendLine("未启用或不可用的包管理器（如 Scoop、Chocolatey）不会由本页自动安装或启用。");
        sb.AppendLine("可用管理器由 UniGetUI 和对应官方包管理器自行处理权限/提升；不经过 BCU 受保护宿主。");
        sb.AppendLine();
        sb.Append(result.RawOutput);
        _unigetOutput.Text = sb.ToString();
        _statusLabel.Text = _unigetManager.Items.Count > 0
            ? "UniGetUI 聚合后端可用；选择管理器后可搜索或检查可用更新（只读）。"
            : "UniGetUI 已连接，但没有已启用且就绪的包管理器；不会自动安装它们。";
    }

    private void ClearUniGetuiManagerChoices()
    {
        _suppressUniGetUiInvalidation = true;
        try
        {
            _unigetManager.Items.Clear();
            _unigetManager.SelectedIndex = -1;
        }
        finally { _suppressUniGetUiInvalidation = false; }
        ClearUniGetuiPackageSelection();
        _unigetUpdates = new List<UniGetUiPackageInfo>();
        ClearUniGetuiUpdateChoices();
    }

    private void ClearUniGetuiPackageSelection()
    {
        _suppressUniGetUiInvalidation = true;
        try
        {
            _unigetPackage.Items.Clear();
            _unigetPackage.SelectedIndex = -1;
            _unigetSearchResults = new List<UniGetUiPackageInfo>();
        }
        finally { _suppressUniGetUiInvalidation = false; }
    }

    private void ClearUniGetuiUpdateChoices()
    {
        if (_unigetUpdateTarget.IsDisposed) return;
        _suppressUniGetUiInvalidation = true;
        try
        {
            _unigetUpdateTarget.BeginUpdate();
            try
            {
                _unigetUpdateTarget.Items.Clear();
                _unigetUpdateTarget.SelectedIndex = -1;
                _unigetUpgradeCandidates = new List<UniGetUiPackageInfo>();
            }
            finally { _unigetUpdateTarget.EndUpdate(); }
        }
        finally { _suppressUniGetUiInvalidation = false; }
    }

    private void RebuildUniGetuiUpdateChoices(bool preserveSelection)
    {
        var selected = preserveSelection ? SelectedUniGetuiUpdate() : null;
        var selectedId = selected?.Id;
        var selectedManager = selected?.Manager;
        var selectedNewVersion = selected?.NewVersion?.Trim();
        var manager = CurrentUniGetuiManager();
        if (_unigetUpdateTarget.IsDisposed) return;
        _suppressUniGetUiInvalidation = true;
        try
        {
            _unigetUpdateTarget.BeginUpdate();
            try
            {
                _unigetUpdateTarget.Items.Clear();
                _unigetUpgradeCandidates = new List<UniGetUiPackageInfo>();
                foreach (var update in _unigetUpdates)
                {
                    if (!IsUniGetuiUpdateEligible(update, manager)) continue;
                    _unigetUpgradeCandidates.Add(update);
                    _unigetUpdateTarget.Items.Add(FormatUniGetuiUpdateChoice(update));
                }
                var restoreIndex = -1;
                if (!string.IsNullOrEmpty(selectedId) && !string.IsNullOrEmpty(selectedManager) && selectedNewVersion != null)
                {
                    for (var i = 0; i < _unigetUpgradeCandidates.Count; i++)
                    {
                        var candidate = _unigetUpgradeCandidates[i];
                        if (string.Equals(candidate.Id, selectedId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(candidate.Manager, selectedManager, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(candidate.NewVersion.Trim(), selectedNewVersion, StringComparison.OrdinalIgnoreCase))
                        {
                            restoreIndex = i;
                            break;
                        }
                    }
                }
                _unigetUpdateTarget.SelectedIndex = restoreIndex;
            }
            finally { _unigetUpdateTarget.EndUpdate(); }
        }
        finally { _suppressUniGetUiInvalidation = false; }
    }

    private static string DisplayName(UniGetUiPackageInfo package) =>
        string.IsNullOrWhiteSpace(package.Name) ? package.Id : package.Name.Trim();

    private static string DisplayVersion(string? version) =>
        string.IsNullOrWhiteSpace(version) ? "未知版本" : version.Trim();

    private static string FormatUniGetuiUpdateChoice(UniGetUiPackageInfo package) =>
        $"{DisplayName(package)}（{package.Id}）：{DisplayVersion(package.Version)} → {package.NewVersion.Trim()}";

    private static bool IsUniGetuiUpdateEligible(UniGetUiPackageInfo? package, string? managerId)
    {
        if (package == null || string.IsNullOrEmpty(managerId) || !package.IsUpgradable) return false;
        if (!string.Equals(package.Manager, managerId, StringComparison.OrdinalIgnoreCase)) return false;
        if (!UniGetUiService.TryValidatePackageId(package.Id, out _)) return false;
        var targetVersion = (package.NewVersion ?? string.Empty).Trim();
        return targetVersion.Length > 0 && UniGetUiService.TryValidateVersion(targetVersion, out _);
    }

    private UniGetUiPackageInfo SelectedUniGetuiUpdate()
    {
        var index = _unigetUpdateTarget.SelectedIndex;
        return index >= 0 && index < _unigetUpgradeCandidates.Count ? _unigetUpgradeCandidates[index] : null;
    }

    private string CurrentUniGetuiManager() => _unigetManager.SelectedItem as string;

    private UniGetUiPackageInfo SelectedUniGetuiPackage()
    {
        var index = _unigetPackage.SelectedIndex;
        return index >= 0 && index < _unigetSearchResults.Count ? _unigetSearchResults[index] : null;
    }

    public async Task SearchUniGetuiPackagesAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        var backend = RequireUniGetuiBackend();
        if (backend != null) { _statusLabel.Text = backend; return; }
        var manager = CurrentUniGetuiManager();
        if (string.IsNullOrEmpty(manager)) { _statusLabel.Text = "尚未选择已就绪的 UniGetUI 管理器；未执行搜索。"; return; }
        if (!UniGetUiService.TryValidateQuery(_unigetQuery.Text, out var query, out var queryReason))
        {
            _unigetHint.Text = queryReason;
            _statusLabel.Text = "搜索未开始：" + queryReason;
            return;
        }

        SetBusy(true);
        ClearUniGetuiPackageSelection();
        _unigetOutput.Text = $"正在通过 UniGetUI 的 {manager} 管理器搜索“{query}”（只读），不会安装或更改任何软件…";
        try
        {
            var result = await _unigetUi.SearchAsync(manager, query, 20, _lifetimeCts.Token);
            if (!IsAlive) return;
            if (!result.Success || result.Data == null)
            {
                _unigetOutput.Text =
                    "UniGetUI 只读搜索失败：" + (result.Error ?? "未知错误") +
                    "\r\n没有执行任何更改。" + RawBlock(result.RawOutput);
                _statusLabel.Text = "UniGetUI 搜索未完成：" + (result.Error ?? "未知错误");
                return;
            }
            _unigetSearchResults = result.Data.ToList();
            _suppressUniGetUiInvalidation = true;
            try
            {
                _unigetPackage.BeginUpdate();
                try
                {
                    _unigetPackage.Items.Clear();
                    foreach (var p in _unigetSearchResults)
                        _unigetPackage.Items.Add($"{p.Name} | {p.Id} | {p.Version} | {p.Source}");
                    _unigetPackage.SelectedIndex = _unigetPackage.Items.Count > 0 ? 0 : -1;
                }
                finally { _unigetPackage.EndUpdate(); }
            }
            finally { _suppressUniGetUiInvalidation = false; }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"UniGetUI 只读搜索结果 — 管理器={manager}，关键词={query}，共 {_unigetSearchResults.Count} 条。");
            sb.AppendLine("此处只展示后台证据；安装前仍会弹出中文确认，不会因搜索结果自动执行。");
            sb.AppendLine();
            sb.Append(FormatPackageLines(_unigetSearchResults));
            sb.Append(RawBlock(result.RawOutput));
            _unigetOutput.Text = sb.ToString();
            _statusLabel.Text = _unigetSearchResults.Count > 0
                ? $"UniGetUI 只读搜索完成，共 {_unigetSearchResults.Count} 条；没有执行任何更改。"
                : "UniGetUI 只读搜索完成，没有返回匹配结果；没有执行任何更改。";
            UpdateButtons();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                _unigetOutput.Text = "UniGetUI 搜索异常：" + ex.Message + "\r\n没有执行任何更改。";
                _statusLabel.Text = "UniGetUI 搜索异常；没有执行任何更改。";
            }
        }
        finally { SetBusy(false); }
    }

    public async Task CheckUniGetuiUpdatesAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        var backend = RequireUniGetuiBackend();
        if (backend != null) { _statusLabel.Text = backend; return; }
        var manager = CurrentUniGetuiManager();
        if (string.IsNullOrEmpty(manager)) { _statusLabel.Text = "尚未选择已就绪的 UniGetUI 管理器；未检查更新。"; return; }
        SetBusy(true);
        _unigetUpdates = new List<UniGetUiPackageInfo>();
        ClearUniGetuiUpdateChoices();
        _unigetOutput.Text = $"正在通过 UniGetUI 检查 {manager} 的可用更新（只读，刷新可能需要一些时间）…";
        try
        {
            var result = await _unigetUi.GetUpdatesAsync(manager, refresh: true, _lifetimeCts.Token);
            if (!IsAlive) return;
            if (!result.Success || result.Data == null)
            {
                _unigetOutput.Text =
                    "UniGetUI 更新检查失败：" + (result.Error ?? "未知错误") +
                    "\r\n没有执行任何升级。" + RawBlock(result.RawOutput);
                _statusLabel.Text = "UniGetUI 更新检查未完成：" + (result.Error ?? "未知错误");
                return;
            }
            _unigetUpdates = result.Data.ToList();
            RebuildUniGetuiUpdateChoices(preserveSelection: false);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"UniGetUI 只读更新检查 — 管理器={manager}，可升级项 {_unigetUpdates.Count} 个。");
            sb.AppendLine("尚未执行任何升级；每次只允许选择一个可核对目标版本的单包，确认后也只升级该项。");
            sb.AppendLine(_unigetUpgradeCandidates.Count > 0
                ? $"可选择单包升级项 {_unigetUpgradeCandidates.Count} 个（仅显示可升级、管理器匹配且目标新版本可校验的项）。"
                : "没有目标新版本可校验、管理器匹配的单包升级项；不会提供升级。");
            sb.AppendLine();
            sb.Append(_unigetUpdates.Count == 0 ? "没有发现可升级项。" : FormatPackageLines(_unigetUpdates));
            sb.Append(RawBlock(result.RawOutput));
            _unigetOutput.Text = sb.ToString();
            _statusLabel.Text = _unigetUpdates.Count > 0
                ? $"UniGetUI 更新检查完成：{manager} 有 {_unigetUpdates.Count} 个可升级项；尚未执行升级。"
                : $"UniGetUI 更新检查完成：{manager} 当前没有可升级项。";
            UpdateButtons();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                _unigetOutput.Text = "UniGetUI 更新检查异常：" + ex.Message + "\r\n没有执行任何升级。";
                _statusLabel.Text = "UniGetUI 更新检查异常；没有执行任何升级。";
            }
        }
        finally { SetBusy(false); }
    }

    public async Task InstallSelectedUniGetuiPackageAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        var backend = RequireUniGetuiBackend();
        if (backend != null) { _statusLabel.Text = backend; return; }
        var manager = CurrentUniGetuiManager();
        var package = SelectedUniGetuiPackage();
        if (string.IsNullOrEmpty(manager) || package == null)
        {
            _statusLabel.Text = "请先搜索并选择一个由当前管理器返回的包；未调用安装。";
            UpdateButtons();
            return;
        }
        if (!string.Equals(package.Manager, manager, StringComparison.OrdinalIgnoreCase))
        {
            _statusLabel.Text = "所选结果的来源管理器与当前选择不一致；未调用安装，请重新搜索。";
            UpdateButtons();
            return;
        }
        if (!UniGetUiService.TryValidatePackageId(package.Id, out var idReason))
        {
            _statusLabel.Text = "所选包不能安装：" + idReason + " 未调用安装。";
            return;
        }
        if (!UniGetUiService.TryValidateVersion(package.Version, out var versionReason))
        {
            _statusLabel.Text = "所选包版本不能安装：" + versionReason + " 未调用安装。";
            return;
        }

        var versionText = string.IsNullOrWhiteSpace(package.Version) ? "（未提供，由包管理器决定；可能无法回读验证）" : package.Version;
        var sourceText = string.IsNullOrWhiteSpace(package.Source) ? "（未提供，由 UniGetUI 默认源/管理器决定）" : package.Source;
        var confirm =
            "即将通过官方 UniGetUI 聚合后端安装以下软件包：\r\n\r\n" +
            "管理器：" + manager + "\r\n" +
            "包名：" + package.Name + "\r\n" +
            "包 ID：" + package.Id + "\r\n" +
            "请求版本：" + versionText + "\r\n" +
            "来源证据：" + sourceText + "\r\n\r\n" +
            "风险说明：\r\n" +
            "• 此操作由 UniGetUI 和对应官方包管理器执行，不经过 BCU 受保护宿主；BCU 不直接运行安装器。\r\n" +
            "• 安装器可能请求 UAC/管理员权限；第三方安装器以管理员运行即进入管理员信任域，可能修改系统。\r\n" +
            "• 来源风险、缺哈希或第三方源风险由 UniGetUI/包管理器及其正常校验规则处理；BCU 只回读核验安装结果。\r\n" +
            "• 不会自动重试、重启或清理。\r\n\r\n" +
            "是否确认现在通过 UniGetUI 安装？";
        if (!_confirmUniGetUiAction(confirm, "确认通过 UniGetUI 安装"))
        {
            _statusLabel.Text = "已取消通过 UniGetUI 安装；未调用安装命令，没有执行任何更改。";
            return;
        }

        SetBusy(true);
        _unigetOutput.Text = $"已确认。正在通过 UniGetUI 安装 {package.Name}（{package.Id}）；如出现 UAC/安装器交互请按官方提示处理…";
        try
        {
            var result = await _unigetUi.InstallAsync(manager, package.Id,
                string.IsNullOrWhiteSpace(package.Version) ? null : package.Version,
                source: null, scope: null, _lifetimeCts.Token);
            if (!IsAlive) return;
            ShowUniGetuiWriteResult("安装", result);
            _statusLabel.Text = "UniGetUI 安装结果：" + VerificationLabel(result.Verification) + "。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                _unigetOutput.Text = "UniGetUI 安装调用异常：" + ex.Message + "\r\n未获得可验证结果；不会自动重试。";
                _statusLabel.Text = "UniGetUI 安装调用未完成；结果未知，未自动重试。";
            }
        }
        finally
        {
            if (IsAlive) { _unigetPackage.Enabled = _unigetSearchResults.Count > 0; UpdateButtons(); }
            SetBusy(false);
        }
    }

    public async Task UpdateSelectedUniGetuiPackageAsync()
    {
        if (_busy || _launching || !IsAlive) return;
        var backend = RequireUniGetuiBackend();
        if (backend != null) { _statusLabel.Text = backend; return; }
        var manager = CurrentUniGetuiManager();
        if (string.IsNullOrEmpty(manager))
        {
            _statusLabel.Text = "尚未选择已就绪的 UniGetUI 管理器；未执行升级。";
            UpdateButtons();
            return;
        }
        if (_unigetUpdates.Count == 0)
        {
            _statusLabel.Text = "尚未检查出可升级项。请先点击“检查可用更新（只读）”；未执行升级。";
            UpdateButtons();
            return;
        }
        var package = SelectedUniGetuiUpdate();
        if (package == null)
        {
            _statusLabel.Text = _unigetUpdateTarget.Items.Count == 0
                ? "当前没有目标新版本可校验、管理器匹配的单包升级项可选；未执行升级。"
                : "请先在下拉列表中选择一个可升级项；未执行升级。";
            UpdateButtons();
            return;
        }
        if (!IsUniGetuiUpdateEligible(package, manager))
        {
            _statusLabel.Text = "所选可升级项不能升级：仅允许当前管理器、可升级且包 ID/目标新版本通过校验的项；未调用升级。";
            UpdateButtons();
            return;
        }
        if (!UniGetUiService.TryValidatePackageId(package.Id, out var idReason))
        {
            _statusLabel.Text = "所选包不能升级：" + idReason + " 未调用升级。";
            UpdateButtons();
            return;
        }
        var targetVersion = package.NewVersion.Trim();
        if (targetVersion.Length == 0)
        {
            _statusLabel.Text = "所选包没有目标新版本，无法回读核对；未调用升级。";
            UpdateButtons();
            return;
        }
        if (!UniGetUiService.TryValidateVersion(targetVersion, out var versionReason))
        {
            _statusLabel.Text = "所选包目标新版本不能通过校验：" + versionReason + " 未调用升级。";
            UpdateButtons();
            return;
        }

        var displayName = DisplayName(package);
        var currentText = DisplayVersion(package.Version);
        var sourceText = string.IsNullOrWhiteSpace(package.Source)
            ? "（未提供，由 UniGetUI 默认源/管理器决定）"
            : package.Source.Trim();
        var confirm =
            "即将通过官方 UniGetUI 聚合后端仅升级以下一个软件包（不会升级该管理器的其他可升级项）：\r\n\r\n" +
            "管理器：" + manager + "\r\n" +
            "包名：" + displayName + "\r\n" +
            "包 ID：" + package.Id + "\r\n" +
            "当前版本：" + currentText + "\r\n" +
            "目标新版本：" + targetVersion + "\r\n" +
            "来源证据：" + sourceText + "\r\n\r\n" +
            "风险说明：\r\n" +
            "• 此操作由 UniGetUI 和对应官方包管理器执行，不经过 BCU 受保护宿主；BCU 不直接运行安装器。\r\n" +
            "• 包管理器或安装器可能请求 UAC、需要交互或提示重启；第三方代码以管理员运行即进入管理员信任域，可能修改系统。\r\n" +
            "• 只升级所选这一项，不会升级该管理器的其他可升级项，也不会升级其他管理器。\r\n" +
            "• 不会自动重试、自动重启或自动清理；若结果不明确或等待超时只会标记未验证，不会自动重试。\r\n" +
            "• 完成后会刷新已安装与可升级列表并回读核验：安装版本必须等于目标新版本，且该项必须不再出现在可升级列表中；否则标记未验证。\r\n\r\n" +
            "是否确认仅升级这一项？";
        if (!_confirmUniGetUiAction(confirm, "确认通过 UniGetUI 升级所选单包"))
        {
            _statusLabel.Text = "已取消通过 UniGetUI 升级所选单包；未调用升级命令，没有执行任何更改。";
            UpdateButtons();
            return;
        }

        SetBusy(true);
        _unigetOutput.Text = $"已确认。正在通过 UniGetUI 仅升级 {displayName}（{package.Id}）：{currentText} → {targetVersion}；不会升级其他项。如出现 UAC/交互提示请按官方提示处理，可能需要一些时间…";
        try
        {
            var result = await _unigetUi.UpdatePackageAsync(manager, package.Id, package.NewVersion, _lifetimeCts.Token);
            if (!IsAlive) return;
            if (result.Verification != UniGetUiVerificationStatus.Failed)
            {
                _unigetUpdates = result.RemainingUpdates.ToList();
                RebuildUniGetuiUpdateChoices(preserveSelection: true);
            }
            ShowUniGetuiWriteResult("升级", result);
            _unigetOutput.Text = $"本次仅升级所选单包：{displayName}（{package.Id}）：{currentText} → {targetVersion}\r\n" + _unigetOutput.Text;
            _statusLabel.Text = "UniGetUI 单包升级结果：" + VerificationLabel(result.Verification) +
                                (result.Verification == UniGetUiVerificationStatus.Verified
                                    ? (_unigetUpdates.Count > 0
                                        ? $"；其他 {_unigetUpdates.Count} 个可升级项未动。"
                                        : "；该管理器当前无其他可升级项。")
                                    : result.Verification == UniGetUiVerificationStatus.Unverified
                                        ? "；结果未验证，不自动重试。"
                                        : "；升级命令未成功，不自动重试。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsAlive)
            {
                _unigetOutput.Text = "UniGetUI 单包升级调用异常：" + ex.Message + "\r\n未获得可验证结果；不会自动重试。";
                _statusLabel.Text = "UniGetUI 单包升级调用未完成；结果未知，未自动重试。";
            }
        }
        finally { SetBusy(false); }
    }

    private string RequireUniGetuiBackend()
    {
        if (!_unigetSession.IsBundlePresent)
            return "未找到内置 UniGetUI 后端；不会回退运行 PATH 上的其他程序。";
        if (_unigetSessionState?.Ready != true)
            return "UniGetUI 聚合后端尚未就绪；请先点击“启动 / 连接 UniGetUI 后端”。未执行任何操作。";
        var manager = CurrentUniGetuiManager();
        if (string.IsNullOrEmpty(manager) || !_unigetManagers.Any(m => m.Enabled && m.Ready
                && string.Equals(m.Name, manager, StringComparison.Ordinal)))
            return "没有选择已启用且就绪的 UniGetUI 包管理器。";
        return null;
    }

    private void ShowUniGetuiWriteResult(string action, UniGetUiWriteResult result)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("UniGetUI " + action + "结果 — " + VerificationLabel(result.Verification));
        sb.AppendLine(result.Summary);
        if (!string.IsNullOrWhiteSpace(result.Error))
            sb.AppendLine("问题：" + result.Error);
        if (result.RemainingUpdates.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("回读该管理器仍可升级的项：");
            sb.Append(FormatPackageLines(result.RemainingUpdates));
        }
        sb.AppendLine();
        sb.AppendLine("官方后端原始摘要（已截断）：");
        sb.Append(string.IsNullOrWhiteSpace(result.RawOutput) ? "（无输出）" : result.RawOutput);
        _unigetOutput.Text = sb.ToString();
    }

    private static string VerificationLabel(UniGetUiVerificationStatus status) => status switch
    {
        UniGetUiVerificationStatus.Verified => "已验证（Verified）",
        UniGetUiVerificationStatus.Unverified => "未验证（Unverified）",
        _ => "失败（Failed）"
    };

    private static string FormatPackageLines(IEnumerable<UniGetUiPackageInfo> packages)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var p in packages)
        {
            sb.Append("- ").Append(p.Name).Append(" | ID=").Append(p.Id).Append(" | 版本=").Append(p.Version);
            if (!string.IsNullOrWhiteSpace(p.NewVersion)) sb.Append(" → ").Append(p.NewVersion);
            sb.Append(" | 来源=").Append(string.IsNullOrWhiteSpace(p.Source) ? "（未提供）" : p.Source);
            sb.Append(" | 管理器=").Append(p.Manager);
            if (p.IsUpgradable) sb.Append(" | 可升级");
            if (p.SystemRestartPending) sb.Append(" | 需要重启");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string RawBlock(string raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : "\r\n\r\n原始 JSON 摘要（已截断）：\r\n" + raw;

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
