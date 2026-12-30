/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using System.Text;
using BCU_agent;
using BCU_agent.Shared;
using UninstallTools;

namespace BCU_agent.Host;

public interface IUninstallLauncher
{
    Task<ChildProcessResult> LaunchAsync(UninstallMechanism mechanism, CancellationToken cancellationToken);
}

/// <summary>
/// Host-owned state machine for one launch. It works only with fresh, live objects. It never
/// consumes ActionPlan, InstallerArtifact, inventory snapshots or any other user-writable state.
/// </summary>
public sealed partial class ProtectedHost
{
    private readonly IHostScanner _scanner;
    private readonly IUninstallLauncher _uninstaller;
    private readonly IHostApprovalUi _approval;
    private readonly IHostAudit _audit;
    private readonly Func<DateTimeOffset> _clock;
    private int _actionStarted;

    public ProtectedHost(
        IHostScanner scanner,
        IUninstallLauncher uninstaller,
        IHostApprovalUi approval,
        IHostAudit audit,
        Func<DateTimeOffset>? clock = null,
        IResidualScanner? residualScanner = null,
        ICleanupReviewUi? cleanupReviewUi = null,
        FileQuarantineEngine? quarantine = null,
        RegistryQuarantineEngine? registry = null)
    {
        _scanner = scanner;
        _uninstaller = uninstaller;
        _approval = approval;
        _audit = audit;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _residualScanner = residualScanner;
        _cleanupReviewUi = cleanupReviewUi;
        _quarantine = quarantine;
        _registry = registry;
    }

