/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent;

public sealed class PlanService
{
    private const int PlanLifetimeMinutes = 30;
    private readonly PlanStore _store;
    private readonly AuditLog _audit;
    private readonly InventoryService _inventory;
    private readonly WingetService _winget;
    private readonly InstallerService _installers;

    public PlanService(PlanStore store, AuditLog audit, InventoryService inventory, WingetService winget, InstallerService installers)
    {
        _store = store;
        _audit = audit;
        _inventory = inventory;
        _winget = winget;
        _installers = installers;
    }

    public async Task<ActionPlan> CreateWingetInstallPlanAsync(string packageId, string? source, string? version, string? scope, bool quiet, CancellationToken cancellationToken = default)
    {
        source = string.IsNullOrWhiteSpace(source) ? "winget" : source.Trim().ToLowerInvariant();
        WingetService.ValidatePackageId(packageId);
        WingetService.ValidateSource(source);
        WingetService.ValidateVersion(version);
        if (scope is not null and not ("user" or "machine"))
            throw new AgentException("INVALID_SCOPE", "Winget scope must be 'user', 'machine', or omitted.", ExitCodes.Usage);

        var installed = await _winget.GetInstalledStateAsync(packageId, source, cancellationToken).ConfigureAwait(false);
        if (installed.IsInstalled)
            throw new AgentException("ALREADY_INSTALLED", $"Winget reports '{packageId}' is already installed. Upgrades are outside the first release and are not started implicitly.", ExitCodes.PlanRejected);

        var show = await _winget.ShowAsync(packageId, source, cancellationToken).ConfigureAwait(false);
        if (show.ExitCode != 0)
            throw new AgentException("WINGET_PACKAGE_NOT_FOUND", $"Winget could not resolve package '{packageId}' from source '{source}'.", ExitCodes.NotFoundOrAmbiguous, new { wingetExitCode = show.ExitCode, output = Excerpt(show.Combined, 2500) });

        var evidence = WingetService.EvidenceLines(show.StdOut);
        var displayVersion = WingetService.ParseVersion(show.StdOut) ?? version;
        var payload = new WingetInstallPayload
        {
            PackageId = packageId,
            Source = source,
            Version = string.IsNullOrWhiteSpace(version) ? null : version,
            Scope = scope,
            PreferQuiet = quiet,
            DisplayVersion = displayVersion,
            ShowEvidence = string.Join('\n', evidence),
            SourceIsStandard = source is "winget" or "msstore"
        };
        var preview = new List<string>
        {
            $"Winget ID: {packageId}",
            $"Source: {source}",
            $"Version: {(string.IsNullOrWhiteSpace(version) ? displayVersion ?? "latest offered by Winget" : version)}",
            $"Scope: {scope ?? "installer default"}",
            $"Quiet preference recorded for preview: {(quiet ? "prefer silent where an installer supports it" : "do not force silent")} (nothing runs now)",
            "PREVIEW ONLY: no agreement is accepted and no package is installed by this build."
        };
        preview.AddRange(evidence.Where(x => !x.StartsWith("Version:", StringComparison.OrdinalIgnoreCase)));
        if (!payload.SourceIsStandard)
            preview.Add("Custom Winget source: only its name was syntactically validated; this build does NOT verify the source repository's identity or trust.");
        return CreateSavedPlan(
            PlanKinds.WingetInstall,
            $"安装预览：Winget 包 {packageId}（仅生成预览计划，不执行安装；升级不在第一版范围内）。",
            preview,
            payload,
            new { packageId, source, version, scope, quiet });
    }

