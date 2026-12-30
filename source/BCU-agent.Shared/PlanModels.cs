/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent;

public static class PlanKinds
{
    public const string Uninstall = "uninstall";
    public const string WingetInstall = "install-winget";
    public const string FileInstall = "install-file";
}

public static class PlanStatuses
{
    public const string Planned = "planned";
}

public sealed class ActionPlan
{
    public string Id { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string Status { get; set; } = PlanStatuses.Planned;
    public string Summary { get; init; } = string.Empty;
    public List<string> PreviewLines { get; init; } = new();
    public string ConfirmationHint { get; init; } = string.Empty;
    public JsonElement Payload { get; init; }
}

public sealed class InventorySnapshot
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset CapturedAtUtc { get; init; }
    public bool IsElevated { get; init; }
    public int Count { get; init; }
    public List<AppRecord> Apps { get; init; } = new();
}

public sealed class UninstallPayload
{
    public List<AppRecord> Targets { get; init; } = new();
    public bool PreferQuiet { get; init; }
}

public sealed class WingetInstallPayload
{
    public string PackageId { get; init; } = string.Empty;
    public string Source { get; init; } = "winget";
    public string? Version { get; init; }
    public string? Scope { get; init; }
    public bool PreferQuiet { get; init; }
    public string? DisplayVersion { get; init; }
    public string ShowEvidence { get; init; } = string.Empty;
    public bool SourceIsStandard { get; init; }
}

public sealed class InstallerArtifact
{
    public int SchemaVersion { get; init; } = 1;
    public string Id { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string SourceKind { get; init; } = string.Empty;
    public string SourceUrl { get; init; } = string.Empty;
    public string? FinalUrl { get; init; }
    public string? ExpectedSha256 { get; init; }
    public string Sha256 { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string SignatureStatus { get; init; } = "unknown";
    public string? SignerSubject { get; init; }
    public string? CompanyName { get; init; }
    public string? ProductName { get; init; }
    public string? FileDescription { get; init; }
    public string? FileVersion { get; init; }
    public string TrustDecision { get; init; } = "rejected";
    public List<string> TrustReasons { get; init; } = new();
    public DateTimeOffset InspectedAtUtc { get; init; }
}

public sealed class FileInstallPayload
{
    public string ArtifactId { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;
    public bool AllowUnsigned { get; init; }
    public string SourceTrustDecision { get; init; } = string.Empty;
}

public sealed class InventoryListResult
{
    public int TotalInstalled { get; init; }
    public int TotalMatched { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; }
    public bool ScanElevated { get; init; }
    public List<AppSummary> Apps { get; init; } = new();
}

public sealed class AppSummary
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? Version { get; init; }
    public string? Publisher { get; init; }
    public string? InstallLocation { get; init; }
    public string? UninstallerKind { get; init; }
    public bool IsProtected { get; init; }
    public bool SystemComponent { get; init; }
    public bool UninstallPossible { get; init; }
    public bool QuietUninstallPossible { get; init; }
    public bool IsOrphaned { get; init; }
    public bool IsRegistered { get; init; }
    public long EstimatedSizeKb { get; init; }
}
