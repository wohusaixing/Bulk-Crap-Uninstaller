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
            reason = "Run the read-only GitHub update check for this application first.";
            return false;
        }
        if (result.Status != GitHubUpdateStatus.UpdateAvailable)
        {
            reason = result.Status == GitHubUpdateStatus.UpToDate
                ? "The last GitHub check reports the installed version is already up to date."
                : "The last GitHub check returned Unknown; no protected upgrade can be prepared.";
            return false;
        }
        if (!GitHubUpdateService.TryMapRepository(app, out var mapped) || !SameRepository(mapped, result.Repository))
        {
            reason = "The update result's repository does not match this application's explicit GitHub mapping.";
            return false;
        }
        var installed = result.InstalledVersion ?? app.DisplayVersion;
        if (!GitHubReleaseVersion.TryCompare(result.LatestVersion, installed, out var comparison) || comparison <= 0)
        {
            reason = "The reported release tag is not a reliably comparable version newer than the installed version.";
            return false;
        }
        if (result.Assets.Count == 0)
        {
            reason = "The inspected release reports no assets; no protected upgrade can be selected.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(selectedAssetName))
        {
            reason = "Select one release asset with a .msi or .exe filename.";
            return false;
        }
        var matches = result.Assets.Where(x => string.Equals(x.Name, selectedAssetName, StringComparison.Ordinal)).ToList();
        if (matches.Count != 1)
        {
            reason = matches.Count == 0
                ? "The selected asset is not in the inspected GitHub release result."
                : "The release reports duplicate assets with the selected name; choose a release with a unique asset.";
            return false;
        }
        var asset = matches[0];
        if (!asset.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            && !asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Only a .msi or .exe release asset can be selected for this protected upgrade path.";
            return false;
        }
        if (!HostLaunchPolicy.TryBuildGitHubUpgradeArguments(app.Id, mapped.Owner + "/" + mapped.Repository, result.LatestVersion, asset.Name, out arguments))
        {
            reason = "The app id, repository, tag or asset filename does not pass the host launch policy.";
            return false;
        }
        reason = asset.DigestSha256 == null
            ? "The host will re-query this release, download the asset to protected staging, validate actual SHA256/signature (no GitHub digest was reported), and ask for its own confirmation."
            : "The host will re-query this release, download the asset to protected staging, compare the GitHub digest and actual SHA256/signature, and ask for its own confirmation.";
        return true;
    }

    private static bool SameRepository(GitHubRepositoryMapping mapped, GitHubRepositoryMapping? reported) =>
        reported != null
        && string.Equals(mapped.Owner, reported.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(mapped.Repository, reported.Repository, StringComparison.OrdinalIgnoreCase);
}
