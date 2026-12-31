/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using BCU_agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

/// <summary>
/// Hidden STA tests for the original-BCU Octokit repository search dialog. Every gateway is a fake;
/// browser/clipboard operations are injected delegates. No real network, browser or clipboard is used.
/// The original assembly is loaded through reflection, matching the other original-dialog tests.
/// </summary>
[TestClass]
public sealed class OriginalGitHubSearchUiTests
{
    private const string OriginalAssemblyName = "BCUninstaller.dll";
    private const string SafeNamespace = "BulkCrapUninstaller.SafeOperations.";
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 31, 2, 0, 0, TimeSpan.Zero);
    private static readonly Lazy<Assembly> OriginalAssembly = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, OriginalAssemblyName);
        Assert.IsTrue(File.Exists(path),
            "Build the original BulkCrapUninstaller project before running these tests: " + path);
        return Assembly.LoadFrom(path);
    });

    private sealed class FakeSearchGateway : IGitHubRepositorySearchGateway
    {
        private int _calls;

        public Func<string, int, CancellationToken, Task<GitHubGatewayResult<GitHubRepositorySearchPage>>> Handler { get; init; } =
            (_, _, _) => Task.FromResult(Ok());

        public int Calls => Volatile.Read(ref _calls);
        public string? LastQuery { get; private set; }
        public int LastPerPage { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public Task<GitHubGatewayResult<GitHubRepositorySearchPage>> SearchRepositoriesAsync(
            string query, int perPage, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            LastQuery = query;
            LastPerPage = perPage;
            LastToken = cancellationToken;
            return Handler(query, perPage, cancellationToken);
        }
    }

    private static GitHubRepositorySearchItem Item(
        string owner = "acme",
        string name = "demo",
        string? fullName = null,
        string? description = "Demo repository",
        string? htmlUrl = null,
        int stars = 12345,
        string? language = "C#",
        DateTimeOffset? updatedAt = null) => new(
            owner,
            name,
            fullName ?? owner + "/" + name,
            description ?? string.Empty,
            htmlUrl ?? "https://github.com/" + owner + "/" + name,
            stars,
            language,
            updatedAt ?? BaseTime);

    private static GitHubGatewayResult<GitHubRepositorySearchPage> Ok(
        GitHubRepositorySearchItem[]? items = null, int? totalCount = null, bool incomplete = false)
    {
        items ??= Array.Empty<GitHubRepositorySearchItem>();
        return GitHubGatewayResult<GitHubRepositorySearchPage>.Ok(
            new GitHubRepositorySearchPage(items, totalCount ?? items.Length, incomplete));
    }

    private static Task<GitHubGatewayResult<GitHubRepositorySearchPage>> OkTask(params GitHubRepositorySearchItem[] items) =>
        Task.FromResult(Ok(items));

    private static Task<GitHubGatewayResult<GitHubRepositorySearchPage>> FailTask(GitHubGatewayFailure failure) =>
        Task.FromResult(GitHubGatewayResult<GitHubRepositorySearchPage>.Fail(failure));

    // ---------------------------------------------------------------------
    // Opening, initial state and menus
    // ---------------------------------------------------------------------

    [TestMethod]
    public void Constructor_IsOffline_InitializesChineseReadOnlyUiAndDisabledActions()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway();
            var opened = new List<Uri>();
            var copied = new List<string>();
            using var dialog = CreateDialog(gateway, opened.Add, copied.Add);

            Assert.AreEqual(0, gateway.Calls, "Constructing/opening the dialog must never query GitHub.");
            StringAssert.Contains(dialog.Text, "GitHub 仓库搜索");
            var title = Field<Label>(dialog, "_titleLabel");
            StringAssert.Contains(title.Text, "GitHub 仓库搜索（只读，由 Octokit.NET 官方 SDK 提供）");
            StringAssert.Contains(Field<Label>(dialog, "_subtitleLabel").Text, "只读");

            var query = Field<TextBox>(dialog, "_query");
            Assert.AreEqual("例如：Obsidian 或 owner/repo", query.PlaceholderText);
            Assert.IsTrue(query.Enabled);

            var maximum = Field<ComboBox>(dialog, "_maxResults");
            Assert.AreEqual(ComboBoxStyle.DropDownList, maximum.DropDownStyle);
            CollectionAssert.AreEqual(new object[] { 10, 20, 30 }, maximum.Items.Cast<object>().ToArray());
            Assert.AreEqual(10, (int)maximum.SelectedItem!);

            var status = Field<Label>(dialog, "_statusLabel");
            Assert.IsTrue(HasChinese(status.Text));
            StringAssert.Contains(status.Text, "尚未搜索");
            StringAssert.Contains(status.Text, "不会联网");

            var results = Field<ListView>(dialog, "_results");
            Assert.AreEqual(View.Details, results.View);
            Assert.IsTrue(results.FullRowSelect);
            Assert.IsFalse(results.MultiSelect);
            Assert.IsTrue(results.GridLines);
            Assert.AreEqual(5, results.Columns.Count);
            StringAssert.Contains(results.Columns[0].Text, "仓库");
            StringAssert.Contains(results.Columns[1].Text, "描述");
            StringAssert.Contains(results.Columns[2].Text, "语言");
            StringAssert.Contains(results.Columns[3].Text, "Stars");
            StringAssert.Contains(results.Columns[4].Text, "最近更新");
            Assert.AreEqual(0, results.Items.Count);

            var details = Field<RichTextBox>(dialog, "_details");
            Assert.IsTrue(details.ReadOnly);
            Assert.IsTrue(details.WordWrap);
            Assert.IsTrue(HasChinese(details.Text));
            StringAssert.Contains(details.Text, "尚未选择");

            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_copyButton").Enabled);
            Assert.AreEqual(0, opened.Count);
            Assert.AreEqual(0, copied.Count);
        });
    }

    [TestMethod]
    public void MaximumResultsOptions_MapToPerPageTwentyAndThirty()
    {
        RunOnSta(() =>
        {
            foreach (var (index, expected) in new[] { (1, 20), (2, 30), (0, 10) })
            {
                var gateway = new FakeSearchGateway();
                using var dialog = CreateDialog(gateway);
                Prepare(dialog);
                var maximum = Field<ComboBox>(dialog, "_maxResults");
                maximum.SelectedIndex = index;
                Assert.AreEqual(expected, (int)maximum.SelectedItem!);
                Field<TextBox>(dialog, "_query").Text = "limit-check";
                var search = Field<Button>(dialog, "_search");
                ClickButton(search);
                WaitFor(() => gateway.Calls == 1 && search.Enabled, "search with mapped limit should complete");
                Assert.AreEqual(expected, gateway.LastPerPage);
                Assert.AreEqual("limit-check", gateway.LastQuery);
                Assert.AreEqual(1, gateway.Calls, "exactly one gateway call expected");
            }
        });
    }

    [TestMethod]
    public void EnterKeyInQuery_StartsOneReadOnlySearch()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => OkTask(Item()) };
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            var query = Field<TextBox>(dialog, "_query");
            query.Text = "Obsidian";
            InvokePrivate(dialog, "Query_KeyDown", query, new KeyEventArgs(Keys.Enter));
            var search = Field<Button>(dialog, "_search");
            WaitFor(() => gateway.Calls == 1 && search.Enabled && Field<ListView>(dialog, "_results").Items.Count == 1,
                "Enter in the query box should run the same read-only search");
            Assert.AreEqual(1, gateway.Calls);
            Assert.AreEqual("Obsidian", gateway.LastQuery);
        });
    }

    [TestMethod]
    public void MainWindowSecurityToolsMenu_AddsAlwaysAvailableReadOnlyGitHubSearchEntry()
    {
        var root = FindRepoRoot();
        var source = ReadSource(root, "source/BulkCrapUninstaller/Forms/Windows/MainWindow.ProtectedUninstall.cs");
        StringAssert.Contains(source, "private ToolStripMenuItem _gitHubSearchMenuItem;");
        StringAssert.Contains(source, "_gitHubSearchMenuItem = new ToolStripMenuItem(\"GitHub 仓库搜索（Octokit，只读）…\")");
        StringAssert.Contains(source, "Name = \"gitHubSearchMenuItem\"");
        StringAssert.Contains(source, "_gitHubSearchMenuItem.Click += (_, _) => OpenGitHubSearchDialog();");
        StringAssert.Contains(source, "private void OpenGitHubSearchDialog()");
        StringAssert.Contains(source, "using var dialog = new GitHubSearchDialog();");
        StringAssert.Contains(source, "dialog.ShowDialog(this);");

        var rangeStart = source.IndexOf("_protectedToolsMenu.DropDownItems.AddRange", StringComparison.Ordinal);
        Assert.IsTrue(rangeStart >= 0, "security tools AddRange not found");
        var rangeEnd = source.IndexOf("});", rangeStart, StringComparison.Ordinal);
        Assert.IsTrue(rangeEnd > rangeStart, "security tools AddRange terminator not found");
        var menuArray = source.Substring(rangeStart, rangeEnd - rangeStart);
        var hostCenterIndex = menuArray.IndexOf("_hostCenterMenuItem,", StringComparison.Ordinal);
        var gitHubIndex = menuArray.IndexOf("_gitHubSearchMenuItem,", StringComparison.Ordinal);
        var selectionIndex = menuArray.IndexOf("_protectedSelectionStatusMenuItem,", StringComparison.Ordinal);
        Assert.IsTrue(hostCenterIndex >= 0 && gitHubIndex > hostCenterIndex && selectionIndex > gitHubIndex,
            "GitHub search should follow host center and precede the disabled selection-status row.");
        Assert.IsFalse(source.Contains("_gitHubSearchMenuItem.Enabled", StringComparison.Ordinal),
            "the GitHub search entry must stay enabled regardless of host readiness or list selection.");
        var safeMode = ReadSource(root, "source/BulkCrapUninstaller/Forms/Windows/MainWindow.SafeMode.cs");
        Assert.IsFalse(safeMode.Contains("_gitHubSearchMenuItem", StringComparison.Ordinal),
            "safe mode must not disable the read-only GitHub search entry.");
    }

    [TestMethod]
    public void DialogSource_UsesOnlySharedSearchServiceForNetwork()
    {
        var root = FindRepoRoot();
        var dialogSource = ReadSource(root, "source/BulkCrapUninstaller/SafeOperations/GitHubSearchDialog.cs");
        var helperSource = ReadSource(root, "source/BulkCrapUninstaller/SafeOperations/GitHubSearchUiSupport.cs");
        StringAssert.Contains(dialogSource, "GitHubRepositorySearchService");
        StringAssert.Contains(dialogSource, "_service.SearchAsync(query, maximumResults, token)");
        foreach (var forbidden in new[] { "HttpClient", "WebClient", "HttpWebRequest", "DownloadFile", "gh.exe", "powershell", "cmd.exe" })
            Assert.IsFalse(dialogSource.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                "dialog must not contain its own network/shell implementation: " + forbidden);
        Assert.IsFalse(helperSource.Contains("HttpClient", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(dialogSource, "UseShellExecute = true");
        StringAssert.Contains(dialogSource, "Process.Start");
        StringAssert.Contains(dialogSource, "Clipboard.SetText");
    }

    // ---------------------------------------------------------------------
    // Input validation / boundaries
    // ---------------------------------------------------------------------

    [TestMethod]
    public void InvalidQueries_NeverCallGateway_AndShowChineseNoRequestReason()
    {
        RunOnSta(() =>
        {
            var cases = new (string Query, string Expected)[]
            {
                ("", "请输入"),
                ("   ", "请输入"),
                ("\n", "无效"),
                ("\0", "无效"),
                ("abc\0def", "无效"),
                ("abc\n", "无效"),
                ("x" + '\u0001' + "y", "无效"),
                (new string('a', 257), "无效")
            };
            foreach (var (value, expected) in cases)
            {
                var gateway = new FakeSearchGateway();
                using var dialog = CreateDialog(gateway);
                Prepare(dialog);
                var query = Field<TextBox>(dialog, "_query");
                query.Text = value;
                Assert.AreEqual(value, query.Text, "the query seam must receive the full requested input");
                ClickButton(Field<Button>(dialog, "_search"));
                Application.DoEvents();
                Assert.AreEqual(0, gateway.Calls, "invalid query must be rejected before reaching the gateway");
                var status = Field<Label>(dialog, "_statusLabel").Text;
                Assert.IsTrue(HasChinese(status), "status must explain the rejection in Chinese");
                StringAssert.Contains(status, expected);
                Assert.IsTrue(Field<Button>(dialog, "_search").Enabled);
                Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
                Assert.IsFalse(Field<Button>(dialog, "_copyButton").Enabled);
                Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
            }
        });
    }

    [TestMethod]
    public void QueryPolicy_RejectsControlCharactersAtEdgesAndHonorsExactLengthBoundary()
    {
        foreach (var (value, expectedValid, expectedQuery) in new (string, bool, string)[]
                 {
                     (new string('a', 256), true, new string('a', 256)),
                     ("  " + new string('b', 256) + "  ", true, new string('b', 256)),
                     (new string('c', 257), false, ""),
                     ("abc\n", false, ""),
                     ("\nabc", false, ""),
                     ("abc\0def", false, ""),
                     ("abc" + '\t' + "def", false, ""),
                     ("   ", false, ""),
                     ("", false, "")
                 })
        {
            var args = new object?[] { value, null, null };
            var ok = (bool)InvokeStatic("GitHubSearchUiSupport", "TryNormalizeQuery", args)!;
            Assert.AreEqual(expectedValid, ok, "unexpected query acceptance for length " + value.Length);
            if (expectedValid)
            {
                Assert.AreEqual(expectedQuery, (string)args[1]!);
                Assert.AreEqual(string.Empty, (string)args[2]!);
            }
            else
            {
                Assert.IsTrue(HasChinese((string)args[2]!), "rejection reason must be Chinese");
            }
        }
    }

    [TestMethod]
    public void MaximumLengthQuery_IsAcceptedByDialogAndSentTrimmed()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway();
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            var boundary = new string('k', 256);
            Field<TextBox>(dialog, "_query").Text = "  " + boundary + "  ";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            WaitFor(() => gateway.Calls == 1 && search.Enabled, "256-character query should be sent after trimming spaces");
            Assert.AreEqual(boundary, gateway.LastQuery);
            Assert.AreEqual(256, gateway.LastQuery!.Length);
            Assert.IsTrue(HasChinese(Field<Label>(dialog, "_statusLabel").Text));
        });
    }

    // ---------------------------------------------------------------------
    // Async busy guard, mapping, details and actions
    // ---------------------------------------------------------------------

    [TestMethod]
    public void BusySearch_DisablesInputsIgnoresReentry_AndRestoresAfterCompletion()
    {
        RunOnSta(() =>
        {
            var completion = new TaskCompletionSource<GitHubGatewayResult<GitHubRepositorySearchPage>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => completion.Task };
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            var query = Field<TextBox>(dialog, "_query");
            var maximum = Field<ComboBox>(dialog, "_maxResults");
            var search = Field<Button>(dialog, "_search");
            var results = Field<ListView>(dialog, "_results");
            var details = Field<RichTextBox>(dialog, "_details");
            var status = Field<Label>(dialog, "_statusLabel");
            var open = Field<Button>(dialog, "_openButton");
            var copy = Field<Button>(dialog, "_copyButton");

            query.Text = "obsidian";
            ClickButton(search);
            Assert.AreEqual(1, gateway.Calls);
            Assert.IsFalse(search.Enabled);
            Assert.IsFalse(query.Enabled);
            Assert.IsFalse(maximum.Enabled);
            Assert.IsFalse(results.Enabled);
            Assert.IsFalse(details.Enabled);
            Assert.IsFalse(open.Enabled);
            Assert.IsFalse(copy.Enabled);
            Assert.IsTrue(HasChinese(status.Text));
            StringAssert.Contains(status.Text, "正在");

            // Disabled button click must do nothing, and even a direct handler reentry must be guarded.
            ClickButton(search);
            query.Text = "must-not-run";
            InvokePrivate(dialog, "SearchButton_Click", search, EventArgs.Empty);
            Application.DoEvents();
            Assert.AreEqual(1, gateway.Calls);
            Assert.AreEqual("obsidian", gateway.LastQuery);

            completion.TrySetResult(Ok(new[] { Item(description: "Deferred result") }));
            WaitFor(() => search.Enabled && results.Items.Count == 1,
                "completed search should restore the UI and populate one row");
            Assert.AreEqual(1, gateway.Calls);
            Assert.IsTrue(query.Enabled);
            Assert.IsTrue(maximum.Enabled);
            Assert.IsTrue(results.Enabled);
            Assert.IsTrue(details.Enabled);
            Assert.IsFalse(open.Enabled, "no row is auto-selected, so actions stay disabled");
            Assert.IsFalse(copy.Enabled);
            StringAssert.Contains(status.Text, "找到 1 个仓库");
            StringAssert.Contains(status.Text, "未下载或执行任何内容");
            StringAssert.Contains(Field<ListView>(dialog, "_results").Items[0].SubItems[1].Text, "Deferred result");
        });
    }

    [TestMethod]
    public void SuccessfulSearch_MapsCanonicalRowsAndFullDetails_AndPassesOnlyCanonicalUrlsToDelegates()
    {
        RunOnSta(() =>
        {
            var longDescription = "用于整理笔记和知识库的演示应用；\r\n" + new string('长', 220) + "\n（完整描述结尾）";
            var harmlessFirst = Item(
                owner: "acme", name: "demo", fullName: "untrusted/other-name",
                description: longDescription, htmlUrl: "javascript:alert(1)", stars: 12345, language: "C#");
            var harmlessSecond = Item(
                owner: "Other-Org", name: "repo.tool", fullName: "evil/full-name",
                description: string.Empty, htmlUrl: "https://evil.example/steal", stars: 0, language: null,
                updatedAt: BaseTime.AddDays(-1));
            var gateway = new FakeSearchGateway
            {
                Handler = (_, _, _) => Task.FromResult(Ok(new[] { harmlessFirst, harmlessSecond }, 42, incomplete: true))
            };
            var opened = new List<Uri>();
            var copied = new List<string>();
            using var dialog = CreateDialog(gateway, opened.Add, copied.Add);
            Prepare(dialog);
            var query = Field<TextBox>(dialog, "_query");
            var search = Field<Button>(dialog, "_search");
            var results = Field<ListView>(dialog, "_results");
            var details = Field<RichTextBox>(dialog, "_details");
            var status = Field<Label>(dialog, "_statusLabel");
            var open = Field<Button>(dialog, "_openButton");
            var copy = Field<Button>(dialog, "_copyButton");

            query.Text = "demo";
            ClickButton(search);
            WaitFor(() => search.Enabled && results.Items.Count == 2, "two valid results should populate the list");
            Assert.AreEqual("demo", gateway.LastQuery);
            Assert.AreEqual(10, gateway.LastPerPage);
            Assert.IsFalse(gateway.LastToken.IsCancellationRequested);
            StringAssert.Contains(status.Text, "搜索完成");
            StringAssert.Contains(status.Text, "找到 2 个仓库");
            StringAssert.Contains(status.Text, "42");
            StringAssert.Contains(status.Text, "不完整");
            Assert.IsTrue(HasChinese(status.Text));

            var firstRow = results.Items[0];
            Assert.AreEqual("acme/demo", firstRow.Text, "display name must be rebuilt from validated Owner and Name");
            Assert.IsInstanceOfType<GitHubRepositorySearchItem>(firstRow.Tag);
            Assert.AreSame(harmlessFirst, firstRow.Tag);
            Assert.AreEqual(longDescription, firstRow.SubItems[1].Text, "full description must be mapped");
            Assert.AreEqual("C#", firstRow.SubItems[2].Text);
            Assert.AreEqual("12345", firstRow.SubItems[3].Text);
            StringAssert.Contains(firstRow.SubItems[4].Text, "2026-12-31 02:00");
            var secondRow = results.Items[1];
            Assert.AreEqual("Other-Org/repo.tool", secondRow.Text);
            Assert.AreEqual("（无描述）", secondRow.SubItems[1].Text);
            Assert.AreEqual("未指定", secondRow.SubItems[2].Text);
            Assert.AreEqual("0", secondRow.SubItems[3].Text);
            StringAssert.Contains(secondRow.SubItems[4].Text, "2026-12-30 02:00");

            Assert.AreEqual(0, results.SelectedIndices.Count, "search completion must not auto-select a row");
            Assert.IsFalse(open.Enabled);
            Assert.IsFalse(copy.Enabled);
            StringAssert.Contains(details.Text, "尚未选择");

            results.SelectedIndices.Clear();
            results.SelectedIndices.Add(0);
            Application.DoEvents();
            Assert.IsTrue(open.Enabled);
            Assert.IsTrue(copy.Enabled);
            StringAssert.Contains(details.Text, "仓库：acme/demo");
            StringAssert.Contains(details.Text, "描述：" + longDescription);
            StringAssert.Contains(details.Text, "URL：https://github.com/acme/demo");
            StringAssert.Contains(details.Text, "语言：C#");
            StringAssert.Contains(details.Text, "Stars：12345");
            StringAssert.Contains(details.Text, "最近更新：2026-12-31 02:00");
            Assert.IsFalse(details.Text.Contains("javascript:alert(1)", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(details.Text.Contains("untrusted/other-name", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(details.Text.Contains("evil.example", StringComparison.OrdinalIgnoreCase));

            ClickButton(open);
            Assert.AreEqual(1, opened.Count);
            Assert.AreEqual("https://github.com/acme/demo", opened[0].AbsoluteUri);
            Assert.AreEqual(Uri.UriSchemeHttps, opened[0].Scheme);
            Assert.AreEqual("github.com", opened[0].Host);
            Assert.AreEqual("/acme/demo", opened[0].AbsolutePath);
            StringAssert.Contains(status.Text, "打开仓库页面");

            ClickButton(copy);
            Assert.AreEqual(1, copied.Count);
            Assert.AreEqual("https://github.com/acme/demo", copied[0]);
            StringAssert.Contains(status.Text, "已复制仓库地址");

            results.SelectedIndices.Clear();
            results.SelectedIndices.Add(1);
            Application.DoEvents();
            Assert.IsTrue(open.Enabled);
            Assert.IsTrue(copy.Enabled);
            StringAssert.Contains(details.Text, "仓库：Other-Org/repo.tool");
            StringAssert.Contains(details.Text, "URL：https://github.com/Other-Org/repo.tool");
            StringAssert.Contains(details.Text, "语言：未指定");
            StringAssert.Contains(details.Text, "Stars：0");
            StringAssert.Contains(details.Text, "（该仓库未提供描述）");
            Assert.IsFalse(details.Text.Contains("evil/full-name", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(details.Text.Contains("evil.example", StringComparison.OrdinalIgnoreCase));
            ClickButton(copy);
            ClickButton(open);
            Assert.AreEqual(2, copied.Count);
            Assert.AreEqual("https://github.com/Other-Org/repo.tool", copied[1]);
            Assert.AreEqual(2, opened.Count);
            Assert.AreEqual("https://github.com/Other-Org/repo.tool", opened[1].AbsoluteUri);
        });
    }

    [TestMethod]
    public void NewSearch_ClearsPreviousResultsDetailsSelectionAndActionsWhilePending()
    {
        RunOnSta(() =>
        {
            var secondCompletion = new TaskCompletionSource<GitHubGatewayResult<GitHubRepositorySearchPage>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var gateway = new FakeSearchGateway
            {
                Handler = (query, _, _) => query == "first"
                    ? OkTask(Item(name: "old-result", description: "old details"))
                    : secondCompletion.Task
            };
            var opened = new List<Uri>();
            var copied = new List<string>();
            using var dialog = CreateDialog(gateway, opened.Add, copied.Add);
            Prepare(dialog);
            var query = Field<TextBox>(dialog, "_query");
            var search = Field<Button>(dialog, "_search");
            var results = Field<ListView>(dialog, "_results");
            var details = Field<RichTextBox>(dialog, "_details");
            var status = Field<Label>(dialog, "_statusLabel");
            var open = Field<Button>(dialog, "_openButton");
            var copy = Field<Button>(dialog, "_copyButton");

            query.Text = "first";
            ClickButton(search);
            WaitFor(() => search.Enabled && results.Items.Count == 1, "first search should populate a row");
            results.SelectedIndices.Clear();
            results.SelectedIndices.Add(0);
            Application.DoEvents();
            Assert.IsTrue(open.Enabled);
            Assert.IsTrue(copy.Enabled);
            StringAssert.Contains(details.Text, "old details");

            query.Text = "second";
            ClickButton(search);
            Assert.AreEqual(2, gateway.Calls);
            Assert.IsFalse(search.Enabled);
            Assert.AreEqual(0, results.Items.Count, "new search must clear old rows before awaiting");
            Assert.AreEqual(0, results.SelectedIndices.Count);
            StringAssert.Contains(details.Text, "尚未选择");
            Assert.IsFalse(details.Text.Contains("old details", StringComparison.Ordinal));
            Assert.IsFalse(open.Enabled);
            Assert.IsFalse(copy.Enabled);
            StringAssert.Contains(status.Text, "正在搜索");
            Assert.IsTrue(HasChinese(status.Text));

            secondCompletion.TrySetResult(Ok(new[] { Item(name: "new-result", description: "new details") }));
            WaitFor(() => search.Enabled && results.Items.Count == 1, "second search should render its own result");
            Assert.AreEqual("acme/new-result", results.Items[0].Text);
            StringAssert.Contains(results.Items[0].SubItems[1].Text, "new details");
            Assert.IsFalse(open.Enabled);
            Assert.IsFalse(copy.Enabled);
            Assert.AreEqual(0, opened.Count);
            Assert.AreEqual(0, copied.Count);
        });
    }

    [TestMethod]
    public void DelegateFailures_ShowChineseStatusWithoutCrashingOrDroppingSelection()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => OkTask(Item()) };
            var opened = new List<Uri>();
            var copied = new List<string>();
            using var dialog = CreateDialog(
                gateway,
                uri => { opened.Add(uri); throw new InvalidOperationException("fake browser failure"); },
                text => { copied.Add(text); throw new InvalidOperationException("fake clipboard failure"); });
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "delegate-failure";
            var search = Field<Button>(dialog, "_search");
            var results = Field<ListView>(dialog, "_results");
            ClickButton(search);
            WaitFor(() => search.Enabled && results.Items.Count == 1, "baseline result should render");
            results.SelectedIndices.Clear();
            results.SelectedIndices.Add(0);
            Application.DoEvents();
            var open = Field<Button>(dialog, "_openButton");
            var copy = Field<Button>(dialog, "_copyButton");
            var status = Field<Label>(dialog, "_statusLabel");
            var details = Field<RichTextBox>(dialog, "_details");
            var beforeDetails = details.Text;

            ClickButton(open);
            Assert.AreEqual(1, opened.Count);
            Assert.AreEqual("https://github.com/acme/demo", opened[0].AbsoluteUri);
            Assert.IsTrue(HasChinese(status.Text));
            StringAssert.Contains(status.Text, "无法打开仓库页面");
            StringAssert.Contains(status.Text, "InvalidOperationException");
            Assert.IsTrue(open.Enabled);
            Assert.IsTrue(copy.Enabled);
            Assert.AreEqual(1, results.Items.Count);
            Assert.AreEqual(beforeDetails, details.Text);

            ClickButton(copy);
            Assert.AreEqual(1, copied.Count);
            Assert.AreEqual("https://github.com/acme/demo", copied[0]);
            Assert.IsTrue(HasChinese(status.Text));
            StringAssert.Contains(status.Text, "无法复制仓库地址");
            StringAssert.Contains(status.Text, "InvalidOperationException");
            Assert.IsTrue(open.Enabled);
            Assert.IsTrue(copy.Enabled);
            Assert.AreEqual(1, results.Items.Count);
            Assert.AreEqual(beforeDetails, details.Text);
        });
    }

    [TestMethod]
    public void Results_AreCappedAtSelectedMaximumResults()
    {
        RunOnSta(() =>
        {
            var items = Enumerable.Range(0, 12)
                .Select(i => Item(name: "repo-" + i, description: "item " + i)).ToArray();
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => OkTask(items) };
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "many";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            WaitFor(() => search.Enabled && Field<ListView>(dialog, "_results").Items.Count > 0, "capped results should render");
            Assert.AreEqual(10, gateway.LastPerPage);
            Assert.AreEqual(10, Field<ListView>(dialog, "_results").Items.Count);
            StringAssert.Contains(Field<Label>(dialog, "_statusLabel").Text, "找到 10 个仓库");
            StringAssert.Contains(Field<Label>(dialog, "_statusLabel").Text, "12");
        });
    }

    // ---------------------------------------------------------------------
    // Failure / empty states
    // ---------------------------------------------------------------------

    [TestMethod]
    public void EmptySearchResult_ShowsChineseNoResultMessageAndDisablesActions()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway();
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "definitely-no-such-repo";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            WaitFor(() => search.Enabled && Field<Label>(dialog, "_statusLabel").Text.Contains("未找到", StringComparison.Ordinal),
                "empty result should show a Chinese no-result status");
            var status = Field<Label>(dialog, "_statusLabel").Text;
            Assert.IsTrue(HasChinese(status));
            StringAssert.Contains(status, "无结果");
            Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
            StringAssert.Contains(Field<RichTextBox>(dialog, "_details").Text, "尚未选择");
            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_copyButton").Enabled);
            Assert.IsTrue(search.Enabled);
            Assert.IsTrue(Field<TextBox>(dialog, "_query").Enabled);
        });
    }

    [TestMethod]
    public void RateLimitedResult_ShowsChineseThrottleStatusAndRecovers()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => FailTask(GitHubGatewayFailure.RateLimited) };
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "rate-limited";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            WaitFor(() => search.Enabled && Field<Label>(dialog, "_statusLabel").Text.Contains("失败", StringComparison.Ordinal),
                "rate-limited result should show a Chinese failure status");
            var status = Field<Label>(dialog, "_statusLabel").Text;
            Assert.IsTrue(HasChinese(status));
            StringAssert.Contains(status, "限流");
            StringAssert.Contains(status, "GitHub 仓库搜索失败");
            Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
            StringAssert.Contains(Field<RichTextBox>(dialog, "_details").Text, "尚未选择");
            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_copyButton").Enabled);
            Assert.IsTrue(Field<TextBox>(dialog, "_query").Enabled);
            Assert.IsTrue(Field<ComboBox>(dialog, "_maxResults").Enabled);
        });
    }

    [TestMethod]
    public void NetworkFailure_ShowsChineseNetworkStatusAndRecovers()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => FailTask(GitHubGatewayFailure.Network) };
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "offline";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            WaitFor(() => search.Enabled && Field<Label>(dialog, "_statusLabel").Text.Contains("失败", StringComparison.Ordinal),
                "network failure should show a Chinese failure status");
            var status = Field<Label>(dialog, "_statusLabel").Text;
            Assert.IsTrue(HasChinese(status));
            StringAssert.Contains(status, "网络");
            StringAssert.Contains(status, "失败");
            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_copyButton").Enabled);
            Assert.IsTrue(search.Enabled);
            Assert.IsTrue(Field<TextBox>(dialog, "_query").Enabled);
        });
    }

    [TestMethod]
    public void GatewayServiceFailures_ShowChineseFailureAndRecover()
    {
        RunOnSta(() =>
        {
            foreach (var failure in new[]
                     {
                         GitHubGatewayFailure.Forbidden, GitHubGatewayFailure.NotFound,
                         GitHubGatewayFailure.ApiError, GitHubGatewayFailure.Unknown
                     })
            {
                var gateway = new FakeSearchGateway { Handler = (_, _, _) => FailTask(failure) };
                using var dialog = CreateDialog(gateway);
                Prepare(dialog);
                Field<TextBox>(dialog, "_query").Text = "failure-" + failure;
                var search = Field<Button>(dialog, "_search");
                ClickButton(search);
                var status = Field<Label>(dialog, "_statusLabel");
                WaitFor(() => search.Enabled && status.Text.Contains("失败", StringComparison.Ordinal),
                    "service failure should be displayed: " + failure);
                Assert.IsTrue(HasChinese(status.Text));
                StringAssert.Contains(status.Text, "GitHub 仓库搜索失败");
                Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
                Assert.IsTrue(search.Enabled);
                Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
            }
        });
    }

    [TestMethod]
    public void GatewayException_ShowsChineseFailureInsteadOfCrashing()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway
            {
                Handler = (_, _, _) => throw new InvalidOperationException("fake transport explosion")
            };
            using var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "throwing";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            var status = Field<Label>(dialog, "_statusLabel");
            WaitFor(() => search.Enabled && status.Text.Contains("失败", StringComparison.Ordinal),
                "gateway exception should be caught and reported in Chinese");
            Assert.IsTrue(HasChinese(status.Text));
            StringAssert.Contains(status.Text, "InvalidOperationException");
            StringAssert.Contains(status.Text, "未下载或执行任何内容");
            Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
            StringAssert.Contains(Field<RichTextBox>(dialog, "_details").Text, "尚未选择");
            Assert.IsTrue(search.Enabled);
            Assert.IsTrue(Field<TextBox>(dialog, "_query").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
        });
    }

    [TestMethod]
    public void SearchTimeout_ShowsChineseTimeoutStatusAndRecovers()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway
            {
                Handler = async (_, _, cancellationToken) =>
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return Ok();
                }
            };
            var service = new GitHubRepositorySearchService(gateway, TimeSpan.FromMilliseconds(100));
            using var dialog = CreateDialog(service);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "slow";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            var status = Field<Label>(dialog, "_statusLabel");
            WaitFor(() => search.Enabled && status.Text.Contains("超时", StringComparison.Ordinal),
                "timeout should show a clear Chinese timeout status");
            Assert.IsTrue(HasChinese(status.Text));
            StringAssert.Contains(status.Text, "超时");
            Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
            Assert.IsTrue(search.Enabled);
            Assert.IsTrue(Field<TextBox>(dialog, "_query").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
        });
    }

    // ---------------------------------------------------------------------
    // Canonical URL policy and malicious tags
    // ---------------------------------------------------------------------

    [TestMethod]
    public void RepositoryPolicy_RebuildsUrlFromValidatedParts_AndRejectsUnsafeInputs()
    {
        var valid = new GitHubRepositorySearchItem(
            "Acme-Org", "repo.name", "evil.com/attacker?x=1", "description",
            "javascript:alert(1)", 5, "C#", BaseTime);
        Assert.IsTrue(TryCanonical(valid, out var uri, out var reason));
        Assert.AreEqual("https://github.com/Acme-Org/repo.name", uri!.AbsoluteUri);
        Assert.AreEqual(string.Empty, reason);
        Assert.IsFalse(uri.AbsoluteUri.Contains("evil", StringComparison.OrdinalIgnoreCase));

        Assert.IsTrue(TryCanonical(Item(owner: "a", name: "a"), out var shortName, out _));
        Assert.AreEqual("https://github.com/a/a", shortName!.AbsoluteUri);
        Assert.IsTrue(TryCanonical(Item(owner: new string('A', 39), name: new string('b', 100)), out var maxBoundary, out _));
        Assert.AreEqual(39, maxBoundary!.Segments[1].Trim('/').Length);
        Assert.IsTrue(TryCanonical(Item(owner: "acme", name: ".github"), out var dotRepo, out _));
        Assert.AreEqual("https://github.com/acme/.github", dotRepo!.AbsoluteUri);

        var invalidItems = new (string? Owner, string? Name, string Label)[]
        {
            ("evil.com", "x", "owner with dot"),
            ("evil_com", "x", "owner with underscore"),
            ("-acme", "x", "owner leading hyphen"),
            ("acme-", "x", "owner trailing hyphen"),
            ("ac me", "x", "owner whitespace"),
            ("acme\n", "x", "owner trailing newline"),
            ("acme\0", "x", "owner trailing NUL"),
            (new string('a', 40), "x", "owner too long"),
            ("", "x", "empty owner"),
            (null, "x", "null owner"),
            ("acme", ".", "dot repository"),
            ("acme", "..", "dot-dot repository"),
            ("acme", "demo?x=1", "query in name"),
            ("acme", "demo#frag", "fragment in name"),
            ("acme", "demo/path", "slash in name"),
            ("acme", "demo\\path", "backslash in name"),
            ("acme", "demo name", "space in name"),
            ("acme", "demo:stuff", "colon in name"),
            ("acme", "demo@evil.com", "at sign in name"),
            ("acme", "demo%2f..", "percent in name"),
            ("acme", "demo\n", "trailing newline in name"),
            ("acme", "demo\0", "trailing NUL in name"),
            ("acme", "", "empty name"),
            ("acme", null, "null name"),
            ("acme", new string('b', 101), "repository too long")
        };
        foreach (var (owner, name, label) in invalidItems)
        {
            var item = new GitHubRepositorySearchItem(
                owner!, name!, "acme/demo", "desc", "https://github.com/acme/demo", 1, "C#", BaseTime);
            Assert.IsFalse(TryCanonical(item, out var rejectedUri, out var rejectedReason),
                "malicious/invalid repository must be rejected: " + label);
            Assert.IsNull(rejectedUri, "no URI may escape for " + label);
            Assert.IsTrue(HasChinese(rejectedReason), "rejection reason must be Chinese for " + label);
        }
    }

    [TestMethod]
    public void CanonicalUriDefence_AcceptsOnlyDefaultHttpsGitHubOwnerRepo()
    {
        Assert.IsTrue(TryValidateUri(new Uri("https://github.com/acme/demo"), out var valid));
        Assert.AreEqual("https://github.com/acme/demo", valid.AbsoluteUri);

        foreach (var text in new[]
                 {
                     "http://github.com/acme/demo",
                     "https://evil.com/acme/demo",
                     "https://github.com.evil.com/acme/demo",
                     "https://github.com/acme/demo?x=1",
                     "https://github.com/acme/demo#frag",
                     "https://user@github.com/acme/demo",
                     "https://github.com:444/acme/demo",
                     "https://github.com/acme/demo/extra",
                     "https://github.com/acme/..",
                     "https://github.com/evil.com/demo",
                     "javascript:alert(1)",
                     "file:///C:/Windows/System32/calc.exe"
                 })
        {
            Assert.IsFalse(TryValidateUri(new Uri(text, UriKind.Absolute), out _),
                "non-canonical URL must be rejected: " + text);
        }
    }

    [TestMethod]
    public void SearchWithOnlyMalformedRepositories_IgnoresAllRowsAndShowsChineseWarning()
    {
        RunOnSta(() =>
        {
            var page = new[]
            {
                Item(owner: "evil.com", name: "x", htmlUrl: "https://github.com/acme/demo"),
                Item(owner: "acme", name: "demo?x=1", description: "malicious"),
                Item(owner: "acme", name: "..", htmlUrl: "https://github.com/acme/demo"),
                Item(owner: "acme-", name: "demo")
            };
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => OkTask(page) };
            var opened = new List<Uri>();
            var copied = new List<string>();
            using var dialog = CreateDialog(gateway, opened.Add, copied.Add);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "malicious";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            var status = Field<Label>(dialog, "_statusLabel");
            WaitFor(() => search.Enabled && status.Text.Contains("无结果", StringComparison.Ordinal),
                "only-malformed results should be ignored with a Chinese explanation");
            Assert.AreEqual(0, Field<ListView>(dialog, "_results").Items.Count);
            StringAssert.Contains(status.Text, "已忽略 4 个格式不合法的条目");
            StringAssert.Contains(status.Text, "未下载或执行任何内容");
            Assert.IsFalse(Field<Button>(dialog, "_openButton").Enabled);
            Assert.IsFalse(Field<Button>(dialog, "_copyButton").Enabled);
            StringAssert.Contains(Field<RichTextBox>(dialog, "_details").Text, "尚未选择");
            Assert.AreEqual(0, opened.Count);
            Assert.AreEqual(0, copied.Count);
        });
    }

    [TestMethod]
    public void TamperedSelectionWithMaliciousTag_DisablesActionsAndNeverInvokesDelegates()
    {
        RunOnSta(() =>
        {
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => OkTask(Item()) };
            var opened = new List<Uri>();
            var copied = new List<string>();
            using var dialog = CreateDialog(gateway, opened.Add, copied.Add);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "tamper";
            var search = Field<Button>(dialog, "_search");
            var results = Field<ListView>(dialog, "_results");
            ClickButton(search);
            WaitFor(() => search.Enabled && results.Items.Count == 1, "valid baseline row should appear");
            results.SelectedIndices.Clear();
            results.SelectedIndices.Add(0);
            Application.DoEvents();
            Assert.IsTrue(Field<Button>(dialog, "_openButton").Enabled);
            Assert.IsTrue(Field<Button>(dialog, "_copyButton").Enabled);

            foreach (var malicious in new[]
                     {
                         new GitHubRepositorySearchItem("evil.com", "x", "acme/demo", "desc",
                             "javascript:alert(1)", 99, "C#", BaseTime),
                         new GitHubRepositorySearchItem("acme", "demo?x=1", "acme/demo", "desc",
                             "https://github.com/acme/demo", 99, "C#", BaseTime),
                         new GitHubRepositorySearchItem("acme", "..", "acme/demo", "desc",
                             "https://github.com/acme/demo", 99, "C#", BaseTime),
                         new GitHubRepositorySearchItem("evil.com", "x", "acme/demo", "desc",
                             "https://github.com/acme/demo", 99, "C#", BaseTime)
                     })
            {
                results.Items[0].Tag = malicious;
                InvokePrivate(dialog, "Results_SelectedIndexChanged", results, EventArgs.Empty);
                var open = Field<Button>(dialog, "_openButton");
                var copy = Field<Button>(dialog, "_copyButton");
                Assert.IsFalse(open.Enabled, "malicious tag must disable open");
                Assert.IsFalse(copy.Enabled, "malicious tag must disable copy");
                StringAssert.Contains(Field<RichTextBox>(dialog, "_details").Text, "尚未选择");
                InvokePrivate(dialog, "OpenSelectedRepository");
                InvokePrivate(dialog, "CopySelectedRepository");
                Assert.AreEqual(0, opened.Count);
                Assert.AreEqual(0, copied.Count);
            }
        });
    }

    // ---------------------------------------------------------------------
    // Cancellation / late completions
    // ---------------------------------------------------------------------

    [TestMethod]
    public void CloseDuringBusySearch_CancelsCapturedToken_AndIgnoresLateResultWithoutException()
    {
        RunOnSta(() =>
        {
            var completion = new TaskCompletionSource<GitHubGatewayResult<GitHubRepositorySearchPage>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => completion.Task };
            var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "closing";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            Assert.AreEqual(1, gateway.Calls);
            var capturedToken = gateway.LastToken;
            Assert.IsFalse(capturedToken.IsCancellationRequested);

            dialog.Close();
            Assert.IsTrue(capturedToken.IsCancellationRequested, "closing must cancel the in-flight search token");
            Assert.IsTrue(Field<bool>(dialog, "_closed"));

            // The fake ignores cancellation and completes later. The continuation must not touch controls.
            completion.TrySetResult(Ok(new[] { Item(description: "late result that must be ignored") }));
            for (var i = 0; i < 30; i++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Assert.IsTrue(completion.Task.IsCompleted);
            dialog.Dispose();
        });
    }

    [TestMethod]
    public void DisposeDuringBusySearch_CancelsCapturedToken_AndIgnoresLateResultWithoutException()
    {
        RunOnSta(() =>
        {
            var completion = new TaskCompletionSource<GitHubGatewayResult<GitHubRepositorySearchPage>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var gateway = new FakeSearchGateway { Handler = (_, _, _) => completion.Task };
            var dialog = CreateDialog(gateway);
            Prepare(dialog);
            Field<TextBox>(dialog, "_query").Text = "disposing";
            var search = Field<Button>(dialog, "_search");
            ClickButton(search);
            Assert.AreEqual(1, gateway.Calls);
            var capturedToken = gateway.LastToken;
            Assert.IsFalse(capturedToken.IsCancellationRequested);

            dialog.Dispose();
            Assert.IsTrue(capturedToken.IsCancellationRequested, "Dispose must cancel the in-flight search token");
            Assert.IsTrue(Field<bool>(dialog, "_closed"));
            Assert.IsTrue(dialog.IsDisposed);

            completion.TrySetResult(Ok(new[] { Item(description: "late result after disposal") }));
            completion.TrySetException(new InvalidOperationException("also ignored"));
            for (var i = 0; i < 30; i++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Assert.IsTrue(completion.Task.IsCompleted);
            // Disposing twice must also be safe.
            dialog.Dispose();
        });
    }

    // ---------------------------------------------------------------------
    // 200% DPI layout
    // ---------------------------------------------------------------------

    [TestMethod]
    public void InitialLayout_KeepsAllPrimaryControlsReadableContainedAndNonOverlapping()
    {
        RunOnSta(() =>
        {
            var scale = (float)OriginalDialogLayoutType.GetProperty("DisplayScale", BindingFlags.Public | BindingFlags.Static)!
                .GetValue(null)!;
            var expectedClient = InvokeLayoutSize("ScaledSize", 840, 640);
            var expectedMinimum = InvokeLayoutSize("ScaledSize", 760, 560);
            var longDescription = "这是一段用于核对 200% DPI 下详情区布局的长描述：" + new string('详', 180) + "（描述结束）";
            var gateway = new FakeSearchGateway
            {
                Handler = (_, _, _) => OkTask(
                    Item(name: "first-repository-with-a-long-name", description: longDescription, updatedAt: BaseTime),
                    Item(name: "second", description: "第二个仓库", language: "Python", updatedAt: BaseTime.AddDays(-2)))
            };
            using var dialog = CreateDialog(gateway);
            Assert.AreEqual<Size>(expectedClient, dialog.ClientSize, "initial client size must follow explicit DPI scaling");
            Assert.AreEqual<Size>(expectedMinimum, dialog.MinimumSize, "minimum size must follow explicit DPI scaling");
            Assert.AreEqual(AutoScaleMode.None, dialog.AutoScaleMode);
            Assert.AreEqual(9.5f, dialog.Font.SizeInPoints, 0.01f);
            Assert.AreEqual("Microsoft YaHei UI", dialog.Font.Name);

            Prepare(dialog);
            Assert.AreEqual<Size>(expectedClient, dialog.ClientSize);
            Field<TextBox>(dialog, "_query").Text = "layout";
            var search = Field<Button>(dialog, "_search");
            var results = Field<ListView>(dialog, "_results");
            ClickButton(search);
            WaitFor(() => search.Enabled && results.Items.Count == 2, "layout fixture should populate two result rows");
            results.SelectedIndices.Clear();
            results.SelectedIndices.Add(0);
            Application.DoEvents();
            Prepare(dialog);

            var keyControls = new (string Name, Control Control)[]
            {
                ("title", Field<Label>(dialog, "_titleLabel")),
                ("subtitle", Field<Label>(dialog, "_subtitleLabel")),
                ("query", Field<TextBox>(dialog, "_query")),
                ("maxResults", Field<ComboBox>(dialog, "_maxResults")),
                ("search", search),
                ("status", Field<Label>(dialog, "_statusLabel")),
                ("results", results),
                ("details", Field<RichTextBox>(dialog, "_details")),
                ("open", Field<Button>(dialog, "_openButton")),
                ("copy", Field<Button>(dialog, "_copyButton")),
                ("close", Field<Button>(dialog, "_closeButton"))
            };

            foreach (var (name, control) in keyControls)
            {
                Assert.IsTrue(control.Width > 0 && control.Height > 0,
                    $"primary control '{name}' collapsed: {control.Bounds}");
                var parent = control.Parent!;
                Assert.IsTrue(control.Left >= 0 && control.Top >= 0
                    && control.Right <= parent.ClientSize.Width + 1
                    && control.Bottom <= parent.ClientSize.Height + 1,
                    $"primary control '{name}' escaped its parent {parent.GetType().Name} " +
                    $"client {parent.ClientSize}: bounds {control.Bounds}");
            }

            // Every managed child should stay inside its immediate parent at the initial 840x640 size.
            foreach (var control in AllControls(dialog))
            {
                if (control.Parent == null) continue;
                var parent = control.Parent;
                Assert.IsTrue(control.Left >= 0 && control.Top >= 0
                    && control.Right <= parent.ClientSize.Width + 1
                    && control.Bottom <= parent.ClientSize.Height + 1,
                    $"control {control.GetType().Name} '{control.Text}' escaped parent client {parent.ClientSize}: {control.Bounds}");
            }

            // Primary regions must not overlap one another.
            for (var left = 0; left < keyControls.Length; left++)
            {
                for (var right = left + 1; right < keyControls.Length; right++)
                {
                    var a = BoundsInForm(keyControls[left].Control, dialog);
                    var b = BoundsInForm(keyControls[right].Control, dialog);
                    var intersection = Rectangle.Intersect(a, b);
                    Assert.IsTrue(intersection.Width <= 0 || intersection.Height <= 0,
                        $"primary controls '{keyControls[left].Name}' {a} and '{keyControls[right].Name}' {b} overlap: {intersection}");
                }
            }

            var title = keyControls[0].Control;
            var subtitle = keyControls[1].Control;
            var query = keyControls[2].Control;
            var status = keyControls[5].Control;
            var details = keyControls[7].Control;
            var open = keyControls[8].Control;
            var copy = keyControls[9].Control;
            var close = keyControls[10].Control;
            var lineHeight = InvokeLayout("LineHeight", dialog.Font);
            Assert.IsTrue(title.Height >= lineHeight, $"title height {title.Height} below one line {lineHeight}");
            Assert.IsTrue(subtitle.Height >= lineHeight, $"subtitle height {subtitle.Height} below one line {lineHeight}");
            Assert.IsTrue(status.Height >= lineHeight, $"status height {status.Height} below one line {lineHeight}");
            Assert.IsTrue(query.Height >= InvokeLayout("Scale", 24), $"query height too small: {query.Height}");
            Assert.IsTrue(results.Height >= InvokeLayout("Scale", 120), $"results list too short: {results.Height}");
            Assert.IsTrue(details.Height >= InvokeLayout("Scale", 100), $"details area too short: {details.Height}");
            Assert.IsTrue(open.Height >= InvokeLayout("Scale", 30), $"open button too short: {open.Height}");
            Assert.IsTrue(copy.Height >= InvokeLayout("Scale", 30), $"copy button too short: {copy.Height}");
            Assert.IsTrue(close.Height >= InvokeLayout("Scale", 30), $"close button too short: {close.Height}");
            Assert.IsTrue(open.Width >= InvokeLayout("Scale", 140), $"open button too narrow: {open.Width}");
            Assert.IsTrue(copy.Width >= InvokeLayout("Scale", 110), $"copy button too narrow: {copy.Width}");
            Assert.IsTrue(results.Width >= InvokeLayout("Scale", 600), $"results list too narrow: {results.Width}");
            Assert.IsTrue(details.Width >= InvokeLayout("Scale", 600), $"details area too narrow: {details.Width}");
            var columnWidthSum = results.Columns.Cast<ColumnHeader>().Sum(column => column.Width);
            Assert.IsTrue(results.Columns.Cast<ColumnHeader>().All(column => column.Width > 0));
            Assert.IsTrue(columnWidthSum <= results.ClientSize.Width + 1,
                $"ListView columns {columnWidthSum} overflow client width {results.ClientSize.Width}");

            Assert.IsTrue(((RichTextBox)details).WordWrap);
            Assert.AreEqual(RichTextBoxScrollBars.Vertical, ((RichTextBox)details).ScrollBars);
            var detailsText = Field<RichTextBox>(dialog, "_details").Text;
            StringAssert.Contains(detailsText, longDescription);
            StringAssert.Contains(detailsText, "https://github.com/acme/first-repository-with-a-long-name");

            if (scale >= 1.9f)
            {
                Assert.IsTrue(title.Height >= 36, $"200% title should be at least 36px: {title.Height}");
                Assert.IsTrue(query.Height >= 38, $"200% query box should be at least 38px: {query.Height}");
                Assert.IsTrue(results.Height >= 240, $"200% results list should be at least 240px: {results.Height}");
                Assert.IsTrue(details.Height >= 200, $"200% details box should be at least 200px: {details.Height}");
                Assert.IsTrue(open.Height >= 56, $"200% open button should be at least 56px: {open.Height}");
            }

            // Resizing down to the declared minimum must not collapse or overlap the same regions.
            dialog.ClientSize = InvokeLayoutSize("ScaledSize", 760, 560);
            Prepare(dialog);
            foreach (var (name, control) in keyControls)
            {
                Assert.IsTrue(control.Width > 0 && control.Height > 0,
                    $"control '{name}' collapsed at minimum size: {control.Bounds}");
                var formBounds = BoundsInForm(control, dialog);
                Assert.IsTrue(formBounds.Left >= 0 && formBounds.Top >= 0
                    && formBounds.Right <= dialog.ClientSize.Width + 1
                    && formBounds.Bottom <= dialog.ClientSize.Height + 1,
                    $"control '{name}' escaped the minimum-size client area {dialog.ClientSize}: {formBounds}");
            }
            for (var left = 0; left < keyControls.Length; left++)
            {
                for (var right = left + 1; right < keyControls.Length; right++)
                {
                    var a = BoundsInForm(keyControls[left].Control, dialog);
                    var b = BoundsInForm(keyControls[right].Control, dialog);
                    var intersection = Rectangle.Intersect(a, b);
                    Assert.IsTrue(intersection.Width <= 0 || intersection.Height <= 0,
                        $"minimum-size overlap: '{keyControls[left].Name}' {a}, '{keyControls[right].Name}' {b}");
                }
            }
        });
    }

    // ---------------------------------------------------------------------
    // Reflection and STA helpers
    // ---------------------------------------------------------------------

    private static Form CreateDialog(
        GitHubRepositorySearchService service,
        Action<Uri>? openRepository = null,
        Action<string>? copyToClipboard = null)
    {
        var ctor = TypeOf("GitHubSearchDialog").GetConstructor(new[]
        {
            typeof(GitHubRepositorySearchService), typeof(Action<Uri>), typeof(Action<string>)
        }) ?? throw new MissingMethodException("GitHubSearchDialog dependency-injected constructor not found.");
        return (Form)ctor.Invoke(new object?[]
        {
            service, openRepository ?? (_ => { }), copyToClipboard ?? (_ => { })
        });
    }

    private static Form CreateDialog(
        FakeSearchGateway gateway,
        Action<Uri>? openRepository = null,
        Action<string>? copyToClipboard = null) =>
        CreateDialog(new GitHubRepositorySearchService(gateway), openRepository, copyToClipboard);

    private static Type OriginalDialogLayoutType => TypeOf("OriginalDialogLayout");

    private static int InvokeLayout(string method, params object[] args)
    {
        return InvokeLayoutValue<int>(method, args);
    }

    private static Size InvokeLayoutSize(string method, params object[] args)
    {
        return InvokeLayoutValue<Size>(method, args);
    }

    private static T InvokeLayoutValue<T>(string method, params object[] args)
    {
        var mi = OriginalDialogLayoutType.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException("OriginalDialogLayout", method);
        var parameters = mi.GetParameters();
        var fullArguments = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            fullArguments[i] = i < args.Length
                ? args[i]
                : parameters[i].HasDefaultValue
                    ? parameters[i].DefaultValue
                    : Type.Missing;
        }
        try
        {
            return (T)mi.Invoke(null, fullArguments)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static Type TypeOf(string shortName) =>
        OriginalAssembly.Value.GetType(SafeNamespace + shortName, throwOnError: true)!;

    private static object? InvokeStatic(string type, string method, params object?[] args)
    {
        var mi = TypeOf(type).GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException(type, method);
        try
        {
            return mi.Invoke(null, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static object? InvokePrivate(object target, string method, params object?[] args)
    {
        var mi = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingMethodException(target.GetType().FullName, method);
        try
        {
            return mi.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static T Field<T>(object target, string fieldName)
    {
        var fi = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(target.GetType().FullName, fieldName);
        return (T)fi.GetValue(target)!;
    }

    private static bool TryCanonical(GitHubRepositorySearchItem? item, out Uri? uri, out string reason)
    {
        var args = new object?[] { item, null, null };
        var ok = (bool)InvokeStatic("GitHubSearchUiSupport", "TryCreateCanonicalRepositoryUri", args)!;
        uri = args[1] as Uri;
        reason = args[2] as string ?? string.Empty;
        return ok;
    }

    private static bool TryValidateUri(Uri? candidate, out Uri canonical)
    {
        var args = new object?[] { candidate, null };
        var ok = (bool)InvokeStatic("GitHubSearchUiSupport", "TryValidateCanonicalRepositoryUri", args)!;
        canonical = args[1] as Uri ?? null!;
        return ok;
    }

    private static bool HasChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');

    private static void ClickButton(Button button)
    {
        if (!button.Enabled) return;
        InvokePrivate(button, "OnClick", EventArgs.Empty);
    }

    private static void Prepare(Form form)
    {
        _ = form.Handle;
        form.CreateControl();
        foreach (var control in AllControls(form).ToList()) _ = control.Handle;
        Layout(form);
    }

    private static void Layout(Form form)
    {
        form.PerformLayout();
        foreach (var control in AllControls(form).ToList()) control.PerformLayout();
        form.PerformLayout();
        foreach (var control in AllControls(form).ToList()) control.PerformLayout();
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        var children = root is TabControl tab
            ? tab.TabPages.Cast<Control>()
            : root.Controls.Cast<Control>();
        foreach (var child in children.ToList())
        {
            yield return child;
            foreach (var descendant in AllControls(child)) yield return descendant;
        }
    }

    private static Rectangle BoundsInForm(Control control, Form form)
    {
        var location = control.Location;
        var parent = control.Parent;
        while (parent != null && parent != form)
        {
            location.Offset(parent.Location);
            parent = parent.Parent;
        }
        return new Rectangle(location, control.Size);
    }

    private static void WaitFor(Func<bool> condition, string because, int timeoutMilliseconds = 5_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                throw new AssertFailedException("Timed out waiting for fake original GitHub search dialog: " + because);
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Application.DoEvents();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Async dialog continuations capture this context; DoEvents pumps them while the
                // test observes the hidden form. No window is displayed.
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("STA original GitHub search dialog test did not finish within 60 seconds.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "source", "BulkCrapUninstaller", "BulkCrapUninstaller.csproj")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    private static string ReadSource(string root, string relativePath) =>
        File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
}
