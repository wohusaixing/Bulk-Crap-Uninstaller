/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Gui;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostLaunchPolicyTests
{
    [TestMethod]
    public void Readiness_RequiresProtectedFileAndValidSignerEvidence()
    {
        var valid = new SignatureEvidence("valid", "CN=Protected Host Publisher", "WinVerifyTrust success");
        Assert.IsTrue(HostLaunchPolicy.Inspect(true, false, valid).Ready);
        Assert.IsFalse(HostLaunchPolicy.Inspect(false, false, valid).Ready);
        Assert.IsFalse(HostLaunchPolicy.Inspect(true, true, valid).Ready);
        Assert.IsFalse(HostLaunchPolicy.Inspect(true, false, null).Ready);
        Assert.IsFalse(HostLaunchPolicy.Inspect(true, false, new SignatureEvidence("unsigned", null, "none")).Ready);
        Assert.IsFalse(HostLaunchPolicy.Inspect(true, false, new SignatureEvidence("valid", null, "no subject")).Ready);
        StringAssert.Contains(HostLaunchPolicy.Inspect(false, false, null).Reason, "not installed");
    }

    [TestMethod]
    public void UninstallIntent_AcceptsOnlyStrictLocalIdAndBuildsRunasStartInfo()
    {
        var args = HostLaunchPolicy.BuildUninstallArguments("app-0123456789abcdef");
        Assert.AreEqual("uninstall --app-id app-0123456789abcdef", args);
        var psi = HostLaunchPolicy.CreateStartInfo(args);
        Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);
        Assert.AreEqual("runas", psi.Verb);
        Assert.IsTrue(psi.UseShellExecute);
        Assert.AreEqual(args, psi.Arguments);
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildUninstallArguments("app-0123456789abcdef --raw"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildUninstallArguments("C:\\Windows\\System32\\cmd.exe"));
    }

    [TestMethod]
    public void InstallIntent_OnlyAcceptsHttpsVendorOrGithubAndOptionalPinnedHash()
    {
        var url = new Uri("https://example.test/Setup.exe?x=1&y=2");
        var sha = new string('A', 64);
        var args = HostLaunchPolicy.BuildInstallArguments(url, "vendor", sha);
        Assert.AreEqual("install --url \"https://example.test/Setup.exe?x=1&y=2\" --source vendor --sha256 " + new string('a', 64), args);
        Assert.AreEqual("install --url \"https://github.com/o/r/releases/download/v1/app.exe\" --source github",
            HostLaunchPolicy.BuildInstallArguments(new Uri("https://github.com/o/r/releases/download/v1/app.exe"), "github", null));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildInstallArguments(new Uri("http://example.test/setup.exe"), "vendor", null));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildInstallArguments(new Uri("file:///C:/setup.exe"), "vendor", null));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildInstallArguments(new Uri("https://user:pass@example.test/a.exe"), "vendor", null));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildInstallArguments(url, "winget", null));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildInstallArguments(url, "vendor", "not-a-hash"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("cleanup --paths C:\\Windows"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("install --url x --arguments /S"));
    }

    [TestMethod]
    public void WingetIntent_RequiresExactValidatedIdAndVersionAndNoExtraOptions()
    {
        var args = HostLaunchPolicy.BuildWingetInstallArguments("Notepad++.Notepad++", "8.9.9.1");
        Assert.AreEqual("install-winget --id Notepad++.Notepad++ --version 8.9.9.1", args);
        var psi = HostLaunchPolicy.CreateStartInfo(args);
        Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);
        Assert.AreEqual("runas", psi.Verb);
        Assert.IsTrue(psi.UseShellExecute);
        Assert.AreEqual(args, psi.Arguments);

        Assert.IsTrue(HostLaunchPolicy.TryBuildWingetInstallArguments("Vendor.Pkg_1+test", "1.2.3-rc.1+build", out var valid));
        Assert.AreEqual("install-winget --id Vendor.Pkg_1+test --version 1.2.3-rc.1+build", valid);
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Notepad++.Notepad++", null, out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments(null, "1.0", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Notepad++.Notepad++", "1.0 --source evil", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Notepad++.Notepad++ --source winget", "1.0", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("-bad", "1.0", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("bad id", "1.0", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Good.Id", "-bad", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Good.Id", "1.0\n--force", out _));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo(args + " --force"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo(args + " --source winget extra"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("install-winget --id Good.Id"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("install-winget --id Good.Id --version 1.0 --silent"));
    }

    [TestMethod]
    public void WingetIntent_AllowsRegisteredSourceAndStrictUninstallIntent()
    {
        Assert.AreEqual("install-winget --id Good.Id --version 1.2.3 --source contoso",
            HostLaunchPolicy.BuildWingetInstallArguments("Good.Id", "1.2.3", "contoso"));
        Assert.AreEqual("install-winget --id Good.Id --version 1.2.3",
            HostLaunchPolicy.BuildWingetInstallArguments("Good.Id", "1.2.3", "winget"));
        Assert.AreEqual("install-winget --id Good.Id --version 1.2.3",
            HostLaunchPolicy.BuildWingetInstallArguments("Good.Id", "1.2.3", "WINGET"));
        Assert.AreEqual("install-winget --id Good.Id --version 1.2.3 --source winget-source_1",
            HostLaunchPolicy.BuildWingetInstallArguments("Good.Id", "1.2.3", "winget-source_1"));
        Assert.AreEqual("uninstall-winget --id astral-sh.uv --source contoso",
            HostLaunchPolicy.BuildWingetUninstallArguments("astral-sh.uv", "contoso"));
        var uninstallPs = HostLaunchPolicy.CreateStartInfo("uninstall-winget --id astral-sh.uv --source winget");
        Assert.AreEqual("runas", uninstallPs.Verb);
        Assert.IsTrue(uninstallPs.UseShellExecute);

        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Good.Id", "1.2.3", "bad source", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Good.Id", "1.2.3", "winget\n--force", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Good.Id", "1.2.3", "-source", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetInstallArguments("Good.Id", "1.2.3", "a" + new string('b', 70), out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetUninstallArguments("bad id", "winget", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetUninstallArguments("Good.Id", "bad source", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetUninstallArguments("Good.Id --force", "winget", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildWingetUninstallArguments("Good.Id", "winget --purge", out _));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildWingetUninstallArguments("Good.Id", "bad/source"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("uninstall-winget --id Good.Id --source winget --version 1.0"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("uninstall-winget --id Good.Id --source winget --force"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("uninstall-winget --id Good.Id"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("uninstall-winget --id Good.Id --source winget --allow-reboot"));
    }

    [TestMethod]
    public void GitHubUpgradeIntent_RequiresExactAppRepoTagAndAssetWithoutExtraOptions()
    {
        const string app = "app-0123456789abcdef";
        Assert.IsTrue(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "WoHusaixing/Bulk-Crap-Uninstaller", "v2.4.0", "Demo-2.4.0-x64.exe", out var args));
        Assert.AreEqual("upgrade-github --app-id app-0123456789abcdef --repo WoHusaixing/Bulk-Crap-Uninstaller --tag v2.4.0 --asset Demo-2.4.0-x64.exe", args);
        var psi = HostLaunchPolicy.CreateStartInfo(args);
        Assert.AreEqual(HostLaunchPolicy.ProtectedHostExecutable, psi.FileName);
        Assert.AreEqual("runas", psi.Verb);
        Assert.IsTrue(psi.UseShellExecute);
        Assert.AreEqual(args, psi.Arguments);
        Assert.IsTrue(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo.app", "release_2.4.0-rc1", "Demo_(x64)+setup.msi", out _));

        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments("app-BAD", "acme/demo", "v2.4.0", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app + " --force", "acme/demo", "v2.4.0", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "https://github.com/acme/demo", "v2.4.0", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo/releases", "v2.4.0", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/..", "v2.4.0", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo --asset x.exe", "v2.4.0", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0 --force", "demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", "demo.zip", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", "dir/demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", "https://evil.test/demo.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", "demo name.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", ".hidden.exe", out _));
        Assert.IsFalse(HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", "demo.exe --sha256 " + new string('a', 64), out _));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.BuildGitHubUpgradeArguments(app, "acme/demo", "v2.4.0", "demo.zip"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo(args + " --force"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo(args + " --sha256 " + new string('a', 64)));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("upgrade-github --app-id " + app + " --repo acme/demo --tag v2.4.0 --asset demo.exe --url https://evil.test/demo.exe"));
        Assert.ThrowsExactly<ArgumentException>(() => HostLaunchPolicy.CreateStartInfo("upgrade-github --app-id " + app + " --repo acme/demo --tag v2.4.0"));
    }
}
