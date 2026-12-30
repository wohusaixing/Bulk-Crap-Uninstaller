/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Globalization;
using BCU_agent.Shared;
using UninstallTools;

namespace BCU_agent.Host;

/// <summary>
/// Strict numeric-dotted version ordering for explicit Winget upgrades. Build metadata is ignored;
/// a prerelease suffix sorts before the same numeric version. Non-numeric vendor versions are not
/// guessed: TryCompare returns false and the host refuses the upgrade request.
/// </summary>
public static class WingetVersionComparer
{
    public static bool TryCompare(string? left, string? right, out int result)
    {
        result = 0;
        if (!TryParse(left, out var a) || !TryParse(right, out var b))
            return false;
        var max = Math.Max(a.Numeric.Count, b.Numeric.Count);
        for (var i = 0; i < max; i++)
        {
            var x = i < a.Numeric.Count ? a.Numeric[i] : 0;
            var y = i < b.Numeric.Count ? b.Numeric[i] : 0;
            if (x != y) { result = x < y ? -1 : 1; return true; }
        }
        if (a.Prerelease == null && b.Prerelease == null) { result = 0; return true; }
        if (a.Prerelease == null) { result = 1; return true; }
        if (b.Prerelease == null) { result = -1; return true; }
        var ai = a.Prerelease.Split('.');
        var bi = b.Prerelease.Split('.');
        for (var i = 0; i < Math.Min(ai.Length, bi.Length); i++)
        {
            var an = long.TryParse(ai[i], NumberStyles.None, CultureInfo.InvariantCulture, out var av);
            var bn = long.TryParse(bi[i], NumberStyles.None, CultureInfo.InvariantCulture, out var bv);
            if (an && bn)
            {
                if (av != bv) { result = av < bv ? -1 : 1; return true; }
            }
            else if (an != bn)
            {
                result = an ? -1 : 1; return true;
            }
            else
            {
                var cmp = string.Compare(ai[i], bi[i], StringComparison.OrdinalIgnoreCase);
                if (cmp != 0) { result = cmp < 0 ? -1 : 1; return true; }
            }
        }
        result = ai.Length == bi.Length ? 0 : ai.Length < bi.Length ? -1 : 1;
        return true;
    }

    private static bool TryParse(string? text, out (List<long> Numeric, string? Prerelease) parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value[..plus];
        string? pre = null;
        var dash = value.IndexOf('-');
        if (dash >= 0) { pre = value[(dash + 1)..]; value = value[..dash]; if (pre.Length == 0) return false; }
        var parts = value.Split('.');
        if (parts.Length == 0 || parts.Length > 8) return false;
        var nums = new List<long>();
        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Any(c => c is < '0' or > '9') || !long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return false;
            nums.Add(n);
        }
        parsed = (nums, pre);
        return true;
    }
}

/// <summary>
/// Host-owned single-use explicit Winget upgrade. It requires an exact package id, registered
/// source and target version that is strictly newer than the installed version. The user approves
/// current→target with source/manifest risks in the host UI. Confirmation is revalidated before
/// Winget runs; success requires Winget list and fresh BCU discovery to show the target version.
/// </summary>
public sealed class WingetUpgradeHost
{
    private readonly IHostScanner _scanner;
    private readonly IWingetUpgradeGateway _winget;
    private readonly IHostApprovalUi _approval;
    private readonly IHostAudit _audit;
    private int _started;

    public WingetUpgradeHost(IHostScanner scanner, IWingetUpgradeGateway winget, IHostApprovalUi approval, IHostAudit audit)
    {
        _scanner = scanner; _winget = winget; _approval = approval; _audit = audit;
    }

