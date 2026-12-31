/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

namespace BCU_agent;

/// <summary>
/// Live read-only UniGetUI adapter. Every operation gets a fresh session manager and disposes it
/// before returning, so an AI CLI or MCP call stops only the headless process it started and never
/// leaves one behind. Only status/manager list/package search/updates/installed commands are used.
/// </summary>
public sealed class UniGetUiReadOnlyBackend : IUniGetUiReadOnlyBackend
{
    private readonly Func<UniGetUiService> _serviceFactory;
    private readonly Func<UniGetUiService, UniGetUiSessionManager> _sessionFactory;

    public UniGetUiReadOnlyBackend()
        : this(() => new UniGetUiService(), service => new UniGetUiSessionManager(service))
    {
    }

    public UniGetUiReadOnlyBackend(UniGetUiService service)
        : this(() => service ?? throw new ArgumentNullException(nameof(service)), s => new UniGetUiSessionManager(s))
    {
    }

    public UniGetUiReadOnlyBackend(
        Func<UniGetUiService> serviceFactory,
        Func<UniGetUiService, UniGetUiSessionManager>? sessionFactory = null)
    {
        _serviceFactory = serviceFactory ?? throw new ArgumentNullException(nameof(serviceFactory));
        _sessionFactory = sessionFactory ?? (service => new UniGetUiSessionManager(service));
    }

    public Task<UniGetUiReadOnlyManagers> ListManagersAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(async (service, ready) =>
        {
            var statusResult = await service.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            var status = statusResult.Data;
            if (!statusResult.Success || status is null)
                throw UniGetUiAiTools.ReadFailed();
            var managersResult = await service.GetManagersAsync(cancellationToken).ConfigureAwait(false);
            var managers = managersResult.Data;
            if (!managersResult.Success || managers is null)
                throw UniGetUiAiTools.ReadFailed();
            var version = string.IsNullOrEmpty(status.Version) ? ready.Version : status.Version;
            return new UniGetUiReadOnlyManagers(
                new UniGetUiStatusInfo
                {
                    Running = status.Running,
                    Version = version ?? string.Empty,
                    Transport = status.Transport
                },
                managers);
        }, cancellationToken);

    public Task<UniGetUiReadOnlyPackages> SearchAsync(
        string managerId, string query, int maxResults, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async (service, ready) =>
        {
            var result = await service.SearchAsync(managerId, query, maxResults, cancellationToken).ConfigureAwait(false);
            var packages = result.Data;
            if (!result.Success || packages is null)
                throw UniGetUiAiTools.ReadFailed();
            return new UniGetUiReadOnlyPackages(packages, ready.Version);
        }, cancellationToken);

    public Task<UniGetUiReadOnlyPackages> GetUpdatesAsync(
        string managerId, bool refresh, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async (service, ready) =>
        {
            var result = await service.GetUpdatesAsync(managerId, refresh, cancellationToken).ConfigureAwait(false);
            var packages = result.Data;
            if (!result.Success || packages is null)
                throw UniGetUiAiTools.ReadFailed();
            return new UniGetUiReadOnlyPackages(packages, ready.Version);
        }, cancellationToken);

    public Task<UniGetUiReadOnlyPackages> GetInstalledAsync(
        string managerId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async (service, ready) =>
        {
            var result = await service.GetInstalledAsync(managerId, cancellationToken).ConfigureAwait(false);
            var packages = result.Data;
            if (!result.Success || packages is null)
                throw UniGetUiAiTools.ReadFailed();
            return new UniGetUiReadOnlyPackages(packages, ready.Version);
        }, cancellationToken);

    private async Task<T> ExecuteAsync<T>(
        Func<UniGetUiService, UniGetUiSessionResult, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        UniGetUiService service;
        try
        {
            service = _serviceFactory();
        }
        catch (Exception)
        {
            throw UniGetUiAiTools.ReadFailed();
        }
        if (service is null || !service.IsBundlePresent)
            throw UniGetUiAiTools.MissingBundle();

        UniGetUiSessionManager session;
        try
        {
            session = _sessionFactory(service)
                      ?? throw new InvalidOperationException("Session factory returned null.");
        }
        catch (AgentException)
        {
            throw;
        }
        catch (Exception)
        {
            throw UniGetUiAiTools.SessionFailed();
        }

        using (session)
        {
            UniGetUiSessionResult ready;
            try
            {
                ready = await session.EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (AgentException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw UniGetUiAiTools.Cancelled();
            }
            catch (Exception)
            {
                throw UniGetUiAiTools.SessionFailed();
            }
            if (!ready.Ready)
                throw UniGetUiAiTools.SessionFailed();

            try
            {
                return await operation(service, ready).ConfigureAwait(false);
            }
            catch (AgentException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw UniGetUiAiTools.Cancelled();
            }
            catch (Exception)
            {
                // Deliberately discard raw output/exception text; only a stable tool error is exposed.
                throw UniGetUiAiTools.ReadFailed();
            }
        }
    }
}
