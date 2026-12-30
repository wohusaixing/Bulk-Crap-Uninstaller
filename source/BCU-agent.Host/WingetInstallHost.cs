/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.RegularExpressions;
using BCU_agent;

namespace BCU_agent.Host;

public sealed record WingetSourceInfo(
    string Name,
    string Type,
    string Argument,
    string? Data,
    string? Identifier,
    string? TrustLevel,
    bool IsOfficialMicrosoftStable);

public sealed record WingetInstallerEvidence(
    string Type,
    string Url,
    string? Sha256,
    string? Architecture,
    string? Scope,
    string? Locale);

public sealed record WingetPackageEvidence(
    string Id,
    string Name,
    string Version,
    string Publisher,
    IReadOnlyList<WingetInstallerEvidence> Installers);

/// <summary>OS boundary used by the host state machine; fake implementations are test-only.</summary>
public interface IWingetHostGateway
{
    Task<WingetSourceInfo> GetSourceAsync(string source, CancellationToken cancellationToken);
    Task<WingetPackageEvidence> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken);
    Task<bool> IsInstalledAsync(string packageId, string source, CancellationToken cancellationToken);
    Task<ChildProcessResult> InstallAsync(string packageId, string source, string version, CancellationToken cancellationToken);
}

/// <summary>Strict parser for Winget's --output-locale en-US show output.</summary>
public static class WingetShowParser
{
    private static readonly Regex Header = new("^Found\\s+.+?\\s+\\[([^\\]]+)\\]\\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Hash = new("^[0-9A-Fa-f]{64}$", RegexOptions.CultureInvariant);

    public static bool TryParse(string output, string expectedId, string expectedVersion, out WingetPackageEvidence? evidence, out string reason)
    {
        evidence = null;
        reason = string.Empty;
        var lines = (output ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string? foundId = null;
        string? name = null;
        string? version = null;
        string? publisher = null;
        var blocks = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var header = Header.Match(line);
            if (header.Success)
            {
                current = null;
                foundId ??= header.Groups[1].Value.Trim();
                if (name == null && line.StartsWith("Found ", StringComparison.Ordinal))
                {
                    var bracket = line.LastIndexOf(" [", StringComparison.Ordinal);
                    if (bracket > 6) name = line[6..bracket].Trim();
                }
                continue;
            }
            if (!char.IsWhiteSpace(line[0]))
            {
                if (line.Equals("Installer:", StringComparison.OrdinalIgnoreCase))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    blocks.Add(current);
                    continue;
                }
                current = null;
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var key = line[..colon].Trim();
                var value = line[(colon + 1)..].Trim();
                if (key.Equals("Version", StringComparison.OrdinalIgnoreCase) && version == null) version = value;
                else if (key.Equals("Publisher", StringComparison.OrdinalIgnoreCase) && publisher == null) publisher = value;
                continue;
            }
            if (current != null)
            {
                var trimmed = line.Trim();
                var colon = trimmed.IndexOf(':');
                if (colon > 0)
                    current[trimmed[..colon].Trim()] = trimmed[(colon + 1)..].Trim();
            }
        }
        if (foundId == null || !foundId.Equals(expectedId, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Winget show did not resolve the exact requested package id.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(version) || !version.Equals(expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Winget show did not return the exact requested version.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(publisher))
        {
            reason = "Winget show is missing package name or publisher.";
            return false;
        }
        if (blocks.Count == 0)
        {
            reason = "Winget show did not expose any installer entries to display.";
            return false;
        }
        var installers = new List<WingetInstallerEvidence>();
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            b.TryGetValue("Installer Type", out var type);
            b.TryGetValue("Installer Url", out var url);
            b.TryGetValue("Installer SHA256", out var sha);
            b.TryGetValue("Installer Architecture", out var arch);
            b.TryGetValue("Installer Scope", out var scope);
            b.TryGetValue("Installer Locale", out var locale);
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(url))
            {
                reason = $"Installer entry {i + 1} is missing its type or URL.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(sha) && !Hash.IsMatch(sha.Trim()))
            {
                reason = $"Installer entry {i + 1} has malformed SHA256 metadata.";
                return false;
            }
            installers.Add(new WingetInstallerEvidence(type.Trim(), url.Trim(), string.IsNullOrWhiteSpace(sha) ? null : sha.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(arch) ? null : arch.Trim(), string.IsNullOrWhiteSpace(scope) ? null : scope.Trim(), string.IsNullOrWhiteSpace(locale) ? null : locale.Trim()));
        }
        evidence = new WingetPackageEvidence(foundId, name, version, publisher, installers);
        return true;
    }
}

/// <summary>Parses the field/value table emitted by winget source list for any registered source.</summary>
public static class WingetSourceParser
{
    private static readonly string[] Keys = { "Trust Level", "Identifier", "Argument", "Priority", "Updated", "Explicit", "Type", "Name", "Data" };

