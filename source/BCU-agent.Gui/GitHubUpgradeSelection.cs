/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Shared;

namespace BCU_agent.Gui;

/// <summary>
/// Pure GUI eligibility gate for a GitHub upgrade request. It ties a read-only update result to
/// the currently selected app and asset, and produces only the strict high-level host intent.
/// It does not download, validate the asset, authorize execution, or talk to the host.
/// </summary>
public static class GitHubUpgradeSelection
{
    public static bool TryBuildArguments(
        AppRecord app,
        string? checkedAppId,
        GitHubUpdateResult? result,
        string? selectedAssetName,
        out string arguments,
        out string reason)
    {
        arguments = string.Empty;
        if (result == null || !string.Equals(checkedAppId, app.Id, StringComparison.Ordinal))
        {
            reason = "请先对当前应用执行只读 GitHub 更新检查。";
            return false;
        }
        if (result.Status != GitHubUpdateStatus.UpdateAvailable)
        {
            reason = result.Status == GitHubUpdateStatus.UpToDate
                ? "最近一次 GitHub 检查显示已安装版本就是最新版本。"
                : "最近一次 GitHub 检查结果为“未知”，无法准备受保护升级。";
            return false;
        }
        if (!GitHubUpdateService.TryMapRepository(app, out var mapped) || !SameRepository(mapped, result.Repository))
        {
            reason = "更新结果对应的仓库与当前应用明确映射的 GitHub 仓库不一致。";
            return false;
        }
        var installed = result.InstalledVersion ?? app.DisplayVersion;
        if (!GitHubReleaseVersion.TryCompare(result.LatestVersion, installed, out var comparison) || comparison <= 0)
        {
            reason = "报告的发布标签无法可靠判断为高于已安装版本的新版本。";
            return false;
        }
        if (result.Assets.Count == 0)
        {
            reason = "该发布没有报告任何资产，无法选择受保护升级资产。";
            return false;
        }
        if (string.IsNullOrWhiteSpace(selectedAssetName))
        {
            reason = "请选择一个文件名以 .msi 或 .exe 结尾的发布资产。";
            return false;
        }
        var matches = result.Assets.Where(x => string.Equals(x.Name, selectedAssetName, StringComparison.Ordinal)).ToList();
        if (matches.Count != 1)
        {
            reason = matches.Count == 0
                ? "所选资产不在本次 GitHub 发布检查结果中。"
                : "该发布报告了多个同名资产；请选择具有唯一资产的发布版本。";
            return false;
        }
        var asset = matches[0];
        if (!asset.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            && !asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "此受保护升级路径只能选择 .msi 或 .exe 发布资产。";
            return false;
        }
        if (!HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app.Id, mapped.Owner + "/" + mapped.Repository, result.LatestVersion, asset.Name, out arguments))
        {
            reason = "应用 ID、仓库、发布标签或资产文件名未通过宿主启动策略校验。";
            return false;
        }
        reason = asset.DigestSha256 == null
            ? "宿主会重新查询此发布，把资产下载到受保护暂存区，核对实际 SHA256 与有效签名（GitHub 未报告摘要），并请求它自己的确认。"
            : "宿主会重新查询此发布，把资产下载到受保护暂存区，比对 GitHub 摘要与实际 SHA256/有效签名，并请求它自己的确认。";
        return true;
    }

    private static bool SameRepository(GitHubRepositoryMapping mapped, GitHubRepositoryMapping? reported) =>
        reported != null
        && string.Equals(mapped.Owner, reported.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(mapped.Repository, reported.Repository, StringComparison.OrdinalIgnoreCase);
}