    public async Task<HostReport> UninstallAsync(string appId, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _actionStarted, 1) != 0)
            throw new InvalidOperationException("A host process may propose only one action.");
        if (!IsValidAppId(appId))
            return Report(HostActionKind.Uninstall, HostFinalStatus.Rejected, "The application id is not a valid local inventory id.");

        FreshScanResult before;
        try
        {
            before = ScanRequired();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "Fresh discovery failed; nothing was changed.");
        }

        var matches = before.Entries.Where(x => string.Equals(AppIdentity.Create(x), appId, StringComparison.Ordinal)).ToList();
        if (matches.Count != 1)
            return Report(HostActionKind.Uninstall, HostFinalStatus.Rejected, matches.Count == 0 ? "The target is not in fresh discovery." : "The target identity is ambiguous.");
        var target = matches[0];
        if (!UninstallMechanismSelector.TrySelect(target, out var mechanism, out var reason) || mechanism == null)
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unsupported, "No supported uninstall mechanism: " + reason);

        var cleanupMechanismSupported = mechanism.Kind is UninstallMechanismKind.WindowsInstaller or UninstallMechanismKind.DirectExecutable;
        var mechanismDescription = mechanism.Kind switch
        {
            UninstallMechanismKind.WindowsInstaller => "Windows Installer product " + mechanism.ProductCode?.ToString("B"),
            UninstallMechanismKind.DirectExecutable => "Registered direct uninstaller: " + mechanism.ExecutablePath,
            UninstallMechanismKind.SdbInst => "Windows compatibility database removal via system sdbinst.exe: " + mechanism.TargetIdentifier,
            UninstallMechanismKind.WindowsFeature => "Windows optional feature disable via system dism.exe: " + mechanism.TargetIdentifier,
            UninstallMechanismKind.StoreApp => "Remove one exact MSIX/UWP package for the current user via in-process Windows PackageManager.RemovePackageAsync: " + mechanism.TargetIdentifier,
            _ => "unsupported mechanism"
        };
        var systemToolMechanism = mechanism.Kind is UninstallMechanismKind.WindowsInstaller or UninstallMechanismKind.SdbInst or UninstallMechanismKind.WindowsFeature or UninstallMechanismKind.StoreApp;
        var facts = new List<HostFact>
        {
            new("Application", target.DisplayName ?? "(unnamed)"),
            new("Version", target.DisplayVersion ?? "unknown"),
            new("Publisher", target.Publisher ?? "unknown"),
            new("Install location", target.InstallLocation ?? "unknown"),
            new("Uninstaller kind", target.UninstallerKind.ToString()),
            new("Mechanism", mechanismDescription),
            new("Arguments", mechanism.Arguments.Count == 0 ? "(none)" : string.Join(' ', mechanism.Arguments)),
            new("Executable signature", mechanism.SignatureStatus == "valid"
                ? "valid: " + (mechanism.SignerSubject ?? "catalog signer")
                : systemToolMechanism
                    ? "Microsoft system tool verified at launch"
                    : mechanism.SignatureStatus + ": " + (mechanism.SignerSubject ?? "no embedded publisher certificate")),
            new("Change scope", mechanism.Kind switch
            {
                UninstallMechanismKind.SdbInst => "Remove one registered application-compatibility database below the Windows directory.",
                UninstallMechanismKind.WindowsFeature => "Disable one allow-listed optional Windows feature system-wide. Restart may be required.",
                UninstallMechanismKind.StoreApp => "Remove one exact MSIX/UWP package for the current user through the Windows deployment API. Package dependencies/frameworks and other packages are not targeted.",
                _ => "Uninstall the single selected application record."
            })
        };
        var consequences = new List<string>
        {
            mechanism.Kind switch
            {
                UninstallMechanismKind.WindowsInstaller => "Windows Installer will remove this product. Its vendor UI may prompt for choices.",
                UninstallMechanismKind.DirectExecutable => "The installed vendor uninstaller will run with this host's administrator token and may show its own UI.",
                UninstallMechanismKind.SdbInst => "The Microsoft system sdbinst.exe will unregister the specified compatibility database. Applications relying on this shim may change behavior.",
                UninstallMechanismKind.WindowsFeature => "Microsoft DISM will disable this optional Windows feature with /NoRestart. This is a system-wide change. Windows may require a restart; the host will not reboot.",
                UninstallMechanismKind.StoreApp => "Windows PackageManager will remove the exact named MSIX/UWP package for the current user in-process. PowerShell and StoreAppHelper command strings from the registry are never executed.",
                _ => "The selected uninstall mechanism is not supported."
            },
            "This action does not delete leftover files. Cleanup is offered separately only after fresh discovery confirms this target is gone.",
            "An installer or uninstaller approved to run as administrator can change software, services, files and this host's state. A valid signature proves origin, not safety."
        };
        var warnings = new List<string>
        {
            "External programs can change installed software concurrently. The host rechecks immediately before and after execution but cannot freeze Windows Installer state like a transaction.",
            "If effects cannot be attributed to this action, the result will be unverified and no cleanup will be offered."
        };
        if (mechanism.Kind == UninstallMechanismKind.WindowsFeature)
            warnings.Add("Only a reviewed allow-list of optional features is enabled. Core features such as .NET, Windows Search and the printing foundation are refused. A pending disable that still appears in fresh inventory will be reported Unverified, not success.");
        if (mechanism.Kind == UninstallMechanismKind.SdbInst)
            warnings.Add("Only an existing absolute .sdb file below the protected Windows directory and an exact '-u <path>' registered command are accepted. Other SdbInst command forms are refused. The raw uninstall string is never executed.");
        if (mechanism.Kind == UninstallMechanismKind.DirectExecutable)
            warnings.Add("Direct uninstaller coverage includes InnoSetup, Nsis, InstallShield and Unknown entries only when the upstream inventory already resolved an existing drive-rooted .exe outside the Windows directory. The raw UninstallString/QuietUninstallString is never executed and no argument is passed. Unsigned/invalid evidence is shown: invalid signatures are refused; unsigned uninstallers are not a signature guarantee. Some vendor uninstallers may require arguments or a specific UI and can fail or remain present after launch.");
        if (mechanism.Kind == UninstallMechanismKind.StoreApp)
            warnings.Add("Only a non-protected, non-system MSIX/UWP package outside the Windows directory is accepted. The full package identity must be an exact safe-character Comment value written by upstream StoreApp discovery; the raw Remove-AppxPackage / StoreAppHelper uninstall strings are ignored. Dependency frameworks and other packages are not removed. Windows may retain app data or report an asynchronous/unknown state; only fresh inventory disappearance is counted as verified.");
        if (!cleanupMechanismSupported)
            warnings.Add("Same-session file/directory/registry cleanup is not offered for this system-tool uninstall mechanism.");
        var proposal = new ActionProposal
        {
            Kind = HostActionKind.Uninstall,
            Title = "Uninstall this application?",
            Facts = facts,
            Consequences = consequences,
            Warnings = warnings
        };
        if (!_approval.Confirm(proposal))
            return Report(HostActionKind.Uninstall, HostFinalStatus.Cancelled, "The user cancelled. Nothing was changed.", facts);

        // The approval applies to this immutable proposal only. Recompute target and mechanism now.
        FreshScanResult justBefore;
        try { justBefore = ScanRequired(); }
        catch
        {
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "The pre-execution fresh discovery failed; nothing was started.", facts);
        }
        var still = justBefore.Entries.Where(x => string.Equals(AppIdentity.Create(x), appId, StringComparison.Ordinal)).ToList();
        if (still.Count != 1 || !SameTarget(target, still[0])
            || !UninstallMechanismSelector.TrySelect(still[0], out var mechanismNow, out _)
            || !SameMechanism(mechanism, mechanismNow!))
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "Installed state changed after confirmation. The approval was not used; nothing was started.", facts);

        // Capture the original scanner input before third-party admin code runs. Cleanup later
        // uses only these host-owned copies, never the original live entries.
        IReadOnlyList<ApplicationUninstallerEntry>? frozenCleanupTargets = null;
        string? closureFailure = null;
        if (cleanupMechanismSupported && _residualScanner != null && _cleanupReviewUi != null && _quarantine != null)
        {
            try
            {
                var closure = ScannerInputClosure.Capture(justBefore.Entries);
                var frozen = closure.Where(x => string.Equals(AppIdentity.Create(x), appId, StringComparison.Ordinal)).ToList();
                if (frozen.Count == 1) frozenCleanupTargets = frozen;
                else closureFailure = "Frozen cleanup inputs did not contain exactly one target.";
            }
            catch (Exception ex)
            {
                closureFailure = "Could not freeze cleanup inputs: " + ex.GetType().Name;
            }
        }

        var attemptId = Guid.NewGuid();
        var digest = Digest(appId + "\n" + target.DisplayVersion + "\n" + target.InstallLocation);
        _audit.Begin(attemptId, HostActionKind.Uninstall, digest);
        _audit.Phase(attemptId, "launching");

        ChildProcessResult child;
        try
        {
            child = await _uninstaller.LaunchAsync(mechanism, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Cancelled while waiting; third-party effects are unknown.");
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "Cancelled while the uninstaller may be running. Its effects are unknown; no cleanup is offered.", notes: new[] { "The host does not kill or retry a started third-party uninstaller." });
        }
        catch (Exception ex)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Launcher failed or outcome is unknown: " + ex.GetType().Name);
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "The uninstaller could not be started or its outcome is unknown. Nothing is assumed to have been removed; no cleanup is offered.");
        }

        if (child.TimedOut)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Timed out waiting; third-party process may still run.");
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "Timed out waiting for the uninstaller. It may still be running or waiting for user input. No cleanup is offered.", child.ExitCode, facts, new[] { child.Observation });
        }

        _audit.Phase(attemptId, "revalidating");
        FreshScanResult after;
        try { after = ScanRequired(); }
        catch
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Post-uninstall discovery failed.");
            return Report(HostActionKind.Uninstall, HostFinalStatus.Unverified, "The uninstaller exited, but fresh discovery failed. Uninstall is not verified and no cleanup is offered.", child.ExitCode, facts);
        }

        var attribution = Classify(before.Entries, after.Entries, appId, target);
        var status = attribution.TargetStillPresent
            ? (child.ExitCode == 0 ? HostFinalStatus.Unverified : HostFinalStatus.Failed)
            : attribution.Confounded ? HostFinalStatus.Unverified : HostFinalStatus.Verified;
        var summary = status switch
        {
            HostFinalStatus.Verified => "Fresh discovery confirms that the target is gone and no concurrent software changes were observed. Uninstall verified.",
            HostFinalStatus.Failed => "Fresh discovery still finds the target. The uninstaller exit code did not prove removal; uninstall failed.",
            _ => attribution.TargetStillPresent
                ? "The target is still installed. Uninstall is not verified and no cleanup is offered."
                : "The target is absent, but other software changed during execution or a related instance appeared. Attribution is unverified; no cleanup is offered."
        };
        _audit.Finish(attemptId, status, summary);
        var cleanupEligible = status == HostFinalStatus.Verified && attribution.CleanupEligible && cleanupMechanismSupported;
        var finalReport = Report(HostActionKind.Uninstall, status, summary, child.ExitCode, facts, new[] { "Observation: " + child.Observation }, cleanupEligible);
        if (!cleanupEligible
            || _residualScanner == null || _cleanupReviewUi == null || _quarantine == null)
            return finalReport;
        if (frozenCleanupTargets == null)
        {
            return WithCleanup(finalReport, Session(CleanupSessionStatus.Failed,
                "Cleanup input closure was unavailable; no cleanup was offered or performed.",
                Array.Empty<CleanupItemResult>(), new[] { closureFailure ?? "Cleanup input capture was not available." }, Array.Empty<CleanupCandidate>()));
        }
        try
        {
            return await RunCleanupReviewAsync(finalReport, appId, target.DisplayName ?? "(unnamed)", frozenCleanupTargets, after.Entries, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return WithCleanup(finalReport, Session(CleanupSessionStatus.Cancelled, "Cleanup review was cancelled before any move. Nothing was moved.", Array.Empty<CleanupItemResult>(), Array.Empty<string>(), Array.Empty<CleanupCandidate>()));
        }
        catch (Exception ex)
        {
            return WithCleanup(finalReport, Session(CleanupSessionStatus.Failed, "Cleanup did not complete safely; check the protected audit. " + ex.GetType().Name, Array.Empty<CleanupItemResult>(), Array.Empty<string>(), Array.Empty<CleanupCandidate>()));
        }
    }

    private FreshScanResult ScanRequired()
    {
        var scan = _scanner.ScanFresh() ?? throw new InvalidOperationException("Scanner returned null.");
        return scan;
    }

    private static bool IsValidAppId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length != 20 || !id.StartsWith("app-", StringComparison.Ordinal))
            return false;
        foreach (var c in id.AsSpan(4))
            if (!Uri.IsHexDigit(c))
                return false;
        return true;
    }

    private static bool SameTarget(ApplicationUninstallerEntry a, ApplicationUninstallerEntry b)
    {
        return string.Equals(a.DisplayVersion, b.DisplayVersion, StringComparison.Ordinal)
               && string.Equals(a.InstallLocation, b.InstallLocation, StringComparison.OrdinalIgnoreCase)
               && string.Equals(a.UninstallerFullFilename, b.UninstallerFullFilename, StringComparison.OrdinalIgnoreCase)
               && a.BundleProviderKey == b.BundleProviderKey
               && a.UninstallerKind == b.UninstallerKind
               && string.Equals(a.RatingId, b.RatingId, StringComparison.Ordinal)
               && (a.UninstallerKind != UninstallerType.SdbInst
                   || string.Equals(a.UninstallString, b.UninstallString, StringComparison.Ordinal));
    }

    private static bool SameMechanism(UninstallMechanism a, UninstallMechanism b)
    {
        return a.Kind == b.Kind
               && a.ProductCode == b.ProductCode
               && string.Equals(a.ExecutablePath, b.ExecutablePath, StringComparison.OrdinalIgnoreCase)
               && a.Arguments.Count == b.Arguments.Count
               && a.Arguments.Zip(b.Arguments, (x, y) => string.Equals(x, y, StringComparison.Ordinal)).All(x => x)
               && string.Equals(a.SignatureStatus, b.SignatureStatus, StringComparison.Ordinal)
               && string.Equals(a.SignerSubject, b.SignerSubject, StringComparison.Ordinal)
               && string.Equals(a.TargetIdentifier, b.TargetIdentifier, StringComparison.OrdinalIgnoreCase)
               && a.MayRequireRestart == b.MayRequireRestart;
    }

    private static (bool TargetStillPresent, bool Confounded, bool CleanupEligible) Classify(
        IReadOnlyList<ApplicationUninstallerEntry> before,
        IReadOnlyList<ApplicationUninstallerEntry> after,
        string targetId,
        ApplicationUninstallerEntry target)
    {
        var targetPresent = after.Any(x => string.Equals(AppIdentity.Create(x), targetId, StringComparison.Ordinal));
        if (targetPresent)
            return (true, false, false);

        var beforeIds = before.Select(AppIdentity.Create).ToHashSet(StringComparer.Ordinal);
        var afterIds = after.Select(AppIdentity.Create).ToHashSet(StringComparer.Ordinal);
        var added = after.Where(x => !beforeIds.Contains(AppIdentity.Create(x))).ToList();
        var removedOthers = before.Where(x => !string.Equals(AppIdentity.Create(x), targetId, StringComparison.Ordinal)
                                               && !afterIds.Contains(AppIdentity.Create(x))).ToList();
        // A new record for the same product/location can mean a concurrent reinstall. An unrelated
        // installer running during our action makes attribution non-atomic; be conservative.
        var relatedAdded = added.Any(x => SameProduct(x, target));
        var confounded = added.Count > 0 || removedOthers.Count > 0;
        return (false, confounded || relatedAdded, !confounded && !relatedAdded && added.Count == 0 && removedOthers.Count == 0);
    }

    private static bool SameProduct(ApplicationUninstallerEntry a, ApplicationUninstallerEntry b)
    {
        if (!string.IsNullOrWhiteSpace(a.DisplayName)
            && string.Equals(a.DisplayName.Trim(), b.DisplayName?.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(a.InstallLocation)
            && string.Equals(a.InstallLocation.Trim().TrimEnd('\\', '/'), b.InstallLocation?.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return true;
        if (a.BundleProviderKey != Guid.Empty && a.BundleProviderKey == b.BundleProviderKey)
            return true;
        return false;
    }

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static HostReport Report(HostActionKind kind, HostFinalStatus status, string summary, IReadOnlyList<HostFact>? facts = null, IReadOnlyList<string>? notes = null)
        => new() { Kind = kind, Status = status, Summary = summary, Facts = facts ?? Array.Empty<HostFact>(), Notes = notes ?? Array.Empty<string>() };

    private static HostReport Report(HostActionKind kind, HostFinalStatus status, string summary, int? exitCode, IReadOnlyList<HostFact> facts, IReadOnlyList<string>? notes = null, bool cleanupEligible = false)
        => new() { Kind = kind, Status = status, Summary = summary, ProcessExitCode = exitCode, Facts = facts, Notes = notes ?? Array.Empty<string>(), CleanupEligible = cleanupEligible };
}