    public async Task<ActionPlan> CreateFileInstallPlanAsync(string artifactId, string? arguments, bool allowUnsigned, CancellationToken cancellationToken = default)
    {
        var artifact = _installers.LoadArtifact(artifactId);
        var installerPath = _installers.GetInstallerPath(artifact);
        if (!File.Exists(installerPath))
            throw new AgentException("ARTIFACT_FILE_MISSING", $"The inspected installer file is missing: {installerPath}", ExitCodes.NotFoundOrAmbiguous);
        var actualHash = await InstallerService.ComputeSha256Async(installerPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new AgentException("ARTIFACT_CHANGED", "The installer file no longer matches the inspected SHA256. Re-inspect it before planning.", ExitCodes.PlanRejected);
        var currentSignature = _installers.InspectSignature(installerPath);
        if (!string.Equals(currentSignature.Status, artifact.SignatureStatus, StringComparison.OrdinalIgnoreCase))
            throw new AgentException("ARTIFACT_CHANGED", "The installer's signature evidence changed since inspection. Re-inspect it before previewing.", ExitCodes.PlanRejected);

        var sourceTrustDecision = artifact.TrustDecision;
        if (sourceTrustDecision == "needs-explicit-approval" && !allowUnsigned)
            throw new AgentException("UNSIGNED_NOT_ALLOWED", "The installer lacks a verified publisher signature and an independent SHA256. Obtain the user's explicit acceptance of this risk, then create the plan with allowUnsigned=true.", ExitCodes.PlanRejected, new { artifactId, artifact.FileName, artifact.SourceUrl, artifact.Sha256, artifact.SignatureStatus, artifact.CompanyName, artifact.ProductName });
        if (sourceTrustDecision is not ("accepted-valid-signature" or "accepted-integrity-pin" or "needs-explicit-approval"))
            throw new AgentException("ARTIFACT_NOT_TRUSTED", $"Installer artifact trust decision '{artifact.TrustDecision}' cannot be planned.", ExitCodes.PlanRejected);

        arguments = arguments ?? string.Empty;
        if (arguments.Length > 2000 || arguments.Any(c => c is '\r' or '\n' or '\0'))
            throw new AgentException("INVALID_INSTALLER_ARGUMENTS", "Installer arguments must be a single line of at most 2000 characters.", ExitCodes.Usage);

        // Ensure there is a local inventory snapshot for the preview context.
        await _inventory.GetAsync(false, cancellationToken).ConfigureAwait(false);
        var payload = new FileInstallPayload
        {
            ArtifactId = artifact.Id,
            Arguments = arguments,
            AllowUnsigned = allowUnsigned && sourceTrustDecision == "needs-explicit-approval",
            SourceTrustDecision = sourceTrustDecision
        };
        var company = string.IsNullOrWhiteSpace(artifact.CompanyName) ? "unknown publisher" : artifact.CompanyName;
        var signature = artifact.SignatureStatus == "valid" ? $"valid Authenticode ({artifact.SignerSubject})" : artifact.SignatureStatus;
        var preview = new List<string>
        {
            $"Installer: {artifact.FileName}",
            $"Source: {artifact.SourceKind} — {artifact.SourceUrl}",
            artifact.FinalUrl == null ? "Final download URL: not redirected" : $"Final download URL: {artifact.FinalUrl}",
            $"SHA256: {artifact.Sha256}",
            $"Publisher metadata: {company} / {artifact.ProductName ?? "unknown product"}",
            $"Signature: {signature}",
            $"Trust evidence: {sourceTrustDecision}",
            $"Run mode: {(string.IsNullOrWhiteSpace(arguments) ? "no arguments (installer UI may be shown)" : "arguments: " + arguments)}",
            "PREVIEW ONLY: this build has no executor; nothing will be installed by this command.",
            payload.AllowUnsigned ? "Unsigned risk acknowledged for this plan preview only." : "No unsigned-risk acceptance is recorded."
        };
        preview.AddRange(artifact.TrustReasons.Select(x => "  - " + x));
        return CreateSavedPlan(
            PlanKinds.FileInstall,
            $"安装预览：{artifact.FileName}（来源 {artifact.SourceKind}）；当前版本仅生成计划，不执行安装。",
            preview,
            payload,
            new { artifact.Id, artifact.Sha256, artifact.SourceUrl, artifact.SignatureStatus, sourceTrustDecision, allowUnsigned = payload.AllowUnsigned });
    }

    public async Task<ActionPlan> CreateUninstallPlanAsync(IEnumerable<string> appIds, bool quiet, CancellationToken cancellationToken = default)
    {
        var ids = appIds.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            throw new AgentException("INVALID_ARGUMENT", "At least one --app id is required.", ExitCodes.Usage);
        if (ids.Count > 50)
            throw new AgentException("TOO_MANY_TARGETS", "At most 50 applications may be included in one uninstall plan.", ExitCodes.Usage);

        var snapshot = await _inventory.GetAsync(false, cancellationToken).ConfigureAwait(false);
        var targets = new List<AppRecord>();
        foreach (var id in ids)
        {
            var app = InventoryService.RequireApp(snapshot, id);
            if (app.IsProtected || app.SystemComponent)
                throw new AgentException("PROTECTED_APPLICATION", $"'{app.DisplayName}' is marked protected/system component and cannot be put in an automated uninstall plan.", ExitCodes.PlanRejected);
            if (!app.UninstallPossible)
                throw new AgentException("NOT_UNINSTALLABLE", $"No uninstall command is available for '{app.DisplayName}'.", ExitCodes.PlanRejected);
            targets.Add(app);
        }

        var payload = new UninstallPayload { Targets = targets, PreferQuiet = quiet };
        var preview = targets.Select(x =>
            $"- {x.DisplayName} {x.DisplayVersion} | {x.Publisher ?? "publisher unknown"} | {x.InstallLocation ?? "location unknown"} | {x.UninstallerKind} | {x.Id}").ToList();
        preview.Add($"Quiet preference recorded for preview: {(quiet ? "prefer quiet uninstallers where available" : "do not force quiet")} (nothing runs now)");
        preview.Add("PREVIEW ONLY: this build has no executor; nothing will be uninstalled by this command.");
        return CreateSavedPlan(
            PlanKinds.Uninstall,
            $"卸载预览：{targets.Count} 个应用；当前版本仅生成计划，不执行卸载。",
            preview,
            payload,
            new { appIds = targets.Select(x => x.Id).ToList(), quiet });
    }

    private ActionPlan CreateSavedPlan(string kind, string summary, IEnumerable<string> previewLines, object payload, object auditData)
    {
        var now = _store.Now;
        var plan = new ActionPlan
        {
            Id = _store.NewId(),
            Kind = kind,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(PlanLifetimeMinutes),
            Status = PlanStatuses.Planned,
            Summary = summary,
            PreviewLines = previewLines.ToList(),
            ConfirmationHint = "Preview only. This build has no executor and cannot install, uninstall, or delete anything. Show the plan to the user for discussion; actual changes must be made through a separately approved hardened executor.",
            Payload = JsonSerializer.SerializeToElement(payload, JsonDefaults.Options)
        };
        _store.Save(plan);
        _audit.Append("plan_created", plan.Id, plan.Kind, plan.Summary, auditData);
        return plan;
    }

    private static string Excerpt(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            return value ?? string.Empty;
        return value[..maxLength] + "…";
    }
}
