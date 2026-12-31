/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Gui;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class GitHubUpgradeSelectionTests
{
    private const string AppId = "app-0123456789abcdef";

    [TestMethod]
    public void UpdateAvailable_MatchingRepoAndSelectedInstaller_BuildsStrictIntent()
    {
        var app = App();
        var result = Result(assets: Assets(Asset("Demo-2.4.0-x64.exe", "sha256:" + new string('a', 64)), Asset("notes.txt")));

        Assert.IsTrue(GitHubUpgradeSelection.TryBuildArguments(app, AppId, result, "Demo-2.4.0-x64.exe", out var args, out var reason), reason);
        Assert.AreEqual("upgrade-github --app-id " + AppId + " --repo acme/demo --tag v2.4.0 --asset Demo-2.4.0-x64.exe", args);
        StringAssert.Contains(reason, "受保护暂存区");
        StringAssert.Contains(reason, "自己的确认");
    }

    [TestMethod]
    public void MissingDigest_StillProducesIntentButExplicitlyWarnsHostMustValidateActualHashAndSignature()
    {
        var result = Result(assets: Assets(Asset("Demo-setup.msi", null)));

        Assert.IsTrue(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, result, "Demo-setup.msi", out var args, out var reason));
        StringAssert.Contains(args, "--asset Demo-setup.msi");
        StringAssert.Contains(reason, "GitHub 未报告摘要");
        StringAssert.Contains(reason, "实际 SHA256");
        StringAssert.Contains(reason, "有效签名");
    }

    [TestMethod]
    public void NonNewerOrUnknownOrUpToDateOrWrongRepo_IsDisabledWithReason()
    {
        var assets = Assets(Asset("Demo.exe"));
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(latest: "v1.0.0", assets: assets), "Demo.exe", out _, out var older));
        StringAssert.Contains(older, "无法可靠判断为高于已安装版本");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(status: GitHubUpdateStatus.UpToDate, assets: assets), "Demo.exe", out _, out var current));
        StringAssert.Contains(current, "就是最新版本");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(status: GitHubUpdateStatus.Unknown, assets: assets), "Demo.exe", out _, out var unknown));
        StringAssert.Contains(unknown, "未知");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(repo: new GitHubRepositoryMapping("other", "demo"), assets: assets), "Demo.exe", out _, out var repo));
        StringAssert.Contains(repo, "不一致");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), "app-ffffffffffffffff", Result(assets: assets), "Demo.exe", out _, out var stale));
        StringAssert.Contains(stale, "请先对当前应用执行只读");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, null, "Demo.exe", out _, out _));
    }

    [TestMethod]
    public void NonInstallerMissingDuplicateOrUnsafeAsset_IsRejected()
    {
        var assets = Assets(Asset("Demo.exe"), Asset("notes.txt"), Asset("bad name.exe"), Asset("dup.msi"), Asset("dup.msi"));
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(assets: assets), "notes.txt", out _, out var notInstaller));
        StringAssert.Contains(notInstaller, ".msi 或 .exe");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(assets: assets), "missing.exe", out _, out var missing));
        StringAssert.Contains(missing, "不在本次 GitHub 发布检查结果中");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(assets: assets), "dup.msi", out _, out var duplicate));
        StringAssert.Contains(duplicate, "多个同名资产");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(assets: assets), "bad name.exe", out _, out var unsafeName));
        StringAssert.Contains(unsafeName, "未通过宿主启动策略");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(assets: assets), null, out _, out var none));
        StringAssert.Contains(none, "请选择一个文件名");
        Assert.IsFalse(GitHubUpgradeSelection.TryBuildArguments(App(), AppId, Result(assets: Array.Empty<GitHubReleaseAsset>()), null, out _, out var noAssets));
        StringAssert.Contains(noAssets, "没有报告任何资产");
    }

    private static AppRecord App(string? about = "https://github.com/acme/demo", string? version = "1.2.3") => new()
    {
        Id = AppId,
        DisplayName = "Fixture App",
        DisplayVersion = version,
        Publisher = "Fixture Publisher",
        AboutUrl = about
    };

    private static GitHubUpdateResult Result(
        GitHubUpdateStatus status = GitHubUpdateStatus.UpdateAvailable,
        GitHubRepositoryMapping? repo = null,
        string? latest = "v2.4.0",
        IReadOnlyList<GitHubReleaseAsset>? assets = null) => new()
    {
        Status = status,
        Repository = repo ?? new GitHubRepositoryMapping("acme", "demo"),
        InstalledVersion = "1.2.3",
        LatestVersion = latest,
        ReleaseUrl = "https://github.com/acme/demo/releases/tag/v2.4.0",
        Assets = assets ?? Array.Empty<GitHubReleaseAsset>()
    };

    private static GitHubReleaseAsset Asset(string name, string? digest = null) =>
        new(name, 123456, "https://github.com/acme/demo/releases/download/v2.4.0/" + name, digest);

    private static IReadOnlyList<GitHubReleaseAsset> Assets(params GitHubReleaseAsset[] assets) => assets;
}
