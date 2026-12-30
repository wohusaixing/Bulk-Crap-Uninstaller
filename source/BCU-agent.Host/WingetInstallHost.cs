/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.RegularExpressions;
using BCU_agent;
using BCU_agent.Shared;

namespace BCU_agent.Host;

/// <summary>OS boundary used by the host Winget install state machine; fake implementations are test-only.</summary>
public interface IWingetHostGateway
{
    Task<WingetSourceInfo> GetSourceAsync(string source, CancellationToken cancellationToken);
    Task<WingetPackageEvidence> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken);
    Task<bool> IsInstalledAsync(string packageId, string source, CancellationToken cancellationToken);
    Task<ChildProcessResult> InstallAsync(string packageId, string source, string version, CancellationToken cancellationToken);
}

/// <summary>Winget upgrade requires an explicit installed version and target manifest.</summary>
public interface IWingetUpgradeGateway : IWingetUninstallGateway
{
    Task<ChildProcessResult> UpgradeAsync(string packageId, string source, string targetVersion, CancellationToken cancellationToken);
}

/// <summary>
/// Production Winget boundary. Executables come only from TrustedWingetLocator; arguments are
/// generated here as an argument vector (never through a shell). Winget itself downloads and
/// validates installer manifest hashes when present. This host cannot independently inspect the
/// downloaded temporary installer, so it displays the manifest evidence and source/trust context,
/// pins the exact version/evidence around confirmation, and relies on Microsoft-signed Winget and
/// the selected source for acquisition.
/// </summary>
public sealed class WingetCliGateway : IWingetHostGateway, IWingetUninstallGateway, IWingetUpgradeGateway
{
    private const int NoInstalledPackageExit = -1978335212;
    private readonly IProcessRunner _runner;
    private readonly TrustedWingetLocator _locator;

    public WingetCliGateway(IProcessRunner? runner = null, TrustedWingetLocator? locator = null)
    {
        _runner = runner ?? new ProcessRunner();
        _locator = locator ?? new TrustedWingetLocator();
    }

