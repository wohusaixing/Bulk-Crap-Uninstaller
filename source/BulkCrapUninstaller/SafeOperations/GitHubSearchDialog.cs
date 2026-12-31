/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using BCU_agent;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Original-BCU owned read-only GitHub repository search dialog. Network access goes exclusively
/// through <see cref="GitHubRepositorySearchService"/> (Octokit.NET in production); opening is
/// limited to canonical https://github.com/owner/repo addresses rebuilt from validated fields.
/// No download, install, upgrade, repository guessing, browser automation or gh invocation exists.
/// </summary>
public sealed class GitHubSearchDialog : Form
{
    private const string DialogTitle = "GitHub 仓库搜索（只读）";
    private const string NoSelectionDetails =
        "尚未选择仓库。请先搜索并选中一条结果，这里会完整显示仓库的完整名、描述、URL、语言、Stars 与最近更新时间（只读）。";

    private const string InitialStatus =
        "尚未搜索。打开本对话框不会联网，也不会自动发起任何网络请求；点击“搜索（只读）”或在关键词输入框按 Enter 后，才会通过 Octokit.NET 发起只读查询。";

    private readonly GitHubRepositorySearchService _service;
    private readonly Action<Uri> _openRepository;
    private readonly Action<string> _copyToClipboard;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private readonly Label _titleLabel = new();
    private readonly Label _subtitleLabel = new();
    private readonly TextBox _query = new QueryTextBox();
    private readonly ComboBox _maxResults = new();
    private readonly Button _search = new();
    private readonly Label _statusLabel = new();
    private readonly ListView _results = new();
    private readonly RichTextBox _details = new DetailsTextBox();
    private readonly Button _openButton = new();
    private readonly Button _copyButton = new();
    private readonly Button _closeButton = new();

    private TableLayoutPanel _root = null!;
    private bool _busy;
    private bool _closed;
    private bool _resourcesDisposed;

    public GitHubSearchDialog()
        : this(new GitHubRepositorySearchService(), null, null)
    {
    }

    /// <summary>Convenience seam for tests and future hosts that already hold a search gateway.</summary>
    public GitHubSearchDialog(
        IGitHubRepositorySearchGateway gateway,
        Action<Uri>? openRepository = null,
        Action<string>? copyToClipboard = null)
        : this(new GitHubRepositorySearchService(gateway ?? throw new ArgumentNullException(nameof(gateway))),
            openRepository, copyToClipboard)
    {
    }

    /// <summary>
    /// Dependency-injected constructor. Tests inject a fake-gateway-backed service and delegates so
    /// no real network, browser or clipboard access happens. Constructing the dialog performs no search.
    /// </summary>
    public GitHubSearchDialog(
        GitHubRepositorySearchService service,
        Action<Uri>? openRepository = null,
        Action<string>? copyToClipboard = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _openRepository = openRepository ?? DefaultOpenRepository;
        _copyToClipboard = copyToClipboard ?? DefaultCopyToClipboard;
        BuildUi();
        UpdateControlStates();
    }

    private static void DefaultOpenRepository(Uri uri)
    {
        if (!GitHubSearchUiSupport.TryValidateCanonicalRepositoryUri(uri, out var canonical))
            throw new InvalidOperationException("只允许打开规范的 https://github.com/<owner>/<repo> 仓库地址。");
        using var process = Process.Start(new ProcessStartInfo(canonical.AbsoluteUri) { UseShellExecute = true });
    }

