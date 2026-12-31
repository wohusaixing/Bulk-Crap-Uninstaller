/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

namespace BCU_agent;

/// <summary>
/// Composition root for the shared, non-elevated product capabilities. GUI and CLI/MCP compose
/// the same services; this type does not launch uninstallers, installers or a host.
/// </summary>
public sealed class AgentRuntime
{
    public required AgentPaths Paths { get; init; }
    public required AuditLog Audit { get; init; }
    public required InventoryService Inventory { get; init; }
    public required WingetService Winget { get; init; }
    public required GitHubUpdateService GitHubUpdates { get; init; }
    public required ScoopUpdateService ScoopUpdates { get; init; }
    public required InstallerService Installers { get; init; }
    public required PlanStore Store { get; init; }
    public required PlanService Plans { get; init; }

    public static AgentRuntime Create(
        string? dataDir = null,
        IProcessRunner? runner = null,
        ISoftwareScanner? scanner = null,
        Func<DateTimeOffset>? clock = null,
        IWingetLocator? wingetLocator = null,
        ISignatureVerifier? signatureVerifier = null,
        Func<HttpClient>? httpClientFactory = null,
        IGitHubLatestReleaseGateway? gitHubReleaseGateway = null,
        string? scoopRoot = null)
    {
        runner ??= new ProcessRunner();
        scanner ??= new BcuSoftwareScanner();
        var paths = new AgentPaths(dataDir);
        paths.EnsureCreated();
        var audit = new AuditLog(paths);
        var inventory = new InventoryService(paths, scanner, audit);
        var winget = new WingetService(runner, wingetLocator);
        var installers = new InstallerService(paths, audit, signatureVerifier, httpClientFactory);
        var githubUpdates = gitHubReleaseGateway == null
            ? new GitHubUpdateService()
            : new GitHubUpdateService(gitHubReleaseGateway);
        var scoopUpdates = new ScoopUpdateService(scoopRoot);
        var store = new PlanStore(paths, clock);
        var plans = new PlanService(store, audit, inventory, winget, installers);
        return new AgentRuntime
        {
            Paths = paths, Audit = audit, Inventory = inventory, Winget = winget, GitHubUpdates = githubUpdates,
            ScoopUpdates = scoopUpdates, Installers = installers,
            Store = store, Plans = plans
        };
    }
}
