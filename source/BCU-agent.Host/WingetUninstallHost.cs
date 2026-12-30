/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Shared;
using UninstallTools;

namespace BCU_agent.Host;

/// <summary>Winget uninstall needs installed-version evidence and one exact uninstall invocation.</summary>
public interface IWingetUninstallGateway : IWingetHostGateway
{
    /// <summary>Returns the exact installed version, or null when Winget reports the id is not installed.</summary>
    Task<string?> GetInstalledVersionAsync(string packageId, string source, CancellationToken cancellationToken);
    Task<ChildProcessResult> UninstallAsync(string packageId, string source, string installedVersion, CancellationToken cancellationToken);
}

/// <summary>
/// Host-owned single-use Winget uninstall. It acts only on an exact currently installed package
/// version from a registered source, shows source/package evidence in the host's own approval UI,
/// revalidates before launch, and verifies both Winget list and fresh BCU inventory afterwards.
/// It never deletes leftovers; residual cleanup needs its own confirmation path.
/// </summary>
public sealed class WingetUninstallHost
{
    private readonly IHostScanner _scanner;
    private readonly IWingetUninstallGateway _winget;
    private readonly IHostApprovalUi _approval;
    private readonly IHostAudit _audit;
    private int _started;

    public WingetUninstallHost(IHostScanner scanner, IWingetUninstallGateway winget, IHostApprovalUi approval, IHostAudit audit)
    {
        _scanner = scanner;
        _winget = winget;
        _approval = approval;
        _audit = audit;
    }

    public async Task<HostReport> UninstallAsync(string packageId, string source, string? requestedVersion = null, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("A host process may propose only one action.");
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(source))
            return Report(HostFinalStatus.Rejected, "An exact Winget package id and registered source name are required.");
        try
        {
            WingetService.ValidatePackageId(packageId);
            WingetService.ValidateSource(source);
            if (!string.IsNullOrWhiteSpace(requestedVersion))
                WingetService.ValidateVersion(requestedVersion);
        }
        catch (AgentException ex)
        {
            return Report(HostFinalStatus.Rejected, ex.Message);
        }

        WingetSourceInfo sourceInfo;
        string installedVersion;
        WingetPackageEvidence evidence;
        try
        {
            sourceInfo = await _winget.GetSourceAsync(source, cancellationToken).ConfigureAwait(false);
            var installed = await _winget.GetInstalledVersionAsync(packageId, source, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(installed))
                return Report(HostFinalStatus.Rejected, "Winget reports this exact package is not installed from the selected source; nothing to uninstall.");
            if (!string.IsNullOrWhiteSpace(requestedVersion) && !installed.Equals(requestedVersion, StringComparison.OrdinalIgnoreCase))
                return Report(HostFinalStatus.Rejected, $"Installed version {installed} does not match the requested version {requestedVersion}; nothing to uninstall.");
            installedVersion = installed;
            evidence = await _winget.ShowExactAsync(packageId, source, installedVersion, cancellationToken).ConfigureAwait(false);
        }
        catch (HostSecurityException ex)
        {
            return Report(HostFinalStatus.Rejected, ex.Message, notes: new[] { ex.Code });
        }
        catch (AgentException ex)
        {
            return Report(HostFinalStatus.Unverified, ex.Message, notes: new[] { ex.Code });
        }
        catch (OperationCanceledException)
        {
            return Report(HostFinalStatus.Cancelled, "Cancelled during read-only Winget inspection; nothing was launched.");
        }
        catch (Exception)
        {
            return Report(HostFinalStatus.Unverified, "Winget inspection failed unexpectedly; nothing was launched.");
        }