    public async Task<HostReport> UpgradeAsync(string packageId, string source, string targetVersion, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("A host process may propose only one action.");
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(targetVersion))
            return Report(HostFinalStatus.Rejected, "An exact Winget package id, registered source name and explicit target version are required.");
        try
        {
            WingetService.ValidatePackageId(packageId);
            WingetService.ValidateSource(source);
            WingetService.ValidateVersion(targetVersion);
        }
        catch (AgentException ex) { return Report(HostFinalStatus.Rejected, ex.Message); }

        WingetSourceInfo sourceInfo;
        string installedVersion;
        WingetPackageEvidence evidence;
        try
        {
            sourceInfo = await _winget.GetSourceAsync(source, cancellationToken).ConfigureAwait(false);
            var installed = await _winget.GetInstalledVersionAsync(packageId, source, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(installed))
                return Report(HostFinalStatus.Rejected, "Winget reports this exact package is not installed from the selected source; nothing to upgrade.");
            if (!WingetVersionComparer.TryCompare(targetVersion, installed, out var order))
                return Report(HostFinalStatus.Rejected, $"Cannot safely compare installed version '{installed}' with target '{targetVersion}'; no upgrade was proposed.");
            if (order <= 0)
                return Report(HostFinalStatus.Rejected, $"Target version {targetVersion} is not newer than installed version {installed}; no upgrade is needed or allowed.");
            installedVersion = installed;
            evidence = await _winget.ShowExactAsync(packageId, source, targetVersion, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(evidence.Version, targetVersion, StringComparison.OrdinalIgnoreCase))
                return Report(HostFinalStatus.Rejected, "Winget manifest evidence did not resolve exactly the requested target version; nothing was launched.");
        }
        catch (HostSecurityException ex) { return Report(HostFinalStatus.Rejected, ex.Message, notes: new[] { ex.Code }); }
        catch (AgentException ex) { return Report(HostFinalStatus.Unverified, ex.Message, notes: new[] { ex.Code }); }
        catch (OperationCanceledException) { return Report(HostFinalStatus.Cancelled, "Cancelled during read-only Winget inspection; nothing was launched."); }
        catch (Exception) { return Report(HostFinalStatus.Unverified, "Winget inspection failed unexpectedly; nothing was launched."); }

