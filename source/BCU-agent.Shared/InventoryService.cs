/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;
using UninstallTools;
using UninstallTools.Factory;

namespace BCU_agent;

public interface ISoftwareScanner
{
    IReadOnlyList<ApplicationUninstallerEntry> Scan();
}

public sealed class BcuSoftwareScanner : ISoftwareScanner
{
    public IReadOnlyList<ApplicationUninstallerEntry> Scan()
    {
        // Match the upstream console configuration. In particular, do not scan Windows Updates
        // and do not use a persistent application info cache that could hide stale entries.
        UninstallToolsGlobalConfig.ScanWinUpdates = false;
        UninstallToolsGlobalConfig.QuietAutomatizationKillStuck = true;
        UninstallToolsGlobalConfig.QuietAutomatization = true;
        UninstallToolsGlobalConfig.UseQuietUninstallDaemon = true;
        UninstallToolsGlobalConfig.AutoDetectCustomProgramFiles = true;
        UninstallToolsGlobalConfig.EnableAppInfoCache = false;

        var entries = ApplicationUninstallerFactory.GetUninstallerEntries(_ => { });
        return entries.AsReadOnly();
    }
}

public sealed class InventoryService
{
    private readonly AgentPaths _paths;
    private readonly ISoftwareScanner _scanner;
    private readonly AuditLog _audit;
    private readonly SemaphoreSlim _scanGate = new(1, 1);

    public InventoryService(AgentPaths paths, ISoftwareScanner scanner, AuditLog audit)
    {
        _paths = paths;
        _scanner = scanner;
        _audit = audit;
    }

    public async Task<InventorySnapshot> GetAsync(bool refresh, CancellationToken cancellationToken = default)
    {
        if (!refresh)
        {
            var cached = AtomicFile.TryReadJson<InventorySnapshot>(_paths.InventoryFile);
            if (IsUsable(cached))
                return cached!;
        }
        return await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<InventorySnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var fresh = await ScanFreshAsync(cancellationToken).ConfigureAwait(false);
        return fresh.Snapshot;
    }

    public sealed record FreshInventory(InventorySnapshot Snapshot, IReadOnlyList<ApplicationUninstallerEntry> Entries);

    public async Task<FreshInventory> ScanFreshAsync(CancellationToken cancellationToken = default)
    {
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await Task.Run(_scanner.Scan, cancellationToken).ConfigureAwait(false);
            var apps = new List<AppRecord>(entries.Count);
            foreach (var entry in entries)
            {
                var record = AppRecord.FromEntry(entry);
                if (!string.IsNullOrWhiteSpace(record.Id))
                    apps.Add(record);
            }

            var snapshot = new InventorySnapshot
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                IsElevated = CurrentProcess.IsElevated(),
                Count = apps.Count,
                Apps = apps
            };
            AtomicFile.WriteJson(_paths.InventoryFile, snapshot);
            _audit.Append("inventory_refreshed", null, null, $"Inventory refreshed with {snapshot.Count} applications.", new { snapshot.Count, snapshot.IsElevated });
            return new FreshInventory(snapshot, entries);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    public async Task<(InventorySnapshot Snapshot, InventoryListResult Result)> ListAsync(bool refresh, string? query, int offset, int limit, CancellationToken cancellationToken = default)
    {
        if (offset < 0)
            throw new AgentException("INVALID_ARGUMENT", "offset must be zero or greater", ExitCodes.Usage);
        if (limit is < 1 or > 500)
            throw new AgentException("INVALID_ARGUMENT", "limit must be between 1 and 500", ExitCodes.Usage);

        var snapshot = await GetAsync(refresh, cancellationToken).ConfigureAwait(false);
        IEnumerable<AppRecord> filtered = snapshot.Apps;
        if (!string.IsNullOrWhiteSpace(query))
        {
            var needle = query.Trim();
            filtered = filtered.Where(x =>
                x.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || (x.Publisher?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)
                || (x.InstallLocation?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        var matched = filtered.ToList();
        var page = matched.Skip(offset).Take(limit).Select(ToSummary).ToList();
        var result = new InventoryListResult
        {
            TotalInstalled = snapshot.Count,
            TotalMatched = matched.Count,
            Offset = offset,
            Limit = limit,
            CapturedAtUtc = snapshot.CapturedAtUtc,
            ScanElevated = snapshot.IsElevated,
            Apps = page
        };
        return (snapshot, result);
    }

    public static AppRecord RequireApp(InventorySnapshot snapshot, string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            throw new AgentException("INVALID_ARGUMENT", "app id is required", ExitCodes.Usage);
        var matches = snapshot.Apps.Where(x => string.Equals(x.Id, appId, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
            throw new AgentException("APP_NOT_FOUND", $"No application with id '{appId}' in the current inventory snapshot. Refresh first if the inventory is stale.", ExitCodes.NotFoundOrAmbiguous);
        if (matches.Count > 1)
            throw new AgentException("APP_ID_AMBIGUOUS", $"Application id '{appId}' occurs {matches.Count} times in the inventory; refusing to guess.", ExitCodes.NotFoundOrAmbiguous);
        return matches[0];
    }

    private static bool IsUsable(InventorySnapshot? snapshot)
    {
        return snapshot is { SchemaVersion: 1 } && snapshot.CapturedAtUtc != default && snapshot.Apps != null;
    }

    private static AppSummary ToSummary(AppRecord app)
    {
        return new AppSummary
        {
            Id = app.Id,
            DisplayName = app.DisplayName,
            Version = app.DisplayVersion,
            Publisher = app.Publisher,
            InstallLocation = app.InstallLocation,
            UninstallerKind = app.UninstallerKind,
            IsProtected = app.IsProtected,
            SystemComponent = app.SystemComponent,
            UninstallPossible = app.UninstallPossible,
            QuietUninstallPossible = app.QuietUninstallPossible,
            IsOrphaned = app.IsOrphaned,
            IsRegistered = app.IsRegistered,
            EstimatedSizeKb = app.EstimatedSizeKb
        };
    }
}