    public async Task<WingetSourceInfo> GetSourceAsync(string source, CancellationToken cancellationToken)
    {
        WingetService.ValidateSource(source);
        var args = new[] { "source", "list", "--name", source, "--disable-interactivity", "--output-locale", "en-US" };
        var output = await RunAsync(args, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        if (output.ExitCode != 0)
            throw new HostSecurityException("WINGET_SOURCE_NOT_FOUND", "Winget could not find a registered source with that exact name.");
        var info = WingetSourceParser.Parse(output.StdOut, source);
        if (info == null)
            throw new HostSecurityException("WINGET_SOURCE_UNREADABLE", "Winget did not return recognizable metadata for that registered source.");
        return info;
    }

    public async Task<WingetPackageEvidence> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken)
    {
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        WingetService.ValidateVersion(version);
        var args = new[] { "show", "--id", packageId, "--exact", "--source", source, "--version", version,
            "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        var output = await RunAsync(args, TimeSpan.FromSeconds(90), cancellationToken).ConfigureAwait(false);
        if (output.ExitCode != 0)
            throw new HostSecurityException("WINGET_PACKAGE_NOT_FOUND", "Winget could not resolve the exact package id, registered source and version.");
        if (!WingetShowParser.TryParse(output.StdOut, packageId, version, out var evidence, out var reason) || evidence == null)
            throw new HostSecurityException("WINGET_UNSUPPORTED_MANIFEST", reason);
        return evidence;
    }

    public async Task<bool> IsInstalledAsync(string packageId, string source, CancellationToken cancellationToken)
    {
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        var args = new[] { "list", "--id", packageId, "--exact", "--source", source,
            "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        var output = await RunAsync(args, TimeSpan.FromSeconds(90), cancellationToken).ConfigureAwait(false);
        if (output.ExitCode == NoInstalledPackageExit || output.StdOut.Contains("No installed package found", StringComparison.OrdinalIgnoreCase))
            return false;
        if (output.ExitCode != 0)
            throw new HostSecurityException("WINGET_STATE_UNAVAILABLE", "Winget could not determine installed state for the package.");
        return output.StdOut.Split('\n').Any(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Equals(packageId, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<ChildProcessResult> InstallAsync(string packageId, string source, string version, CancellationToken cancellationToken)
    {
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        WingetService.ValidateVersion(version);
        var args = new[] { "install", "--id", packageId, "--exact", "--source", source, "--version", version,
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" };
        try
        {
            var output = await RunAsync(args, TimeSpan.FromMinutes(60), cancellationToken).ConfigureAwait(false);
            return new ChildProcessResult(output.ExitCode, false, "Observed Winget exit code " + output.ExitCode + ".");
        }
        catch (AgentException ex) when (ex.Code == "PROCESS_TIMEOUT")
        {
            return new ChildProcessResult(null, true, "Winget did not finish within the host wait limit.");
        }
    }

    public async Task<string?> GetInstalledVersionAsync(string packageId, string source, CancellationToken cancellationToken)
    {
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        var args = new[] { "list", "--id", packageId, "--exact", "--source", source,
            "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        var output = await RunAsync(args, TimeSpan.FromSeconds(90), cancellationToken).ConfigureAwait(false);
        if (output.ExitCode == NoInstalledPackageExit || output.StdOut.Contains("No installed package found", StringComparison.OrdinalIgnoreCase))
            return null;
        if (output.ExitCode != 0)
            throw new HostSecurityException("WINGET_STATE_UNAVAILABLE", "Winget could not determine the installed version for the package.");
        if (!WingetInstalledListParser.TryParseVersion(output.StdOut, packageId, out var installed, out var reason))
            throw new HostSecurityException("WINGET_STATE_UNREADABLE", reason);
        return installed;
    }

    public async Task<ChildProcessResult> UninstallAsync(string packageId, string source, string installedVersion, CancellationToken cancellationToken)
    {
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        WingetService.ValidateVersion(installedVersion);
        var args = new[] { "uninstall", "--id", packageId, "--exact", "--source", source, "--version", installedVersion,
            "--accept-source-agreements", "--disable-interactivity" };
        try
        {
            var output = await RunAsync(args, TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
            return new ChildProcessResult(output.ExitCode, false, "Observed Winget exit code " + output.ExitCode + ".");
        }
        catch (AgentException ex) when (ex.Code == "PROCESS_TIMEOUT")
        {
            return new ChildProcessResult(null, true, "Winget uninstall did not finish within the host wait limit.");
        }
    }

    public async Task<ChildProcessResult> UpgradeAsync(string packageId, string source, string targetVersion, CancellationToken cancellationToken)
    {
        var args = BuildUpgradeArguments(packageId, source, targetVersion);
        try
        {
            var output = await RunAsync(args, TimeSpan.FromMinutes(60), cancellationToken).ConfigureAwait(false);
            return new ChildProcessResult(output.ExitCode, false, "Observed Winget upgrade exit code " + output.ExitCode + ".");
        }
        catch (AgentException ex) when (ex.Code == "PROCESS_TIMEOUT")
        {
            return new ChildProcessResult(null, true, "Winget upgrade did not finish within the host wait limit.");
        }
    }

    /// <summary>The complete fixed argv for an explicit upgrade; no scope/force/ignore-hash/reboot options.</summary>
    public static string[] BuildUpgradeArguments(string packageId, string source, string targetVersion)
    {
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        WingetService.ValidateVersion(targetVersion);
        // winget upgrade --help was checked read-only: --version, --source, --id/--exact,
        // --accept-package-agreements, --accept-source-agreements, --disable-interactivity are supported.
        return new[] { "upgrade", "--id", packageId, "--exact", "--source", source, "--version", targetVersion,
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" };
    }

    private Task<ProcessOutput> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var executable = _locator.ResolveExecutable();
        if (!Path.IsPathFullyQualified(executable))
            throw new HostSecurityException("UNTRUSTED_WINGET_PATH", "Winget path is not absolute after trusted resolution.");
        PathSafety.EnsureNoReparse(executable);
        return _runner.RunAsync(executable, args, workingDirectory: Environment.SystemDirectory, timeout: timeout, cancellationToken: cancellationToken);
    }
}

/// <summary>
/// In-memory single-use Winget action. Under the updated product rules it accepts any registered
/// source, multiple installers, and missing manifest hashes, clearly displaying those risks. The
/// host never supplies an installer-index/scope/architecture/silent/force/upgrade switch: Winget
/// chooses its default installer for this machine. Attribution mismatch after execution is
/// Unverified, not a refusal to run an already confirmed action.
/// </summary>
public sealed class WingetInstallHost
{
    private readonly IHostScanner _scanner;
    private readonly IWingetHostGateway _winget;
    private readonly IHostApprovalUi _approval;
    private readonly IHostAudit _audit;
    private int _started;

    public WingetInstallHost(IHostScanner scanner, IWingetHostGateway winget, IHostApprovalUi approval, IHostAudit audit)
    {
        _scanner = scanner;
        _winget = winget;
        _approval = approval;
        _audit = audit;
    }

    public async Task<HostReport> InstallAsync(string packageId, string version, string source = "winget", CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("A host process may propose only one action.");
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(source))
            return Report(HostFinalStatus.Rejected, "An exact Winget package id, version and registered source name are required.");
        try
        {
            WingetService.ValidatePackageId(packageId);
            WingetService.ValidateSource(source);
            WingetService.ValidateVersion(version);
        }
        catch (AgentException ex)
        {
            return Report(HostFinalStatus.Rejected, ex.Message);
        }

        WingetSourceInfo sourceInfo;
        WingetPackageEvidence evidence;
        try
        {
            sourceInfo = await _winget.GetSourceAsync(source, cancellationToken).ConfigureAwait(false);
            if (await _winget.IsInstalledAsync(packageId, source, cancellationToken).ConfigureAwait(false))
                return Report(HostFinalStatus.Rejected, "Winget reports this package is already installed. Upgrades/reinstalls are outside this action.");
            evidence = await _winget.ShowExactAsync(packageId, source, version, cancellationToken).ConfigureAwait(false);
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
            return Report(HostFinalStatus.Unverified, "Fresh inventory baseline failed; nothing was launched.", facts: WingetFacts(sourceInfo, evidence));
        }

        var facts = WingetFacts(sourceInfo, evidence);
        var missingHash = evidence.Installers.Where(x => x.Sha256 == null).ToList();
        var consequences = new List<string>
        {
            $"Microsoft-signed Winget will download pinned version {evidence.Version} from registered source '{sourceInfo.Name}' and use its platform default installer selection. This host does not pass installer-index, architecture, scope, --silent, --force, upgrade or arbitrary installer arguments.",
            "The package's default installer UI/restart prompts may appear. The installer runs with this host's administrator token; the host never reboots.",
            "The host checks source metadata, version and displayed installer evidence before confirmation and again before launch, then requires Winget installed-state plus fresh inventory evidence. Attribution mismatch is Unverified; no cleanup is offered.",
            "A valid Microsoft signature on Winget proves the tool's origin, not the package publisher, repository contents or safety. An approved third-party installer/source gains administrator rights."
        };
        var warnings = new List<string>
        {
            "Winget downloads the installer internally; this host cannot independently re-hash the temporary download after Winget removes it and relies on Winget plus the selected source/manifest policy.",
            "The host displays source metadata reported by Winget but does not independently verify a custom/third-party repository's identity, curation or trustworthiness."
        };
        if (!sourceInfo.IsOfficialMicrosoftStable)
            warnings.Add($"RISK — non-official/custom registered source '{sourceInfo.Name}': its type, trust level and argument are shown above; this host has NOT verified the repository or package publisher. Only continue if you trust this source.");
        if (evidence.Installers.Count > 1)
            warnings.Add($"RISK — {evidence.Installers.Count} installers exist in this manifest. Winget will choose its default for this machine; this host does not pin an installer index/architecture. The actual chosen installer may differ from the one you expected; confirmation covers the package version and this default-selection uncertainty.");
        if (missingHash.Count > 0)
            warnings.Add($"RISK — {missingHash.Count} of {evidence.Installers.Count} installer entries have NO SHA256. Winget cannot validate a manifest-supplied hash for those entries; integrity depends only on source/TLS/Winget policy and source trust. Confirm only if you accept this risk.");

        var proposal = new ActionProposal
        {
            Kind = HostActionKind.InstallWinget,
            Title = "Install this exact Winget package as administrator?",
            Facts = facts,
            Consequences = consequences,
            Warnings = warnings
        };
        if (!_approval.Confirm(proposal))
            return Report(HostFinalStatus.Cancelled, "The user cancelled. Nothing was installed.", facts: facts);

        var attemptId = Guid.NewGuid();
        _audit.Begin(attemptId, HostActionKind.InstallWinget, Digest(EvidenceDigest(sourceInfo, evidence)));
        _audit.Phase(attemptId, "revalidating");
        try
        {
            if (await _winget.IsInstalledAsync(packageId, source, cancellationToken).ConfigureAwait(false))
            {
                _audit.Finish(attemptId, HostFinalStatus.Rejected, "PLAN_STALE: package became installed before launch.");
                return Report(HostFinalStatus.Rejected, "PLAN_STALE: Winget reports the package became installed after confirmation; nothing was launched.", facts: facts);
            }
            var sourceNow = await _winget.GetSourceAsync(source, cancellationToken).ConfigureAwait(false);
            var now = await _winget.ShowExactAsync(packageId, source, version, cancellationToken).ConfigureAwait(false);
            if (!SameSource(sourceInfo, sourceNow) || !SameEvidence(evidence, now))
            {
                _audit.Finish(attemptId, HostFinalStatus.Rejected, "PLAN_STALE: source or package manifest evidence changed after confirmation.");
                return Report(HostFinalStatus.Rejected, "PLAN_STALE: source metadata or package version/installer evidence changed after confirmation; nothing was launched.", facts: facts);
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
        try { child = await _winget.InstallAsync(packageId, source, version, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Cancelled while Winget may be running.");
            return Report(HostFinalStatus.Unverified, "Cancelled while Winget may be running. Installation is unverified; no cleanup is offered.", facts: facts);
        }
        catch (Exception ex)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Winget outcome unknown: " + ex.GetType().Name);
            return Report(HostFinalStatus.Unverified, "Winget could not be started or its outcome is unknown. Installation is unverified.", facts: facts);
        }
        if (child.TimedOut)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Timed out waiting; Winget may still run.");
            return Report(HostFinalStatus.Unverified, "Timed out waiting for Winget. It may still be running; installation is unverified.", child.ExitCode, facts, new[] { child.Observation });
        }

        _audit.Phase(attemptId, "revalidating");
        FreshScanResult after;
        bool wingetInstalled;
        try
        {
            after = _scanner.ScanFresh();
            wingetInstalled = await _winget.IsInstalledAsync(packageId, source, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _audit.Finish(attemptId, HostFinalStatus.Unverified, "Post-install verification unavailable.");
            return Report(HostFinalStatus.Unverified, "Winget exited, but post-install verification failed. Installation is unverified.", child.ExitCode, facts);
        }

        var beforeIds = before.Entries.Select(AppIdentity.Create).ToHashSet(StringComparer.Ordinal);
        var afterIds = after.Entries.Select(AppIdentity.Create).ToHashSet(StringComparer.Ordinal);
        var added = after.Entries.Where(x => !beforeIds.Contains(AppIdentity.Create(x))).ToList();
        var removed = before.Entries.Where(x => !afterIds.Contains(AppIdentity.Create(x))).ToList();
        var matching = added.Where(x => MatchesPackage(x, evidence)).ToList();
        HostFinalStatus status;
        string summary;
        if (wingetInstalled && matching.Count == 1 && added.Count == 1 && removed.Count == 0)
        {
            status = HostFinalStatus.Verified;
            summary = "Winget reports the exact package installed and fresh discovery shows one new application matching its name, publisher and pinned version. Installation verified.";
        }
        else
        {
            status = HostFinalStatus.Unverified;
            summary = "Winget exited after the confirmed action, but fresh inventory/Winget installed-state evidence cannot attribute exactly one matching new application without other software changes. Installation is unverified, not a rollback or refusal.";
        }
        _audit.Finish(attemptId, status, summary);
        return Report(status, summary, child.ExitCode, facts, new[]
        {
            "Observation: " + child.Observation,
            "Winget installed state: " + wingetInstalled + "; added records: " + added.Count + "; removed records: " + removed.Count + "; name/publisher/version matches: " + matching.Count
        });
    }

    internal static bool SameSource(WingetSourceInfo a, WingetSourceInfo b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Type, b.Type, StringComparison.Ordinal)
        && string.Equals(a.Argument, b.Argument, StringComparison.Ordinal) && string.Equals(a.Data, b.Data, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Identifier, b.Identifier, StringComparison.OrdinalIgnoreCase) && string.Equals(a.TrustLevel, b.TrustLevel, StringComparison.OrdinalIgnoreCase);

    internal static bool SameEvidence(WingetPackageEvidence a, WingetPackageEvidence b) =>
        string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Version, b.Version, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Name, b.Name, StringComparison.Ordinal) && string.Equals(a.Publisher, b.Publisher, StringComparison.Ordinal)
        && a.Installers.Count == b.Installers.Count
        && a.Installers.Zip(b.Installers, (x, y) => string.Equals(x.Type, y.Type, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Url, y.Url, StringComparison.Ordinal)
            && string.Equals(x.Sha256, y.Sha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Architecture, y.Architecture, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Scope, y.Scope, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Locale, y.Locale, StringComparison.OrdinalIgnoreCase)).All(x => x);

    internal static string EvidenceDigest(WingetSourceInfo source, WingetPackageEvidence e)
    {
        var installers = string.Join("\n", e.Installers.Select(i => $"{i.Type}|{i.Url}|{i.Architecture}|{i.Scope}|{i.Locale}|{i.Sha256 ?? "NO_HASH"}"));
        return string.Join("\n", "source", source.Name, source.Type, source.Argument, source.Data ?? "", source.Identifier ?? "", source.TrustLevel ?? "",
            "package", e.Id, e.Name, e.Version, e.Publisher, installers);
    }

    internal static bool MatchesPackage(UninstallTools.ApplicationUninstallerEntry candidate, WingetPackageEvidence evidence)
    {
        if (!string.Equals(candidate.DisplayVersion?.Trim(), evidence.Version.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(candidate.Publisher?.Trim(), evidence.Publisher.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        var display = candidate.DisplayName?.Trim() ?? string.Empty;
        var name = evidence.Name.Trim();
        if (display.Length < 3 || name.Length < 3) return false;
        return string.Equals(display, name, StringComparison.OrdinalIgnoreCase)
               || display.Contains(name, StringComparison.OrdinalIgnoreCase)
               || name.Contains(display, StringComparison.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<HostFact> WingetFacts(WingetSourceInfo s, WingetPackageEvidence e)
    {
        var facts = new List<HostFact>
        {
            new("Winget ID", e.Id),
            new("Package name", e.Name),
            new("Pinned version", e.Version),
            new("Publisher", e.Publisher),
            new("Source name", s.Name),
            new("Source type", s.Type),
            new("Source argument", s.Argument),
            new("Source data / identifier", (s.Data ?? "(none)") + " / " + (s.Identifier ?? "(none)")),
            new("Source trust metadata", (s.TrustLevel ?? "(not reported)") + (s.IsOfficialMicrosoftStable ? " — official Microsoft stable source metadata matched" : " — NOT independently verified by this host")),
            new("Installer count", e.Installers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Execution", $"Trusted Microsoft-signed winget.exe, argument vector, no shell; source from registered '{s.Name}'; no installer-index/architecture/scope/silent/force/upgrade override")
        };
        for (var i = 0; i < e.Installers.Count; i++)
        {
            var item = e.Installers[i];
            facts.Add(new HostFact($"Installer #{i + 1}", $"{item.Type}; architecture={item.Architecture ?? "unspecified"}; scope={item.Scope ?? "unspecified"}; locale={item.Locale ?? "unspecified"}"));
            facts.Add(new HostFact($"Installer #{i + 1} URL", item.Url));
            facts.Add(new HostFact($"Installer #{i + 1} SHA256", item.Sha256 ?? "NONE — no manifest hash; source-trust only"));
        }
        return facts;
    }

    internal static string Digest(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static HostReport Report(HostFinalStatus status, string summary, int? exitCode = null, IReadOnlyList<HostFact>? facts = null, IReadOnlyList<string>? notes = null) =>
        new() { Kind = HostActionKind.InstallWinget, Status = status, Summary = summary, ProcessExitCode = exitCode, Facts = facts ?? Array.Empty<HostFact>(), Notes = notes ?? Array.Empty<string>() };
}
