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
    private readonly ListBox _apps = new();
    private readonly TextBox _search = new();
    private readonly TextBox _details = new();
    private readonly Label _status = new();
    private readonly Button _refresh = new();
    private readonly Button _previewUninstall = new();
    private readonly Button _checkGitHubUpdate = new();
    private readonly Button _checkScoopUpdate = new();
    private readonly ComboBox _gitHubAsset = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _runGitHubUpgrade = new();
    private readonly Label _gitHubUpgradeHint = new();
    private readonly Button _runUninstall = new();
    private readonly TextBox _wingetQuery = new();
    private readonly TextBox _wingetId = new();
    private readonly TextBox _wingetOutput = new();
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
    private readonly TextBox _installerOutput = new();
    private readonly Button _inspect = new();
    private readonly Button _previewInstall = new();
    private readonly Button _runInstall = new();
    private readonly Label _hostState = new();
    private readonly TextBox _hostResults = new();
    private readonly Button _refreshHostResults = new();
    private readonly TextBox _reviewOutput = new();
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
    private HostReadiness _host = new(false, "Checking protected host…", null);
    private DateTimeOffset? _hostRequestedAt;
    private bool _busy;

    public MainForm()
    {
        Text = "BCU Agent — human workbench";
        Font = new Font("Segoe UI", 10f);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1100, 700);
        Size = new Size(1380, 860);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildInstalledTab());
        tabs.TabPages.Add(BuildWingetTab());
        tabs.TabPages.Add(BuildInstallerTab());
        tabs.TabPages.Add(BuildHostInfoTab());

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(10, 8, 10, 6) };
        _status.Dock = DockStyle.Fill;
        _status.Text = "Starting workbench…";
        _status.AutoEllipsis = true;
        bottom.Controls.Add(_status);

        Controls.Add(tabs);
        Controls.Add(bottom);
        _resultTimer.Tick += (_, _) => { RefreshHostResultView(); RefreshReviewViews(); };
        FormClosed += (_, _) => _resultTimer.Stop();
        Shown += async (_, _) => { RefreshHostReadiness(); RefreshReviewViews(); _resultTimer.Start(); await LoadInventoryAsync(false); await LoadWingetSourcesAsync(); };
    }

    private TabPage BuildInstalledTab()
    {
        var page = new TabPage("Installed software");
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 142, Padding = new Padding(8), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var inventoryRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        top.Controls.Add(inventoryRow);
        inventoryRow.Controls.Add(new Label { Text = "Search:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _search.Width = 300;
        _search.PlaceholderText = "Name, publisher or install location";
        _search.TextChanged += (_, _) => RenderApps();
        inventoryRow.Controls.Add(_search);
        _refresh.Text = "Refresh fresh inventory";
        _refresh.AutoSize = true;
        _refresh.Click += async (_, _) => await LoadInventoryAsync(true);
        inventoryRow.Controls.Add(_refresh);
        _previewUninstall.Text = "Preview uninstall (no execution)";
        _previewUninstall.AutoSize = true;
        _previewUninstall.Click += async (_, _) => await PreviewUninstallAsync();
        inventoryRow.Controls.Add(_previewUninstall);
        _checkGitHubUpdate.Text = "Check GitHub update (read-only)…";
        _checkGitHubUpdate.AutoSize = true;
        _checkGitHubUpdate.Click += async (_, _) => await CheckGitHubUpdateAsync();
        inventoryRow.Controls.Add(_checkGitHubUpdate);
        _checkScoopUpdate.Text = "Check Scoop update (read-only)…";
        _checkScoopUpdate.AutoSize = true;
        _checkScoopUpdate.Click += (_, _) => CheckScoopUpdate();
        inventoryRow.Controls.Add(_checkScoopUpdate);
        _runUninstall.Text = "Start protected uninstall…";
        _runUninstall.AutoSize = true;
        _runUninstall.Click += (_, _) => LaunchUninstall();
        inventoryRow.Controls.Add(_runUninstall);

        var gitHubUpgradeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        top.Controls.Add(gitHubUpgradeRow);
        gitHubUpgradeRow.Controls.Add(new Label { Text = "Release asset:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _gitHubAsset.Width = 260;
        _gitHubAsset.Enabled = false;
        _gitHubAsset.SelectedIndexChanged += (_, _) => UpdateButtons();
        gitHubUpgradeRow.Controls.Add(_gitHubAsset);
        _runGitHubUpgrade.Text = "Run read-only GitHub update check first";
        _runGitHubUpgrade.AutoSize = true;
        _runGitHubUpgrade.Click += (_, _) => LaunchGitHubUpgrade();
        gitHubUpgradeRow.Controls.Add(_runGitHubUpgrade);
        _gitHubUpgradeHint.AutoSize = true;
        _gitHubUpgradeHint.MaximumSize = new Size(1300, 0);
        _gitHubUpgradeHint.Margin = new Padding(3, 2, 3, 2);
        top.Controls.Add(_gitHubUpgradeHint);
        top.Resize += (_, _) => _gitHubUpgradeHint.MaximumSize = new Size(Math.Max(300, top.ClientSize.Width - top.Padding.Horizontal - 8), 0);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 640 };
        _apps.Dock = DockStyle.Fill;
        _apps.IntegralHeight = false;
        _apps.SelectedIndexChanged += (_, _) => RenderDetails();
        _apps.DrawMode = DrawMode.OwnerDrawFixed;
        _apps.ItemHeight = 22;
        _apps.DrawItem += DrawAppRow;
        split.Panel1.Controls.Add(_apps);
        _details.Dock = DockStyle.Fill;
        _details.Multiline = true;
        _details.ReadOnly = true;
        _details.ScrollBars = ScrollBars.Both;
        _details.WordWrap = false;
        _details.BackColor = Color.White;
        _details.Font = new Font("Consolas", 9.5f);
        split.Panel2.Controls.Add(_details);
        split.Resize += (_, _) => { if (split.Width > 860) split.SplitterDistance = Math.Min(640, split.Width / 2); };
        page.Controls.Add(split);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildWingetTab()
    {
        var page = new TabPage("Winget discovery & preview");
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 186, Padding = new Padding(8), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row1.Controls.Add(new Label { Text = "Search packages:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _wingetQuery.Width = 380;
        _wingetQuery.PlaceholderText = "e.g. Notepad++";
        row1.Controls.Add(_wingetQuery);
        _wingetSearch.Text = "Search Winget (read-only)";
        _wingetSearch.AutoSize = true;
        _wingetSearch.Click += async (_, _) => await WingetSearchAsync();
        row1.Controls.Add(_wingetSearch);
        top.Controls.Add(row1);

        var rowSource = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        rowSource.Controls.Add(new Label { Text = "Registered source:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _wingetSource.Width = 190;
        _wingetSource.SelectedIndexChanged += (_, _) =>
        {
            // A preview/install intent belongs to the source shown at preview time.
            _wingetPreviewId = null;
            _wingetPreviewVersion = null;
            _wingetPreviewSource = null;
            UpdateButtons();
        };
        rowSource.Controls.Add(_wingetSource);
        _wingetLoadSources.Text = "Reload registered sources (read-only)";
        _wingetLoadSources.AutoSize = true;
        _wingetLoadSources.Click += async (_, _) => await LoadWingetSourcesAsync();
        rowSource.Controls.Add(_wingetLoadSources);
        rowSource.Controls.Add(new Label { Text = "Any registered source is allowed; custom/third-party sources are shown with risk and confirmed in the host.", AutoSize = true, Padding = new Padding(8, 8, 0, 0) });
        top.Controls.Add(rowSource);

        var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row2.Controls.Add(new Label { Text = "Exact package id:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _wingetId.Width = 380;
        _wingetId.PlaceholderText = "e.g. Notepad++.Notepad++";
        _wingetId.TextChanged += (_, _) =>
        {
            // A preview belongs to the exact id/version displayed at preview time. Editing the
            // requested id invalidates it; the user must review a new preview before any launch.
            _wingetPreviewId = null;
            _wingetPreviewVersion = null;
            _wingetPreviewSource = null;
            UpdateButtons();
        };
        row2.Controls.Add(_wingetId);
        _wingetPreview.Text = "Create install preview (no execution)";
        _wingetPreview.AutoSize = true;
        _wingetPreview.Click += async (_, _) => await PreviewWingetAsync();
        row2.Controls.Add(_wingetPreview);
        _runWinget.Text = "Preview exact Winget version first";
        _runWinget.AutoSize = true;
        _runWinget.Click += (_, _) => LaunchWinget();
        row2.Controls.Add(_runWinget);
        _wingetUninstall.Text = "Start protected Winget uninstall…";
        _wingetUninstall.AutoSize = true;
        _wingetUninstall.Click += (_, _) => LaunchWingetUninstall();
        row2.Controls.Add(_wingetUninstall);
        top.Controls.Add(row2);

        var rowUpgrade = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        rowUpgrade.Controls.Add(new Label { Text = "Explicit upgrade target version:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _wingetTargetVersion.Width = 170;
        _wingetTargetVersion.PlaceholderText = "e.g. 2.0.0 (never auto-latest)";
        _wingetTargetVersion.TextChanged += (_, _) => UpdateButtons();
        rowUpgrade.Controls.Add(_wingetTargetVersion);
        _wingetUpgrade.Text = "Start protected Winget upgrade…";
        _wingetUpgrade.AutoSize = true;
        _wingetUpgrade.Click += (_, _) => LaunchWingetUpgrade();
        rowUpgrade.Controls.Add(_wingetUpgrade);
        rowUpgrade.Controls.Add(new Label { Text = "Host reads installed version, requires target > installed and exact target manifest; no automatic latest, force, ignore-hash or reboot.", AutoSize = true, Padding = new Padding(8, 8, 0, 0) });
        top.Controls.Add(rowUpgrade);
        _wingetOutput.Dock = DockStyle.Fill;
        _wingetOutput.Multiline = true;
        _wingetOutput.ReadOnly = true;
        _wingetOutput.ScrollBars = ScrollBars.Both;
        _wingetOutput.WordWrap = false;
        _wingetOutput.BackColor = Color.White;
        _wingetOutput.Font = new Font("Consolas", 9.5f);
        _wingetOutput.Text = "Winget discovery and preview are read-only and use the shared core. Select any registered source for search/preview; custom sources, multiple installers and missing hashes are displayed as risks rather than rejected. Installed package uninstall is an exact-id/source host action that resolves the installed version itself. Upgrade is a separate explicit intent with a user-entered target version (never automatic latest); the host confirms current→target and verifies both Winget list and fresh inventory. When a valid signed protected host is deployed, buttons only submit checked high-level intents through UAC; this GUI never calls winget install/uninstall/upgrade or deletes software.\r\n";
        page.Controls.Add(_wingetOutput);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildInstallerTab()
    {
        var page = new TabPage("Verified file installer");
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 104, Padding = new Padding(8), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row1.Controls.Add(new Label { Text = "HTTPS installer URL:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _url.Width = 520;
        _url.PlaceholderText = "https://github.com/… or vendor URL";
        row1.Controls.Add(_url);
        row1.Controls.Add(new Label { Text = "Source:", AutoSize = true, Padding = new Padding(8, 8, 0, 0) });
        _sourceKind.DropDownStyle = ComboBoxStyle.DropDownList;
        _sourceKind.Items.AddRange(new object[] { "vendor", "github" });
        _sourceKind.SelectedIndex = 0;
        _sourceKind.Width = 100;
        row1.Controls.Add(_sourceKind);
        top.Controls.Add(row1);
        var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row2.Controls.Add(new Label { Text = "Expected SHA256 (optional):", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        _expectedSha.Width = 400;
        row2.Controls.Add(_expectedSha);
        _inspect.Text = "Download & inspect only";
        _inspect.AutoSize = true;
        _inspect.Click += async (_, _) => await InspectInstallerAsync();
        row2.Controls.Add(_inspect);
        _previewInstall.Text = "Create install preview";
        _previewInstall.AutoSize = true;
        _previewInstall.Click += async (_, _) => await PreviewInstallAsync();
        row2.Controls.Add(_previewInstall);
        _runInstall.Text = "Start protected install…";
        _runInstall.AutoSize = true;
        _runInstall.Click += (_, _) => LaunchInstall();
        row2.Controls.Add(_runInstall);
        top.Controls.Add(row2);
        _installerOutput.Dock = DockStyle.Fill;
        _installerOutput.Multiline = true;
        _installerOutput.ReadOnly = true;
        _installerOutput.ScrollBars = ScrollBars.Both;
        _installerOutput.WordWrap = false;
        _installerOutput.BackColor = Color.White;
        _installerOutput.Font = new Font("Consolas", 9.5f);
        _installerOutput.Text = "Inspect downloads .exe/.msi into the normal-user quarantine; it never executes. Preview is not permission. Only a verified signature and protected-host confirmation can execute, and only for URLs inspected here.\r\n";
        page.Controls.Add(_installerOutput);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildHostInfoTab()
    {
        var page = new TabPage("Host, results & recovery");
        _hostState.Dock = DockStyle.Top;
        _hostState.Height = 176;
        _hostState.AutoSize = false;
        _hostState.Padding = new Padding(16, 10, 16, 6);
        _hostState.Text = "Checking…";
        _hostState.UseCompatibleTextRendering = false;

        var inner = new TabControl { Dock = DockStyle.Fill };
        var resultsPage = new TabPage("Results & status");
        _hostResults.Dock = DockStyle.Fill;
        _hostResults.Multiline = true;
        _hostResults.ReadOnly = true;
        _hostResults.WordWrap = false;
        _hostResults.ScrollBars = ScrollBars.Both;
        _hostResults.BackColor = Color.White;
        _hostResults.Font = new Font("Consolas", 9.5f);
        _hostResults.Text = "Reading display-only host result projection…";
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(8), WrapContents = false };
        _refreshHostResults.Text = "Refresh host readiness and results";
        _refreshHostResults.AutoSize = true;
        _refreshHostResults.Click += (_, _) => { RefreshHostReadiness(); RefreshHostResultView(); };
        bar.Controls.Add(_refreshHostResults);
        bar.Controls.Add(new Label { Text = "Display-only result projection; not approval. Updates every 2 seconds.", AutoSize = true, Padding = new Padding(10, 8, 0, 0) });
        resultsPage.Controls.Add(_hostResults);
        resultsPage.Controls.Add(bar);

        var reviewPage = new TabPage("Audit & backups");
        _reviewOutput.Dock = DockStyle.Fill;
        _reviewOutput.Multiline = true;
        _reviewOutput.ReadOnly = true;
        _reviewOutput.WordWrap = false;
        _reviewOutput.ScrollBars = ScrollBars.Both;
        _reviewOutput.BackColor = Color.White;
        _reviewOutput.Font = new Font("Consolas", 9.5f);
        _reviewOutput.Text = "No audit or backup display copy loaded yet. Refresh, then use the protected host commands through UAC. Display copies are not authoritative and are never permission.";
        var reviewBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 86, Padding = new Padding(8), WrapContents = true };
        _exportAudit.Text = "Export protected audit…";
        _exportAudit.AutoSize = true;
        _exportAudit.Click += (_, _) => LaunchReviewHost(HostLaunchPolicy.BuildAuditArguments(), "audit export", expectNewResult: false);
        reviewBar.Controls.Add(_exportAudit);
        _listBackups.Text = "List protected backups…";
        _listBackups.AutoSize = true;
        _listBackups.Click += (_, _) => LaunchReviewHost(HostLaunchPolicy.BuildListBackupsArguments(), "backup listing", expectNewResult: false);
        reviewBar.Controls.Add(_listBackups);
        _backupChoices.Width = 330;
        _backupChoices.SelectedIndexChanged += (_, _) => UpdateButtons();
        reviewBar.Controls.Add(new Label { Text = "Backup:", AutoSize = true, Padding = new Padding(6, 7, 0, 0) });
        reviewBar.Controls.Add(_backupChoices);
        _restoreBackup.Text = "Restore selected backup…";
        _restoreBackup.AutoSize = true;
        _restoreBackup.Click += (_, _) => LaunchRestoreBackup();
        reviewBar.Controls.Add(_restoreBackup);
        reviewBar.Controls.Add(new Label { Text = "Audit/backup views are user-writable display copies written by the host. Restore revalidates and asks for confirmation in the host; the GUI never touches files or registry directly. Requires a deployed signed host and UAC.", AutoSize = true, Padding = new Padding(10, 8, 0, 0) });
        reviewPage.Controls.Add(_reviewOutput);
        reviewPage.Controls.Add(reviewBar);
        inner.TabPages.Add(resultsPage);
        inner.TabPages.Add(reviewPage);

        page.Controls.Add(inner);
        page.Controls.Add(_hostState);
        return page;
    }

    private void RefreshHostReadiness()
    {
        _host = HostLaunchPolicy.InspectProduction();
        _hostState.Text =
            "PROTECTED EXECUTION HOST\r\n" +
            "Expected path: " + HostLaunchPolicy.ProtectedHostExecutable + "\r\n" +
            "Signed in: " + (_host.Signer ?? "unknown") + "\r\n" +
            "Ready: " + _host.Ready + "\r\n" + _host.Reason + "\r\n\r\n" +
            "When ready, buttons here only submit checked high-level intents through UAC; the host re-discovers, confirms, performs and verifies.\r\n" +
            "Runtime state is inferred from local request/result projections, not a protected process/lock feed. Protected audit remains authoritative.";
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
            _hostResults.Text = "Host result projection is unavailable: " + ex.GetType().Name;
        }
    }

    private void RefreshReviewViews()
    {
        try
        {
            var audit = _reviewStore.ReadAudit();
            var backups = _reviewStore.ReadBackups();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("USER-WRITABLE DISPLAY COPIES — not authoritative, not approval");
            sb.AppendLine("Protected audit/backups remain in the administrator-protected host store.");
            sb.AppendLine();
            sb.AppendLine("PROTECTED AUDIT VIEW");
            if (audit.View == null)
                sb.AppendLine("  " + (audit.Error ?? "unavailable"));
            else
            {
                sb.AppendLine("  Generated: " + audit.View.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " | limit " + audit.View.RequestedLimit + " | truncated=" + audit.View.Truncated + " | unreadableLines=" + audit.View.UnreadableLines);
                if (audit.View.Events.Count == 0) sb.AppendLine("  No readable events.");
                foreach (var e in audit.View.Events)
                {
                    var who = e.AttemptId != null && e.AttemptId.Length >= 8 ? e.AttemptId[..8] : "?";
                    var action = e.Kind ?? e.Phase ?? e.Status ?? e.Type;
                    var suffix = e.Detail != null ? " | " + e.Detail : e.Status != null ? " | status=" + e.Status : string.Empty;
                    sb.AppendLine($"  {e.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {e.Type} | {who} | {action}{suffix}");
                }
            }
            sb.AppendLine();
            sb.AppendLine("PROTECTED BACKUPS VIEW");
            if (backups.View == null)
                sb.AppendLine("  " + (backups.Error ?? "unavailable"));
            else
            {
                sb.AppendLine("  Generated: " + backups.View.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " | backups=" + backups.View.Backups.Count + " | unreadableRecords=" + backups.View.UnreadableRecords);
                if (backups.View.Backups.Count == 0) sb.AppendLine("  No backup records.");
                foreach (var b in backups.View.Backups)
                    sb.AppendLine($"  {b.RecordedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {b.Category} | {b.Status} | restorable={b.Restorable} | {b.DisplayTarget} | id={b.Id}");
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
            _reviewOutput.Text = "Audit/backup display projection is unavailable: " + ex.GetType().Name;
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
            _status.Text = $"UAC / protected host {kind} requested. Complete the host's own window; the GUI only reads display copies.";
            if (expectNewResult) RefreshHostResultView();
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchRestoreBackup()
    {
        if (_busy || !_host.Ready || _backupChoices.SelectedItem is not BackupChoice choice || !choice.Entry.Restorable) return;
        try { LaunchReviewHost(HostLaunchPolicy.BuildRestoreBackupArguments(choice.Entry.Id), "restore backup", expectNewResult: true); }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private async Task LoadInventoryAsync(bool refresh)
    {
        if (_busy) return;
        SetBusy(true);
        _status.Text = refresh ? "Scanning installed software… this can take tens of seconds." : "Loading inventory snapshot…";
        try
        {
            var runtime = _runtime ??= await Task.Run(() => AgentRuntime.Create());
            _snapshot = refresh
                ? await Task.Run(() => runtime.Inventory.RefreshAsync())
                : await Task.Run(() => runtime.Inventory.GetAsync(false));
            RenderApps();
            _status.Text = $"READ-ONLY | {_snapshot.Count} applications | scan at {_snapshot.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | elevated={_snapshot.IsElevated}";
        }
        catch (Exception ex) { _status.Text = "Inventory unavailable: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private void RenderApps()
    {
        var previousId = (_apps.SelectedItem as AppRecord)?.Id;
        var needle = _search.Text.Trim();
        var apps = _snapshot?.Apps ?? new List<AppRecord>();
        var filtered = string.IsNullOrEmpty(needle)
            ? apps
            : apps.Where(x => Contains(x.DisplayName, needle) || Contains(x.Publisher, needle) || Contains(x.InstallLocation, needle)).ToList();
        _apps.BeginUpdate();
        try
        {
            _apps.Items.Clear();
            foreach (var app in filtered) _apps.Items.Add(app);
            if (previousId != null)
                for (var i = 0; i < _apps.Items.Count; i++)
                    if (_apps.Items[i] is AppRecord r && r.Id == previousId) { _apps.SelectedIndex = i; break; }
        }
        finally { _apps.EndUpdate(); }
        RenderDetails();
    }

    private void RenderDetails()
    {
        if (_apps.SelectedItem is not AppRecord app)
        {
            ClearGitHubSelection();
            _details.Text = "Select an application to inspect its recorded evidence.\r\n\r\nPreview and protected execution are separate. This process never removes software itself.";
            UpdateButtons();
            return;
        }
        if (!string.Equals(_gitHubCheckedAppId, app.Id, StringComparison.Ordinal))
            ClearGitHubSelection();
        var scoopLine = "Scoop update check unavailable: Scoop update service is unavailable.";
        if (_runtime != null)
        {
            scoopLine = ScoopUpdateUiPolicy.CanCheck(_runtime.ScoopUpdates, app, _busy, out var scoopReason)
                ? "Scoop update check  : " + scoopReason
                : "Scoop update check unavailable: " + scoopReason;
        }
        _details.Text = string.Join(Environment.NewLine, new[]
        {
            app.DisplayName, new string('─', Math.Min(80, Math.Max(20, app.DisplayName.Length))),
            $"Local inventory id : {app.Id}",
            $"Version           : {app.DisplayVersion ?? "unknown"}",
            $"Publisher         : {app.Publisher ?? "unknown"}",
            $"Install location  : {app.InstallLocation ?? "unknown"}",
            $"Estimated size KB : {app.EstimatedSizeKb}",
            $"Uninstall kind    : {app.UninstallerKind ?? "unknown"}",
            $"Registered        : {app.IsRegistered}    Orphaned: {app.IsOrphaned}",
            $"Protected         : {app.IsProtected}    System component: {app.SystemComponent}",
            $"Uninstall possible: {app.UninstallPossible}    Quiet possible: {app.QuietUninstallPossible}",
            $"Registry path     : {app.RegistryPath ?? "unknown"}",
            $"Uninstaller       : {app.UninstallerFullFilename ?? "unknown"}",
            $"GitHub repo       : {(GitHubUpdateService.TryMapRepository(app, out var repo) ? $"{repo.Owner}/{repo.Repository} (explicit metadata; not guessed)" : "not mapped")}",
            scoopLine,
            string.Empty, "Preview only. A preview plan is not permission to execute."
        });
        UpdateButtons();
    }

    private async Task PreviewUninstallAsync()
    {
        if (_busy || _apps.SelectedItem is not AppRecord app || _runtime == null) return;
        SetBusy(true);
        _status.Text = "Preparing uninstall preview (no changes)…";
        try
        {
            var plan = await _runtime.Plans.CreateUninstallPlanAsync(new[] { app.Id }, quiet: false);
            _details.Text = FormatPlan(plan);
            _status.Text = "Uninstall preview created. Nothing was started.";
        }
        catch (Exception ex) { _status.Text = "Preview unavailable: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task CheckGitHubUpdateAsync()
    {
        if (_busy || _apps.SelectedItem is not AppRecord app || _runtime == null) return;
        if (!GitHubUpdateService.TryMapRepository(app, out var repo))
        {
            ClearGitHubSelection();
            _status.Text = "GitHub update check unavailable: this app has no explicit GitHub repository-root mapping in its metadata.";
            return;
        }
        ClearGitHubSelection();
        SetBusy(true);
        _status.Text = $"Checking GitHub releases for {repo.Owner}/{repo.Repository} (read-only)…";
        try
        {
            var result = await _runtime.GitHubUpdates.CheckAsync(app);
            if (!string.Equals((_apps.SelectedItem as AppRecord)?.Id, app.Id, StringComparison.Ordinal))
            {
                _status.Text = "GitHub update check completed for a previously selected application; the stale result was discarded and nothing was changed.";
                return;
            }
            _gitHubCheckedAppId = app.Id;
            _gitHubUpdateResult = result;
            PopulateGitHubAssets(result);
            _details.Text = FormatGitHubUpdate(app, result);
            _status.Text = result.Status switch
            {
                GitHubUpdateStatus.UpdateAvailable => $"GitHub update check: a newer release tag is reported for {repo.Owner}/{repo.Repository}. Nothing was downloaded or upgraded.",
                GitHubUpdateStatus.UpToDate => $"GitHub update check: installed version is equal to or newer than the latest stable release tag. Nothing was changed.",
                _ => "GitHub update check returned Unknown. Nothing was downloaded or upgraded."
            };
        }
        catch (Exception ex)
        {
            _details.Text = "GITHUB RELEASE UPDATE CHECK — READ-ONLY\r\n\r\nUpdate check unavailable: " + ex.Message + "\r\nNothing was downloaded or upgraded.";
            _status.Text = "GitHub update check unavailable. Nothing was changed.";
        }
        finally { SetBusy(false); }
    }

    private void CheckScoopUpdate()
    {
        if (_busy || _apps.SelectedItem is not AppRecord app || _runtime == null) return;
        if (!ScoopUpdateUiPolicy.CanCheck(_runtime.ScoopUpdates, app, _busy, out var reason))
        {
            _status.Text = "Scoop update check unavailable: " + reason;
            return;
        }
        _status.Text = "Reading local Scoop metadata (read-only)…";
        try
        {
            var result = _runtime.ScoopUpdates.Check(app);
            if (!string.Equals((_apps.SelectedItem as AppRecord)?.Id, app.Id, StringComparison.Ordinal))
            {
                _status.Text = "Scoop update check completed for a previously selected application; the stale result was discarded and nothing was changed.";
                return;
            }
            _details.Text = FormatScoopUpdate(app, result);
            _status.Text = result.Status switch
            {
                ScoopUpdateStatus.UpdateAvailable => "Scoop update check: the local bucket manifest reports a newer version. No scoop command was run and nothing was downloaded or upgraded.",
                ScoopUpdateStatus.UpToDate => "Scoop update check: installed version is equal to or newer than the local bucket manifest. Nothing was changed.",
                _ => "Scoop update check returned Unknown. Nothing was downloaded or upgraded."
            };
        }
        catch (Exception ex)
        {
            _details.Text = "SCOOP UPDATE CHECK — READ-ONLY EVIDENCE\r\n\r\nScoop update check unavailable: " + ex.Message + "\r\nNo scoop command was run and nothing was downloaded or upgraded.";
            _status.Text = "Scoop update check unavailable. Nothing was changed.";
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
        _gitHubUpgradeHint.Text = string.Empty;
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
        if (_busy || !_host.Ready || _apps.SelectedItem is not AppRecord app) return;
        if (!GitHubUpgradeSelection.TryBuildArguments(app, _gitHubCheckedAppId, _gitHubUpdateResult, _gitHubAsset.SelectedItem as string, out var arguments, out var reason))
        {
            _status.Text = "GitHub upgrade unavailable: " + reason;
            UpdateButtons();
            return;
        }
        try { LaunchCheckedHost(arguments, "GitHub upgrade"); }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private string CurrentWingetSource() => _wingetSource.SelectedItem?.ToString() ?? "winget";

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
                _wingetOutput.Text = "Registered Winget sources could not be loaded (read-only source list failed or returned none). Only the default 'winget' label is shown; no search/preview of other sources is available.\r\n\r\n" + Clip(output.Combined, 12000);
                _status.Text = "Winget source list unavailable; no changes made.";
            }
            else
            {
                _status.Text = $"Loaded {names.Count} registered Winget source(s) (read-only). Source metadata is shown in previews; custom sources are user-confirmed risks.";
            }
        }
        catch (Exception ex)
        {
            if (_wingetSource.Items.Count == 0) _wingetSource.Items.Add("winget");
            _wingetSource.SelectedIndex = 0;
            _status.Text = "Winget source list unavailable: " + ex.Message;
        }
        finally { SetBusy(false); }
    }

    private async Task WingetSearchAsync()
    {
        if (_busy || _runtime == null) return;
        SetBusy(true);
        _wingetOutput.Text = "Searching Winget (read-only)…";
        try
        {
            var source = CurrentWingetSource();
            var output = await _runtime.Winget.SearchAsync(_wingetQuery.Text, source);
            _wingetOutput.Text = $"READ-ONLY Winget search | source={source} | exit={output.ExitCode}\r\n\r\n{Clip(output.Combined, 200000)}\r\n\r\nRaw output is evidence, not parsed installed state.";
            _status.Text = "Winget search finished (read-only).";
        }
        catch (Exception ex) { _wingetOutput.Text = "Winget search unavailable: " + ex.Message; }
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
        _wingetOutput.Text = $"Preparing Winget install preview from registered source '{source}' (no changes)…";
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
                    + "\r\n\r\n" + (structured ?? "Structured manifest/source evidence unavailable; raw preview lines above are the only evidence. Execution is allowed after host revalidation, but risks may be less visible here.")
                    + "\r\n\r\nExact package id/version/source available for protected execution. Nothing has been executed. The start button requires a deployed, validly signed host and submits only the checked high-level intent through UAC; the host re-fetches source/manifest evidence and asks for its own confirmation.";
                _status.Text = "Winget preview created with exact evidence. Nothing was started.";
            }
            else
            {
                _wingetOutput.Text = FormatPlan(plan) + "\r\n\r\nPreview only. Protected install stays disabled because the preview does not identify a valid exact package id/version/source. Uninstall of an already installed exact package can still be requested below; the host will confirm and verify it.";
                _status.Text = "Winget preview created without an exact executable pin. Nothing was started.";
            }
        }
        catch (Exception ex) { _wingetOutput.Text = "Winget preview unavailable: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task InspectInstallerAsync()
    {
        if (_busy || _runtime == null) return;
        _inspected = null; _inspectedUri = null;
        SetBusy(true);
        _installerOutput.Text = "Downloading into the normal-user quarantine and inspecting. Nothing will be executed…";
        try
        {
            var urlText = _url.Text.Trim();
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri)) throw new InvalidOperationException("Enter an absolute HTTPS installer URL.");
            var artifact = await _runtime.Installers.InspectAsync(url: urlText, localPath: null, sourceKind: _sourceKind.SelectedItem?.ToString(), expectedSha256: EmptyToNull(_expectedSha.Text));
            _inspected = artifact; _inspectedUri = uri;
            _installerOutput.Text = FormatArtifact(artifact) + "\r\n\r\nNOT EXECUTED. Inspect only writes the quarantine/evidence. Preview and protected install are separate.";
            _status.Text = "Installer inspected; nothing was executed.";
        }
        catch (Exception ex) { _installerOutput.Text = "Inspection unavailable: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task PreviewInstallAsync()
    {
        if (_busy || _runtime == null || _inspected == null) return;
        SetBusy(true);
        try
        {
            var plan = await _runtime.Plans.CreateFileInstallPlanAsync(_inspected.Id, null, allowUnsigned: false);
            _installerOutput.Text = FormatPlan(plan) + "\r\n\r\nThis is a preview only, not execution permission.";
            _status.Text = "File install preview created. Nothing was started.";
        }
        catch (Exception ex) { _installerOutput.Text = "Install preview unavailable: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private void LaunchUninstall()
    {
        if (_busy || !_host.Ready || _apps.SelectedItem is not AppRecord app || app.IsProtected || app.SystemComponent || !app.UninstallPossible) return;
        try { LaunchCheckedHost(HostLaunchPolicy.BuildUninstallArguments(app.Id), "uninstall"); }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchInstall()
    {
        if (_busy || !_host.Ready || _inspected == null || _inspectedUri == null || _inspected.SignatureStatus != "valid") return;
        try
        {
            var args = HostLaunchPolicy.BuildInstallArguments(_inspectedUri, _inspected.SourceKind, _inspected.Sha256);
            LaunchCheckedHost(args, "install");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchWinget()
    {
        if (_busy || !_host.Ready || _wingetPreviewId == null || _wingetPreviewVersion == null || _wingetPreviewSource == null) return;
        try
        {
            var args = HostLaunchPolicy.BuildWingetInstallArguments(_wingetPreviewId, _wingetPreviewVersion, _wingetPreviewSource);
            LaunchCheckedHost(args, "Winget install");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchWingetUninstall()
    {
        if (_busy || !_host.Ready) return;
        try
        {
            var args = HostLaunchPolicy.BuildWingetUninstallArguments(_wingetId.Text.Trim(), CurrentWingetSource());
            LaunchCheckedHost(args, "Winget uninstall");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchWingetUpgrade()
    {
        if (_busy || !_host.Ready) return;
        try
        {
            var args = HostLaunchPolicy.BuildWingetUpgradeArguments(_wingetId.Text.Trim(), CurrentWingetSource(), _wingetTargetVersion.Text.Trim());
            LaunchCheckedHost(args, "Winget upgrade");
        }
        catch (Exception ex) { ShowLaunchError(ex); }
    }

    private void LaunchCheckedHost(string arguments, string kind)
    {
        var info = HostLaunchPolicy.CreateStartInfo(arguments);
        Process.Start(info);
        _hostRequestedAt = DateTimeOffset.UtcNow;
        RefreshHostResultView();
        _status.Text = $"UAC / protected host {kind} intent submitted. Complete the host's own confirmation window; this GUI is not the executor.";
    }

    private void ShowLaunchError(Exception ex)
    {
        if (ex is Win32Exception win && win.NativeErrorCode == 1223)
            _status.Text = "UAC was cancelled. Nothing was started.";
        else
            _status.Text = "Protected host was not started: " + ex.Message;
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        _refresh.Enabled = !value;
        _wingetSearch.Enabled = !value;
        _wingetPreview.Enabled = !value;
        _inspect.Enabled = !value;
        _previewInstall.Enabled = !value;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var app = _apps.SelectedItem as AppRecord;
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
            ? "Protected host not deployed"
            : canHostGitHubUpgrade ? "Start protected GitHub upgrade…" : "GitHub upgrade unavailable";
        _gitHubUpgradeHint.Text = app == null
            ? "Select an application, then run the read-only GitHub update check."
            : !gitHubEligible
                ? gitHubReason
                : !_host.Ready
                    ? "Protected host not ready: " + _host.Reason + " Once a signed protected host is deployed: " + gitHubReason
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
        _runUninstall.Text = _host.Ready ? "Start protected uninstall…" : "Protected host not deployed";
        _runInstall.Text = _host.Ready ? "Start protected install…" : "Protected host not deployed";
        _runWinget.Text = !_host.Ready
            ? "Protected host not deployed"
            : canHostWinget ? "Start protected Winget install…" : "Preview exact Winget version first";
        _wingetUninstall.Text = !_host.Ready
            ? "Protected host not deployed"
            : canHostWingetUninstall ? "Start protected Winget uninstall…" : "Enter exact Winget id for uninstall";
        _wingetUpgrade.Text = !_host.Ready
            ? "Protected host not deployed"
            : canHostWingetUpgrade ? "Start protected Winget upgrade…" : "Enter exact id and explicit target version to upgrade";
        var canReview = !_busy && _host.Ready;
        _exportAudit.Enabled = canReview;
        _listBackups.Enabled = canReview;
        _backupChoices.Enabled = canReview;
        _restoreBackup.Enabled = canReview && _backupChoices.SelectedItem is BackupChoice choice && choice.Entry.Restorable;
    }

    private sealed class BackupChoice
    {
        public BackupChoice(HostBackupEntryView entry) => Entry = entry;
        public HostBackupEntryView Entry { get; }
        public override string ToString()
        {
            var target = Entry.DisplayTarget.Length > 72 ? Entry.DisplayTarget[..71] + "…" : Entry.DisplayTarget;
            return Entry.Category + " | " + Entry.Status + (Entry.Restorable ? " | RESTORABLE" : "") + " | " + target + " | " + Entry.Id[..8];
        }
    }

    private void DrawAppRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        e.DrawBackground();
        if (_apps.Items[e.Index] is AppRecord app)
        {
            var brush = (e.State & DrawItemState.Selected) != 0 ? SystemBrushes.HighlightText : SystemBrushes.ControlText;
            var version = app.DisplayVersion is { Length: > 28 } v ? v[..27] + "…" : app.DisplayVersion ?? "";
            var text = $"{app.DisplayName}    {version}    [{app.UninstallerKind ?? "?"}]";
            e.Graphics.DrawString(text, e.Font ?? Font, brush, new RectangleF(e.Bounds.X + 4, e.Bounds.Y + 2, e.Bounds.Width - 8, e.Bounds.Height - 2));
        }
        e.DrawFocusRectangle();
    }

    private static string FormatPlan(ActionPlan plan) =>
        $"PREVIEW ONLY — {plan.Summary}{Environment.NewLine}Plan id: {plan.Id}{Environment.NewLine}{Environment.NewLine}" +
        string.Join(Environment.NewLine, plan.PreviewLines) + Environment.NewLine + Environment.NewLine + plan.ConfirmationHint;

    private static string FormatArtifact(InstallerArtifact a) => string.Join(Environment.NewLine, new[]
    {
        "QUARANTINED INSTALLER EVIDENCE — NOT EXECUTED",
        $"Artifact id    : {a.Id}",
        $"File           : {a.FileName}",
        $"Size (bytes)   : {a.SizeBytes}",
        $"Source kind    : {a.SourceKind}",
        $"Source URL     : {a.SourceUrl}",
        $"Final URL      : {a.FinalUrl ?? "(no redirect)"}",
        $"SHA256         : {a.Sha256}",
        $"Expected hash  : {a.ExpectedSha256 ?? "(none pinned)"}",
        $"Authenticode   : {a.SignatureStatus}",
        $"Signer         : {a.SignerSubject ?? "unknown"}",
        $"Company/Product: {a.CompanyName ?? "unknown"} / {a.ProductName ?? "unknown"}",
        $"Trust decision : {a.TrustDecision}",
        "Trust reasons  :", string.Join(Environment.NewLine, a.TrustReasons.Select(x => "  - " + x))
    });

    private static string FormatGitHubUpdate(AppRecord app, GitHubUpdateResult result)
    {
        var lines = new List<string>
        {
            "GITHUB RELEASE UPDATE CHECK — READ-ONLY EVIDENCE",
            "No download, installer, upgrade or cleanup was started.",
            string.Empty,
            $"Application       : {app.DisplayName}",
            $"Installed version : {result.InstalledVersion ?? app.DisplayVersion ?? "unknown"}",
            $"Repository        : {(result.Repository != null ? result.Repository.Owner + "/" + result.Repository.Repository : "not mapped")}",
            $"Status            : {result.Status}",
            $"Reason            : {result.Reason ?? "(none)"}"
        };
        if (result.LatestVersion != null) lines.Add($"Latest release tag: {result.LatestVersion}");
        if (!string.IsNullOrWhiteSpace(result.ReleaseName)) lines.Add($"Release name      : {result.ReleaseName}");
        if (result.PublishedAtUtc != null) lines.Add($"Published (UTC)   : {result.PublishedAtUtc:yyyy-MM-dd HH:mm:ss}");
        if (!string.IsNullOrWhiteSpace(result.ReleaseUrl)) lines.Add($"Release page      : {result.ReleaseUrl}");
        if (result.IsPrerelease == true) lines.Add("Release is marked prerelease; no stable update conclusion is made.");
        if (result.IsDraft == true) lines.Add("Release is marked draft; no update conclusion is made.");
        lines.Add(string.Empty);
        lines.Add($"Release assets reported by GitHub ({result.Assets.Count}) — evidence only, not downloaded or verified by this app:");
        if (result.Assets.Count == 0) lines.Add("  (none reported)");
        foreach (var asset in result.Assets)
        {
            lines.Add($"  - {asset.Name}  ({asset.Size} bytes)");
            lines.Add("    GitHub digest: " + (asset.DigestSha256 ?? "not reported — host must rely on actual SHA256/signature checks"));
            lines.Add($"    {asset.DownloadUrl}");
        }
        lines.Add(string.Empty);
        lines.Add("This is a read-only update check using GitHub's public API without credentials. It does not prove the installed app came from that repository, does not validate release binaries, and creates no execution permission.");
        lines.Add(string.Empty);
        lines.Add("PROTECTED UPGRADE (GUI submits only a checked intent when eligible)");
        lines.Add("Select one .msi/.exe release asset above. The protected host will re-query this release, download to protected staging, verify the GitHub digest (when reported) plus actual SHA256/signature, and ask for its own confirmation. This GUI never downloads or executes the asset.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatScoopUpdate(AppRecord app, ScoopUpdateResult result)
    {
        var lines = new List<string>
        {
            "SCOOP UPDATE CHECK — READ-ONLY LOCAL EVIDENCE",
            "No scoop command, PowerShell, download, installer, upgrade or cleanup was started. Scoop files were only read.",
            string.Empty,
            $"Application           : {app.DisplayName}",
            $"Install location      : {app.InstallLocation ?? "(not recorded)"}",
            $"Scoop app             : {result.AppName ?? "not mapped"}",
            $"Scoop root            : {result.ScoopRoot ?? "unavailable"}",
            $"Bucket                : {result.Bucket ?? "not resolved"}",
            $"Installed version     : {result.InstalledVersion ?? "unknown"}",
            $"Available version     : {result.AvailableVersion ?? "unknown"}",
            $"Status                : {result.Status}",
            $"Reason                : {result.Reason ?? "(none)"}",
            $"Installed metadata    : {result.InstalledManifestPath ?? "(not found)"}",
            $"Available manifest    : {result.AvailableManifestPath ?? "(not found)"}",
            string.Empty,
            "The app mapping comes only from an InstallLocation under <Scoop root>\\apps\\<app>; display names are never guessed. Bucket manifests are matched by exact app name and ambiguous buckets, conflicting versions or unreadable metadata return Unknown. This check does not validate upgrades or create any upgrade permission."
        };
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatWingetEvidence(string requestedSource, WingetSourceInfo? source, WingetPackageEvidence evidence)
    {
        var lines = new List<string>
        {
            "STRUCTURED WINGET EVIDENCE — READ-ONLY, NOT EXECUTION",
            $"Requested registered source: {requestedSource}",
            $"Package: {evidence.Name} [{evidence.Id}]  version {evidence.Version}",
            $"Publisher: {evidence.Publisher}",
            "Manifest installer entries: " + evidence.Installers.Count
        };
        if (source == null)
            lines.Add("Source metadata: unavailable (source listing failed); the host must re-check before its own confirmation.");
        else
        {
            lines.Add($"Source metadata reported by Winget: name={source.Name}; type={source.Type}; argument={source.Argument}");
            lines.Add("Source data/identifier: " + (source.Data ?? "(none)") + " / " + (source.Identifier ?? "(none)"));
            lines.Add("Source trust metadata: " + (source.TrustLevel ?? "(none reported)") + (source.IsOfficialMicrosoftStable ? " — matches official Microsoft stable metadata" : " — NOT independently verified; custom/third-party source risk"));
        }
        for (var i = 0; i < evidence.Installers.Count; i++)
        {
            var item = evidence.Installers[i];
            lines.Add($"  Installer #{i + 1}: type={item.Type}; arch={item.Architecture ?? "unspecified"}; scope={item.Scope ?? "unspecified"}; locale={item.Locale ?? "unspecified"}");
            lines.Add("    URL: " + item.Url);
            lines.Add("    SHA256: " + (item.Sha256 ?? "NONE — no manifest hash; integrity depends on source/TLS/Winget trust policy"));
        }
        if (!evidence.Installers.Any(x => x.Sha256 == null) && evidence.Installers.Count > 0)
            lines.Add("Hashes: manifest-supplied values displayed; GUI does not download or independently verify the installer.");
        else
            lines.Add("RISK: one or more installers have no manifest SHA256; this is shown for the user's informed decision and is not a blanket refusal.");
        if (evidence.Installers.Count > 1)
            lines.Add("RISK: multiple installers exist; Winget chooses its platform default. The host does not pass installer-index/architecture/scope; actual chosen installer may differ.");
        lines.Add("The protected host re-fetches source/manifest evidence before its own confirmation and revalidates before execution.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "\r\n… truncated for display …";
    private static string? EmptyToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static bool Contains(string? value, string needle) => value?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
}
