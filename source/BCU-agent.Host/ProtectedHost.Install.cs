/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent;
using UninstallTools;

namespace BCU_agent.Host;

public sealed partial class ProtectedHost
{
    private readonly IHostInstallerAcquirer? _acquirer;
    private readonly IInstallLauncher? _installer;
    private readonly IInstallerRevalidator _revalidator;

    public ProtectedHost(IHostScanner scanner, IUninstallLauncher uninstaller, IHostInstallerAcquirer acquirer, IInstallLauncher installer, IHostApprovalUi approval, IHostAudit audit, Func<DateTimeOffset>? clock = null)
        : this(scanner, uninstaller, approval, audit, clock)
    {
        _acquirer = acquirer;
        _installer = installer;
        _revalidator = new HostInstallerRevalidator();
    }

    public ProtectedHost(IHostScanner scanner, IUninstallLauncher uninstaller, IHostInstallerAcquirer acquirer, IInstallLauncher installer, IHostApprovalUi approval, IHostAudit audit, IInstallerRevalidator revalidator, Func<DateTimeOffset>? clock = null)
        : this(scanner, uninstaller, acquirer, installer, approval, audit, clock)
    {
        _revalidator = revalidator;
    }

    public async Task<HostReport> InstallFileAsync(string url, string sourceKind, string? expectedSha256 = null, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _actionStarted, 1) != 0)
            throw new InvalidOperationException("A host process may propose only one action.");
        if (_acquirer == null || _installer == null)
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unsupported, "File installation is not configured in this host.");

        AcquiredInstaller acquired;
        try
        {
            acquired = await _acquirer.AcquireAsync(url, sourceKind, expectedSha256, cancellationToken).ConfigureAwait(false);
        }
        catch (HostSecurityException ex)
        {
            return Report(HostActionKind.InstallFile, HostFinalStatus.Rejected, ex.Message, notes: new[] { ex.Code });
        }
        catch (OperationCanceledException)
        {
            return Report(HostActionKind.InstallFile, HostFinalStatus.Cancelled, "Cancelled during acquisition; nothing was executed.");
        }
        catch (Exception)
        {
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "Acquisition failed unexpectedly; nothing was executed.");
        }

        FreshScanResult before;
        try
        {
            before = ScanRequired();
            if (!string.IsNullOrWhiteSpace(acquired.ProductName)
                && before.Entries.Any(x => !x.IsProtected && string.Equals(x.DisplayName?.Trim(), acquired.ProductName.Trim(), StringComparison.OrdinalIgnoreCase)))
                return Report(HostActionKind.InstallFile, HostFinalStatus.Rejected, "An application with this product name is already installed. The first release does not upgrade or reinstall it.", facts: InstallFacts(acquired));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "Fresh baseline discovery failed; nothing was executed.", facts: InstallFacts(acquired));
        }

        var facts = InstallFacts(acquired);
        var proposal = new ActionProposal
        {
            Kind = HostActionKind.InstallFile,
            Title = "Install this verified file as administrator?",
            Facts = facts,
            Consequences = new[]
            {
                "The installer will run with this elevated host's administrator token, from the protected staging copy. Its vendor UI may appear.",
                "The installer may create services, files, shortcuts, registry entries or request a reboot. This host never reboots the machine.",
                "The host checks fresh discovery before and after but does not upgrade an existing product. If success cannot be attributed to this product, the result is unverified.",
                "A valid Authenticode signature proves origin and integrity, not that the publisher or software is benign."
            },
            Warnings = new[]
            {
                "Approving a third-party installer gives its code administrator rights. It can then change the host, backups and audits; those later protections cannot be relied on against it.",
                "External software changes during installation can confound attribution. No retry or cleanup will be offered for an unverified result."
            }
        };
        if (!_approval.Confirm(proposal))
            return Report(HostActionKind.InstallFile, HostFinalStatus.Cancelled, "The user cancelled. Nothing was executed.", facts: facts);

        // Recheck only protected staging file identity and the fresh baseline immediately before launch.
        try
        {
            if (!await _revalidator.UnchangedAsync(acquired, cancellationToken).ConfigureAwait(false))
                return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "Installer staging evidence changed after confirmation; nothing was executed.", facts: facts);
            var again = ScanRequired();
            if (!string.Equals(Fingerprint(before.Entries), Fingerprint(again.Entries), StringComparison.Ordinal))
                return Report(HostActionKind.InstallFile, HostFinalStatus.Rejected, "Installed state changed after confirmation; the approval was not used and nothing was executed.", facts: facts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "Pre-execution verification failed (" + ex.GetType().Name + "); nothing was executed.", facts: facts);
        }

        var attemptId = Guid.NewGuid();
        _audit.Begin(attemptId, HostActionKind.InstallFile, Digest(acquired.Sha256 + "\n" + acquired.SignerSubject));
        _audit.Phase(attemptId, "launching");
        ChildProcessResult child;
        try
        {
            child = await _installer.LaunchAsync(acquired, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Cancelled while waiting; installer effects are unknown.");
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "Cancelled while the installer may be running. Effects are unknown.", facts: facts);
        }
        catch (Exception ex)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Installer launch/outcome unknown: " + ex.GetType().Name);
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "The installer could not be started or its outcome is unknown (" + ex.GetType().Name + "). Nothing is verified as installed.", facts: facts);
        }
        if (child.TimedOut)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Timed out waiting; installer may still run.");
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "Timed out waiting for the installer. It may still be running; no success is claimed and it was not killed.", child.ExitCode, facts, new[] { child.Observation });
        }

        _audit.Phase(attemptId, "revalidating");
        FreshScanResult after;
        try { after = ScanRequired(); }
        catch
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Post-install discovery failed.");
            return Report(HostActionKind.InstallFile, HostFinalStatus.Unverified, "The installer exited, but fresh discovery failed. Installation is unverified.", child.ExitCode, facts);
        }
        var baselineIds = before.Entries.Select(AppIdentity.Create).ToHashSet(StringComparer.Ordinal);
        var afterIds = after.Entries.Select(AppIdentity.Create).ToHashSet(StringComparer.Ordinal);
        var added = after.Entries.Where(x => !baselineIds.Contains(AppIdentity.Create(x))).ToList();
        var removed = before.Entries.Where(x => !afterIds.Contains(AppIdentity.Create(x))).ToList();
        var matching = added.Where(x => MatchesProduct(x, acquired)).ToList();
        HostFinalStatus status;
        string summary;
        if (matching.Count == 1 && added.Count == 1 && removed.Count == 0)
        {
            status = HostFinalStatus.Verified;
            summary = "Fresh discovery shows one new application matching the installer's own product metadata. Installation verified.";
        }
        else if (matching.Count > 0)
        {
            status = HostFinalStatus.Unverified;
            summary = "A matching application appeared, but other software also changed or multiple targets appeared. Attribution is unverified.";
        }
        else
        {
            status = HostFinalStatus.Unverified;
            summary = "The installer exited, but fresh discovery cannot attribute a new installed application to this product. Installation is unverified.";
        }
        _audit.Finish(attemptId, status, summary);
        return Report(HostActionKind.InstallFile, status, summary, child.ExitCode, facts, new[] { "Observation: " + child.Observation, "Added records: " + added.Count + "; removed records: " + removed.Count + "; product-matching additions: " + matching.Count });
    }

    private static IReadOnlyList<HostFact> InstallFacts(AcquiredInstaller installer) => new[]
    {
        new HostFact("Installer file", installer.FileName),
        new HostFact("Source URL", installer.SourceUrl),
        new HostFact("Final URL", installer.FinalUrl),
        new HostFact("Size (bytes)", installer.Size.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        new HostFact("SHA256", installer.Sha256),
        new HostFact("Authenticode", "valid: " + (installer.SignerSubject ?? "(catalog signer)")),
        new HostFact("Product metadata", (installer.CompanyName ?? "unknown company") + " / " + (installer.ProductName ?? "unknown product") + " (file metadata is not a trust verdict)"),
        new HostFact("Execution", "From protected staging copy, elevated; no caller-supplied arguments")
    };

    private static bool MatchesProduct(ApplicationUninstallerEntry candidate, AcquiredInstaller installer)
    {
        var product = installer.ProductName?.Trim();
        if (string.IsNullOrWhiteSpace(product))
            return false;
        return string.Equals(candidate.DisplayName?.Trim(), product, StringComparison.OrdinalIgnoreCase)
               || (candidate.DisplayName?.Contains(product, StringComparison.OrdinalIgnoreCase) == true)
               || (!string.IsNullOrWhiteSpace(installer.CompanyName)
                   && string.Equals(candidate.Publisher?.Trim(), installer.CompanyName.Trim(), StringComparison.OrdinalIgnoreCase)
                   && candidate.DisplayName?.Contains(product, StringComparison.OrdinalIgnoreCase) == true);
    }

    private static string Fingerprint(IReadOnlyList<ApplicationUninstallerEntry> entries) =>
        string.Join("\n", entries.Select(x =>
        {
            var r = AppRecord.FromEntry(x);
            return r.Id + "|" + r.DisplayName + "|" + r.DisplayVersion + "|" + r.InstallLocation + "|" + r.UninstallerKind;
        }).OrderBy(x => x, StringComparer.Ordinal));
}
