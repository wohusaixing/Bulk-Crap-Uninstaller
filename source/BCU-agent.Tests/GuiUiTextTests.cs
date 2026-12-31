/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Gui;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class GuiUiTextTests
{
    [TestMethod]
    public void CoreChineseCopy_IsCentralizedAndContainsRequiredTerms()
    {
        foreach (var text in new[]
        {
            UiText.AppTitle, UiText.TabInstalled, UiText.TabWinget, UiText.TabInstaller, UiText.TabHost,
            UiText.SearchLabel, UiText.RefreshInventory, UiText.PreviewUninstall, UiText.CheckGitHub, UiText.CheckScoop,
            UiText.RunUninstall, UiText.GitHubAssetLabel, UiText.RunGitHubUpgrade, UiText.RefreshHostState,
            UiText.HostStateChecking, UiText.HostStateReady, UiText.HostStateNotReady,
            UiText.WingetRunInstall, UiText.WingetRunUninstall, UiText.WingetRunUpgrade,
            UiText.ColumnName, UiText.ColumnVersion, UiText.ColumnPublisher, UiText.ColumnUninstallKind,
            UiText.InstalledListTitle, UiText.InstalledDetailsTitle, UiText.DetailsPlaceholder,
            UiText.SearchPlaceholder, UiText.WingetSourceLabel, UiText.WingetReloadSources, UiText.WingetQueryLabel,
            UiText.WingetSearch, UiText.WingetExactIdLabel, UiText.WingetPreview, UiText.WingetTargetLabel,
            UiText.WingetSourceSection, UiText.WingetActionSection, UiText.WingetEvidenceSection,
            UiText.InstallerSourceSection, UiText.InstallerActionSection, UiText.InstallerEvidenceSection,
            UiText.InstallerUrlLabel, UiText.InstallerUrlPlaceholder, UiText.InstallerSourceKindLabel,
            UiText.InstallerShaLabel, UiText.InstallerShaPlaceholder, UiText.InstallerInspect, UiText.InstallerPreview,
            UiText.InstallerRun, UiText.InstallerHint, UiText.HostStateTitle, UiText.HostRefreshResults,
            UiText.HostResultsPollingHint, UiText.HostResultsTab, UiText.HostReviewTab, UiText.HostResultsPlaceholder,
            UiText.HostReviewPlaceholder, UiText.HostExportAudit, UiText.HostListBackups, UiText.HostBackupLabel,
            UiText.HostRestoreBackup, UiText.HostReviewHint, UiText.WingetSourceHint, UiText.WingetActionHint
        })
        {
            Assert.IsTrue(UiText.IsChineseCopy(text), "Expected Chinese user-facing copy: " + text);
        }

        Assert.AreEqual("BCU Agent 软件管理工作台", UiText.AppTitle);
        Assert.AreEqual("已安装软件", UiText.TabInstalled);
        StringAssert.Contains(UiText.TabWinget, "Winget");
        StringAssert.Contains(UiText.TabInstaller, "已验证安装包");
        StringAssert.Contains(UiText.TabHost, "宿主");
        StringAssert.Contains(UiText.CheckGitHub, "GitHub");
        StringAssert.Contains(UiText.CheckScoop, "Scoop");
        StringAssert.Contains(UiText.WingetSourceSection, "Winget");
        StringAssert.Contains(UiText.InstallerUrlLabel, "HTTPS");
        StringAssert.Contains(UiText.InstallerUrlLabel, "URL");
        StringAssert.Contains(UiText.InstallerShaLabel, "SHA256");
        Assert.AreEqual("名称", UiText.ColumnName);
        Assert.AreEqual("版本", UiText.ColumnVersion);
        Assert.AreEqual("发布者", UiText.ColumnPublisher);
        Assert.AreEqual("卸载类型", UiText.ColumnUninstallKind);

        foreach (var oldEnglish in new[]
        {
            "human workbench", "Start protected", "Refresh fresh inventory", "Preview uninstall (no execution)",
            "Check GitHub update", "Check Scoop update", "Installed software", "Winget discovery & preview",
            "Verified file installer", "Host, results & recovery", "Run read-only GitHub update check first",
            "Protected host not deployed", "Host upgrade unavailable", "Search:", "Release asset:"
        })
        {
            Assert.IsFalse(UiText.AppTitle.Contains(oldEnglish, StringComparison.Ordinal), oldEnglish);
            Assert.IsFalse(UiText.PreviewUninstall.Contains(oldEnglish, StringComparison.OrdinalIgnoreCase), oldEnglish);
            Assert.IsFalse(UiText.RunUninstall.Contains(oldEnglish, StringComparison.OrdinalIgnoreCase), oldEnglish);
        }
    }

    [TestMethod]
    public void StatusAndEvidenceMappings_LocalizeHumanFacingText()
    {
        StringAssert.Contains(UiText.DescribeUninstallerKind("Msiexec"), "MSI");
        StringAssert.Contains(UiText.DescribeUninstallerKind("InnoSetup"), "Inno");
        StringAssert.Contains(UiText.DescribeUninstallerKind("Unknown"), "未知");
        Assert.AreEqual("未知", UiText.DescribeUninstallerKind(null));

        StringAssert.Contains(UiText.DescribeHostStatus("Failed"), "失败");
        StringAssert.Contains(UiText.DescribeHostStatus("Verified"), "已验证");
        StringAssert.Contains(UiText.DescribeHostAction("UninstallWinget"), "Winget 卸载");
        StringAssert.Contains(UiText.DescribeCleanupStatus("Completed"), "已完成");
        StringAssert.Contains(UiText.DescribeCleanupOutcome("Quarantined"), "已隔离");
        Assert.AreEqual("文件", UiText.DescribeCleanupKind("File"));
        Assert.AreEqual("应用", UiText.DescribeFactLabel("Application"));
        StringAssert.Contains(UiText.DescribeFactValue("Eligible; host revalidates original location and backup identity."), "可恢复");

        StringAssert.Contains(UiText.DescribeHostUnavailable("The result projection JSON is malformed and was ignored."), "格式损坏");
        StringAssert.Contains(UiText.DescribeHostUnavailable("No host result projection is available yet."), "尚无宿主结果投影");
        StringAssert.Contains(UiText.DescribeReviewUnavailable("No display copy is available yet."), "尚无显示副本");
        StringAssert.Contains(UiText.DescribeSourceKind("github"), "GitHub");
        StringAssert.Contains(UiText.DescribeSourceKind("vendor"), "厂商官网");
        StringAssert.Contains(UiText.DescribeSignatureStatus("unsigned"), "未签名");
        StringAssert.Contains(UiText.DescribeTrustDecision("accepted-valid-signature"), "发布者签名有效");

        StringAssert.Contains(UiText.DescribeGitHubStatus(GitHubUpdateStatus.UpdateAvailable), "发现可用更新");
        StringAssert.Contains(UiText.DescribeGitHubReason(GitHubUpdateStatus.Unknown, "GitHub API returned 403 (rate limit or access forbidden)."), "403");
        StringAssert.Contains(UiText.DescribeGitHubReason(GitHubUpdateStatus.Unknown, "The GitHub update check timed out."), "超时");
        StringAssert.Contains(UiText.DescribeGitHubReason(GitHubUpdateStatus.UpdateAvailable, null), "高于已安装版本");
        StringAssert.Contains(UiText.DescribeScoopStatus(ScoopUpdateStatus.UpToDate), "已是最新");
        StringAssert.Contains(UiText.DescribeScoopReason(ScoopUpdateStatus.Unknown, "Configured Scoop root is empty.", null, null, null), "为空");
        StringAssert.Contains(UiText.DescribeScoopReason(ScoopUpdateStatus.UpdateAvailable, null, "1.0.0", "2.0.0", "main"), "2.0.0");
    }

    [TestMethod]
    public void PlanFormatter_TranslatesKnownSharedLinesButKeepsRawEvidence()
    {
        var plan = new ActionPlan
        {
            Id = "plan-test-1",
            Summary = "安装预览：测试包（仅生成预览计划，不执行安装）。",
            PreviewLines = new List<string>
            {
                "Winget ID: Vendor.Demo",
                "Source: winget",
                "Version: 2.0.0",
                "PREVIEW ONLY: no agreement is accepted and no package is installed by this build.",
                "Raw evidence line 123"
            },
            ConfirmationHint = "Preview only."
        };

        var text = UiText.FormatPlanText(plan);
        StringAssert.Contains(text, "仅预览，不执行");
        StringAssert.Contains(text, "Winget 包 ID：Vendor.Demo");
        StringAssert.Contains(text, "来源：winget");
        StringAssert.Contains(text, "版本：2.0.0");
        StringAssert.Contains(text, "仅预览：不接受任何协议");
        StringAssert.Contains(text, "Raw evidence line 123");
        StringAssert.Contains(text, "没有执行器");
        Assert.IsFalse(text.Contains("PREVIEW ONLY", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains("Preview only.", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LayoutMath_RespectsMinimumPaneWidthsAndReasonableWindowDimensions()
    {
        Assert.IsTrue(UiLayout.MinimumWindowWidth > UiLayout.LeftPaneMinWidth + UiLayout.RightPaneMinWidth + UiLayout.SplitterWidth);
        Assert.IsTrue(UiLayout.InitialWindowWidth >= UiLayout.MinimumWindowWidth);
        Assert.IsTrue(UiLayout.InitialWindowHeight >= UiLayout.MinimumWindowHeight);
        Assert.IsTrue(UiLayout.ButtonMinHeight >= 28);
        Assert.IsTrue(UiLayout.ButtonHorizontalPadding >= 8);
        Assert.IsTrue(UiLayout.ContentGap >= 6);
        Assert.IsTrue(UiLayout.SectionGap >= 8);

        foreach (var width in new[] { 700, 900, 1100, 1420, 2200 })
        {
            var distance = UiLayout.ComputeSplitterDistance(width);
            Assert.IsTrue(distance >= UiLayout.LeftPaneMinWidth, $"left pane too small at {width}: {distance}");
            Assert.IsTrue(width - distance - UiLayout.SplitterWidth >= UiLayout.RightPaneMinWidth, $"right pane too small at {width}: {distance}");
        }
        Assert.AreEqual(UiLayout.LeftPaneMinWidth, UiLayout.ComputeSplitterDistance(500), "Narrow transient width should not throw.");

        // Explicit physical-pixel scaling is what keeps the 200% DPI window, fixed input widths,
        // margins and splitter minimums proportionally sized when AutoSize text grows with DPI.
        Assert.AreEqual(200, UiLayout.Scale(100, 2f));
        Assert.AreEqual(25, UiLayout.Scale(10, 2.5f));
        Assert.AreEqual(new Size(2840, 1800), UiLayout.ScaledSize(UiLayout.InitialWindowWidth, UiLayout.InitialWindowHeight, 2f));
        Assert.AreEqual(new Padding(20, 16, 20, 12), UiLayout.ScaledPadding(10, 8, 10, 6, 2f));
        var wide = UiLayout.ComputeSplitterDistance(2000, 680, 640, 16);
        Assert.IsTrue(wide >= 680 && 2000 - wide - 16 >= 640, $"scaled splitter invalid: {wide}");
        Assert.IsTrue(wide > 2000 - wide - 16, "The list pane should receive the larger share at wide sizes.");
        Assert.IsTrue(UiLayout.DisplayScale >= 1f);
    }

    [TestMethod]
    public void AppColumnWidths_GiveTheLongNameColumnEnoughRoomWithoutStarvingOtherColumns()
    {
        var widths = UiLayout.ComputeAppColumnWidths(1450, 36, 2f);
        var drawable = 1450 - 36 - UiLayout.Scale(6, 2f);
        Assert.AreEqual(drawable, widths.Sum());
        Assert.IsTrue(widths[0] >= 490, "Name column too narrow: " + widths[0]);
        Assert.IsTrue(widths[1] >= 330, "Version column too narrow: " + widths[1]);
        Assert.IsTrue(widths[2] >= 340, "Publisher column too narrow: " + widths[2]);
        Assert.IsTrue(widths[3] >= 200, "Uninstall kind column too narrow: " + widths[3]);
        Assert.IsTrue(widths[0] > widths[1] && widths[0] > widths[2], "Name should be the widest column.");

        var narrow = UiLayout.ComputeAppColumnWidths(500, 36, 2f);
        Assert.AreEqual(UiLayout.Scale(300, 2f), narrow.Sum(), "Very narrow lists use the safe minimum width.");
        Assert.IsTrue(narrow.All(x => x > 0), "No column may receive zero or negative width.");
    }

    [TestMethod]
    public void MainForm_UsesChineseListViewAndWrappedDetails_WithoutShowingWindow()
    {
        RunOnSta(() =>
        {
            using var form = new MainForm();

            Assert.AreEqual(UiText.AppTitle, form.Text);
            Assert.IsTrue(UiText.IsChineseCopy(form.Text));
            Assert.AreEqual(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.AreEqual(UiLayout.MinimumWindowSize, form.MinimumSize);
            Assert.AreEqual(UiText.FontFamilyName, form.Font.Name);
            Assert.IsTrue(form.Font.Size >= 9f);

            form.CreateControl();
            var all = AllControls(form).ToList();
            var outerTabs = all.OfType<TabControl>().Single(x => x.TabPages.Count == 4);
            CollectionAssert.AreEqual(
                new[] { UiText.TabInstalled, UiText.TabWinget, UiText.TabInstaller, UiText.TabHost },
                outerTabs.TabPages.Cast<TabPage>().Select(x => x.Text).ToArray());
            Assert.IsTrue(outerTabs.TabPages.Cast<TabPage>().All(x => UiText.IsChineseCopy(x.Text)));

            var list = all.OfType<ListView>().Single();
            Assert.AreEqual(View.Details, list.View);
            Assert.IsTrue(list.FullRowSelect);
            Assert.IsFalse(list.MultiSelect);
            Assert.AreEqual(4, list.Columns.Count);
            CollectionAssert.AreEqual(
                new[] { UiText.ColumnName, UiText.ColumnVersion, UiText.ColumnPublisher, UiText.ColumnUninstallKind },
                list.Columns.Cast<ColumnHeader>().Select(x => x.Text).ToArray());

            var details = all.OfType<RichTextBox>().Single(x => x.AccessibleName == "应用详情");
            Assert.IsTrue(details.ReadOnly);
            Assert.IsTrue(details.WordWrap, "Application details must wrap long lines.");
            Assert.AreEqual(RichTextBoxScrollBars.Vertical, details.ScrollBars);
            Assert.AreEqual(DockStyle.Fill, details.Dock);
            Assert.AreEqual(UiText.DetailsPlaceholder, details.Text);
            Assert.IsTrue(UiText.IsChineseCopy(details.Text));

            var richBoxes = all.OfType<RichTextBox>().ToList();
            Assert.IsTrue(richBoxes.Count >= 6);
            Assert.IsTrue(richBoxes.All(x => x.ReadOnly && x.WordWrap && x.DetectUrls == false), "Every evidence/detail box must be read-only, wrapped and must not open links.");

            foreach (var control in all.Where(x => x is not TabControl && !string.IsNullOrWhiteSpace(x.Text)))
                Assert.IsTrue(UiText.IsChineseCopy(control.Text), $"Untranslated visible text on {control.GetType().Name}: {control.Text}");

            var textBoxes = all.OfType<TextBox>().Where(x => !string.IsNullOrWhiteSpace(x.PlaceholderText)).ToList();
            Assert.IsTrue(textBoxes.Count >= 5);
            foreach (var box in textBoxes)
                Assert.IsTrue(UiText.IsChineseCopy(box.PlaceholderText), $"Untranslated placeholder on {box.GetType().Name}: {box.PlaceholderText}");

            var buttons = all.OfType<Button>().ToList();
            Assert.IsTrue(buttons.Count >= 15);
            foreach (var button in buttons)
                Assert.IsTrue(UiText.IsChineseCopy(button.Text), "Untranslated button: " + button.Text);
            Assert.IsTrue(buttons.Any(x => x.Text == UiText.RefreshInventory && x.Enabled));
            Assert.IsTrue(buttons.Any(x => x.Text == UiText.RefreshHostState && x.Enabled));
            var protectedButtons = buttons.Where(x => x.Text.Contains("受保护", StringComparison.Ordinal)).ToList();
            Assert.IsTrue(protectedButtons.Count >= 5);
            Assert.IsTrue(protectedButtons.All(x => !x.Enabled), "No protected execution button may be enabled before the host is inspected and deployed.");
            foreach (var actionName in new[]
                     {
                         UiText.RunUninstall, UiText.RunGitHubUpgrade, UiText.InstallerRun,
                         UiText.WingetRunInstall, UiText.WingetRunUninstall, UiText.WingetRunUpgrade
                     })
            {
                Assert.IsTrue(protectedButtons.Any(x => x.Text == actionName),
                    "A disabled action button must still show its action name: " + actionName);
            }
            Assert.IsFalse(buttons.Any(x => x.Text == "受保护宿主未部署"), "Do not replace action names with a deployment status.");
            Assert.IsTrue(all.OfType<Label>().Count(x => x.Text == UiText.HostStateNotReady) >= 3,
                "Installed, Winget and installer pages should each state that the protected host is not ready.");
            Assert.IsTrue(buttons.Any(x => x.Text == UiText.PreviewUninstall && !x.Enabled));
            Assert.IsTrue(buttons.Any(x => x.Text == UiText.CheckGitHub && !x.Enabled));

            var sourceKind = all.OfType<ComboBox>().Single(x => x.Items.Count == 2 && x.Items[0]?.ToString() == "厂商官网（vendor）");
            Assert.AreEqual("厂商官网（vendor）", sourceKind.Text);

            foreach (var oldEnglish in new[]
            {
                "human workbench", "Installed software", "Winget discovery & preview", "Verified file installer",
                "Host, results & recovery", "Start protected", "Refresh fresh inventory", "Check GitHub update",
                "Check Scoop update", "Preview uninstall (no execution)", "Protected host not deployed",
                "Run read-only GitHub update check first", "Search:", "Release asset:", "No audit or backup"
            })
            {
                Assert.IsFalse(all.Any(x => x.Text.Contains(oldEnglish, StringComparison.OrdinalIgnoreCase)),
                    "Old English UI copy is still present: " + oldEnglish);
            }
        });
    }

    [TestMethod]
    public void MainForm_AtInitialAndMinimumSizes_VisibleSiblingsDoNotOverlapOrOverflow()
    {
        RunOnSta(() =>
        {
            using var form = new MainForm();
            form.CreateControl();

            foreach (var size in new[] { UiLayout.InitialWindowSize, UiLayout.MinimumWindowSize })
            {
                form.Size = size;
                form.PerformLayout();
                var outer = AllControls(form).OfType<TabControl>().Single(x => x.TabPages.Count == 4);
                for (var outerIndex = 0; outerIndex < outer.TabPages.Count; outerIndex++)
                {
                    outer.SelectedIndex = outerIndex;
                    LayoutEverything(form);
                    var inner = AllControls(outer.SelectedTab!).OfType<TabControl>().FirstOrDefault();
                    if (inner == null)
                    {
                        VerifyDisplayedLayout(form, $"{size.Width}x{size.Height} / {outer.SelectedTab.Text}");
                        continue;
                    }
                    for (var innerIndex = 0; innerIndex < inner.TabPages.Count; innerIndex++)
                    {
                        inner.SelectedIndex = innerIndex;
                        LayoutEverything(form);
                        VerifyDisplayedLayout(form, $"{size.Width}x{size.Height} / {outer.SelectedTab.Text} / {inner.SelectedTab!.Text}");
                    }
                }
            }
        });
    }

    private static void LayoutEverything(Form form)
    {
        // Force native handles for the hidden controls so WinForms computes real docked bounds
        // without ever showing a window or starting the Shown timer/inventory work.
        foreach (var control in AllControls(form)) _ = control.Handle;
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
        // A second pass settles auto-sized groups whose preferred height changed when children wrapped.
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
    }

    private static void VerifyDisplayedLayout(Control root, string context)
    {
        if (root is TabControl tab)
        {
            if (tab.SelectedTab != null)
            {
                Assert.IsTrue(tab.SelectedTab.Width > 0 && tab.SelectedTab.Height > 0, "Selected tab has no layout at " + context);
                VerifyDisplayedLayout(tab.SelectedTab, context);
            }
            return;
        }

        var children = root.Controls.Cast<Control>().Where(x => x.Width > 0 && x.Height > 0).ToList();
        for (var i = 0; i < children.Count; i++)
        {
            var a = children[i];
            if (a.Left < -1 || a.Top < -1 || a.Right > root.ClientSize.Width + 2 || a.Bottom > root.ClientSize.Height + 2)
            {
                Assert.Fail($"Control overflows parent at {context}: parent={Describe(root)} ({root.ClientSize.Width}x{root.ClientSize.Height}), child={Describe(a)} bounds={a.Bounds}");
            }
            for (var j = i + 1; j < children.Count; j++)
            {
                var b = children[j];
                var overlap = Rectangle.Intersect(a.Bounds, b.Bounds);
                if (overlap.Width > 1 && overlap.Height > 1)
                {
                    Assert.Fail($"Sibling controls overlap at {context}: parent={Describe(root)}, a={Describe(a)} bounds={a.Bounds}, b={Describe(b)} bounds={b.Bounds}, overlap={overlap}");
                }
            }
        }

        foreach (var child in children) VerifyDisplayedLayout(child, context);
    }

    private static string Describe(Control control)
    {
        var text = control.Text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length > 32) text = text[..32] + "…";
        return $"{control.GetType().Name}[{text}]";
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

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("STA GUI layout test did not finish within 60 seconds.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