        FreshScanResult before;
        try { before = _scanner.ScanFresh(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report(HostFinalStatus.Unverified, "Fresh inventory baseline failed; nothing was launched.", facts: WingetInstallHost.WingetFacts(sourceInfo, evidence));
        }

        var missingHash = evidence.Installers.Where(x => x.Sha256 == null).ToList();
        var facts = new List<HostFact>(WingetInstallHost.WingetFacts(sourceInfo, evidence))
        {
            new("Action", "Explicit Winget upgrade to the pinned target version"),
            new("Installed version", installedVersion),
            new("Target version", targetVersion)
        };
        var consequences = new List<string>
        {
            $"Microsoft-signed Winget will upgrade exact package '{evidence.Id}' from installed version {installedVersion} to explicit target version {targetVersion} from registered source '{sourceInfo.Name}' using the platform default installer selection.",
            "The host passes no --force, --ignore-security-hash, --allow-reboot, --silent, installer-index/architecture/scope or arbitrary options, and never reboots automatically. Vendor installer/upgrade behavior may change files, settings or services and may not be reversible.",
            "The host rechecks installed version, source metadata and target manifest before launch, then requires Winget installed-state and fresh BCU inventory to show the target version. Mismatch/unknown is Unverified, not success; no automatic cleanup is performed."
        };
        var warnings = new List<string>
        {
            "Winget is trusted by Microsoft signature for tool origin only. A custom/third-party source's repository identity and curation are not independently verified by this host.",
            "The manifest evidence shown is the source's metadata for the explicit target version. After the final check, external replacement of the source/manifest still relies on Winget and source trust; this host cannot independently re-hash Winget's temporary download.",
            "A vendor upgrade installer may change or remove old data. This action is an explicit upgrade, not an install, reinstall, rollback or driver/firmware update."
        };
        if (!sourceInfo.IsOfficialMicrosoftStable)
            warnings.Add($"RISK — custom/registered source '{sourceInfo.Name}' is not an official Microsoft stable source; the host displays its metadata but cannot attest its trustworthiness.");
        if (evidence.Installers.Count > 1)
            warnings.Add($"INFO — manifest contains {evidence.Installers.Count} installer entries. Winget will choose the default for this machine; the actual selected installer may differ from what was expected.");
        if (missingHash.Count > 0)
            warnings.Add($"RISK — {missingHash.Count} of {evidence.Installers.Count} installer entries have no manifest SHA256. Integrity depends on source/TLS/Winget policy and source trust; confirm only if you accept this risk.");

        var proposal = new ActionProposal
        {
            Kind = HostActionKind.UpgradeWinget,
            Title = $"Upgrade this exact Winget package from {installedVersion} to {targetVersion}?",
            Facts = facts,
            Consequences = consequences,
            Warnings = warnings
        };
        if (!_approval.Confirm(proposal))
            return Report(HostFinalStatus.Cancelled, "The user cancelled. Nothing was upgraded.", facts: facts);

        var attemptId = Guid.NewGuid();
        _audit.Begin(attemptId, HostActionKind.UpgradeWinget,
            WingetInstallHost.Digest(WingetInstallHost.EvidenceDigest(sourceInfo, evidence) + "\nupgrade\n" + installedVersion + "\n" + targetVersion));
        _audit.Phase(attemptId, "revalidating");
        try
        {
            var installedNow = await _winget.GetInstalledVersionAsync(packageId, source, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(installedNow) || !installedNow.Equals(installedVersion, StringComparison.OrdinalIgnoreCase))
            {
                _audit.Finish(attemptId, HostFinalStatus.Rejected, "PLAN_STALE: installed package/version changed before launch.");
                return Report(HostFinalStatus.Rejected, "PLAN_STALE: the package's installed state/version changed after confirmation; nothing was launched.", facts: facts);
            }
            var sourceNow = await _winget.GetSourceAsync(source, cancellationToken).ConfigureAwait(false);
            var evidenceNow = await _winget.ShowExactAsync(packageId, source, targetVersion, cancellationToken).ConfigureAwait(false);
            if (!WingetInstallHost.SameSource(sourceInfo, sourceNow) || !WingetInstallHost.SameEvidence(evidence, evidenceNow))
            {
                _audit.Finish(attemptId, HostFinalStatus.Rejected, "PLAN_STALE: source or target manifest evidence changed after confirmation.");
                return Report(HostFinalStatus.Rejected, "PLAN_STALE: source metadata or target version/manifest evidence changed after confirmation; nothing was launched.", facts: facts);
            }
        }
        catch (HostSecurityException ex)
        {
            _audit.Finish(attemptId, HostFinalStatus.Rejected, "Pre-launch revalidation refused: " + ex.Code);
            return Report(HostFinalStatus.Rejected, "Pre-launch revalidation failed (" + ex.Code + "); nothing was launched.", notes: new[] { ex.Code }, facts: facts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Pre-launch revalidation unavailable.");
            return Report(HostFinalStatus.Unverified, "Could not revalidate the package immediately before launch; nothing was launched.", facts: facts);
        }

        _audit.Phase(attemptId, "launching");
        ChildProcessResult child;
        try { child = await _winget.UpgradeAsync(packageId, source, targetVersion, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Cancelled while Winget may be running.");
            return Report(HostFinalStatus.Unverified, "Cancelled while Winget may be running. Upgrade is unverified; no cleanup was offered.", facts: facts);
        }
        catch (Exception ex)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Winget outcome unknown: " + ex.GetType().Name);
            return Report(HostFinalStatus.Unverified, "Winget could not be started or its outcome is unknown. Upgrade is unverified; no cleanup was offered.", facts: facts);
        }
        if (child.TimedOut)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Timed out waiting; Winget may still run.");
            return Report(HostFinalStatus.Unverified, "Timed out waiting for Winget. It may still be running; upgrade is unverified and no cleanup was offered.", child.ExitCode, facts, new[] { child.Observation });
        }

        _audit.Phase(attemptId, "revalidating");
        FreshScanResult after;
        string? wingetVersionAfter;
        try
        {
            after = _scanner.ScanFresh();
            wingetVersionAfter = await _winget.GetInstalledVersionAsync(packageId, source, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Post-upgrade verification unavailable.");
            return Report(HostFinalStatus.Unverified, "Winget exited, but post-upgrade verification failed. Upgrade is unverified; no cleanup was offered.", child.ExitCode, facts);
        }

        var matchingTarget = after.Entries.Where(x => WingetInstallHost.MatchesPackage(x, evidence)).ToList();
        var oldProductRemains = after.Entries.Any(x => LooksLikeSameProduct(x, evidence)
            && !string.Equals(x.DisplayVersion?.Trim(), targetVersion, StringComparison.OrdinalIgnoreCase));
        var wingetAtTarget = string.Equals(wingetVersionAfter, targetVersion, StringComparison.OrdinalIgnoreCase);
        HostFinalStatus status;
        string summary;
        if (wingetAtTarget && matchingTarget.Count == 1 && !oldProductRemains)
        {
            status = HostFinalStatus.Verified;
            summary = $"Winget reports installed version {targetVersion}, and fresh BCU discovery shows exactly one matching product at that target version with no old-version entry remaining. Upgrade verified; no cleanup was offered.";
        }
        else if (string.Equals(wingetVersionAfter, installedVersion, StringComparison.OrdinalIgnoreCase))
        {
            status = child.ExitCode == 0 ? HostFinalStatus.Unverified : HostFinalStatus.Failed;
            summary = $"Winget still reports installed version {wingetVersionAfter}; the upgrade exit code did not prove the version changed. Upgrade is not verified.";
        }
        else
        {
            status = HostFinalStatus.Unverified;
            summary = $"Winget exited, but Winget installed version '{wingetVersionAfter ?? "(not installed)"}' and fresh BCU discovery (matching target entries: {matchingTarget.Count}; old-version product remains: {oldProductRemains}) do not confirm exactly one product upgraded to {targetVersion}. Upgrade is unverified, not a rollback.";
        }
        _audit.Finish(attemptId, status, summary);
        return Report(status, summary, child.ExitCode, facts, new[]
        {
            "Observation: " + child.Observation,
            "Winget installed version after action: " + (wingetVersionAfter ?? "(not installed)") + "; BCU target-version matches: " + matchingTarget.Count + "; old-version product remains: " + oldProductRemains,
            "No automatic cleanup was performed. Any residual cleanup requires a separate reviewed action."
        });
    }

    private static bool LooksLikeSameProduct(ApplicationUninstallerEntry candidate, WingetPackageEvidence evidence)
    {
        if (!string.Equals(candidate.Publisher?.Trim(), evidence.Publisher.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        var display = candidate.DisplayName?.Trim() ?? string.Empty;
        var name = evidence.Name.Trim();
        if (display.Length < 3 || name.Length < 3) return false;
        return string.Equals(display, name, StringComparison.OrdinalIgnoreCase)
               || display.Contains(name, StringComparison.OrdinalIgnoreCase)
               || name.Contains(display, StringComparison.OrdinalIgnoreCase);
    }

    private static HostReport Report(HostFinalStatus status, string summary, int? exitCode = null, IReadOnlyList<HostFact>? facts = null, IReadOnlyList<string>? notes = null) =>
        new() { Kind = HostActionKind.UpgradeWinget, Status = status, Summary = summary, ProcessExitCode = exitCode, Facts = facts ?? Array.Empty<HostFact>(), Notes = notes ?? Array.Empty<string>() };
}
