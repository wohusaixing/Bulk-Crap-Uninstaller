/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows.Forms;
using BCU_agent;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

/// <summary>
/// Tests for the original-BCU Install and Winget dialog and the shared pure gates/evidence copy.
/// Original UI tests load the built BCUninstaller.dll by reflection, as the existing original UI
/// tests do. All Winget runners, HTTP handlers, signature verifiers, host inspections and process
/// starters are fakes rooted in temp directories; no real network, Winget, installer or UAC is used.
/// </summary>
[TestClass]
public sealed class OriginalInstallUpgradeUiTests
{
    private const string OriginalAssemblyName = "BCUninstaller.dll";
    private const string SafeNamespace = "BulkCrapUninstaller.SafeOperations.";
    private const string ValidHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly Lazy<Assembly> OriginalAssembly = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, OriginalAssemblyName);
        Assert.IsTrue(File.Exists(path), "Build the original BulkCrapUninstaller project before running these tests: " + path);
        return Assembly.LoadFrom(path);
    });

    [TestMethod]
    public void FileInstallGate_RequiresValidSignatureHttpsUrlMatchingSourceAndReadyHost()
    {
        const string url = "https://vendor.example/FixtureSetup.exe";
        var ready = ReadyHost();
        var notReady = new HostReadiness(false, "受保护宿主尚未部署。", null);
        var valid = Artifact(url, "FixtureSetup.exe");

        var allowed = OriginalInstallWingetPolicy.EvaluateFileInstall(url, "vendor", valid, ready);
        Assert.IsTrue(allowed.Allowed, allowed.Reason);
        Assert.AreEqual("install --url \"https://vendor.example/FixtureSetup.exe\" --source vendor --sha256 " + ValidHash, allowed.Arguments);
        StringAssert.Contains(allowed.Reason, "有效签名");
        StringAssert.Contains(allowed.Reason, "宿主");
        var psi = HostLaunchPolicy.CreateStartInfo(allowed.Arguments);
        Assert.AreEqual("runas", psi.Verb);
        Assert.IsTrue(psi.UseShellExecute);
        Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);

        var unready = OriginalInstallWingetPolicy.EvaluateFileInstall(url, "vendor", valid, notReady);
        Assert.IsFalse(unready.Allowed);
        Assert.AreEqual(string.Empty, unready.Arguments, "No arguments may be returned while host is unavailable.");
        StringAssert.Contains(unready.Reason, "未就绪");
        StringAssert.Contains(unready.Reason, "尚未部署");

        var noInspection = OriginalInstallWingetPolicy.EvaluateFileInstall(url, "vendor", null, ready);
        Assert.IsFalse(noInspection.Allowed);
        Assert.AreEqual(string.Empty, noInspection.Arguments);
        StringAssert.Contains(noInspection.Reason, "尚未检验");

        foreach (var status in new[] { "invalid", "unsigned", "unknown", "" })
        {
            var bad = Artifact(url, "FixtureSetup.exe", signatureStatus: status, signer: "CN=Fixture Publisher");
            var g = OriginalInstallWingetPolicy.EvaluateFileInstall(url, "vendor", bad, ready);
            Assert.IsFalse(g.Allowed, "Signature status must gate install: " + status);
            Assert.AreEqual(string.Empty, g.Arguments);
            StringAssert.Contains(g.Reason, "没有有效的 Authenticode 发布者签名");
        }
        foreach (var badUrl in new[] { "http://vendor.example/setup.exe", "ftp://vendor.example/setup.exe", "https://user:pass@vendor.example/setup.exe", "/relative/setup.exe", "" })
        {
            var g = OriginalInstallWingetPolicy.EvaluateFileInstall(badUrl, "vendor", valid, ready);
            Assert.IsFalse(g.Allowed, "Non-HTTPS or credentialed URL must be rejected: " + badUrl);
            StringAssert.Contains(g.Reason, "HTTPS");
        }

        var changedUrl = OriginalInstallWingetPolicy.EvaluateFileInstall("https://vendor.example/Other.exe", "vendor", valid, ready);
        Assert.IsFalse(changedUrl.Allowed);
        StringAssert.Contains(changedUrl.Reason, "URL 在检验后已修改");

        var sourceMismatch = OriginalInstallWingetPolicy.EvaluateFileInstall(url, "github", valid, ready);
        Assert.IsFalse(sourceMismatch.Allowed);
        StringAssert.Contains(sourceMismatch.Reason, "来源类型在检验后已更改");
        Assert.IsFalse(OriginalInstallWingetPolicy.EvaluateFileInstall(url, "local", valid, ready).Allowed);
        var localArtifact = Artifact(url, "FixtureSetup.exe", sourceKind: "local");
        Assert.IsFalse(OriginalInstallWingetPolicy.EvaluateFileInstall(url, "local", localArtifact, ready).Allowed);
        var fakeGitHub = Artifact("https://vendor.example/FixtureSetup.exe", "FixtureSetup.exe", sourceKind: "github");
        var githubHostGate = OriginalInstallWingetPolicy.EvaluateFileInstall(url, "github", fakeGitHub, ready);
        Assert.IsFalse(githubHostGate.Allowed);
        StringAssert.Contains(githubHostGate.Reason, "github.com");

        var badSha = Artifact(url, "FixtureSetup.exe", sha: "not-a-sha");
        Assert.IsFalse(OriginalInstallWingetPolicy.EvaluateFileInstall(url, "vendor", badSha, ready).Allowed);
        var badExtension = Artifact(url, "FixtureSetup.zip");
        Assert.IsFalse(OriginalInstallWingetPolicy.EvaluateFileInstall(url, "vendor", badExtension, ready).Allowed);
    }

    [TestMethod]
    public void WingetGates_AcceptOnlyStrictFixedIntentsAndRejectStaleOrInjectedRequests()
    {
        var ready = ReadyHost();
        var notReady = new HostReadiness(false, "受保护宿主尚未安装。", null);

        var install = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "contoso", "Contoso.Editor", "2.1.0", "contoso", ready);
        Assert.IsTrue(install.Allowed, install.Reason);
        Assert.AreEqual("install-winget --id Contoso.Editor --version 2.1.0 --source contoso", install.Arguments);
        var officialInstall = OriginalInstallWingetPolicy.EvaluateWingetInstall("Vendor.Demo", "winget", "Vendor.Demo", "1.0.0", "winget", ready);
        Assert.IsTrue(officialInstall.Allowed, officialInstall.Reason);
        Assert.AreEqual("install-winget --id Vendor.Demo --version 1.0.0", officialInstall.Arguments);

        var noPreview = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "contoso", null, null, null, ready);
        Assert.IsFalse(noPreview.Allowed);
        StringAssert.Contains(noPreview.Reason, "尚未取得精确版本预览");
        var staleId = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Other", "contoso", "Contoso.Editor", "2.1.0", "contoso", ready);
        Assert.IsFalse(staleId.Allowed);
        StringAssert.Contains(staleId.Reason, "包 ID 在预览后已修改");
        var staleSource = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "winget", "Contoso.Editor", "2.1.0", "contoso", ready);
        Assert.IsFalse(staleSource.Allowed);
        StringAssert.Contains(staleSource.Reason, "已注册源在预览后已更改");
        var missingPreviewVersion = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "contoso", "Contoso.Editor", "", "contoso", ready);
        Assert.IsFalse(missingPreviewVersion.Allowed);
        StringAssert.Contains(missingPreviewVersion.Reason, "精确版本预览");

        var injectedId = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor --force", "contoso", "Contoso.Editor --force", "2.1.0", "contoso", ready);
        Assert.IsFalse(injectedId.Allowed);
        Assert.AreEqual(string.Empty, injectedId.Arguments);
        var injectedVersion = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "contoso", "Contoso.Editor", "2.1.0 --silent", "contoso", ready);
        Assert.IsFalse(injectedVersion.Allowed);
        Assert.AreEqual(string.Empty, injectedVersion.Arguments);
        var invalidSource = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "bad source!", "Contoso.Editor", "2.1.0", "bad source!", ready);
        Assert.IsFalse(invalidSource.Allowed);
        var unreadyInstall = OriginalInstallWingetPolicy.EvaluateWingetInstall("Contoso.Editor", "contoso", "Contoso.Editor", "2.1.0", "contoso", notReady);
        Assert.IsFalse(unreadyInstall.Allowed);
        Assert.AreEqual(string.Empty, unreadyInstall.Arguments);
        StringAssert.Contains(unreadyInstall.Reason, "未就绪");

        var uninstall = OriginalInstallWingetPolicy.EvaluateWingetUninstall("Contoso.Editor", "contoso", ready);
        Assert.IsTrue(uninstall.Allowed, uninstall.Reason);
        Assert.AreEqual("uninstall-winget --id Contoso.Editor --source contoso", uninstall.Arguments);
        var uninstallNoId = OriginalInstallWingetPolicy.EvaluateWingetUninstall(" ", "contoso", ready);
        Assert.IsFalse(uninstallNoId.Allowed);
        StringAssert.Contains(uninstallNoId.Reason, "请输入精确的 Winget 包 ID");
        var uninstallNoSource = OriginalInstallWingetPolicy.EvaluateWingetUninstall("Contoso.Editor", "", ready);
        Assert.IsFalse(uninstallNoSource.Allowed);
        StringAssert.Contains(uninstallNoSource.Reason, "已注册的 Winget 源");
        var uninstallInjected = OriginalInstallWingetPolicy.EvaluateWingetUninstall("Contoso.Editor --force", "contoso", ready);
        Assert.IsFalse(uninstallInjected.Allowed);
        Assert.AreEqual(string.Empty, uninstallInjected.Arguments);
        Assert.IsFalse(OriginalInstallWingetPolicy.EvaluateWingetUninstall("Contoso.Editor", "bad source", ready).Allowed);
        var unreadyUninstall = OriginalInstallWingetPolicy.EvaluateWingetUninstall("Contoso.Editor", "contoso", notReady);
        Assert.IsFalse(unreadyUninstall.Allowed);
        StringAssert.Contains(unreadyUninstall.Reason, "未就绪");

        var upgrade = OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor", "contoso", "3.0.0", ready);
        Assert.IsTrue(upgrade.Allowed, upgrade.Reason);
        Assert.AreEqual("upgrade-winget --id Contoso.Editor --source contoso --version 3.0.0", upgrade.Arguments);
        foreach (var missingTarget in new[] { "", " ", null })
        {
            var g = OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor", "contoso", missingTarget, ready);
            Assert.IsFalse(g.Allowed);
            Assert.AreEqual(string.Empty, g.Arguments);
            StringAssert.Contains(g.Reason, "明确的升级目标版本");
            StringAssert.Contains(g.Reason, "不会自动取最新");
        }
        var latest = OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor", "contoso", "latest", ready);
        Assert.IsFalse(latest.Allowed, "A literal latest target must not be treated as an explicit version.");
        StringAssert.Contains(latest.Reason, "latest");
        var injectedTarget = OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor", "contoso", "3.0.0 --force", ready);
        Assert.IsFalse(injectedTarget.Allowed);
        Assert.AreEqual(string.Empty, injectedTarget.Arguments);
        var injectedUpgradeId = OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor;calc", "contoso", "3.0.0", ready);
        Assert.IsFalse(injectedUpgradeId.Allowed);
        Assert.IsFalse(OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor", "bad source", "3.0.0", ready).Allowed);
        var unreadyUpgrade = OriginalInstallWingetPolicy.EvaluateWingetUpgrade("Contoso.Editor", "contoso", "3.0.0", notReady);
        Assert.IsFalse(unreadyUpgrade.Allowed);
        Assert.AreEqual(string.Empty, unreadyUpgrade.Arguments);
        StringAssert.Contains(unreadyUpgrade.Reason, "未就绪");

        foreach (var fixedArguments in new[] { install.Arguments, uninstall.Arguments, upgrade.Arguments })
        {
            foreach (var forbidden in new[] { "--force", "--silent", "--purge", "--allow-reboot", "--ignore-security-hash", "--scope", "--architecture", "installer-index" })
                Assert.IsFalse(fixedArguments.Contains(forbidden, StringComparison.OrdinalIgnoreCase), fixedArguments + " must not contain " + forbidden);
        }
        foreach (var fixedArguments in new[] { install.Arguments, uninstall.Arguments, upgrade.Arguments })
        {
            var psi = HostLaunchPolicy.CreateStartInfo(fixedArguments);
            Assert.AreEqual("runas", psi.Verb);
            Assert.IsTrue(psi.UseShellExecute);
        }
    }

    [TestMethod]
    public void EvidenceAndFailureText_AreChineseAndNeverHideMissingHashOrMultiInstallerRisk()
    {
        var custom = new WingetSourceInfo("contoso", "Microsoft.Rest", "https://packages.contoso.example/api", "contoso-data", "contoso-id", "None", false);
        var evidence = new WingetPackageEvidence("Contoso.Editor", "Contoso Editor", "2.1.0", "Contoso Publisher", new[]
        {
            new WingetInstallerEvidence("exe", "https://cdn.contoso.example/setup-x64.exe", ValidHash, "x64", "user", "en-US"),
            new WingetInstallerEvidence("exe", "https://cdn.contoso.example/setup-arm64.exe", null, "arm64", null, null)
        });
        var structured = OriginalInstallWingetText.FormatWingetEvidence("contoso", custom, evidence);
        StringAssert.Contains(structured, "只读，不是执行许可");
        StringAssert.Contains(structured, "包名：Contoso Editor [Contoso.Editor]  版本 2.1.0");
        StringAssert.Contains(structured, "发布者：Contoso Publisher");
        StringAssert.Contains(structured, "Manifest 安装器条目数：2");
        StringAssert.Contains(structured, "未独立验证；自定义/第三方源存在风险");
        StringAssert.Contains(structured, "缺失");
        StringAssert.Contains(structured, "SHA256");
        StringAssert.Contains(structured, "风险：一个或多个安装器缺少 Manifest SHA256");
        StringAssert.Contains(structured, "风险：存在多个安装器");
        StringAssert.Contains(structured, "installer-index/architecture/scope");
        Assert.IsTrue(HasChinese(structured));

        var noSource = OriginalInstallWingetText.FormatWingetEvidence("contoso", null, evidence);
        StringAssert.Contains(noSource, "源元数据：不可用");
        StringAssert.Contains(noSource, "宿主必须在展示自己的确认窗口前重新核验");

        var unsigned = Artifact("https://vendor.example/FixtureSetup.exe", "FixtureSetup.exe", signatureStatus: "unsigned", trustDecision: "needs-explicit-approval", signer: null);
        var artifactText = OriginalInstallWingetText.FormatArtifact(unsigned);
        StringAssert.Contains(artifactText, "尚未执行");
        StringAssert.Contains(artifactText, "未签名（unsigned）");
        StringAssert.Contains(artifactText, "风险：当前证据没有有效发布者签名");
        StringAssert.Contains(artifactText, "不会启用");
        StringAssert.Contains(artifactText, "隔离区 ID");

        var plan = new ActionPlan
        {
            Id = "plan-test-1",
            Kind = PlanKinds.WingetInstall,
            Summary = "安装预览：Winget 包 Contoso.Editor（仅生成预览计划，不执行安装；升级不在第一版范围内）。",
            PreviewLines = new List<string>
            {
                "Winget ID: Contoso.Editor",
                "Source: contoso",
                "Version: 2.1.0",
                "PREVIEW ONLY: no agreement is accepted and no package is installed by this build.",
                "Custom Winget source: only its name was syntactically validated; this build does NOT verify the source repository's identity or trust.",
                "Installer SHA256: missing",
                "Raw evidence line 123"
            }
        };
        var planText = OriginalInstallWingetText.FormatPlan(plan);
        StringAssert.Contains(planText, "仅预览，不执行");
        StringAssert.Contains(planText, "Winget 包 ID：Contoso.Editor");
        StringAssert.Contains(planText, "来源：contoso");
        StringAssert.Contains(planText, "版本：2.1.0");
        StringAssert.Contains(planText, "仅预览：不接受任何协议");
        StringAssert.Contains(planText, "自定义 Winget 源");
        StringAssert.Contains(planText, "Installer SHA256: missing");
        StringAssert.Contains(planText, "Raw evidence line 123");
        StringAssert.Contains(planText, "实际变更只能由已部署且签名有效的受保护宿主");

        StringAssert.Contains(OriginalInstallWingetText.DescribeFailure(new AgentException("ALREADY_INSTALLED", "installed", ExitCodes.PlanRejected)), "不会隐式升级或重装");
        StringAssert.Contains(OriginalInstallWingetText.DescribeFailure(new AgentException("WINGET_PACKAGE_NOT_FOUND", "missing")), "无法从所选已注册源解析");
        StringAssert.Contains(OriginalInstallWingetText.DescribeFailure(new AgentException("INVALID_SIGNATURE", "bad signature")), "签名无效");
        StringAssert.Contains(OriginalInstallWingetText.DescribeFailure(new OperationCanceledException()), "取消");
        StringAssert.Contains(OriginalInstallWingetText.DescribeFailure(new InvalidOperationException("boom")), "共享服务暂时不可用");
    }

    [TestMethod]
    public void Dialog_NotReady_IsChineseAndDisablesEveryProtectedButtonWhileKeepingReadOnlyActionsAvailable()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var runner = new FakeRunner(_ => new ProcessOutput(0, string.Empty, string.Empty));
            var runtime = Runtime(temp.Path, runner);
            var inspectCalls = 0;
            using var form = CreateDialog(runtime, () =>
            {
                inspectCalls++;
                return new HostReadiness(false, "受保护宿主尚未安装。", null);
            }, _ => throw new AssertFailedException("No process may start for an unavailable host."));
            form.CreateControl();
            LayoutEverything(form);

            StringAssert.Contains(form.Text, "安装与升级");
            Assert.IsTrue(HasChinese(form.Text));
            var tabs = Field<TabControl>(form, "_tabs");
            Assert.AreEqual(3, tabs.TabPages.Count);
            Assert.IsTrue(HasChinese(tabs.TabPages[0].Text) && tabs.TabPages[0].Text.Contains("UniGetUI"));
            Assert.IsTrue(HasChinese(tabs.TabPages[1].Text) && tabs.TabPages[1].Text.Contains("已验证安装包"));
            Assert.IsTrue(HasChinese(tabs.TabPages[2].Text) && tabs.TabPages[2].Text.Contains("Winget"));

            var inspectButton = Field<Button>(form, "_inspectInstaller");
            var refreshSources = Field<Button>(form, "_refreshWingetSources");
            Assert.IsTrue(inspectButton.Enabled, "Read-only inspection must remain available without a ready host.");
            Assert.IsTrue(refreshSources.Enabled, "Read-only source listing must remain available without a ready host.");
            Assert.IsFalse(Field<Button>(form, "_runInstall").Enabled);
            Assert.IsFalse(Field<Button>(form, "_runWingetInstall").Enabled);
            Assert.IsFalse(Field<Button>(form, "_runWingetUninstall").Enabled);
            Assert.IsFalse(Field<Button>(form, "_runWingetUpgrade").Enabled);
            Assert.IsFalse(Field<Button>(form, "_previewWinget").Enabled, "No package id/source yet.");

            var hostLabel = Field<Label>(form, "_hostStatusLabel");
            StringAssert.Contains(hostLabel.Text, "受保护宿主：未就绪");
            StringAssert.Contains(hostLabel.Text, "受保护宿主尚未安装");
            StringAssert.Contains(hostLabel.Text, "按钮保持禁用");
            StringAssert.Contains(hostLabel.Text, "只读检验、搜索和预览仍可使用");
            Assert.IsTrue(inspectCalls >= 1);

            foreach (var control in AllControls(form))
            {
                if (control is Button button && !string.IsNullOrWhiteSpace(button.Text))
                    Assert.IsTrue(HasChinese(button.Text), "Untranslated button: " + button.Text);
                if (control is Label label && !string.IsNullOrWhiteSpace(label.Text))
                    Assert.IsTrue(HasChinese(label.Text), "Untranslated label: " + label.Text);
            }
            foreach (var protectedAction in new[] { "_runInstall", "_runWingetInstall", "_runWingetUninstall", "_runWingetUpgrade" })
            {
                var button = Field<Button>(form, protectedAction);
                StringAssert.Contains(button.Text, "受保护");
                Assert.IsFalse(button.Enabled);
                Assert.IsTrue(button.Width >= 80, "Protected button collapsed: " + button.Bounds);
            }

            var oldSize = form.ClientSize;
            var scale = form.MinimumSize.Width / 900f;
            Assert.IsTrue(scale >= 1f && scale <= 3f, "Unexpected dialog scale: " + scale);
            var sizes = new[]
            {
                new Size((int)Math.Round(980 * scale), (int)Math.Round(720 * scale)),
                new Size((int)Math.Round(900 * scale), (int)Math.Round(650 * scale))
            };
            try
            {
                foreach (var size in sizes)
                {
                    form.ClientSize = size;
                    LayoutEverything(form);
                    var installerOutput = Field<RichTextBox>(form, "_installerOutput");
                    var wingetOutput = Field<RichTextBox>(form, "_wingetOutput");
                    Assert.IsTrue(form.ClientSize.Width >= (int)Math.Round(890 * scale) && form.ClientSize.Height >= (int)Math.Round(640 * scale), "Dialog shrank below usable minimum: " + form.ClientSize);
                    Assert.IsTrue(installerOutput.Width >= (int)Math.Round(600 * scale) && installerOutput.Height >= (int)Math.Round(80 * scale), "Installer evidence collapsed: " + installerOutput.Bounds);
                    Assert.IsTrue(wingetOutput.Width >= (int)Math.Round(600 * scale) && wingetOutput.Height >= (int)Math.Round(60 * scale), "Winget evidence collapsed: " + wingetOutput.Bounds);
                    Assert.IsTrue(Field<Button>(form, "_runInstall").Right <= installerOutput.Parent!.Parent!.Right + 2, "Installer action overflowed its page.");
                    Assert.IsTrue(Field<Button>(form, "_runWingetInstall").Parent!.Right <= wingetOutput.Parent!.Parent!.Right + 4, "Winget action row overflowed its page.");
                }
            }
            finally { form.ClientSize = oldSize; }
        });
    }

    [TestMethod]
    public void Dialog_Ready_InspectsVerifiedInstallerAndSubmitsOnlyStrictRunasIntentOnce_ThenInvalidatesOnEdit()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            const string url = "https://vendor.example/FixtureSetup.exe";
            var runner = new FakeRunner(_ => new ProcessOutput(0, string.Empty, string.Empty));
            var handler = new StubHandler(_ => Task.FromResult(InstallerResponse("FixtureSetup.exe", "MZ-fixture-payload")));
            var signature = new StubSignatureVerifier(new SignatureEvidence("valid", "CN=Fixture Publisher", "stub valid signature"));
            var runtime = Runtime(temp.Path, runner, signature, () => new HttpClient(handler, disposeHandler: false));
            var starts = new List<ProcessStartInfo>();
            var inspectCalls = 0;
            using var form = CreateDialog(runtime, () => { inspectCalls++; return ReadyHost(); }, psi => { starts.Add(psi); return true; });
            form.CreateControl();

            var urlBox = Field<TextBox>(form, "_url");
            var runInstall = Field<Button>(form, "_runInstall");
            var previewInstall = Field<Button>(form, "_previewInstaller");
            urlBox.Text = url;
            Assert.IsFalse(runInstall.Enabled, "Uninspected installer must not enable protected install.");
            WaitForTask((Task)InvokePrivate(form, "InspectInstallerAsync")!);
            Assert.AreEqual(1, handler.Requests.Count, "Inspection must perform exactly one fake network request.");
            Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
            var artifact = Field<InstallerArtifact?>(form, "_inspected");
            Assert.IsNotNull(artifact);
            Assert.AreEqual("valid", artifact!.SignatureStatus);
            Assert.AreEqual("accepted-valid-signature", artifact.TrustDecision);
            StringAssert.Contains(Field<RichTextBox>(form, "_installerOutput").Text, "FixtureSetup.exe");
            StringAssert.Contains(Field<RichTextBox>(form, "_installerOutput").Text, "有效（valid）");
            StringAssert.Contains(Field<RichTextBox>(form, "_installerOutput").Text, "CN=Fixture Publisher");
            Assert.IsTrue(previewInstall.Enabled, "A successfully inspected artifact may be previewed.");
            Assert.IsTrue(runInstall.Enabled, "A validly signed inspected artifact with a ready host may submit protected install: " + Field<Label>(form, "_installerHint").Text);
            StringAssert.Contains(Field<Label>(form, "_installerHint").Text, "有效签名");

            InvokePrivate(form, "LaunchFileInstall");
            Assert.AreEqual(1, starts.Count, "A valid file install must submit exactly once.");
            var psi = starts[0];
            Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);
            Assert.AreEqual("runas", psi.Verb);
            Assert.IsTrue(psi.UseShellExecute);
            Assert.AreEqual("install --url \"https://vendor.example/FixtureSetup.exe\" --source vendor --sha256 " + artifact.Sha256, psi.Arguments);
            Assert.IsFalse(psi.Arguments.Contains("--force", StringComparison.OrdinalIgnoreCase));
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "请完成 UAC 与宿主自己的确认");
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "宿主自己的确认");
            Assert.IsFalse(Field<Label>(form, "_statusLabel").Text.Contains("安装成功", StringComparison.Ordinal));
            Assert.IsFalse(Field<Label>(form, "_statusLabel").Text.Contains("已安装", StringComparison.Ordinal));
            Assert.IsTrue(inspectCalls >= 2, "Readiness must be re-inspected at click time.");

            urlBox.Text = "https://vendor.example/Other.exe";
            Assert.IsNull(Field<InstallerArtifact?>(form, "_inspected"), "Editing the URL must clear prior inspection state.");
            Assert.IsFalse(runInstall.Enabled);
            Assert.IsFalse(previewInstall.Enabled);
            StringAssert.Contains(Field<Label>(form, "_installerHint").Text, "尚未检验");
            InvokePrivate(form, "LaunchFileInstall");
            Assert.AreEqual(1, starts.Count, "Invalidated installer must not submit again without re-inspection.");
        });
    }

    [TestMethod]
    public void Dialog_Ready_WingetPreviewShowsMultiInstallerMissingHashRisks_SubmitsFixedIntents_AndEditInvalidatesPreview()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var runner = new FakeWingetRunner();
            var runtime = Runtime(temp.Path, runner);
            var starts = new List<ProcessStartInfo>();
            var inspectCalls = 0;
            using var form = CreateDialog(runtime, () => { inspectCalls++; return ReadyHost(); }, psi => { starts.Add(psi); return true; });
            form.CreateControl();

            WaitForTask((Task)InvokePrivate(form, "LoadWingetSourcesAsync")!);
            var source = Field<ComboBox>(form, "_wingetSource");
            Assert.AreEqual(2, source.Items.Count);
            CollectionAssert.AreEqual(new[] { "winget", "contoso" }, source.Items.Cast<string>().ToArray());
            Assert.AreEqual("winget", source.SelectedItem as string);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "已加载 2 个已注册 Winget 源");

            source.SelectedItem = "contoso";
            var idBox = Field<TextBox>(form, "_wingetId");
            idBox.Text = "Contoso.Editor";
            var runInstall = Field<Button>(form, "_runWingetInstall");
            var runUninstall = Field<Button>(form, "_runWingetUninstall");
            var runUpgrade = Field<Button>(form, "_runWingetUpgrade");
            Assert.IsFalse(runInstall.Enabled, "Install requires a fresh exact preview.");

            WaitForTask((Task)InvokePrivate(form, "PreviewWingetAsync")!);
            Assert.AreEqual("Contoso.Editor", Field<string?>(form, "_wingetPreviewId"));
            Assert.AreEqual("2.1.0", Field<string?>(form, "_wingetPreviewVersion"));
            Assert.AreEqual("contoso", Field<string?>(form, "_wingetPreviewSource"));
            Assert.IsTrue(runInstall.Enabled, "Preview with ready host must enable protected Winget install: " + Field<Label>(form, "_wingetInstallHint").Text);
            var output = Field<RichTextBox>(form, "_wingetOutput").Text;
            StringAssert.Contains(output, "仅预览，不执行");
            StringAssert.Contains(output, "Winget 包 ID：Contoso.Editor");
            StringAssert.Contains(output, "版本：2.1.0");
            StringAssert.Contains(output, "来源：contoso");
            StringAssert.Contains(output, "未独立验证；自定义/第三方源存在风险");
            StringAssert.Contains(output, "Manifest 安装器条目数：2");
            StringAssert.Contains(output, "缺失");
            StringAssert.Contains(output, "SHA256");
            StringAssert.Contains(output, "风险：一个或多个安装器缺少 Manifest SHA256");
            StringAssert.Contains(output, "风险：存在多个安装器");
            StringAssert.Contains(output, "没有执行任何内容");
            var sourceMetaCalls = runner.Calls.Count(c => c.Args.Count >= 2 && c.Args[0] == "source" && c.Args.Contains("--name"));
            Assert.AreEqual(1, sourceMetaCalls, "Preview must read metadata for the selected registered source only.");
            Assert.AreEqual(1, runner.Calls.Count(c => c.Args.Count > 0 && c.Args[0] == "list" && c.Args.Contains("--id")), "Preview must read installed state before offering install.");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Args.Count > 0 && c.Args[0] is "install" or "uninstall" or "upgrade"), "Preview must never call a mutating Winget command.");

            InvokePrivate(form, "LaunchWingetInstall");
            Assert.AreEqual(1, starts.Count);
            Assert.AreEqual("runas", starts[0].Verb);
            Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, starts[0].FileName);
            Assert.AreEqual("install-winget --id Contoso.Editor --version 2.1.0 --source contoso", starts[0].Arguments);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "请完成 UAC 与宿主自己的确认");
            Assert.IsFalse(Field<Label>(form, "_statusLabel").Text.Contains("安装成功", StringComparison.Ordinal));

            idBox.Text = "Contoso.Other";
            Assert.IsNull(Field<string?>(form, "_wingetPreviewId"), "Changing the exact id must clear previous preview.");
            Assert.IsNull(Field<string?>(form, "_wingetPreviewVersion"));
            Assert.IsNull(Field<string?>(form, "_wingetPreviewSource"));
            Assert.IsFalse(runInstall.Enabled);
            StringAssert.Contains(Field<RichTextBox>(form, "_wingetOutput").Text, "之前的安装预览已失效");
            StringAssert.Contains(Field<Label>(form, "_wingetInstallHint").Text, "尚未取得精确版本预览");
            InvokePrivate(form, "LaunchWingetInstall");
            Assert.AreEqual(1, starts.Count, "Stale preview must not submit after id edit.");

            idBox.Text = "Contoso.Editor";
            WaitForTask((Task)InvokePrivate(form, "PreviewWingetAsync")!);
            Assert.IsTrue(runInstall.Enabled);
            source.SelectedItem = "winget";
            Assert.IsNull(Field<string?>(form, "_wingetPreviewId"), "Changing the registered source must clear previous preview.");
            Assert.IsFalse(runInstall.Enabled);
            StringAssert.Contains(Field<RichTextBox>(form, "_wingetOutput").Text, "已注册源选择已更改");
            InvokePrivate(form, "LaunchWingetInstall");
            Assert.AreEqual(1, starts.Count, "Stale preview must not submit after source change.");

            source.SelectedItem = "contoso";
            idBox.Text = "Contoso.Editor";
            Assert.IsTrue(runUninstall.Enabled, "Valid exact id + registered source should enable uninstall when host ready: " + Field<Label>(form, "_wingetUninstallHint").Text);
            Assert.IsFalse(runUpgrade.Enabled, "Explicit target version is required for upgrade.");
            StringAssert.Contains(Field<Label>(form, "_wingetUpgradeHint").Text, "明确的升级目标版本");
            StringAssert.Contains(Field<Label>(form, "_wingetUpgradeHint").Text, "不会自动取最新");

            var targetBox = Field<TextBox>(form, "_wingetTargetVersion");
            targetBox.Text = "3.0.0 --force";
            Assert.IsFalse(runUpgrade.Enabled, "Injected target version must not enable upgrade.");
            InvokePrivate(form, "LaunchWingetUpgrade");
            Assert.AreEqual(1, starts.Count);
            targetBox.Text = "latest";
            Assert.IsFalse(runUpgrade.Enabled, "Literal latest must not act as an explicit target.");
            InvokePrivate(form, "LaunchWingetUpgrade");
            Assert.AreEqual(1, starts.Count);
            targetBox.Text = "3.0.0";
            Assert.IsTrue(runUpgrade.Enabled, "Explicit target with ready host should enable upgrade: " + Field<Label>(form, "_wingetUpgradeHint").Text);

            InvokePrivate(form, "LaunchWingetUpgrade");
            Assert.AreEqual(2, starts.Count);
            Assert.AreEqual("upgrade-winget --id Contoso.Editor --source contoso --version 3.0.0", starts[1].Arguments);
            Assert.AreEqual("runas", starts[1].Verb);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "Winget 升级");

            InvokePrivate(form, "LaunchWingetUninstall");
            Assert.AreEqual(3, starts.Count);
            Assert.AreEqual("uninstall-winget --id Contoso.Editor --source contoso", starts[2].Arguments);
            Assert.AreEqual("runas", starts[2].Verb);
            StringAssert.Contains(Field<Label>(form, "_statusLabel").Text, "Winget 卸载");
            Assert.IsTrue(inspectCalls >= 4, "Every protected click must re-inspect host readiness.");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Args.Count > 0 && c.Args[0] is "install" or "uninstall" or "upgrade"), "Dialog must never directly invoke Winget mutations.");

            idBox.Text = "Contoso.Editor --force";
            Assert.IsFalse(runUninstall.Enabled);
            Assert.IsFalse(runUpgrade.Enabled);
            InvokePrivate(form, "LaunchWingetUninstall");
            InvokePrivate(form, "LaunchWingetUpgrade");
            Assert.AreEqual(3, starts.Count, "Injected UI inputs must never submit.");
        });
    }

    [TestMethod]
    public void Dialog_Ready_FileInstallButton_StaysDisabledForInvalidOrUnsignedSignatureBadUrlAndInvalidSource()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            const string url = "https://vendor.example/FixtureSetup.exe";
            var runtime = Runtime(temp.Path, new FakeRunner(_ => new ProcessOutput(0, string.Empty, string.Empty)));
            using var form = CreateDialog(runtime, ReadyHost, _ => throw new AssertFailedException("No process may start for an invalid install state."));
            form.CreateControl();
            var urlBox = Field<TextBox>(form, "_url");
            var runInstall = Field<Button>(form, "_runInstall");
            var hint = Field<Label>(form, "_installerHint");

            foreach (var status in new[] { "invalid", "unsigned", "unknown", "" })
            {
                urlBox.Text = url;
                SetField(form, "_inspected", Artifact(url, "FixtureSetup.exe", signatureStatus: status, signer: null));
                InvokePrivate(form, "UpdateButtons");
                Assert.IsFalse(runInstall.Enabled, "Signature state must disable protected install in the UI: " + status);
                StringAssert.Contains(hint.Text, "没有有效的 Authenticode 发布者签名");
                InvokePrivate(form, "LaunchFileInstall");
            }

            urlBox.Text = "http://vendor.example/FixtureSetup.exe";
            SetField(form, "_inspected", Artifact("http://vendor.example/FixtureSetup.exe", "FixtureSetup.exe"));
            InvokePrivate(form, "UpdateButtons");
            Assert.IsFalse(runInstall.Enabled, "Non-HTTPS installer URL must disable protected install.");
            StringAssert.Contains(hint.Text, "HTTPS");

            var githubUrl = "https://github.com/acme/demo/releases/download/v2/FixtureSetup.exe";
            urlBox.Text = githubUrl;
            SetField(form, "_inspected", Artifact(githubUrl, "FixtureSetup.exe", sourceKind: "github"));
            InvokePrivate(form, "UpdateButtons");
            Assert.IsFalse(runInstall.Enabled, "A GitHub-typed artifact with vendor selected must be rejected.");
            StringAssert.Contains(hint.Text, "来源类型在检验后已更改");

            urlBox.Text = url;
            SetField(form, "_inspected", Artifact(url, "FixtureSetup.exe", sourceKind: "local"));
            InvokePrivate(form, "UpdateButtons");
            Assert.IsFalse(runInstall.Enabled, "Local/unsupported source kind must disable protected install.");
            StringAssert.Contains(hint.Text, "来源类型不是受支持的 GitHub 或厂商官网");

            urlBox.Text = url;
            SetField(form, "_inspected", Artifact(url, "FixtureSetup.exe"));
            InvokePrivate(form, "UpdateButtons");
            Assert.IsTrue(runInstall.Enabled, "Only valid signature + HTTPS + matching vendor source + ready host should enable install: " + hint.Text);
            StringAssert.Contains(hint.Text, "有效签名");
        });
    }

    [TestMethod]
    public void Dialog_Ready_UacCancelAndLaunchErrors_AreChineseNeverRetryAndNeverFallBackToLegacyTools()
    {
        RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var runner = new FakeWingetRunner();
            var runtime = Runtime(temp.Path, runner);
            var starts = 0;
            var mode = 1223;
            using var form = CreateDialog(runtime, ReadyHost, _ =>
            {
                starts++;
                if (mode == 1223) throw new Win32Exception(1223);
                if (mode == 5) throw new Win32Exception(5);
                if (mode == 0) return false;
                return true;
            });
            form.CreateControl();

            var source = Field<ComboBox>(form, "_wingetSource");
            source.Items.Add("winget");
            source.SelectedItem = "winget";
            Field<TextBox>(form, "_wingetId").Text = "Vendor.Demo";
            Field<TextBox>(form, "_wingetTargetVersion").Text = "2.0.0";
            var upgrade = Field<Button>(form, "_runWingetUpgrade");
            Assert.IsTrue(upgrade.Enabled);

            InvokePrivate(form, "LaunchWingetUpgrade");
            Assert.AreEqual(1, starts, "UAC cancel must attempt exactly once; no automatic retry.");
            var status = Field<Label>(form, "_statusLabel").Text;
            StringAssert.Contains(status, "已取消 UAC");
            StringAssert.Contains(status, "未执行");
            StringAssert.Contains(status, "不重试");
            Assert.IsFalse(status.Contains("升级成功", StringComparison.Ordinal));
            StringAssert.Contains(Field<Label>(form, "_hostStatusLabel").Text, "已就绪");
            Thread.Sleep(30);
            Application.DoEvents();
            Assert.AreEqual(1, starts, "Cancelled launch must not retry asynchronously or via fallback.");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Args.Count > 0 && c.Args[0] is "install" or "uninstall" or "upgrade"), "No Winget fallback is allowed.");

            mode = 5;
            InvokePrivate(form, "LaunchWingetUpgrade");
            Assert.AreEqual(2, starts);
            status = Field<Label>(form, "_statusLabel").Text;
            StringAssert.Contains(status, "系统错误 5");
            StringAssert.Contains(status, "不会自动重试");
            StringAssert.Contains(status, "未执行");
            Assert.IsFalse(status.Contains("升级成功", StringComparison.Ordinal));
            Thread.Sleep(30);
            Application.DoEvents();
            Assert.AreEqual(2, starts);

            mode = 0;
            InvokePrivate(form, "LaunchWingetUninstall");
            Assert.AreEqual(3, starts);
            status = Field<Label>(form, "_statusLabel").Text;
            StringAssert.Contains(status, "未能启动受保护宿主");
            StringAssert.Contains(status, "未确认请求已发出");
            StringAssert.Contains(status, "不会自动重试");
            Assert.AreEqual(0, runner.Calls.Count(c => c.Args.Count > 0 && c.Args[0] is "install" or "uninstall" or "upgrade"));
        });
    }

    // ---------- Fixtures and reflection helpers ----------

    private static HostReadiness ReadyHost() => new(true, "受保护宿主位于受保护路径且签名有效。", "BCU Test Publisher");

    private static InstallerArtifact Artifact(
        string sourceUrl,
        string fileName,
        string sourceKind = "vendor",
        string signatureStatus = "valid",
        string? signer = "CN=Fixture Publisher",
        string trustDecision = "accepted-valid-signature",
        string sha = ValidHash) => new()
    {
        Id = "inst-" + (sha.Length >= 16 ? sha[..16] : new string('a', 16)),
        FileName = fileName,
        SourceKind = sourceKind,
        SourceUrl = sourceUrl,
        Sha256 = sha,
        SizeBytes = 4096,
        SignatureStatus = signatureStatus,
        SignerSubject = signer,
        CompanyName = "Fixture Publisher",
        ProductName = "Fixture Editor",
        TrustDecision = trustDecision,
        TrustReasons = new List<string> { "Stub signature evidence for tests." },
        InspectedAtUtc = new DateTimeOffset(2026, 12, 31, 2, 0, 0, TimeSpan.Zero)
    };

    private static AgentRuntime Runtime(string dir, IProcessRunner runner, ISignatureVerifier? signatures = null, Func<HttpClient>? httpClientFactory = null) =>
        AgentRuntime.Create(
            dataDir: dir,
            runner: runner,
            signatureVerifier: signatures,
            httpClientFactory: httpClientFactory,
            wingetLocator: new FakeWingetLocator(),
            scoopRoot: Path.Combine(dir, "missing-scoop"));

    private static Form CreateDialog(AgentRuntime runtime, Func<HostReadiness> inspect, Func<ProcessStartInfo, bool> starter)
    {
        var ctor = TypeOf("InstallUpgradeDialog").GetConstructor(new[]
        {
            typeof(AgentRuntime), typeof(Func<HostReadiness>), typeof(Func<string, ProcessStartInfo>), typeof(Func<ProcessStartInfo, bool>)
        }) ?? throw new MissingMethodException("InstallUpgradeDialog dependency-injected constructor not found.");
        return (Form)ctor.Invoke(new object[]
        {
            runtime, inspect, (Func<string, ProcessStartInfo>)HostLaunchPolicy.CreateStartInfo, starter
        });
    }

    private static HttpResponseMessage InstallerResponse(string fileName, string payload)
    {
        var content = new ByteArrayContent(Encoding.ASCII.GetBytes(payload));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = fileName };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static Type TypeOf(string shortName) =>
        OriginalAssembly.Value.GetType(SafeNamespace + shortName, throwOnError: true)!;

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

    private static void SetField<T>(object target, string fieldName, T value)
    {
        var fi = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(target.GetType().FullName, fieldName);
        fi.SetValue(target, value);
    }

    private static bool HasChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');

    private static void LayoutEverything(Form form)
    {
        foreach (var control in AllControls(form)) _ = control.Handle;
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
        form.PerformLayout();
        foreach (var control in AllControls(form)) control.PerformLayout();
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

    private static void WaitForTask(Task task, int timeoutMilliseconds = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!task.IsCompleted)
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Timed out waiting for fake dialog task.");
            Application.DoEvents();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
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
        if (!thread.Join(TimeSpan.FromSeconds(90)))
            throw new TimeoutException("STA original-dialog UI test did not finish within 90 seconds.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BCU-agent-install-ui-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class FakeWingetLocator : IWingetLocator
    {
        public string ResolveExecutable() => @"C:\Fake\WindowsApps\winget.exe";
    }

    private sealed class FakeRunner : IProcessRunner
    {
        private readonly Func<IReadOnlyList<string>, ProcessOutput> _handler;

        public FakeRunner(Func<IReadOnlyList<string>, ProcessOutput> handler) => _handler = handler;

        public List<(string FileName, IReadOnlyList<string> Args)> Calls { get; } = new();

        public Task<ProcessOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null, string? outputLog = null, CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments.ToArray()));
            return Task.FromResult(_handler(arguments));
        }
    }

    private sealed class FakeWingetRunner : IProcessRunner
    {
        private const string Hash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string SourcesTable =
            "Name        Argument                                      Explicit\n" +
            "------------------------------------------------------------------\n" +
            "winget      https://cdn.example/cache                          false\n" +
            "contoso     https://packages.contoso.example/api                true\n";
        private const string ContosoSource =
            "Field       Value\n" +
            "-----------------------------------------\n" +
            "Name        contoso\n" +
            "Type        Microsoft.Rest\n" +
            "Argument    https://packages.contoso.example/api\n" +
            "Data        contoso-data\n" +
            "Identifier  contoso-id\n" +
            "Trust Level None\n";
        private const string WingetSource =
            "Field       Value\n" +
            "--------------------------------------------------\n" +
            "Name        winget\n" +
            "Type        Microsoft.PreIndexed.Package\n" +
            "Argument    https://cdn.winget.microsoft.com/cache\n" +
            "Data        Microsoft.Winget.Source_8wekyb3d8bbwe\n" +
            "Identifier  Microsoft.Winget.Source_8wekyb3d8bbwe\n" +
            "Trust Level Trusted|StoreOrigin\n" +
            "Explicit    false\n";
        private const string SimpleShow =
            "Found Contoso Editor [Contoso.Editor]\n" +
            "Version: 2.1.0\n" +
            "Publisher: Contoso Publisher\n" +
            "Publisher Url: https://contoso.example\n" +
            "Installer Url: https://cdn.contoso.example/setup-x64.exe\n" +
            "Installer SHA256: " + Hash + "\n";
        private const string MultiInstallerShow =
            "Found Contoso Editor [Contoso.Editor]\n" +
            "Version: 2.1.0\n" +
            "Publisher: Contoso Publisher\n" +
            "Publisher Url: https://contoso.example\n" +
            "Installer:\n" +
            "  Installer Type: exe\n" +
            "  Installer Architecture: x64\n" +
            "  Installer Scope: user\n" +
            "  Installer Locale: en-US\n" +
            "  Installer Url: https://cdn.contoso.example/setup-x64.exe\n" +
            "  Installer SHA256: " + Hash + "\n" +
            "Installer:\n" +
            "  Installer Type: exe\n" +
            "  Installer Architecture: arm64\n" +
            "  Installer Url: https://cdn.contoso.example/setup-arm64.exe\n";

        public List<(string FileName, IReadOnlyList<string> Args)> Calls { get; } = new();

        public Task<ProcessOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null, string? outputLog = null, CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments.ToArray()));
            var args = arguments.ToArray();
            if (args.Length > 0 && args[0] == "source" && args.Contains("list"))
            {
                if (args.Contains("--name"))
                {
                    var name = args.SkipWhile(x => x != "--name").Skip(1).FirstOrDefault();
                    var text = string.Equals(name, "contoso", StringComparison.OrdinalIgnoreCase) ? ContosoSource
                        : string.Equals(name, "winget", StringComparison.OrdinalIgnoreCase) ? WingetSource : string.Empty;
                    return Task.FromResult(new ProcessOutput(0, text, string.Empty));
                }
                return Task.FromResult(new ProcessOutput(0, SourcesTable, string.Empty));
            }
            if (args.Length > 0 && args[0] == "list")
                return Task.FromResult(new ProcessOutput(0, "No installed package found matching input criteria.\n", string.Empty));
            if (args.Length > 0 && args[0] == "show")
            {
                if (args.Contains("--version"))
                    return Task.FromResult(new ProcessOutput(0, MultiInstallerShow, string.Empty));
                return Task.FromResult(new ProcessOutput(0, SimpleShow, string.Empty));
            }
            if (args.Length > 0 && args[0] == "search")
                return Task.FromResult(new ProcessOutput(0, "Name          Id               Version\n-----------------------------------\nContoso Editor Contoso.Editor  2.1.0\n", string.Empty));
            return Task.FromResult(new ProcessOutput(0, string.Empty, string.Empty));
        }
    }

    private sealed class StubSignatureVerifier : ISignatureVerifier
    {
        private readonly SignatureEvidence _evidence;
        public StubSignatureVerifier(SignatureEvidence evidence) => _evidence = evidence;
        public SignatureEvidence Inspect(string filePath) => _evidence;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _handler = handler;
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return _handler(request);
        }
    }
}
