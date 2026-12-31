/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using BCU_agent.Shared;

namespace BCU_agent.Gui;

/// <summary>
/// Normal-privilege human workbench. Read-only previews use the shared core directly. Mutation
/// buttons can only start the separately deployed protected host through UAC with a checked
/// high-level intent; this process never launches uninstallers or deletes files/registry keys.
/// </summary>
public sealed class MainForm : Form
{
    private readonly ListView _apps = new();
    private readonly TextBox _search = new();
    private readonly RichTextBox _details = new();
    private readonly Label _status = new();
    private readonly Button _refresh = new();
    private readonly Button _previewUninstall = new();
    private readonly Button _checkGitHubUpdate = new();
    private readonly Button _checkScoopUpdate = new();
    private readonly ComboBox _gitHubAsset = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _runGitHubUpgrade = new();
    private readonly Label _gitHubUpgradeHint = new();
    private readonly Button _runUninstall = new();
    private readonly Button _refreshInstalledHost = new();
    private readonly Label _installedHostState = new();
    private readonly TextBox _wingetQuery = new();
    private readonly TextBox _wingetId = new();
    private readonly RichTextBox _wingetOutput = new();
    private readonly Button _wingetSearch = new();
    private readonly Button _wingetPreview = new();
    private readonly Button _runWinget = new();
    private readonly Button _wingetUninstall = new();
    private readonly TextBox _wingetTargetVersion = new();
    private readonly Button _wingetUpgrade = new();
    private readonly Button _wingetLoadSources = new();
    private readonly ComboBox _wingetSource = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _url = new();
    private readonly TextBox _expectedSha = new();
    private readonly ComboBox _sourceKind = new();
    private readonly RichTextBox _installerOutput = new();
    private readonly Button _inspect = new();
    private readonly Button _previewInstall = new();
    private readonly Button _runInstall = new();
    private readonly RichTextBox _hostState = new();
    private readonly RichTextBox _hostResults = new();
    private readonly Button _refreshHostResults = new();
    private readonly RichTextBox _reviewOutput = new();
    private readonly Button _exportAudit = new();
    private readonly Button _listBackups = new();
    private readonly Button _restoreBackup = new();
    private readonly ComboBox _backupChoices = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly HostReviewStore _reviewStore = new();
    private readonly System.Windows.Forms.Timer _resultTimer = new() { Interval = 2000 };
    private AgentRuntime? _runtime;
    private InventorySnapshot? _snapshot;
    private InstallerArtifact? _inspected;
    private Uri? _inspectedUri;
    private string? _wingetPreviewId;
    private string? _wingetPreviewVersion;
    private string? _wingetPreviewSource;
    private GitHubUpdateResult? _gitHubUpdateResult;
    private string? _gitHubCheckedAppId;
    private HostReadiness _host = new(false, "正在检查受保护宿主…", null);
    private DateTimeOffset? _hostRequestedAt;
    private bool _busy;

    public MainForm()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = UiText.AppTitle;
        Font = new Font(UiText.FontFamilyName, 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        var minimumWindow = UiLayout.MinimumWindowSize;
        var initialWindow = UiLayout.InitialWindowSize;
        var workArea = Screen.PrimaryScreen?.WorkingArea;
        if (workArea.HasValue)
        {
            var screenMargin = UiLayout.Scale(24);
            var maxWidth = Math.Max(minimumWindow.Width, workArea.Value.Width - screenMargin);
            var maxHeight = Math.Max(minimumWindow.Height, workArea.Value.Height - screenMargin);
            minimumWindow = new Size(Math.Min(minimumWindow.Width, maxWidth), Math.Min(minimumWindow.Height, maxHeight));
            initialWindow = new Size(Math.Min(initialWindow.Width, maxWidth), Math.Min(initialWindow.Height, maxHeight));
        }
        MinimumSize = minimumWindow;
        Size = new Size(Math.Max(initialWindow.Width, minimumWindow.Width), Math.Max(initialWindow.Height, minimumWindow.Height));
        BackColor = UiLayout.PageBackColor;
        ForeColor = UiLayout.TextColor;

        var tabs = new TabControl { Dock = DockStyle.Fill, Font = new Font(UiText.FontFamilyName, 10f), Padding = new Point(UiLayout.Scale(18), UiLayout.Scale(7)) };
        tabs.TabPages.Add(BuildInstalledTab());
        tabs.TabPages.Add(BuildWingetTab());
        tabs.TabPages.Add(BuildInstallerTab());
        tabs.TabPages.Add(BuildHostInfoTab());

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = UiLayout.PagePaddingValue,
            Margin = new Padding(0),
            BackColor = UiLayout.PageBackColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _status.Text = "正在启动软件管理工作台…";
        _status.AutoSize = true;
        _status.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _status.ForeColor = UiLayout.TextColor;
        _status.BackColor = UiLayout.PageBackColor;
        _status.Margin = UiLayout.ScaledPadding(2, 8, 2, 0);
        _status.MaximumSize = new Size(UiLayout.Scale(1200), 0);
        root.Resize += (_, _) => _status.MaximumSize = new Size(Math.Max(UiLayout.Scale(360), root.ClientSize.Width - root.Padding.Horizontal - UiLayout.Scale(4)), 0);
        root.Controls.Add(tabs, 0, 0);
        root.Controls.Add(_status, 0, 1);
        Controls.Add(root);

        _resultTimer.Tick += (_, _) => { RefreshHostResultView(); RefreshReviewViews(); };
        FormClosed += (_, _) => _resultTimer.Stop();
        Shown += async (_, _) => { RefreshHostReadiness(); RefreshReviewViews(); _resultTimer.Start(); await LoadInventoryAsync(false); await LoadWingetSourcesAsync(); };
        UpdateButtons();
    }

