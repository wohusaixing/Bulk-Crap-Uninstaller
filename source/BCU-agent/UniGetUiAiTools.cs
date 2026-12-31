/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

namespace BCU_agent;

public static class UniGetUiAiErrorCodes
{
    public const string InvalidArgument = "INVALID_ARGUMENT";
    public const string BackendMissing = "UNIGETUI_BACKEND_MISSING";
    public const string SessionFailed = "UNIGETUI_SESSION_FAILED";
    public const string ReadFailed = "UNIGETUI_READ_FAILED";
    public const string Cancelled = "UNIGETUI_CANCELLED";
}

public sealed record UniGetUiReadOnlyManagers(
    UniGetUiStatusInfo Status,
    IReadOnlyList<UniGetUiManagerInfo> Managers);

public sealed record UniGetUiReadOnlyPackages(
    IReadOnlyList<UniGetUiPackageInfo> Packages,
    string BackendVersion);

/// <summary>
/// Injection boundary for AI read-only discovery. Implementations may only query the bundled
/// UniGetUI backend; this contract intentionally has no install, upgrade, uninstall or cleanup
/// operation.
/// </summary>
public interface IUniGetUiReadOnlyBackend
{
    Task<UniGetUiReadOnlyManagers> ListManagersAsync(CancellationToken cancellationToken = default);
    Task<UniGetUiReadOnlyPackages> SearchAsync(string managerId, string query, int maxResults, CancellationToken cancellationToken = default);
    Task<UniGetUiReadOnlyPackages> GetUpdatesAsync(string managerId, bool refresh, CancellationToken cancellationToken = default);
    Task<UniGetUiReadOnlyPackages> GetInstalledAsync(string managerId, CancellationToken cancellationToken = default);
}

public sealed record UniGetUiStatusView(
    bool Running,
    string Version,
    string Transport);

public sealed record UniGetUiManagerView(
    string Name,
    string DisplayName,
    bool Enabled,
    bool Ready,
    string HealthState,
    string HealthReason);

public sealed record UniGetUiPackageView(
    string Name,
    string Id,
    string Version,
    string NewVersion,
    string Source,
    string Manager,
    bool IsUpgradable,
    bool SystemRestartPending);

public sealed record UniGetUiManagersAiResult(
    bool Success,
    bool ReadOnly,
    bool CanInstallOrUpgrade,
    string Guidance,
    bool BackendReady,
    string BackendVersion,
    UniGetUiStatusView Status,
    IReadOnlyList<UniGetUiManagerView> Managers);

public sealed record UniGetUiPackagesAiResult(
    bool Success,
    bool ReadOnly,
    bool CanInstallOrUpgrade,
    string Guidance,
    bool BackendReady,
    string BackendVersion,
    string Manager,
    string? Query,
    int? MaxResults,
    bool? Refresh,
    IReadOnlyList<UniGetUiPackageView> Packages);

/// <summary>
/// Shared validation, projection and read-only contract for the AI-facing CLI/MCP discovery tools.
/// These tools can never change software. Installation and upgrades remain human-confirmed actions
/// in the original BCU "安全工具 → 安装与升级…" dialog, backed by UniGetUI/official managers.
/// </summary>
public sealed class UniGetUiAiTools
{
    public const int DefaultMaxResults = 10;
    public const int MinimumMaxResults = 1;
    public const int MaximumMaxResults = 50;

    public const string ReadOnlyGuidance =
        "只读发现，不会安装、升级、卸载或清理任何软件。AI 当前没有写入工具；如需安装或升级，请让用户在原版 BulkCrapUninstaller 的“安全工具 → 安装与升级…”对话框中确认（由 UniGetUI/官方包管理器执行，可能请求 UAC）。";

    private static readonly string MissingBundleMessage =
        "未找到内置 UniGetUI 聚合后端（unigetui）；AI 只读工具不会运行 PATH 上的其他程序，也不会自动联网下载。未执行任何安装、升级或卸载。";
    private static readonly string SessionFailedMessage =
        "未能启动或连接内置 UniGetUI headless 会话；未执行任何安装、升级或卸载。";
    private static readonly string ReadFailedMessage =
        "UniGetUI 只读查询失败或超时，未获得可验证结果；未执行任何安装、升级、卸载或清理。";
    private static readonly string CancelledMessage =
        "UniGetUI 只读查询已取消；未执行任何安装、升级或卸载。";

    private readonly IUniGetUiReadOnlyBackend _backend;