    public static WingetSourceInfo? Parse(string output, string expectedName)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (output ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('-')) continue;
            foreach (var key in Keys)
            {
                if (line.StartsWith(key + " ", StringComparison.OrdinalIgnoreCase))
                {
                    fields[key] = line[(key.Length + 1)..].Trim();
                    break;
                }
            }
        }
        if (!fields.TryGetValue("Name", out var name) || !name.Equals(expectedName, StringComparison.OrdinalIgnoreCase)
            || !fields.TryGetValue("Type", out var type) || string.IsNullOrWhiteSpace(type)
            || !fields.TryGetValue("Argument", out var argument) || string.IsNullOrWhiteSpace(argument))
            return null;
        fields.TryGetValue("Data", out var data);
        fields.TryGetValue("Identifier", out var identifier);
        fields.TryGetValue("Trust Level", out var trust);
        var official = name.Equals("winget", StringComparison.OrdinalIgnoreCase)
                       && type.Equals("Microsoft.PreIndexed.Package", StringComparison.Ordinal)
                       && argument.Equals("https://cdn.winget.microsoft.com/cache", StringComparison.OrdinalIgnoreCase)
                       && string.Equals(data, "Microsoft.Winget.Source_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
                       && string.Equals(identifier, "Microsoft.Winget.Source_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
                       && trust?.Contains("Trusted", StringComparison.OrdinalIgnoreCase) == true
                       && trust?.Contains("StoreOrigin", StringComparison.OrdinalIgnoreCase) == true;
        return new WingetSourceInfo(name, type, argument, NullIfBlank(data), NullIfBlank(identifier), NullIfBlank(trust), official);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Production Winget boundary. Executables come only from TrustedWingetLocator; arguments are
/// generated here as an argument vector (never through a shell). Winget itself downloads and
/// validates installer manifest hashes when present. This host cannot independently inspect the
/// downloaded temporary installer, so it displays the manifest evidence and source/trust context,
/// pins the exact version/evidence around confirmation, and relies on Microsoft-signed Winget and
/// the selected source for acquisition.
/// </summary>
public sealed class WingetCliGateway : IWingetHostGateway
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

    private static bool SameSource(WingetSourceInfo a, WingetSourceInfo b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Type, b.Type, StringComparison.Ordinal)
        && string.Equals(a.Argument, b.Argument, StringComparison.Ordinal) && string.Equals(a.Data, b.Data, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Identifier, b.Identifier, StringComparison.OrdinalIgnoreCase) && string.Equals(a.TrustLevel, b.TrustLevel, StringComparison.OrdinalIgnoreCase);

    private static bool SameEvidence(WingetPackageEvidence a, WingetPackageEvidence b) =>
        string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Version, b.Version, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Name, b.Name, StringComparison.Ordinal) && string.Equals(a.Publisher, b.Publisher, StringComparison.Ordinal)
        && a.Installers.Count == b.Installers.Count
        && a.Installers.Zip(b.Installers, (x, y) => string.Equals(x.Type, y.Type, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Url, y.Url, StringComparison.Ordinal)
            && string.Equals(x.Sha256, y.Sha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Architecture, y.Architecture, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Scope, y.Scope, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Locale, y.Locale, StringComparison.OrdinalIgnoreCase)).All(x => x);

    private static string EvidenceDigest(WingetSourceInfo source, WingetPackageEvidence e)
    {
        var installers = string.Join("\n", e.Installers.Select(i => $"{i.Type}|{i.Url}|{i.Architecture}|{i.Scope}|{i.Locale}|{i.Sha256 ?? "NO_HASH"}"));
        return string.Join("\n", "source", source.Name, source.Type, source.Argument, source.Data ?? "", source.Identifier ?? "", source.TrustLevel ?? "",
            "package", e.Id, e.Name, e.Version, e.Publisher, installers);
    }

    private static bool MatchesPackage(UninstallTools.ApplicationUninstallerEntry candidate, WingetPackageEvidence evidence)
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

    private static IReadOnlyList<HostFact> WingetFacts(WingetSourceInfo s, WingetPackageEvidence e)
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

    private static string Digest(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static HostReport Report(HostFinalStatus status, string summary, int? exitCode = null, IReadOnlyList<HostFact>? facts = null, IReadOnlyList<string>? notes = null) =>
        new() { Kind = HostActionKind.InstallWinget, Status = status, Summary = summary, ProcessExitCode = exitCode, Facts = facts ?? Array.Empty<HostFact>(), Notes = notes ?? Array.Empty<string>() };
}