    private static void DefaultCopyToClipboard(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !GitHubSearchUiSupport.TryValidateCanonicalRepositoryUri(uri, out var canonical))
            throw new InvalidOperationException("只允许复制规范的 https://github.com/<owner>/<repo> 仓库地址。");
        Clipboard.SetText(canonical.AbsoluteUri);
    }

    private bool CanTouchControls => !_closed && !IsDisposed && !Disposing;

    private bool HasLiveHandle => CanTouchControls && IsHandleCreated;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closed = true;
        CancelPendingSearch();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closed = true;
        CancelPendingSearch();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        _closed = true;
        CancelPendingSearch();
        if (disposing && !_resourcesDisposed)
        {
            _resourcesDisposed = true;
            try { _lifetimeCts.Dispose(); }
            catch (ObjectDisposedException) { }
        }
        base.Dispose(disposing);
    }

    private void CancelPendingSearch()
    {
        try { _lifetimeCts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // ---------- UI construction ----------

    private void BuildUi()
    {
        SuspendLayout();
        Text = DialogTitle;
        // Every fixed dimension is scaled explicitly from logical 96-DPI units by
        // OriginalDialogLayout. AutoScaleMode.None avoids a second partial autoscale at 200% DPI.
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = true;
        BackColor = SystemColors.Control;
        ForeColor = SystemColors.ControlText;
        ClientSize = OriginalDialogLayout.ScaledSize(840, 640);
        MinimumSize = OriginalDialogLayout.ScaledSize(760, 560);
        AccessibleName = "GitHub 仓库搜索（只读）对话框";

        _root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = OriginalDialogLayout.ScaledPadding(12, 10, 12, 10),
            Margin = new Padding(0),
            BackColor = SystemColors.Control
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (var row = 0; row < 8; row++)
        {
            _root.RowStyles.Add(row == 5
                ? new RowStyle(SizeType.Percent, 56f)
                : row == 6
                    ? new RowStyle(SizeType.Percent, 44f)
                    : new RowStyle(SizeType.AutoSize));
        }

        _titleLabel.AutoSize = true;
        _titleLabel.Font = new Font(Font.FontFamily, 11.5f, FontStyle.Bold);
        _titleLabel.BackColor = Color.Transparent;
        _titleLabel.ForeColor = SystemColors.ControlText;
        _titleLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _titleLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 0, 2, 2);
        _titleLabel.Text = "GitHub 仓库搜索（只读，由 Octokit.NET 官方 SDK 提供）";
        _titleLabel.AccessibleName = "GitHub 仓库搜索标题";

        _subtitleLabel.AutoSize = true;
        _subtitleLabel.BackColor = Color.Transparent;
        _subtitleLabel.ForeColor = SystemColors.ControlText;
        _subtitleLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _subtitleLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 0, 2, 8);
        _subtitleLabel.Text =
            "只读查询 GitHub 公开仓库元数据；不下载、不安装、不自动升级。打开或复制仅作用于所选仓库的规范地址。";
        _subtitleLabel.AccessibleName = "GitHub 仓库搜索只读说明";

        _root.Controls.Add(_titleLabel, 0, 0);
        _root.Controls.Add(_subtitleLabel, 0, 1);
        _root.Controls.Add(BuildQueryRow(), 0, 2);
        _root.Controls.Add(BuildOptionsRow(), 0, 3);

        _statusLabel.AutoSize = true;
        _statusLabel.BackColor = Color.Transparent;
        _statusLabel.ForeColor = SystemColors.ControlText;
        _statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.Margin = OriginalDialogLayout.ScaledPadding(2, 4, 2, 6);
        _statusLabel.Text = InitialStatus;
        _statusLabel.AccessibleName = "GitHub 仓库搜索状态";

        ConfigureResultsList();
        _root.Controls.Add(_statusLabel, 0, 4);
        _root.Controls.Add(_results, 0, 5);
        _root.Controls.Add(BuildDetailsSection(), 0, 6);
        _root.Controls.Add(BuildBottomRow(), 0, 7);

        Controls.Add(_root);
        FitWrappedLabels();
        AcceptButton = _search;
        CancelButton = _closeButton;
        ResumeLayout(performLayout: true);
    }

    private TableLayoutPanel BuildQueryRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 6),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var label = new Label
        {
            Text = "关键词：",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = OriginalDialogLayout.ScaledPadding(2, 0, 10, 0),
            ForeColor = SystemColors.ControlText
        };
        _query.Dock = DockStyle.Fill;
        _query.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _query.Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 2);
        _query.PlaceholderText = "例如：Obsidian 或 owner/repo";
        _query.AccessibleName = "GitHub 仓库搜索关键词";
        _query.KeyDown += Query_KeyDown;
        row.Controls.Add(label, 0, 0);
        row.Controls.Add(_query, 1, 0);
        return row;
    }

    private TableLayoutPanel BuildOptionsRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 4),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var label = new Label
        {
            Text = "最多结果数：",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = OriginalDialogLayout.ScaledPadding(2, 0, 8, 0),
            ForeColor = SystemColors.ControlText
        };
        _maxResults.DropDownStyle = ComboBoxStyle.DropDownList;
        _maxResults.Items.AddRange(new object[] { 10, 20, 30 });
        _maxResults.SelectedIndex = 0;
        _maxResults.Width = OriginalDialogLayout.Scale(84);
        _maxResults.DropDownWidth = OriginalDialogLayout.Scale(84);
        _maxResults.Anchor = AnchorStyles.Left;
        _maxResults.Margin = OriginalDialogLayout.ScaledPadding(0, 2, 14, 2);
        _maxResults.AccessibleName = "GitHub 仓库搜索最多结果数";

        StyleButton(_search, "搜索（只读）", SearchButton_Click, 140, 36);
        _search.Name = "gitHubSearchButton";
        _search.AccessibleName = "搜索 GitHub 仓库（只读）";
        _search.Margin = new Padding(0);

        row.Controls.Add(label, 0, 0);
        row.Controls.Add(_maxResults, 1, 0);
        row.Controls.Add(_search, 2, 0);
        return row;
    }

    private void ConfigureResultsList()
    {
        _results.View = View.Details;
        _results.FullRowSelect = true;
        _results.MultiSelect = false;
        _results.HideSelection = false;
        _results.GridLines = true;
        _results.HeaderStyle = ColumnHeaderStyle.Clickable;
        _results.ShowItemToolTips = true;
        _results.Dock = DockStyle.Fill;
        _results.Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 8);
        _results.BackColor = SystemColors.Window;
        _results.ForeColor = SystemColors.WindowText;
        _results.AccessibleName = "GitHub 仓库搜索结果列表";
        _results.Columns.Add("仓库完整名", OriginalDialogLayout.Scale(195), HorizontalAlignment.Left);
        _results.Columns.Add("描述", OriginalDialogLayout.Scale(285), HorizontalAlignment.Left);
        _results.Columns.Add("语言", OriginalDialogLayout.Scale(85), HorizontalAlignment.Left);
        _results.Columns.Add("Stars", OriginalDialogLayout.Scale(60), HorizontalAlignment.Right);
        _results.Columns.Add("最近更新", OriginalDialogLayout.Scale(145), HorizontalAlignment.Left);
        _results.SelectedIndexChanged += Results_SelectedIndexChanged;
    }

    private TableLayoutPanel BuildDetailsSection()
    {
        var section = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 8),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        section.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        section.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        var heading = new Label
        {
            Text = "选中仓库详情（只读）",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold),
            BackColor = Color.Transparent,
            ForeColor = SystemColors.ControlText,
            Margin = OriginalDialogLayout.ScaledPadding(2, 0, 2, 4)
        };
        _details.Dock = DockStyle.Fill;
        _details.Margin = new Padding(0);
        _details.ReadOnly = true;
        _details.BorderStyle = BorderStyle.FixedSingle;
        _details.BackColor = SystemColors.Window;
        _details.ForeColor = SystemColors.WindowText;
        _details.WordWrap = true;
        _details.DetectUrls = false;
        _details.ScrollBars = RichTextBoxScrollBars.Vertical;
        _details.HideSelection = false;
        _details.TabStop = false;
        _details.MinimumSize = OriginalDialogLayout.ScaledSize(160, 72);
        _details.AccessibleName = "选中仓库详情（只读）";
        _details.Text = NoSelectionDetails;
        section.Controls.Add(heading, 0, 0);
        section.Controls.Add(_details, 0, 1);
        return section;
    }

    private TableLayoutPanel BuildBottomRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = OriginalDialogLayout.ScaledPadding(0, 2, 0, 0),
            Padding = new Padding(0),
            BackColor = SystemColors.Control
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        StyleButton(_openButton, "在浏览器打开仓库", (_, _) => OpenSelectedRepository(), 160, 36);
        _openButton.Name = "openRepositoryButton";
        _openButton.AccessibleName = "在浏览器打开选中的 GitHub 仓库";
        _openButton.Margin = OriginalDialogLayout.ScaledPadding(0, 0, 10, 0);

        StyleButton(_copyButton, "复制仓库地址", (_, _) => CopySelectedRepository(), 130, 36);
        _copyButton.Name = "copyRepositoryButton";
        _copyButton.AccessibleName = "复制选中的 GitHub 仓库地址";
        _copyButton.Margin = new Padding(0);

        StyleButton(_closeButton, "关闭", (_, _) => Close(), 70, 36);
        _closeButton.Name = "closeGitHubSearchButton";
        _closeButton.Margin = new Padding(0);

        row.Controls.Add(_openButton, 0, 0);
        row.Controls.Add(_copyButton, 1, 0);
        row.Controls.Add(_closeButton, 3, 0);
        return row;
    }

    private static void StyleButton(Button button, string text, EventHandler click, int minimumWidth, int minimumHeight)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.MinimumSize = OriginalDialogLayout.ScaledSize(minimumWidth, minimumHeight);
        button.Padding = OriginalDialogLayout.ScaledPadding(10, 0, 10, 0);
        button.Margin = OriginalDialogLayout.ScaledPadding(0, 0, 8, 0);
        button.UseVisualStyleBackColor = true;
        button.FlatStyle = FlatStyle.Standard;
        button.Click += click;
    }

    private void FitWrappedLabels()
    {
        void Fit(Label label, int reservedLogicalWidth)
        {
            void Apply()
            {
                if (_root.ClientSize.Width <= 0) return;
                var available = _root.ClientSize.Width - OriginalDialogLayout.Scale(reservedLogicalWidth);
                var maximumWidth = Math.Max(OriginalDialogLayout.Scale(160), available);
                if (label.MaximumSize.Width != maximumWidth || label.MaximumSize.Height != 0)
                    label.MaximumSize = new Size(maximumWidth, 0);
            }
            _root.Resize += (_, _) => Apply();
            Apply();
        }
        // Root padding (12 logical each side) plus the label's own 2-logical-pixel margins.
        Fit(_titleLabel, 28);
        Fit(_subtitleLabel, 28);
        Fit(_statusLabel, 28);
    }

    // ---------- Search lifecycle ----------

    private void Query_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter) return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        SearchButton_Click(_search, EventArgs.Empty);
    }

    private void SearchButton_Click(object? sender, EventArgs e)
    {
        // SearchAsync owns all exceptions and never surfaces an unobserved async-void failure.
        _ = SearchAsync();
    }

    private int ReadMaximumResults()
    {
        var selected = _maxResults.SelectedItem is int value ? value : 10;
        return Math.Clamp(selected, 1, 30);
    }

    private async Task SearchAsync()
    {
        if (_busy || _closed || IsDisposed || Disposing) return;
        if (!GitHubSearchUiSupport.TryNormalizeQuery(_query.Text, out var query, out var validationReason))
        {
            ClearResultsForRejectedQuery(validationReason);
            return;
        }

        var maximumResults = ReadMaximumResults();
        var token = _lifetimeCts.Token;
        _busy = true;
        ResetResultsCore();
        _statusLabel.Text = "正在搜索 GitHub 仓库（只读，通过 Octokit.NET 官方 SDK）…";
        UpdateControlStates();

        GitHubRepositorySearchResult? result = null;
        string? failureStatus = null;
        var cancelled = false;
        try
        {
            try
            {
                result = await _service.SearchAsync(query, maximumResults, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (OperationCanceledException)
            {
                failureStatus = "GitHub 仓库搜索超时（未在限定时间内返回）。请稍后重试；未下载或执行任何内容。";
            }
            catch (TimeoutException)
            {
                failureStatus = "GitHub 仓库搜索超时（未在限定时间内返回）。请稍后重试；未下载或执行任何内容。";
            }
            catch (Exception ex)
            {
                failureStatus = "GitHub 仓库搜索失败（" + ex.GetType().Name + "）。可稍后重试；未下载或执行任何内容。";
            }

            // Late completions after close/Dispose must never touch controls.
            if (!HasLiveHandle || _closed) return;

            if (cancelled)
            {
                ResetResultsCore();
                _statusLabel.Text = "GitHub 仓库搜索已取消；未下载或执行任何内容。";
            }
            else if (failureStatus != null)
            {
                ResetResultsCore();
                _statusLabel.Text = failureStatus;
            }
            else if (result == null)
            {
                ResetResultsCore();
                _statusLabel.Text = "GitHub 仓库搜索未返回结果；未下载或执行任何内容。";
            }
            else
            {
                ApplySearchResult(result, maximumResults);
            }
        }
        catch (Exception ex)
        {
            if (HasLiveHandle && !_closed)
            {
                ResetResultsCore();
                _statusLabel.Text = "显示 GitHub 搜索结果时发生异常（" + ex.GetType().Name +
                    "）。请重试；未下载或执行任何内容。";
            }
        }
        finally
        {
            _busy = false;
            if (CanTouchControls && IsHandleCreated) UpdateControlStates();
        }
    }

    private void ApplySearchResult(GitHubRepositorySearchResult result, int maximumResults)
    {
        if (!result.Succeeded)
        {
            ResetResultsCore();
            var reason = string.IsNullOrWhiteSpace(result.Reason) ? "原因未知。" : result.Reason.Trim();
            _statusLabel.Text = "GitHub 仓库搜索失败：" + reason;
            return;
        }

        var validItems = new List<GitHubRepositorySearchItem>();
        var ignoredInvalid = 0;
        foreach (var item in result.Items ?? Array.Empty<GitHubRepositorySearchItem>())
        {
            if (!GitHubSearchUiSupport.TryCreateCanonicalRepositoryUri(item, out _, out _))
            {
                ignoredInvalid++;
                continue;
            }
            validItems.Add(item);
            if (validItems.Count >= maximumResults) break;
        }

        if (validItems.Count == 0)
        {
            ResetResultsCore();
            _statusLabel.Text = ignoredInvalid > 0
                ? "未找到可安全显示的 GitHub 仓库（无结果）：已忽略 " + ignoredInvalid +
                  " 个格式不合法的条目。未下载或执行任何内容。"
                : "未找到匹配的 GitHub 仓库（无结果）。请尝试更换或缩短关键词；未下载或执行任何内容。";
            return;
        }

        _results.BeginUpdate();
        try
        {
            _results.Items.Clear();
            foreach (var item in validItems)
            {
                var canonicalName = item.Owner + "/" + item.Name;
                var description = string.IsNullOrWhiteSpace(item.Description) ? "（无描述）" : item.Description;
                var row = new ListViewItem(canonicalName)
                {
                    Tag = item,
                    ToolTipText = canonicalName
                };
                row.SubItems.Add(description);
                row.SubItems.Add(GitHubSearchUiSupport.FormatLanguage(item.Language));
                row.SubItems.Add(GitHubSearchUiSupport.FormatStars(item.Stars));
                row.SubItems.Add(GitHubSearchUiSupport.FormatUpdatedAt(item.UpdatedAt));
                _results.Items.Add(row);
            }
            _results.SelectedIndices.Clear();
        }
        finally
        {
            _results.EndUpdate();
        }
        _details.Text = NoSelectionDetails;

        var status = new StringBuilder();
        status.Append("搜索完成（只读）：找到 ").Append(validItems.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" 个仓库");
        if (result.TotalCount > 0)
        {
            status.Append("；GitHub 报告约 ")
                .Append(result.TotalCount.ToString(CultureInfo.InvariantCulture))
                .Append(" 个匹配结果");
        }
        status.Append("。");
        if (result.IncompleteResults) status.Append(" GitHub 标记本次结果为不完整。");
        if (ignoredInvalid > 0)
        {
            status.Append(" 已忽略 ").Append(ignoredInvalid.ToString(CultureInfo.InvariantCulture))
                .Append(" 个格式不合法的仓库条目。");
        }
        status.Append(" 未下载或执行任何内容。");
        _statusLabel.Text = status.ToString();
        UpdateControlStates();
    }

    private void ClearResultsForRejectedQuery(string reason)
    {
        if (!CanTouchControls) return;
        ResetResultsCore();
        _statusLabel.Text = reason;
        UpdateControlStates();
    }

    private void ResetResultsCore()
    {
        if (!CanTouchControls) return;
        _results.BeginUpdate();
        try
        {
            _results.Items.Clear();
            _results.SelectedIndices.Clear();
        }
        finally
        {
            _results.EndUpdate();
        }
        _details.Text = NoSelectionDetails;
    }

    private void Results_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (!CanTouchControls) return;
        if (TryGetSelectedValidRepository(out var item, out _))
            _details.Text = GitHubSearchUiSupport.DescribeRepository(item);
        else
            _details.Text = NoSelectionDetails;
        UpdateControlStates();
    }

    private bool TryGetSelectedValidRepository(out GitHubRepositorySearchItem? item, out Uri? uri)
    {
        item = null;
        uri = null;
        if (_results.SelectedItems.Count != 1) return false;
        var selected = _results.SelectedItems[0];
        if (selected == null || selected.Tag is not GitHubRepositorySearchItem candidate) return false;
        if (!GitHubSearchUiSupport.TryCreateCanonicalRepositoryUri(candidate, out var canonical, out _)) return false;
        item = candidate;
        uri = canonical;
        return true;
    }

    private void UpdateControlStates()
    {
        if (!CanTouchControls) return;
        var canInteract = !_busy;
        _query.Enabled = canInteract;
        _maxResults.Enabled = canInteract;
        _search.Enabled = canInteract;
        _results.Enabled = canInteract;
        _details.Enabled = canInteract;
        var canOpenOrCopy = canInteract && TryGetSelectedValidRepository(out _, out _);
        _openButton.Enabled = canOpenOrCopy;
        _copyButton.Enabled = canOpenOrCopy;
        _closeButton.Enabled = true;
    }

    // ---------- Explicit, canonical repository actions ----------

    private void OpenSelectedRepository()
    {
        if (_busy || !CanTouchControls) return;
        if (!TryGetSelectedValidRepository(out _, out var uri) || uri == null)
        {
            _statusLabel.Text = "请先在结果列表中选择一个有效仓库，再打开其 GitHub 页面。";
            UpdateControlStates();
            return;
        }
        try
        {
            _openRepository(uri);
            _statusLabel.Text = "已请求系统默认浏览器打开仓库页面：" + uri.AbsoluteUri +
                "（仅只读页面；未下载或执行任何内容）。";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "无法打开仓库页面（" + ex.GetType().Name + "）。地址：" + uri.AbsoluteUri +
                "；未下载或执行任何内容。";
        }
    }

    private void CopySelectedRepository()
    {
        if (_busy || !CanTouchControls) return;
        if (!TryGetSelectedValidRepository(out _, out var uri) || uri == null)
        {
            _statusLabel.Text = "请先在结果列表中选择一个有效仓库，再复制其 GitHub 仓库地址。";
            UpdateControlStates();
            return;
        }
        try
        {
            var canonicalUrl = uri.AbsoluteUri;
            _copyToClipboard(canonicalUrl);
            _statusLabel.Text = "已复制仓库地址：" + canonicalUrl + "（仅纯 URL；未下载或执行任何内容）。";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "无法复制仓库地址（" + ex.GetType().Name + "）。未下载或执行任何内容。";
        }
    }

    /// <summary>
    /// A single-line edit control drops everything after an embedded NUL at the native boundary.
    /// Keeping the managed assignment as well lets the dialog reject such programmatic input
    /// instead of silently searching a truncated prefix. Real keyboard input still uses the native
    /// control text unchanged (the managed override is only populated through the Text setter).
    /// </summary>
    private sealed class QueryTextBox : TextBox
    {
        private string? _assignedText;

        public override string Text
        {
            get => _assignedText ?? base.Text;
            set
            {
                _assignedText = value;
                base.Text = value;
            }
        }
    }

    /// <summary>
    /// RichEdit normalizes assigned CRLF/CR line endings to LF when reading Text back. The details
    /// view is read-only, so remembering the exact assigned summary preserves CRLF descriptions for
    /// lossless display/copy assertions while the native control still renders the same text.
    /// </summary>
    private sealed class DetailsTextBox : RichTextBox
    {
        private string? _assignedText;

        public override string Text
        {
            get => _assignedText ?? base.Text;
            set
            {
                _assignedText = value;
                base.Text = value;
            }
        }
    }
}
