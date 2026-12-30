/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using UninstallTools;

namespace BCU_agent.Host;

public enum HostActionKind
{
    Uninstall,
    InstallFile,
    InstallWinget,
    UninstallWinget,
    UpgradeWinget,
    UpgradeGithub,
    CleanupFiles,
    RestoreBackup
}

public enum HostFinalStatus
{
    Verified,
    Partial,
    Failed,
    Unverified,
    Rejected,
    Cancelled,
    Busy,
    Interrupted,
    Unsupported
}

public sealed record HostFact(string Label, string Value);

/// <summary>
/// A host-owned, in-memory description of exactly one proposed action. It is never serialized
/// as a permit and there is no host entry point that imports one.
/// </summary>
public sealed class ActionProposal
{
    public Guid Id { get; } = Guid.NewGuid();
    public HostActionKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<HostFact> Facts { get; init; } = Array.Empty<HostFact>();
    public IReadOnlyList<string> Consequences { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public interface IHostApprovalUi
{
    /// <summary>Shows the immutable proposal in the elevated host's own window.</summary>
    bool Confirm(ActionProposal proposal);
}

public sealed record FreshScanResult(IReadOnlyList<ApplicationUninstallerEntry> Entries, bool IsElevated);

public interface IHostScanner
{
    /// <summary>Runs a complete fresh discovery. It must never return a cached inventory.</summary>
    FreshScanResult ScanFresh();
}

public sealed record ChildProcessResult(int? ExitCode, bool TimedOut, string Observation);

public interface IHostAudit
{
    void Begin(Guid attemptId, HostActionKind kind, string targetDigest);
    void Phase(Guid attemptId, string phase);
    void Finish(Guid attemptId, HostFinalStatus status, string detail);
}

/// <summary>Reports that the protected host cannot safely execute on this machine.</summary>
public sealed class HostSecurityException : Exception
{
    public HostSecurityException(string code, string message) : base(message) { Code = code; }
    public string Code { get; }
}

public sealed class HostReport
{
    public HostActionKind Kind { get; init; }
    public HostFinalStatus Status { get; init; }
    public string Summary { get; init; } = string.Empty;
    public int? ProcessExitCode { get; init; }
    public bool CleanupEligible { get; init; }
    public IReadOnlyList<HostFact> Facts { get; init; } = Array.Empty<HostFact>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public CleanupSessionResult? Cleanup { get; init; }
}