        FreshScanResult before;
        try { before = _scanner.ScanFresh(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report(HostFinalStatus.Unverified, "Fresh inventory baseline failed; nothing was launched.", facts: WingetInstallHost.WingetFacts(sourceInfo, evidence));
        }

        var facts = new List<HostFact>(WingetInstallHost.WingetFacts(sourceInfo, evidence))
        {
            new("Action", "Uninstall exact installed Winget package from the selected registered source"),
            new("Installed version", installedVersion)
        };
        var missingHash = evidence.Installers.Where(x => x.Sha256 == null).ToList();
        var consequences = new List<string>
        {
            $"Microsoft-signed Winget will uninstall only exact package '{evidence.Id}' version {installedVersion} from registered source '{sourceInfo.Name}'. It is not a force/upgrade/reinstall command.",
            "The host passes no --force, --purge, --allow-reboot or arbitrary options. Dependents are not removed by this action; Winget/vendor uninstaller behavior may still change shared software.",
            "Winget uninstall does not delete leftover files/settings/registry values. No automatic cleanup is performed; such residual cleanup requires its own user confirmation and supported cleanup capability.",
            "The host rechecks installed version and manifest/source evidence before launch, then requires Winget to report the package gone and fresh BCU discovery not to show the same product as still installed."
        };
        var warnings = new List<string>
        {
            "Winget is trusted by Microsoft signature for tool origin only. A custom/third-party source's repository identity and curation are not independently verified by this host.",
            "The manifest evidence shown is the source's currently available metadata for this installed version. Legacy or locally modified packages may behave differently when Winget resolves the uninstall command."
        };
        if (!sourceInfo.IsOfficialMicrosoftStable)
            warnings.Add($"RISK — custom/registered source '{sourceInfo.Name}' is not an official Microsoft stable source; the host displays its metadata but cannot attest its trustworthiness.");
        if (evidence.Installers.Count > 1)
            warnings.Add($"INFO — manifest contains {evidence.Installers.Count} installer entries. Uninstall targets the already installed exact package/version; Winget chooses the vendor uninstall mechanism.");
        if (missingHash.Count > 0)
            warnings.Add($"INFO — {missingHash.Count} of {evidence.Installers.Count} installer entries have no manifest SHA256. Uninstall does not download that installer merely for verification.");

        var proposal = new ActionProposal
        {
            Kind = HostActionKind.UninstallWinget,
            Title = "Uninstall this exact installed Winget package as administrator?",
            Facts = facts,
            Consequences = consequences,
            Warnings = warnings
        };
        if (!_approval.Confirm(proposal))
            return Report(HostFinalStatus.Cancelled, "The user cancelled. Nothing was uninstalled.", facts: facts);

        var attemptId = Guid.NewGuid();
        _audit.Begin(attemptId, HostActionKind.UninstallWinget, WingetInstallHost.Digest(WingetInstallHost.EvidenceDigest(sourceInfo, evidence) + "\nuninstall\n" + installedVersion));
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
            var now = await _winget.ShowExactAsync(packageId, source, installedVersion, cancellationToken).ConfigureAwait(false);
            if (!WingetInstallHost.SameSource(sourceInfo, sourceNow) || !WingetInstallHost.SameEvidence(evidence, now))
            {
                _audit.Finish(attemptId, HostFinalStatus.Rejected, "PLAN_STALE: source or package evidence changed after confirmation.");
                return Report(HostFinalStatus.Rejected, "PLAN_STALE: source metadata or package evidence changed after confirmation; nothing was launched.", facts: facts);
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
        try { child = await _winget.UninstallAsync(packageId, source, installedVersion, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Cancelled while Winget may be running.");
            return Report(HostFinalStatus.Unverified, "Cancelled while Winget may be running. Uninstall is unverified; no cleanup was offered.", facts: facts);
        }
        catch (Exception ex)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Winget outcome unknown: " + ex.GetType().Name);
            return Report(HostFinalStatus.Unverified, "Winget could not be started or its outcome is unknown. Uninstall is unverified; no cleanup was offered.", facts: facts);
        }
        if (child.TimedOut)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Timed out waiting; Winget may still run.");
            return Report(HostFinalStatus.Unverified, "Timed out waiting for Winget. It may still be running; uninstall is unverified and no cleanup was offered.", child.ExitCode, facts, new[] { child.Observation });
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
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Post-uninstall verification unavailable.");
            return Report(HostFinalStatus.Unverified, "Winget exited, but post-uninstall verification failed. Uninstall is unverified; no cleanup was offered.", child.ExitCode, facts);
        }

        var sameProductRemains = after.Entries.Any(x => LooksLikeSameProduct(x, evidence));
        HostFinalStatus status;
        string summary;
        if (!string.IsNullOrWhiteSpace(wingetVersionAfter))
        {
            status = child.ExitCode == 0 ? HostFinalStatus.Unverified : HostFinalStatus.Failed;
            summary = $"Winget still reports package version {wingetVersionAfter}. The uninstall exit code did not prove removal; no cleanup was offered.";
        }
        else if (sameProductRemains)
        {
            status = HostFinalStatus.Unverified;
            summary = "Winget no longer lists the package, but fresh BCU discovery still shows a matching product. The host cannot claim complete uninstall; no cleanup was offered.";
        }
        else
        {
            status = HostFinalStatus.Verified;
            summary = "Winget reports the exact package/version is no longer installed, and fresh BCU discovery shows no matching product. Uninstall verified; leftovers require separate cleanup confirmation.";
        }
        _audit.Finish(attemptId, status, summary);
        return Report(status, summary, child.ExitCode, facts, new[]
        {
            "Observation: " + child.Observation,
            "Winget installed version after action: " + (wingetVersionAfter ?? "(not installed)") + "; BCU matching product remains: " + sameProductRemains,
            "No automatic cleanup was performed. Residual files/registry entries require a separate reviewed cleanup action."
        });
    }

    /// <summary>For uninstall, any remaining BCU product with the manifest name and publisher is suspicious even if its version differs.</summary>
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
        new() { Kind = HostActionKind.UninstallWinget, Status = status, Summary = summary, ProcessExitCode = exitCode, Facts = facts ?? Array.Empty<HostFact>(), Notes = notes ?? Array.Empty<string>() };
}