    public UniGetUiAiTools(IUniGetUiReadOnlyBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public async Task<UniGetUiManagersAiResult> ListManagersAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await RunBackendAsync(
            () => _backend.ListManagersAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (snapshot is null || snapshot.Status is null || snapshot.Managers is null)
            throw ReadFailed();
        var status = snapshot.Status;
        var managers = snapshot.Managers;
        var version = string.IsNullOrEmpty(status.Version) ? string.Empty : status.Version;
        var transport = string.IsNullOrEmpty(status.Transport) ? string.Empty : status.Transport;
        var projected = new List<UniGetUiManagerView>(managers.Count);
        foreach (var manager in managers)
        {
            projected.Add(new UniGetUiManagerView(
                manager.Name ?? string.Empty,
                manager.DisplayName ?? string.Empty,
                manager.Enabled,
                manager.Ready,
                manager.HealthState ?? string.Empty,
                manager.HealthReason ?? string.Empty));
        }
        return new UniGetUiManagersAiResult(
            true, true, false, ReadOnlyGuidance, true, version,
            new UniGetUiStatusView(status.Running, version, transport),
            projected);
    }

    public async Task<UniGetUiPackagesAiResult> SearchAsync(
        string? managerId,
        string? query,
        int maxResults = DefaultMaxResults,
        CancellationToken cancellationToken = default)
    {
        var manager = ValidateManager(managerId);
        if (!UniGetUiService.TryValidateQuery(query, out var normalized, out var reason))
            throw new AgentException(UniGetUiAiErrorCodes.InvalidArgument, reason, ExitCodes.Usage);
        ValidateMaxResults(maxResults);
        var response = await RunBackendAsync(
            () => _backend.SearchAsync(manager, normalized, maxResults, cancellationToken), cancellationToken).ConfigureAwait(false);
        return ProjectPackages(manager, normalized, maxResults, null, response);
    }

    public async Task<UniGetUiPackagesAiResult> UpdatesAsync(
        string? managerId,
        bool refresh = true,
        CancellationToken cancellationToken = default)
    {
        var manager = ValidateManager(managerId);
        var response = await RunBackendAsync(
            () => _backend.GetUpdatesAsync(manager, refresh, cancellationToken), cancellationToken).ConfigureAwait(false);
        return ProjectPackages(manager, null, null, refresh, response);
    }

    public async Task<UniGetUiPackagesAiResult> InstalledAsync(
        string? managerId,
        CancellationToken cancellationToken = default)
    {
        var manager = ValidateManager(managerId);
        var response = await RunBackendAsync(
            () => _backend.GetInstalledAsync(manager, cancellationToken), cancellationToken).ConfigureAwait(false);
        return ProjectPackages(manager, null, null, null, response);
    }

    private static UniGetUiPackagesAiResult ProjectPackages(
        string manager,
        string? query,
        int? maxResults,
        bool? refresh,
        UniGetUiReadOnlyPackages response)
    {
        if (response is null || response.Packages is null)
            throw ReadFailed();
        var packages = response.Packages;
        var projected = new List<UniGetUiPackageView>(packages.Count);
        foreach (var package in packages)
        {
            projected.Add(new UniGetUiPackageView(
                package.Name ?? string.Empty,
                package.Id ?? string.Empty,
                package.Version ?? string.Empty,
                package.NewVersion ?? string.Empty,
                package.Source ?? string.Empty,
                package.Manager ?? string.Empty,
                package.IsUpgradable,
                package.SystemRestartPending));
        }
        var version = string.IsNullOrEmpty(response.BackendVersion) ? string.Empty : response.BackendVersion;
        return new UniGetUiPackagesAiResult(
            true, true, false, ReadOnlyGuidance, true, version,
            manager, query, maxResults, refresh, projected);
    }

    private static string ValidateManager(string? managerId)
    {
        if (string.IsNullOrEmpty(managerId) || !UniGetUiService.IsSupportedManagerId(managerId))
        {
            throw new AgentException(
                UniGetUiAiErrorCodes.InvalidArgument,
                "manager 必须是受支持的 UniGetUI 管理器 ID（例如 winget、scoop、chocolatey、npm、pip、dotnet-tool）。",
                ExitCodes.Usage);
        }
        return managerId;
    }

    private static void ValidateMaxResults(int maxResults)
    {
        if (maxResults is < MinimumMaxResults or > MaximumMaxResults)
        {
            throw new AgentException(
                UniGetUiAiErrorCodes.InvalidArgument,
                $"max_results 必须在 {MinimumMaxResults}–{MaximumMaxResults} 之间。",
                ExitCodes.Usage);
        }
    }

    private static async Task<T> RunBackendAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (AgentException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw Cancelled();
        }
        catch (Exception)
        {
            // Never surface backend exceptions, raw process output or credentials from the tool layer.
            throw ReadFailed();
        }
    }

    internal static AgentException MissingBundle() =>
        new(UniGetUiAiErrorCodes.BackendMissing, MissingBundleMessage, ExitCodes.OperationIncomplete);

    internal static AgentException SessionFailed() =>
        new(UniGetUiAiErrorCodes.SessionFailed, SessionFailedMessage, ExitCodes.OperationIncomplete);

    internal static AgentException ReadFailed() =>
        new(UniGetUiAiErrorCodes.ReadFailed, ReadFailedMessage, ExitCodes.OperationIncomplete);

    internal static AgentException Cancelled() =>
        new(UniGetUiAiErrorCodes.Cancelled, CancelledMessage, ExitCodes.Cancelled);
}