    private static void StyleButton(Button button, string text, EventHandler click)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.MinimumSize = new Size(UiLayout.Scale(UiLayout.ButtonMinWidth), UiLayout.Scale(UiLayout.ButtonMinHeight));
        button.Padding = UiLayout.ScaledPadding(UiLayout.ButtonHorizontalPadding, UiLayout.ButtonVerticalPadding, UiLayout.ButtonHorizontalPadding, UiLayout.ButtonVerticalPadding);
        button.Margin = UiLayout.ButtonMargin;
        button.UseVisualStyleBackColor = true;
        button.FlatStyle = FlatStyle.Standard;
        button.Click += click;
    }

    private static Label CreateWrappedLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = UiLayout.MutedTextColor,
        BackColor = Color.Transparent,
        Margin = UiLayout.ScaledPadding(2, 3, 2, 3),
        MaximumSize = new Size(UiLayout.Scale(900), 0)
    };

    private static void FitWrappedLabels(Control container, int reservedWidth, params Label[] labels)
    {
        void Apply()
        {
            var available = container.ClientSize.Width - UiLayout.Scale(reservedWidth);
            var width = available >= UiLayout.Scale(360) ? available : UiLayout.Scale(900);
            foreach (var label in labels) label.MaximumSize = new Size(width, 0);
        }
        container.Resize += (_, _) => Apply();
        Apply();
    }

    private static TabPage CreatePage(string title) => new(title)
    {
        BackColor = UiLayout.PageBackColor,
        ForeColor = UiLayout.TextColor,
        Padding = UiLayout.PagePaddingValue
    };

    private static TableLayoutPanel SingleColumnRoot(int rowCount)
    {
        var panel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = rowCount,
            Padding = new Padding(0),
            Margin = new Padding(0),
            BackColor = Color.Transparent
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        return panel;
    }

    private static TableLayoutPanel FillRoot(int rowCount)
    {
        var panel = SingleColumnRoot(rowCount);
        panel.AutoSize = false;
        panel.AutoSizeMode = AutoSizeMode.GrowOnly;
        panel.Dock = DockStyle.Fill;
        panel.BackColor = UiLayout.PageBackColor;
        return panel;
    }

    private static TableLayoutPanel StackRows(params Control[] rows)
    {
        var panel = SingleColumnRoot(rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (rows[i] is Label label) label.Anchor = AnchorStyles.Left;
            panel.Controls.Add(rows[i], 0, i);
        }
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
            Margin = UiLayout.ScaledPadding(0, 5, 0, 5),
            Padding = new Padding(0),
            BackColor = Color.Transparent
        };
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(stretchInput ? new ColumnStyle(SizeType.Percent, 100f) : new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = UiLayout.ScaledPadding(0, 0, 10, 0),
            ForeColor = UiLayout.TextColor
        }, 0, 0);
        if (stretchInput)
        {
            input.Dock = DockStyle.Fill;
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            input.Margin = UiLayout.ScaledPadding(0, 2, trailing.Length > 0 ? UiLayout.ContentGap : 0, 2);
        }
        else
        {
            input.Dock = DockStyle.None;
            input.Anchor = AnchorStyles.Left;
            input.Margin = UiLayout.ScaledPadding(0, 2, trailing.Length > 0 ? UiLayout.ContentGap : 0, 2);
        }
        row.Controls.Add(input, 1, 0);
        for (var i = 0; i < trailing.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var control = trailing[i];
            control.Anchor = AnchorStyles.Left;
            control.Margin = UiLayout.ScaledPadding(0, 0, i == trailing.Length - 1 ? 0 : UiLayout.ContentGap, 0);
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
            Margin = UiLayout.ScaledPadding(0, 5, 0, 3),
            BackColor = Color.Transparent
        };
        foreach (var control in controls)
        {
            control.Margin = UiLayout.ScaledPadding(0, 0, UiLayout.ContentGap, UiLayout.ContentGap);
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
            Padding = UiLayout.ScaledPadding(12, 8, 12, 10),
            Margin = UiLayout.SectionMargin,
            BackColor = UiLayout.PageBackColor,
            ForeColor = UiLayout.TextColor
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
            Padding = UiLayout.ScaledPadding(12, 8, 12, 10),
            Margin = new Padding(0),
            BackColor = UiLayout.PageBackColor,
            ForeColor = UiLayout.TextColor
        };
        content.Dock = DockStyle.Fill;
        content.Margin = new Padding(0);
        box.Controls.Add(content);
        return box;
    }

    private static void ConfigureReadOnlyBox(RichTextBox box, float size = 9.5f)
    {
        box.Dock = DockStyle.Fill;
        box.Margin = new Padding(0);
        box.ReadOnly = true;
        box.BorderStyle = BorderStyle.None;
        box.BackColor = UiLayout.PanelBackColor;
        box.ForeColor = UiLayout.TextColor;
        box.Font = new Font(UiText.FontFamilyName, size);
        box.WordWrap = true;
        box.ScrollBars = RichTextBoxScrollBars.Vertical;
        box.DetectUrls = false;
        box.HideSelection = false;
        box.TabStop = false;
    }

    private void ResizeAppColumns()
    {
        if (_apps.Columns.Count < 4) return;
        // Reserve the vertical scrollbar and a little slack so populated lists do not also show a
        // horizontal scrollbar. Column widths are fractions of the real pane width, so they grow
        // with both the window and the display DPI.
        var available = Math.Max(UiLayout.Scale(300), _apps.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - UiLayout.Scale(6));
        var name = Math.Max(UiLayout.Scale(200), (int)(available * 0.32));
        var version = Math.Max(UiLayout.Scale(110), (int)(available * 0.24));
        var publisher = Math.Max(UiLayout.Scale(130), (int)(available * 0.24));
        var kind = Math.Max(UiLayout.Scale(110), available - name - version - publisher);
        _apps.Columns[0].Width = name;
        _apps.Columns[1].Width = version;
        _apps.Columns[2].Width = publisher;
        _apps.Columns[3].Width = kind;
    }

    private TabPage BuildInstalledTab()
    {
        var page = CreatePage(UiText.TabInstalled);
        var root = FillRoot(2);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _search.PlaceholderText = UiText.SearchPlaceholder;
        _search.TextChanged += (_, _) => RenderApps();
        StyleButton(_refresh, UiText.RefreshInventory, async (_, _) => await LoadInventoryAsync(true));
        var searchRow = CreateFieldRow(UiText.SearchLabel, _search, _refresh);

        StyleButton(_previewUninstall, UiText.PreviewUninstall, async (_, _) => await PreviewUninstallAsync());
        StyleButton(_checkGitHubUpdate, UiText.CheckGitHub, async (_, _) => await CheckGitHubUpdateAsync());
        StyleButton(_checkScoopUpdate, UiText.CheckScoop, (_, _) => CheckScoopUpdate());
        StyleButton(_runUninstall, UiText.RunUninstall, (_, _) => LaunchUninstall());
        StyleButton(_refreshInstalledHost, UiText.RefreshHostState, (_, _) => { RefreshHostReadiness(); RefreshReviewViews(); });
        _installedHostState.AutoSize = true;
        _installedHostState.ForeColor = UiLayout.MutedTextColor;
        _installedHostState.BackColor = Color.Transparent;
        _installedHostState.Margin = UiLayout.ScaledPadding(2, 9, 0, 0);
        _installedHostState.Text = "宿主状态：正在检查…";
        var actionRow = CreateActionRow(_previewUninstall, _checkGitHubUpdate, _checkScoopUpdate, _runUninstall, _installedHostState, _refreshInstalledHost);

        _gitHubAsset.Enabled = false;
        _gitHubAsset.SelectedIndexChanged += (_, _) => UpdateButtons();
        _gitHubAsset.Width = UiLayout.Scale(UiLayout.GitHubAssetPreferredWidth);
        _gitHubAsset.DropDownWidth = UiLayout.Scale(560);
        _gitHubAsset.MaximumSize = new Size(UiLayout.Scale(UiLayout.GitHubAssetPreferredWidth), 0);
        StyleButton(_runGitHubUpgrade, UiText.RunGitHubUpgrade, (_, _) => LaunchGitHubUpgrade());
        var gitHubRow = CreateFieldRow(UiText.GitHubAssetLabel, _gitHubAsset, stretchInput: false, _runGitHubUpgrade);

        _gitHubUpgradeHint.Text = "请选择一个应用，然后执行只读 GitHub 更新检查。";
        _gitHubUpgradeHint.AutoSize = true;
        _gitHubUpgradeHint.ForeColor = UiLayout.MutedTextColor;
        _gitHubUpgradeHint.BackColor = Color.Transparent;
        _gitHubUpgradeHint.Margin = UiLayout.ScaledPadding(2, 3, 2, 3);
        _gitHubUpgradeHint.MaximumSize = new Size(UiLayout.Scale(900), 0);

        var top = StackRows(searchRow, actionRow, gitHubRow, _gitHubUpgradeHint);
        top.Dock = DockStyle.Fill;
        FitWrappedLabels(page, 54, _gitHubUpgradeHint);

        _apps.Dock = DockStyle.Fill;
        _apps.View = View.Details;
        _apps.FullRowSelect = true;
        _apps.MultiSelect = false;
        _apps.HideSelection = false;
        _apps.GridLines = true;
        _apps.LabelEdit = false;
        _apps.ShowItemToolTips = true;
        _apps.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _apps.BorderStyle = BorderStyle.FixedSingle;
        _apps.BackColor = UiLayout.PanelBackColor;
        _apps.ForeColor = UiLayout.TextColor;
        _apps.AccessibleName = "已安装软件列表";
        _apps.Columns.Add(UiText.ColumnName, UiLayout.Scale(250), HorizontalAlignment.Left);
        _apps.Columns.Add(UiText.ColumnVersion, UiLayout.Scale(110), HorizontalAlignment.Left);
        _apps.Columns.Add(UiText.ColumnPublisher, UiLayout.Scale(170), HorizontalAlignment.Left);
        _apps.Columns.Add(UiText.ColumnUninstallKind, UiLayout.Scale(120), HorizontalAlignment.Left);
        _apps.SelectedIndexChanged += (_, _) => RenderDetails();
        _apps.Resize += (_, _) => ResizeAppColumns();
        ResizeAppColumns();
        var leftGroup = CreateFillSection(UiText.InstalledListTitle, _apps);

        ConfigureReadOnlyBox(_details, 10f);
        _details.Text = UiText.DetailsPlaceholder;
        _details.AccessibleName = "应用详情";
        var rightGroup = CreateFillSection(UiText.InstalledDetailsTitle, _details);

        var split = new SplitContainer
        {
            Size = UiLayout.ScaledSize(1000, 520),
            Orientation = Orientation.Vertical,
            SplitterWidth = UiLayout.Scale(UiLayout.SplitterWidth),
            BackColor = UiLayout.PageBackColor,
            Dock = DockStyle.Fill,
            Margin = UiLayout.ScaledPadding(0, 8, 0, 0)
        };
        split.SplitterDistance = UiLayout.Scale(500);
        split.Panel1MinSize = UiLayout.Scale(UiLayout.LeftPaneMinWidth);
        split.Panel2MinSize = UiLayout.Scale(UiLayout.RightPaneMinWidth);
        split.Panel1.BackColor = UiLayout.PageBackColor;
        split.Panel2.BackColor = UiLayout.PageBackColor;
        split.Panel1.Padding = UiLayout.ScaledPadding(0, 0, 4, 0);
        split.Panel2.Padding = UiLayout.ScaledPadding(4, 0, 0, 0);
        var splitterWidth = UiLayout.Scale(UiLayout.SplitterWidth);
        var leftMinimum = UiLayout.Scale(UiLayout.LeftPaneMinWidth);
        var rightMinimum = UiLayout.Scale(UiLayout.RightPaneMinWidth);
        var splitInitialized = false;
        split.Resize += (_, _) =>
        {
            if (splitInitialized || split.Width < leftMinimum + rightMinimum + splitterWidth) return;
            split.SplitterDistance = UiLayout.ComputeSplitterDistance(split.Width, leftMinimum, rightMinimum, splitterWidth);
            splitInitialized = true;
        };
        split.Panel1.Controls.Add(leftGroup);
        split.Panel2.Controls.Add(rightGroup);

        root.Controls.Add(top, 0, 0);
        root.Controls.Add(split, 0, 1);
        page.Controls.Add(root);
        return page;
    }

    private TabPage BuildWingetTab()
    {
        var page = CreatePage(UiText.TabWinget);
        var root = FillRoot(4);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _wingetSource.Width = UiLayout.Scale(UiLayout.WingetSourcePreferredWidth);
        _wingetSource.SelectedIndexChanged += (_, _) =>
        {
            // A preview/install intent belongs to the source shown at preview time.
            _wingetPreviewId = null;
            _wingetPreviewVersion = null;
            _wingetPreviewSource = null;
            UpdateButtons();
        };
        StyleButton(_wingetLoadSources, UiText.WingetReloadSources, async (_, _) => await LoadWingetSourcesAsync());
        var sourceRow = CreateFieldRow(UiText.WingetSourceLabel, _wingetSource, stretchInput: false, _wingetLoadSources);

        _wingetQuery.PlaceholderText = "例如：Notepad++";
        StyleButton(_wingetSearch, UiText.WingetSearch, async (_, _) => await WingetSearchAsync());
        var queryRow = CreateFieldRow(UiText.WingetQueryLabel, _wingetQuery, _wingetSearch);
        var sourceHint = CreateWrappedLabel(UiText.WingetSourceHint);
        var sourceContent = StackRows(sourceRow, queryRow, sourceHint);
        root.Controls.Add(CreateSection(UiText.WingetSourceSection, sourceContent), 0, 0);

        _wingetId.PlaceholderText = "例如：Notepad++.Notepad++";
        _wingetId.TextChanged += (_, _) =>
        {
            // A preview belongs to the exact id/version displayed at preview time. Editing the
            // requested id invalidates it; the user must review a new preview before any launch.
            _wingetPreviewId = null;
            _wingetPreviewVersion = null;
            _wingetPreviewSource = null;
            UpdateButtons();
        };
        StyleButton(_wingetPreview, UiText.WingetPreview, async (_, _) => await PreviewWingetAsync());
        var idRow = CreateFieldRow(UiText.WingetExactIdLabel, _wingetId, _wingetPreview);
        StyleButton(_runWinget, "受保护 Winget 安装…", (_, _) => LaunchWinget());
        StyleButton(_wingetUninstall, "受保护 Winget 卸载…", (_, _) => LaunchWingetUninstall());
        var wingetActionRow = CreateActionRow(_runWinget, _wingetUninstall);

        _wingetTargetVersion.Width = UiLayout.Scale(UiLayout.WingetVersionPreferredWidth);
        _wingetTargetVersion.PlaceholderText = "例如：2.0.0（不自动取最新）";
        _wingetTargetVersion.TextChanged += (_, _) => UpdateButtons();
        StyleButton(_wingetUpgrade, "受保护 Winget 升级…", (_, _) => LaunchWingetUpgrade());
        var targetRow = CreateFieldRow(UiText.WingetTargetLabel, _wingetTargetVersion, stretchInput: false, _wingetUpgrade);
        var actionHint = CreateWrappedLabel(UiText.WingetActionHint);
        var actionContent = StackRows(idRow, wingetActionRow, targetRow, actionHint);
        root.Controls.Add(CreateSection(UiText.WingetActionSection, actionContent), 0, 1);

        ConfigureReadOnlyBox(_wingetOutput);
        _wingetOutput.Text =
            "Winget 发现与预览只通过共享核心进行只读查询。可为搜索和预览选择任意已注册源；自定义源、多个安装器及缺少哈希会作为风险展示，而不是一律拒绝。已安装包卸载是按精确 ID 与来源解析已装版本的宿主动作。升级是单独的显式意图，必须输入目标版本（不自动取最新版）；宿主会确认“当前 → 目标”，并在完成后核验 Winget 与新鲜盘点。只有已部署且签名有效的受保护宿主存在时，按钮才会启用，并且只通过 UAC 提交经过校验的高阶意图；本界面从不直接调用 winget install/uninstall/upgrade，也不删除软件。\r\n";
        var evidenceHint = CreateWrappedLabel("以下区域显示安装预览、结构化证据以及只读搜索/来源输出。原始输出只作为证据，不代表已安装状态或执行许可。");
        var evidenceContent = StackRows(evidenceHint, _wingetOutput);
        // This area receives whatever vertical space remains after the fixed action groups. Do not
        // let the rich-text box's preferred height force the group taller than its allocated row.
        evidenceContent.AutoSize = false;
        evidenceContent.AutoSizeMode = AutoSizeMode.GrowOnly;
        evidenceContent.Dock = DockStyle.Fill;
        evidenceContent.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        evidenceContent.RowStyles[1] = new RowStyle(SizeType.Percent, 100f);
        root.Controls.Add(CreateFillSection(UiText.WingetEvidenceSection, evidenceContent), 0, 3);

        FitWrappedLabels(page, 54, sourceHint, actionHint, evidenceHint);
        page.Controls.Add(root);
        return page;
    }

    private TabPage BuildInstallerTab()
    {
        var page = CreatePage(UiText.TabInstaller);
        var root = FillRoot(2);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _url.PlaceholderText = UiText.InstallerUrlPlaceholder;
        var urlRow = CreateFieldRow(UiText.InstallerUrlLabel, _url);

        _sourceKind.DropDownStyle = ComboBoxStyle.DropDownList;
        _sourceKind.Items.AddRange(new object[] { "厂商官网（vendor）", "GitHub（github）" });
        _sourceKind.SelectedIndex = 0;
        _sourceKind.Width = UiLayout.Scale(UiLayout.InstallerSourcePreferredWidth);
        var sourceKindRow = CreateFieldRow(UiText.InstallerSourceKindLabel, _sourceKind, stretchInput: false);

        _expectedSha.PlaceholderText = UiText.InstallerShaPlaceholder;
        var shaRow = CreateFieldRow(UiText.InstallerShaLabel, _expectedSha);
        var fieldContent = StackRows(urlRow, sourceKindRow, shaRow);
        var fieldsSection = CreateSection(UiText.InstallerSourceSection, fieldContent);

        StyleButton(_inspect, UiText.InstallerInspect, async (_, _) => await InspectInstallerAsync());
        StyleButton(_previewInstall, UiText.InstallerPreview, async (_, _) => await PreviewInstallAsync());
        StyleButton(_runInstall, UiText.InstallerRun, (_, _) => LaunchInstall());
        var installActions = CreateActionRow(_inspect, _previewInstall, _runInstall);
        var installHint = CreateWrappedLabel(UiText.InstallerHint);
        var actionContent = StackRows(installActions, installHint);
        var actionSection = CreateSection(UiText.InstallerActionSection, actionContent);
        var top = StackRows(fieldsSection, actionSection);
        top.Dock = DockStyle.Fill;

        ConfigureReadOnlyBox(_installerOutput);
        _installerOutput.Text =
            "“下载并仅检验”只会把 .exe/.msi 下载到普通用户隔离区并读取证据，绝不执行安装程序。预览也不是执行许可。只有发布者签名有效、来源与 URL 匹配，并且受保护宿主重新核验、展示它自己的确认窗口后，才可能安装。\r\n";
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(CreateFillSection(UiText.InstallerEvidenceSection, _installerOutput), 0, 1);
        FitWrappedLabels(page, 54, installHint);
        page.Controls.Add(root);
        return page;
    }

    private TabPage BuildHostInfoTab()
    {
        var page = CreatePage(UiText.TabHost);
        var root = FillRoot(2);
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 26f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 74f));

        ConfigureReadOnlyBox(_hostState);
        _hostState.Text = "正在读取受保护宿主状态…";
        _hostState.AccessibleName = "受保护宿主状态";
        var hostStateGroup = CreateFillSection(UiText.HostStateTitle, _hostState);
        hostStateGroup.Margin = UiLayout.ScaledPadding(0, 0, 0, UiLayout.SectionGap);
        root.Controls.Add(hostStateGroup, 0, 0);

        var inner = new TabControl { Dock = DockStyle.Fill, Font = new Font(UiText.FontFamilyName, 9.5f), Padding = new Point(UiLayout.Scale(14), UiLayout.Scale(6)) };

        var resultsPage = CreatePage(UiText.HostResultsTab);
        var resultsLayout = FillRoot(3);
        resultsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        resultsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        resultsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        StyleButton(_refreshHostResults, UiText.HostRefreshResults, (_, _) => { RefreshHostReadiness(); RefreshHostResultView(); });
        var resultsBar = CreateActionRow(_refreshHostResults);
        var pollingHint = CreateWrappedLabel(UiText.HostResultsPollingHint);
        ConfigureReadOnlyBox(_hostResults);
        _hostResults.Text = UiText.HostResultsPlaceholder;
        _hostResults.AccessibleName = "宿主结果投影与历史";
        resultsLayout.Controls.Add(resultsBar, 0, 0);
        resultsLayout.Controls.Add(pollingHint, 0, 1);
        resultsLayout.Controls.Add(CreateFillSection("最近结果与历史（只读）", _hostResults), 0, 2);
        resultsPage.Controls.Add(resultsLayout);
        FitWrappedLabels(resultsPage, 44, pollingHint);

        var reviewPage = CreatePage(UiText.HostReviewTab);
        var reviewLayout = FillRoot(4);
        for (var i = 0; i < 3; i++) reviewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        reviewLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        StyleButton(_exportAudit, UiText.HostExportAudit, (_, _) => LaunchReviewHost(HostLaunchPolicy.BuildAuditArguments(), "审计导出", expectNewResult: false));
        StyleButton(_listBackups, UiText.HostListBackups, (_, _) => LaunchReviewHost(HostLaunchPolicy.BuildListBackupsArguments(), "备份列表", expectNewResult: false));
        var auditBar = CreateActionRow(_exportAudit, _listBackups);
        _backupChoices.Width = UiLayout.Scale(360);
        _backupChoices.MaximumSize = new Size(UiLayout.Scale(360), 0);
        _backupChoices.SelectedIndexChanged += (_, _) => UpdateButtons();
        StyleButton(_restoreBackup, UiText.HostRestoreBackup, (_, _) => LaunchRestoreBackup());
        var backupRow = CreateFieldRow(UiText.HostBackupLabel, _backupChoices, stretchInput: false, _restoreBackup);
        var reviewHint = CreateWrappedLabel(UiText.HostReviewHint);
        ConfigureReadOnlyBox(_reviewOutput);
        _reviewOutput.Text = UiText.HostReviewPlaceholder;
        _reviewOutput.AccessibleName = "审计与备份显示副本";
        reviewLayout.Controls.Add(auditBar, 0, 0);
        reviewLayout.Controls.Add(backupRow, 0, 1);
        reviewLayout.Controls.Add(reviewHint, 0, 2);
        reviewLayout.Controls.Add(CreateFillSection("审计与备份显示副本（只读）", _reviewOutput), 0, 3);
        reviewPage.Controls.Add(reviewLayout);
        FitWrappedLabels(reviewPage, 54, reviewHint);

        inner.TabPages.Add(resultsPage);
        inner.TabPages.Add(reviewPage);
        root.Controls.Add(inner, 0, 1);
        page.Controls.Add(root);
        return page;
    }

    private AppRecord? SelectedApp => _apps.SelectedItems.Count == 1 ? _apps.SelectedItems[0].Tag as AppRecord : null;

    private void RefreshHostReadiness()
    {
        _host = HostLaunchPolicy.InspectProduction();
        _hostState.Text =
            "受保护执行宿主\r\n" +
            "预期路径：" + HostLaunchPolicy.ProtectedHostExecutable + "\r\n" +
            "签名主体：" + (_host.Signer ?? "未知（签名缺失或无效）") + "\r\n" +
            "是否就绪：" + YesNo(_host.Ready) + "\r\n" + _host.Reason + "\r\n\r\n" +
            "就绪时，本界面的操作按钮只会通过 UAC 提交经过校验的高阶意图；重新发现、确认、执行与核验都由宿主自己完成。\r\n" +
            "运行状态仅根据本地请求/结果投影推断，不是受保护进程或文件锁的实时状态；受保护审计才是权威记录。";
        _installedHostState.Text = _host.Ready ? "宿主状态：已就绪（签名有效）" : "宿主状态：未就绪";
        _installedHostState.ForeColor = _host.Ready ? UiLayout.ReadyTextColor : UiLayout.NotReadyTextColor;
        UpdateButtons();
        RefreshHostResultView();
    }

    private void RefreshHostResultView()
    {
        try
        {
            var store = new HostResultStore();
            var load = store.ReadLatest();
            var history = store.ListRecent(20);
            var view = HostResultPresenter.Build(load, history, _host.Ready, _hostRequestedAt, DateTimeOffset.UtcNow);
            _hostResults.Text = view.Text;
        }
        catch (Exception ex)
        {
            // Polling a corrupt/unavailable user projection must never crash the workbench.
            _hostResults.Text = "宿主结果投影当前不可用：" + ex.GetType().Name;
        }
    }

    private void RefreshReviewViews()
    {
        try
        {
            var audit = _reviewStore.ReadAudit();
            var backups = _reviewStore.ReadBackups();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("用户可写的显示副本——不是权威记录，也不是执行批准");
            sb.AppendLine("受保护审计与备份仍保存在管理员保护的宿主存储中。");
            sb.AppendLine();
            sb.AppendLine("受保护审计视图");
            if (audit.View == null)
                sb.AppendLine("  " + UiText.DescribeReviewUnavailable(audit.Error));
            else
            {
                sb.AppendLine("  生成时间：" + audit.View.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                    + " | 请求上限：" + audit.View.RequestedLimit
                    + " | 已截断：" + YesNo(audit.View.Truncated)
                    + " | 无法解析的行数：" + audit.View.UnreadableLines);
                if (audit.View.Events.Count == 0) sb.AppendLine("  尚无审计事件。");
                foreach (var e in audit.View.Events)
                {
                    var who = e.AttemptId != null && e.AttemptId.Length >= 8 ? e.AttemptId[..8] : "?";
                    var action = e.Kind != null
                        ? UiText.DescribeHostAction(e.Kind)
                        : e.Phase != null
                            ? "阶段：" + e.Phase
                            : e.Status != null
                                ? UiText.DescribeHostStatus(e.Status)
                                : e.Type;
                    var suffix = e.Detail != null ? " | 详情：" + e.Detail : e.Status != null ? " | 状态=" + UiText.DescribeHostStatus(e.Status) : string.Empty;
                    sb.AppendLine($"  {e.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | 事件={e.Type} | 尝试={who} | {action}{suffix}");
                }
            }
            sb.AppendLine();
            sb.AppendLine("受保护备份视图");
            if (backups.View == null)
                sb.AppendLine("  " + UiText.DescribeReviewUnavailable(backups.Error));
            else
            {
                sb.AppendLine("  生成时间：" + backups.View.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                    + " | 备份数：" + backups.View.Backups.Count
                    + " | 无法读取的记录数：" + backups.View.UnreadableRecords);
                if (backups.View.Backups.Count == 0) sb.AppendLine("  尚无备份记录。");
                foreach (var b in backups.View.Backups)
                    sb.AppendLine($"  {b.RecordedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | 类别：{DescribeBackupCategory(b.Category)} | 状态：{DescribeBackupStatus(b.Status)} | 可恢复：{YesNo(b.Restorable)} | {b.DisplayTarget} | ID：{b.Id}");
            }
            _reviewOutput.Text = sb.ToString();

            var selectedId = (_backupChoices.SelectedItem as BackupChoice)?.Entry.Id;
            var choices = (backups.View?.Backups ?? Array.Empty<HostBackupEntryView>()).Select(x => new BackupChoice(x)).ToList();
            var currentIds = string.Join(",", _backupChoices.Items.Cast<BackupChoice>().Select(x => x.Entry.Id));
            var newIds = string.Join(",", choices.Select(x => x.Entry.Id));
            if (currentIds != newIds)
            {
                _backupChoices.BeginUpdate();
                _backupChoices.Items.Clear();
                foreach (var choice in choices) _backupChoices.Items.Add(choice);
                if (selectedId != null)
                    for (var i = 0; i < _backupChoices.Items.Count; i++)
                        if (_backupChoices.Items[i] is BackupChoice c && c.Entry.Id == selectedId) { _backupChoices.SelectedIndex = i; break; }
                _backupChoices.EndUpdate();
            }
            UpdateButtons();
        }
        catch (Exception ex)
        {
            _reviewOutput.Text = "审计/备份显示投影当前不可用：" + ex.GetType().Name;
        }
    }

    private void LaunchReviewHost(string arguments, string kind, bool expectNewResult)
    {
        if (_busy || !_host.Ready) return;
        try
        {
            var info = HostLaunchPolicy.CreateStartInfo(arguments);
            Process.Start(info);
            if (expectNewResult) _hostRequestedAt = DateTimeOffset.UtcNow;
            _status.Text = $"已请求 UAC / 受保护宿主执行“{kind}”。请在该宿主自己的窗口完成确认；本界面只读取显示副本。";
            if (expectNewResult) RefreshHostResultView();
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchRestoreBackup()
    {
        if (_busy || !_host.Ready || _backupChoices.SelectedItem is not BackupChoice choice || !choice.Entry.Restorable) return;
        try { LaunchReviewHost(HostLaunchPolicy.BuildRestoreBackupArguments(choice.Entry.Id), "恢复所选备份", expectNewResult: true); }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private async Task LoadInventoryAsync(bool refresh)
    {
        if (_busy) return;
        SetBusy(true);
        _status.Text = refresh ? "正在重新扫描已安装软件…这可能需要数十秒。" : "正在读取软件盘点快照…";
        try
        {
            var runtime = _runtime ??= await Task.Run(() => AgentRuntime.Create());
            _snapshot = refresh
                ? await Task.Run(() => runtime.Inventory.RefreshAsync())
                : await Task.Run(() => runtime.Inventory.GetAsync(false));
            RenderApps();
            _status.Text = $"只读盘点 | 共 {_snapshot.Count} 个应用 | 扫描时间：{_snapshot.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | 提权扫描：{YesNo(_snapshot.IsElevated)}";
        }
        catch (Exception ex) { _status.Text = "软件清单不可用：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private void RenderApps()
    {
        var previousId = SelectedApp?.Id;
        var needle = _search.Text.Trim();
        var apps = _snapshot?.Apps ?? new List<AppRecord>();
        var filtered = string.IsNullOrEmpty(needle)
            ? apps
            : apps.Where(x => Contains(x.DisplayName, needle) || Contains(x.Publisher, needle) || Contains(x.InstallLocation, needle)).ToList();
        _apps.BeginUpdate();
        try
        {
            _apps.Items.Clear();
            ListViewItem? restore = null;
            foreach (var app in filtered)
            {
                var kind = UiText.DescribeUninstallerKind(app.UninstallerKind);
                var item = new ListViewItem(app.DisplayName)
                {
                    Tag = app,
                    ToolTipText = $"{app.DisplayName}\r\n版本：{app.DisplayVersion ?? UiText.Unknown}\r\n发布者：{app.Publisher ?? UiText.Unknown}\r\n卸载类型：{kind}"
                };
                item.SubItems.Add(app.DisplayVersion ?? UiText.Unknown);
                item.SubItems.Add(app.Publisher ?? UiText.Unknown);
                item.SubItems.Add(kind);
                _apps.Items.Add(item);
                if (previousId != null && string.Equals(app.Id, previousId, StringComparison.Ordinal)) restore = item;
            }
            if (restore != null)
            {
                restore.Selected = true;
                restore.Focused = true;
            }
        }
        finally { _apps.EndUpdate(); }
        RenderDetails();
    }

    private void RenderDetails()
    {
        var app = SelectedApp;
        if (app == null)
        {
            ClearGitHubSelection();
            _details.Text = UiText.DetailsPlaceholder;
            UpdateButtons();
            return;
        }
        if (!string.Equals(_gitHubCheckedAppId, app.Id, StringComparison.Ordinal))
            ClearGitHubSelection();
        var scoopLine = "Scoop 更新检查不可用：Scoop 更新检查服务尚未初始化。";
        if (_runtime != null)
        {
            scoopLine = ScoopUpdateUiPolicy.CanCheck(_runtime.ScoopUpdates, app, _busy, out var scoopReason)
                ? "Scoop 更新检查：" + scoopReason
                : "Scoop 更新检查不可用：" + scoopReason;
        }
        _details.Text = string.Join(Environment.NewLine, new[]
        {
            app.DisplayName, new string('─', Math.Min(80, Math.Max(20, app.DisplayName.Length))),
            "本地盘点 ID：" + app.Id,
            "版本：" + (app.DisplayVersion ?? UiText.Unknown),
            "发布者：" + (app.Publisher ?? UiText.Unknown),
            "安装位置：" + (app.InstallLocation ?? UiText.Unknown),
            "估算大小（KB）：" + app.EstimatedSizeKb,
            "卸载类型：" + UiText.DescribeUninstallerKind(app.UninstallerKind),
            "已登记：" + YesNo(app.IsRegistered) + "    孤立条目：" + YesNo(app.IsOrphaned),
            "受保护：" + YesNo(app.IsProtected) + "    系统组件：" + YesNo(app.SystemComponent),
            "允许卸载：" + YesNo(app.UninstallPossible) + "    可静默卸载：" + YesNo(app.QuietUninstallPossible),
            "注册表路径：" + (app.RegistryPath ?? UiText.Unknown),
            "卸载程序：" + (app.UninstallerFullFilename ?? UiText.Unknown),
            "GitHub 仓库：" + (GitHubUpdateService.TryMapRepository(app, out var repo) ? $"{repo.Owner}/{repo.Repository}（来自明确元数据，不猜测）" : "未映射"),
            scoopLine,
            string.Empty, "仅用于预览；预览计划不是执行许可。受保护卸载必须由宿主重新核验并确认。"
        });
        UpdateButtons();
    }

    private async Task PreviewUninstallAsync()
    {
        if (_busy || SelectedApp is not AppRecord app || _runtime == null) return;
        SetBusy(true);
        _status.Text = "正在生成卸载预览（不会做任何更改）…";
        try
        {
            var plan = await _runtime.Plans.CreateUninstallPlanAsync(new[] { app.Id }, quiet: false);
            _details.Text = FormatPlan(plan);
            _status.Text = "卸载预览已生成，没有启动任何操作。";
        }
        catch (Exception ex) { _status.Text = "预览不可用：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task CheckGitHubUpdateAsync()
    {
        if (_busy || SelectedApp is not AppRecord app || _runtime == null) return;
        if (!GitHubUpdateService.TryMapRepository(app, out var repo))
        {
            ClearGitHubSelection();
            _status.Text = "GitHub 更新检查不可用：该应用的元数据没有明确映射到 GitHub 仓库根。";
            return;
        }
        ClearGitHubSelection();
        SetBusy(true);
        _status.Text = $"正在检查 GitHub 发布（{repo.Owner}/{repo.Repository}，只读）…";
        try
        {
            var result = await _runtime.GitHubUpdates.CheckAsync(app);
            if (!string.Equals(SelectedApp?.Id, app.Id, StringComparison.Ordinal))
            {
                _status.Text = "GitHub 更新检查针对先前选择的应用完成；过期结果已丢弃，没有更改任何内容。";
                return;
            }
            _gitHubCheckedAppId = app.Id;
            _gitHubUpdateResult = result;
            PopulateGitHubAssets(result);
            _details.Text = FormatGitHubUpdate(app, result);
            _status.Text = result.Status switch
            {
                GitHubUpdateStatus.UpdateAvailable => $"GitHub 更新检查：{repo.Owner}/{repo.Repository} 报告了更新的发布标签。没有下载或升级任何内容。",
                GitHubUpdateStatus.UpToDate => "GitHub 更新检查：已安装版本等于或新于最新稳定发布标签。没有更改任何内容。",
                _ => "GitHub 更新检查返回“未知”。没有下载或升级任何内容。"
            };
        }
        catch (Exception ex)
        {
            _details.Text = "GitHub 发布更新检查 — 只读\r\n\r\n更新检查不可用：" + ex.Message + "\r\n没有下载或升级任何内容。";
            _status.Text = "GitHub 更新检查不可用。没有更改任何内容。";
        }
        finally { SetBusy(false); }
    }

    private void CheckScoopUpdate()
    {
        if (_busy || SelectedApp is not AppRecord app || _runtime == null) return;
        if (!ScoopUpdateUiPolicy.CanCheck(_runtime.ScoopUpdates, app, _busy, out var reason))
        {
            _status.Text = "Scoop 更新检查不可用：" + reason;
            return;
        }
        _status.Text = "正在读取本地 Scoop 元数据（只读）…";
        try
        {
            var result = _runtime.ScoopUpdates.Check(app);
            if (!string.Equals(SelectedApp?.Id, app.Id, StringComparison.Ordinal))
            {
                _status.Text = "Scoop 更新检查针对先前选择的应用完成；过期结果已丢弃，没有更改任何内容。";
                return;
            }
            _details.Text = FormatScoopUpdate(app, result);
            _status.Text = result.Status switch
            {
                ScoopUpdateStatus.UpdateAvailable => "Scoop 更新检查：本地桶清单报告的版本高于已安装版本。没有运行 scoop 命令，也没有下载或升级任何内容。",
                ScoopUpdateStatus.UpToDate => "Scoop 更新检查：已安装版本等于或新于本地桶清单版本。没有更改任何内容。",
                _ => "Scoop 更新检查返回“未知”。没有下载或升级任何内容。"
            };
        }
        catch (Exception ex)
        {
            _details.Text = "Scoop 更新检查 — 只读本地证据\r\n\r\nScoop 更新检查不可用：" + ex.Message + "\r\n没有运行 scoop 命令，也没有下载或升级任何内容。";
            _status.Text = "Scoop 更新检查不可用。没有更改任何内容。";
        }
    }

    private void ClearGitHubSelection()
    {
        _gitHubCheckedAppId = null;
        _gitHubUpdateResult = null;
        _gitHubAsset.BeginUpdate();
        try
        {
            _gitHubAsset.Items.Clear();
            _gitHubAsset.SelectedIndex = -1;
        }
        finally { _gitHubAsset.EndUpdate(); }
        _gitHubAsset.Enabled = false;
        _runGitHubUpgrade.Enabled = false;
        _gitHubUpgradeHint.Text = "请选择一个应用，然后执行只读 GitHub 更新检查。";
    }

    private void PopulateGitHubAssets(GitHubUpdateResult result)
    {
        _gitHubAsset.BeginUpdate();
        try
        {
            _gitHubAsset.Items.Clear();
            _gitHubAsset.SelectedIndex = -1;
            if (result.Status != GitHubUpdateStatus.UpdateAvailable)
                return;
            foreach (var asset in result.Assets)
                _gitHubAsset.Items.Add(asset.Name);
            var preferred = result.Assets.FirstOrDefault(x =>
                x.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
                || x.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (preferred != null)
                _gitHubAsset.SelectedItem = preferred.Name;
            else if (_gitHubAsset.Items.Count > 0)
                _gitHubAsset.SelectedIndex = 0;
        }
        finally { _gitHubAsset.EndUpdate(); }
    }

    private void LaunchGitHubUpgrade()
    {
        if (_busy || !_host.Ready || SelectedApp is not AppRecord app) return;
        if (!GitHubUpgradeSelection.TryBuildArguments(app, _gitHubCheckedAppId, _gitHubUpdateResult, _gitHubAsset.SelectedItem as string, out var arguments, out var reason))
        {
            _status.Text = "GitHub 升级当前不可用：" + reason;
            UpdateButtons();
            return;
        }
        try { LaunchCheckedHost(arguments, "GitHub 升级"); }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private string CurrentWingetSource() => _wingetSource.SelectedItem?.ToString() ?? "winget";

    private string SelectedSourceKind() => _sourceKind.SelectedIndex == 1 ? "github" : "vendor";

    private async Task LoadWingetSourcesAsync()
    {
        if (_busy || _runtime == null) return;
        SetBusy(true);
        try
        {
            var output = await _runtime.Winget.ListSourcesAsync();
            var names = output.ExitCode == 0 ? WingetSourceListParser.ParseNames(output.Combined) : Array.Empty<string>();
            var previous = _wingetSource.SelectedItem?.ToString();
            _wingetSource.BeginUpdate();
            try
            {
                _wingetSource.Items.Clear();
                foreach (var name in names) _wingetSource.Items.Add(name);
                if (_wingetSource.Items.Count == 0) _wingetSource.Items.Add("winget");
                var target = previous != null && names.Contains(previous, StringComparer.OrdinalIgnoreCase) ? previous : names.FirstOrDefault(x => x.Equals("winget", StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault() ?? "winget";
                _wingetSource.SelectedItem = _wingetSource.Items.Cast<string>().First(x => x.Equals(target, StringComparison.OrdinalIgnoreCase));
            }
            finally { _wingetSource.EndUpdate(); }
            _wingetPreviewId = null; _wingetPreviewVersion = null; _wingetPreviewSource = null;
            if (output.ExitCode != 0 || names.Count == 0)
            {
                _wingetOutput.Text = "无法加载已注册的 Winget 源（只读源列表读取失败，或没有返回任何源）。目前只显示默认名称“winget”；无法搜索或预览其他源。\r\n\r\n" + Clip(output.Combined, 12000);
                _status.Text = "Winget 源列表不可用；没有做任何更改。";
            }
            else
            {
                _status.Text = $"已加载 {names.Count} 个已注册 Winget 源（只读）。预览中会展示源元数据；自定义源的风险由用户确认。";
            }
        }
        catch (Exception ex)
        {
            if (_wingetSource.Items.Count == 0) _wingetSource.Items.Add("winget");
            _wingetSource.SelectedIndex = 0;
            _status.Text = "Winget 源列表不可用：" + ex.Message;
        }
        finally { SetBusy(false); }
    }

    private async Task WingetSearchAsync()
    {
        if (_busy || _runtime == null) return;
        SetBusy(true);
        _wingetOutput.Text = "正在搜索 Winget（只读）…";
        try
        {
            var source = CurrentWingetSource();
            var output = await _runtime.Winget.SearchAsync(_wingetQuery.Text, source);
            _wingetOutput.Text = $"Winget 只读搜索 | 源={source} | 退出码={output.ExitCode}\r\n\r\n{Clip(output.Combined, 200000)}\r\n\r\n原始输出只是证据，不等于已解析的安装状态。";
            _status.Text = "Winget 搜索完成（只读）。";
        }
        catch (Exception ex) { _wingetOutput.Text = "Winget 搜索不可用：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task PreviewWingetAsync()
    {
        if (_busy || _runtime == null) return;
        _wingetPreviewId = null;
        _wingetPreviewVersion = null;
        _wingetPreviewSource = null;
        var source = CurrentWingetSource();
        SetBusy(true);
        _wingetOutput.Text = $"正在从已注册源“{source}”生成 Winget 安装预览（不会做任何更改）…";
        try
        {
            var plan = await _runtime.Plans.CreateWingetInstallPlanAsync(_wingetId.Text.Trim(), source, null, null, false);
            var payload = System.Text.Json.JsonSerializer.Deserialize<WingetInstallPayload>(plan.Payload, JsonDefaults.Options);
            var exactVersion = payload?.Version ?? payload?.DisplayVersion;
            if (plan.Kind == PlanKinds.WingetInstall && payload != null
                && HostLaunchPolicy.TryBuildWingetInstallArguments(payload.PackageId, exactVersion, source, out _))
            {
                string? structured = null;
                try
                {
                    var show = await _runtime.Winget.ShowExactAsync(payload.PackageId, source, exactVersion!);
                    var sourceOutput = await _runtime.Winget.GetSourceAsync(source);
                    if (show.ExitCode == 0 && WingetShowParser.TryParse(show.StdOut, payload.PackageId, exactVersion!, out var evidence, out _) && evidence != null)
                    {
                        var sourceInfo = sourceOutput.ExitCode == 0 ? WingetSourceParser.Parse(sourceOutput.StdOut, source) : null;
                        structured = FormatWingetEvidence(source, sourceInfo, evidence);
                    }
                }
                catch (Exception) { }
                _wingetPreviewId = payload.PackageId;
                _wingetPreviewVersion = exactVersion;
                _wingetPreviewSource = source;
                _wingetOutput.Text = FormatPlan(plan)
                    + "\r\n\r\n" + (structured ?? "结构化 Manifest/源证据不可用；上方原始预览行是唯一证据。宿主重新核验后可以继续执行，但此处可见的风险可能较少。")
                    + "\r\n\r\n已取得用于受保护执行的精确包 ID、版本与源。没有执行任何内容。启动按钮要求已部署且签名有效的宿主，并且只通过 UAC 提交经过校验的高阶意图；宿主会重新获取源/Manifest 证据并展示它自己的确认窗口。";
                _status.Text = "Winget 预览已生成，包含精确证据。没有启动任何操作。";
            }
            else
            {
                _wingetOutput.Text = FormatPlan(plan) + "\r\n\r\n仅预览。受保护安装保持禁用，因为预览没有确定有效的精确包 ID、版本与源。上方仍可请求卸载已安装的精确包；宿主会确认并核验。";
                _status.Text = "Winget 预览已生成，但没有可执行的精确版本定位。没有启动任何操作。";
            }
        }
        catch (Exception ex) { _wingetOutput.Text = "Winget 预览不可用：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task InspectInstallerAsync()
    {
        if (_busy || _runtime == null) return;
        _inspected = null; _inspectedUri = null;
        SetBusy(true);
        _installerOutput.Text = "正在下载到普通用户隔离区并进行检验，不会执行任何内容…";
        try
        {
            var urlText = _url.Text.Trim();
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri)) throw new InvalidOperationException("请输入绝对的 HTTPS 安装包 URL。");
            var artifact = await _runtime.Installers.InspectAsync(url: urlText, localPath: null, sourceKind: SelectedSourceKind(), expectedSha256: EmptyToNull(_expectedSha.Text));
            _inspected = artifact; _inspectedUri = uri;
            _installerOutput.Text = FormatArtifact(artifact) + "\r\n\r\n未执行。检验只写入隔离区和证据；预览与受保护安装是分开的步骤。";
            _status.Text = "安装包已检验；没有执行任何内容。";
        }
        catch (Exception ex) { _installerOutput.Text = "检验不可用：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task PreviewInstallAsync()
    {
        if (_busy || _runtime == null || _inspected == null) return;
        SetBusy(true);
        try
        {
            var plan = await _runtime.Plans.CreateFileInstallPlanAsync(_inspected.Id, null, allowUnsigned: false);
            _installerOutput.Text = FormatPlan(plan) + "\r\n\r\n这只是预览，不是执行许可。只有有效签名、匹配来源与受保护宿主确认后才可能安装。";
            _status.Text = "文件安装预览已生成。没有启动任何操作。";
        }
        catch (Exception ex) { _installerOutput.Text = "安装预览不可用：" + ex.Message; }
        finally { SetBusy(false); }
    }

    private void LaunchUninstall()
    {
        if (_busy || !_host.Ready || SelectedApp is not AppRecord app || app.IsProtected || app.SystemComponent || !app.UninstallPossible) return;
        try { LaunchCheckedHost(HostLaunchPolicy.BuildUninstallArguments(app.Id), "卸载"); }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchInstall()
    {
        if (_busy || !_host.Ready || _inspected == null || _inspectedUri == null || _inspected.SignatureStatus != "valid") return;
        try
        {
            var args = HostLaunchPolicy.BuildInstallArguments(_inspectedUri, _inspected.SourceKind, _inspected.Sha256);
            LaunchCheckedHost(args, "安装");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchWinget()
    {
        if (_busy || !_host.Ready || _wingetPreviewId == null || _wingetPreviewVersion == null || _wingetPreviewSource == null) return;
        try
        {
            var args = HostLaunchPolicy.BuildWingetInstallArguments(_wingetPreviewId, _wingetPreviewVersion, _wingetPreviewSource);
            LaunchCheckedHost(args, "Winget 安装");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchWingetUninstall()
    {
        if (_busy || !_host.Ready) return;
        try
        {
            var args = HostLaunchPolicy.BuildWingetUninstallArguments(_wingetId.Text.Trim(), CurrentWingetSource());
            LaunchCheckedHost(args, "Winget 卸载");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchWingetUpgrade()
    {
        if (_busy || !_host.Ready) return;
        try
        {
            var args = HostLaunchPolicy.BuildWingetUpgradeArguments(_wingetId.Text.Trim(), CurrentWingetSource(), _wingetTargetVersion.Text.Trim());
            LaunchCheckedHost(args, "Winget 升级");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchCheckedHost(string arguments, string kind)
    {
        var info = HostLaunchPolicy.CreateStartInfo(arguments);
        Process.Start(info);
        _hostRequestedAt = DateTimeOffset.UtcNow;
        RefreshHostResultView();
        _status.Text = $"已通过 UAC 提交受保护宿主意图（{kind}）。请在宿主自己的确认窗口完成操作；本界面不是执行器。";
    }

    private void ShowLaunchError(Exception ex)
    {
        if (ex is Win32Exception win && win.NativeErrorCode == 1223)
            _status.Text = "UAC 已取消，没有启动任何操作。";
        else
            _status.Text = "受保护宿主未启动：" + ex.Message;
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        _refresh.Enabled = !value;
        _refreshInstalledHost.Enabled = !value;
        _refreshHostResults.Enabled = !value;
        _wingetSearch.Enabled = !value;
        _wingetPreview.Enabled = !value;
        _inspect.Enabled = !value;
        _previewInstall.Enabled = !value;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var app = SelectedApp;
        var canUninstall = !_busy && app != null && app.UninstallPossible && !app.IsProtected && !app.SystemComponent;
        _previewUninstall.Enabled = canUninstall;
        _checkGitHubUpdate.Enabled = !_busy && app != null && GitHubUpdateService.TryMapRepository(app, out _);
        _checkScoopUpdate.Enabled = ScoopUpdateUiPolicy.CanCheck(_runtime?.ScoopUpdates, app, _busy, out _);
        _runUninstall.Enabled = canUninstall && _host.Ready;
        var gitHubReason = string.Empty;
        var gitHubEligible = app != null
            && GitHubUpgradeSelection.TryBuildArguments(app, _gitHubCheckedAppId, _gitHubUpdateResult,
                _gitHubAsset.SelectedItem as string, out _, out gitHubReason);
        var gitHubCheckApplies = app != null && _gitHubUpdateResult != null
            && string.Equals(_gitHubCheckedAppId, app.Id, StringComparison.Ordinal);
        _gitHubAsset.Enabled = !_busy && gitHubCheckApplies
            && _gitHubUpdateResult!.Status == GitHubUpdateStatus.UpdateAvailable
            && _gitHubAsset.Items.Count > 0;
        var canHostGitHubUpgrade = !_busy && _host.Ready && gitHubEligible;
        _runGitHubUpgrade.Enabled = canHostGitHubUpgrade;
        _runGitHubUpgrade.Text = !_host.Ready
            ? "受保护宿主未部署"
            : canHostGitHubUpgrade ? UiText.RunGitHubUpgrade : "暂不可升级";
        _gitHubUpgradeHint.Text = app == null
            ? "请选择一个应用，然后执行只读 GitHub 更新检查。"
            : !gitHubEligible
                ? gitHubReason
                : !_host.Ready
                    ? "受保护宿主尚未就绪：" + _host.Reason + " 部署有效签名的宿主后：" + gitHubReason
                    : gitHubReason;
        _previewInstall.Enabled = !_busy && _inspected != null;
        var canHostInstall = !_busy && _host.Ready && _inspected != null && _inspectedUri != null
            && _inspected.SignatureStatus == "valid" && _inspected.SourceKind is "github" or "vendor";
        _runInstall.Enabled = canHostInstall;
        var canHostWinget = !_busy && _host.Ready && _wingetPreviewId != null && _wingetPreviewVersion != null && _wingetPreviewSource != null
            && HostLaunchPolicy.TryBuildWingetInstallArguments(_wingetPreviewId, _wingetPreviewVersion, _wingetPreviewSource, out _);
        _runWinget.Enabled = canHostWinget;
        var canHostWingetUninstall = !_busy && _host.Ready
            && HostLaunchPolicy.TryBuildWingetUninstallArguments(_wingetId.Text.Trim(), CurrentWingetSource(), out _);
        _wingetUninstall.Enabled = canHostWingetUninstall;
        var canHostWingetUpgrade = !_busy && _host.Ready
            && HostLaunchPolicy.TryBuildWingetUpgradeArguments(_wingetId.Text.Trim(), CurrentWingetSource(), _wingetTargetVersion.Text.Trim(), out _);
        _wingetUpgrade.Enabled = canHostWingetUpgrade;
        _wingetSource.Enabled = !_busy;
        _wingetLoadSources.Enabled = !_busy;
        _refreshInstalledHost.Enabled = !_busy;
        _refreshHostResults.Enabled = !_busy;
        _installedHostState.Text = _host.Ready ? "宿主状态：已就绪（签名有效）" : "宿主状态：未就绪";
        _installedHostState.ForeColor = _host.Ready ? UiLayout.ReadyTextColor : UiLayout.NotReadyTextColor;
        _runUninstall.Text = _host.Ready ? UiText.RunUninstall : "受保护宿主未部署";
        _runInstall.Text = _host.Ready ? UiText.InstallerRun : "受保护宿主未部署";
        _runWinget.Text = !_host.Ready
            ? "受保护宿主未部署"
            : canHostWinget ? "受保护 Winget 安装…" : "请先生成精确 Winget 版本预览";
        _wingetUninstall.Text = !_host.Ready
            ? "受保护宿主未部署"
            : canHostWingetUninstall ? "受保护 Winget 卸载…" : "请输入精确 Winget 包 ID";
        _wingetUpgrade.Text = !_host.Ready
            ? "受保护宿主未部署"
            : canHostWingetUpgrade ? "受保护 Winget 升级…" : "请输入精确包 ID 与显式目标版本";
        var canReview = !_busy && _host.Ready;
        _exportAudit.Enabled = canReview;
        _listBackups.Enabled = canReview;
        _backupChoices.Enabled = canReview;
        _restoreBackup.Enabled = canReview && _backupChoices.SelectedItem is BackupChoice choice && choice.Entry.Restorable;
    }

    private static string DescribeBackupCategory(string category) => category switch
    {
        "File" => "文件",
        "Directory" => "目录",
        "RegistryKey" => "注册表项",
        "RegistryValue" => "注册表值",
        _ => category
    };

    private static string DescribeBackupStatus(string status) => status switch
    {
        "quarantined" => "已隔离（quarantined）",
        "restored" => "已恢复（restored）",
        _ => status
    };

    private sealed class BackupChoice
    {
        public BackupChoice(HostBackupEntryView entry) => Entry = entry;
        public HostBackupEntryView Entry { get; }
        public override string ToString()
        {
            var target = Entry.DisplayTarget.Length > 72 ? Entry.DisplayTarget[..71] + "…" : Entry.DisplayTarget;
            return DescribeBackupCategory(Entry.Category) + " | " + DescribeBackupStatus(Entry.Status) + (Entry.Restorable ? " | 可恢复" : " | 不可恢复") + " | " + target + " | " + Entry.Id[..8];
        }
    }

    private static string YesNo(bool value) => value ? UiText.Yes : UiText.No;

    private static string FormatPlan(ActionPlan plan) => UiText.FormatPlanText(plan);

    private static string FormatArtifact(InstallerArtifact a) => string.Join(Environment.NewLine, new[]
    {
        "隔离区中的安装包证据 — 尚未执行",
        "隔离区 ID：" + a.Id,
        "文件名：" + a.FileName,
        "大小（字节）：" + a.SizeBytes,
        "来源类型：" + UiText.DescribeSourceKind(a.SourceKind),
        "来源 URL：" + a.SourceUrl,
        "最终 URL：" + (a.FinalUrl ?? "（无重定向）"),
        "实际 SHA256：" + a.Sha256,
        "预期哈希：" + (a.ExpectedSha256 ?? "（未固定）"),
        "Authenticode 签名：" + UiText.DescribeSignatureStatus(a.SignatureStatus),
        "签名主体：" + (a.SignerSubject ?? UiText.Unknown),
        "公司 / 产品：" + (a.CompanyName ?? UiText.Unknown) + " / " + (a.ProductName ?? UiText.Unknown),
        "信任结论：" + UiText.DescribeTrustDecision(a.TrustDecision),
        "信任说明（共享核心原始证据）：", string.Join(Environment.NewLine, a.TrustReasons.Select(x => "  - " + x))
    });

    private static string FormatGitHubUpdate(AppRecord app, GitHubUpdateResult result)
    {
        var lines = new List<string>
        {
            "GitHub 发布更新检查 — 只读证据",
            "没有下载、安装、升级或清理任何内容。",
            string.Empty,
            "应用：" + app.DisplayName,
            "已安装版本：" + (result.InstalledVersion ?? app.DisplayVersion ?? UiText.Unknown),
            "仓库：" + (result.Repository != null ? result.Repository.Owner + "/" + result.Repository.Repository : "未映射"),
            "状态：" + UiText.DescribeGitHubStatus(result.Status),
            "原因：" + UiText.DescribeGitHubReason(result.Status, result.Reason)
        };
        if (result.LatestVersion != null) lines.Add("最新发布标签：" + result.LatestVersion);
        if (!string.IsNullOrWhiteSpace(result.ReleaseName)) lines.Add("发布名称：" + result.ReleaseName);
        if (result.PublishedAtUtc != null) lines.Add("发布时间（UTC）：" + result.PublishedAtUtc.Value.ToString("yyyy-MM-dd HH:mm:ss"));
        if (!string.IsNullOrWhiteSpace(result.ReleaseUrl)) lines.Add("发布页面：" + result.ReleaseUrl);
        if (result.IsPrerelease == true) lines.Add("该发布被标记为预发布，不据此得出稳定版更新结论。");
        if (result.IsDraft == true) lines.Add("该发布被标记为草稿，不据此得出更新结论。");
        lines.Add(string.Empty);
        lines.Add($"GitHub 报告的发布资产（共 {result.Assets.Count} 个）— 此处仅为证据；本应用尚未下载或验证这些资产：");
        if (result.Assets.Count == 0) lines.Add("  （未报告任何资产）");
        foreach (var asset in result.Assets)
        {
            lines.Add($"  - {asset.Name}（{asset.Size} 字节）");
            lines.Add("    GitHub 摘要：" + (asset.DigestSha256 ?? "未报告 — 宿主必须自行核对实际 SHA256 与有效签名"));
            lines.Add("    " + asset.DownloadUrl);
        }
        lines.Add(string.Empty);
        lines.Add("这是使用 GitHub 公共 API 的只读更新检查，不带任何凭据。它不能证明已安装应用来自该仓库，也不验证发布二进制文件，更不会产生执行许可。");
        lines.Add(string.Empty);
        lines.Add("受保护升级（仅当条件满足时，界面才提交经校验的升级意图）");
        lines.Add("请在上方选择一个 .msi/.exe 发布资产。受保护宿主会重新查询此发布，下载到受保护暂存区，核对 GitHub 摘要（若已报告）以及实际 SHA256/有效签名，并展示它自己的确认窗口。本界面从不下载或执行该资产。");
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatScoopUpdate(AppRecord app, ScoopUpdateResult result)
    {
        var lines = new List<string>
        {
            "Scoop 更新检查 — 只读本地证据",
            "没有启动 scoop 命令、PowerShell、下载、安装、升级或清理；只读取了 Scoop 文件。",
            string.Empty,
            "应用：" + app.DisplayName,
            "安装位置：" + (app.InstallLocation ?? "（未记录）"),
            "Scoop 应用：" + (result.AppName ?? "未映射"),
            "Scoop 根目录：" + (result.ScoopRoot ?? "不可用"),
            "桶（Bucket）：" + (result.Bucket ?? "未解析"),
            "已安装版本：" + (result.InstalledVersion ?? UiText.Unknown),
            "可用版本：" + (result.AvailableVersion ?? UiText.Unknown),
            "状态：" + UiText.DescribeScoopStatus(result.Status),
            "原因：" + UiText.DescribeScoopReason(result.Status, result.Reason, result.InstalledVersion, result.AvailableVersion, result.Bucket),
            "已安装元数据文件：" + (result.InstalledManifestPath ?? "（未找到）"),
            "可用清单文件：" + (result.AvailableManifestPath ?? "（未找到）"),
            string.Empty,
            "应用映射只来自位于 <Scoop 根目录>\\apps\\<应用名> 的安装位置，绝不根据显示名称猜测。桶清单按精确应用名匹配；存在多个桶歧义、版本冲突或元数据无法读取时返回“未知”。此检查不验证升级包，也不产生任何升级许可。"
        };
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatWingetEvidence(string requestedSource, WingetSourceInfo? source, WingetPackageEvidence evidence)
    {
        var lines = new List<string>
        {
            "Winget 结构化证据 — 只读，不是执行许可",
            "请求的已注册源：" + requestedSource,
            $"包名：{evidence.Name} [{evidence.Id}]  版本 {evidence.Version}",
            "发布者：" + evidence.Publisher,
            "Manifest 安装器条目数：" + evidence.Installers.Count
        };
        if (source == null)
            lines.Add("源元数据：不可用（源列表读取失败）；宿主必须在展示自己的确认窗口前重新核验。");
        else
        {
            lines.Add($"Winget 报告的源元数据：名称={source.Name}；类型={source.Type}；参数={source.Argument}");
            lines.Add("源数据/标识：" + (source.Data ?? "（无）") + " / " + (source.Identifier ?? "（无）"));
            lines.Add("源信任元数据：" + (source.TrustLevel ?? "（未报告）") + (source.IsOfficialMicrosoftStable ? " — 与 Microsoft 官方稳定源元数据匹配" : " — 未独立验证；自定义/第三方源存在风险"));
        }
        for (var i = 0; i < evidence.Installers.Count; i++)
        {
            var item = evidence.Installers[i];
            lines.Add($"  安装器 #{i + 1}：类型={item.Type}；架构={item.Architecture ?? "未指定"}；作用域={item.Scope ?? "未指定"}；区域设置={item.Locale ?? "未指定"}");
            lines.Add("    URL：" + item.Url);
            lines.Add("    SHA256：" + (item.Sha256 ?? "缺失 — Manifest 未提供哈希；完整性依赖来源、TLS 与 Winget 信任策略"));
        }
        if (!evidence.Installers.Any(x => x.Sha256 == null) && evidence.Installers.Count > 0)
            lines.Add("哈希：显示的是 Manifest 提供的值；本界面不下载，也不独立验证安装器。");
        else
            lines.Add("风险：一个或多个安装器缺少 Manifest SHA256；这里明确展示供你知情决策，而不是一律拒绝。");
        if (evidence.Installers.Count > 1)
            lines.Add("风险：存在多个安装器；Winget 会选择其平台默认安装器。宿主不会传递 installer-index/architecture/scope 等参数；实际选中的安装器可能不同。");
        lines.Add("受保护宿主会在展示自己的确认窗口前重新获取源/Manifest 证据，并在执行前再次复核。");
        return string.Join(Environment.NewLine, lines);
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "\r\n… 显示内容已截断 …";
    private static string? EmptyToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static bool Contains(string? value, string needle) => value?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
}
