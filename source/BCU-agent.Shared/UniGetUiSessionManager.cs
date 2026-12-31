/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;

namespace BCU_agent;

public interface IUniGetUiProcessHandle : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    void StopOwnedProcess();
}

public sealed record UniGetUiSessionResult(
    bool Ready,
    bool StartedByUs,
    bool ReusedExternal,
    string StatusText,
    string Version,
    string? Error);

/// <summary>
/// Manages the bundled official UniGetUI headless process. An already-running user session is
/// reused and never stopped. Only a process started by this manager is ever terminated, and only
/// through its own handle/process tree; no other UniGetUI instance is touched.
/// </summary>
public sealed class UniGetUiSessionManager : IDisposable
{
    private readonly UniGetUiService _service;
    private readonly Func<ProcessStartInfo, IUniGetUiProcessHandle> _processStarter;
    private readonly int _startupAttempts;
    private readonly TimeSpan _pollDelay;
    private readonly object _gate = new();
    private IUniGetUiProcessHandle? _ownedProcess;
    private bool _disposed;

    public UniGetUiSessionManager(
        UniGetUiService service,
        Func<ProcessStartInfo, IUniGetUiProcessHandle>? processStarter = null,
        int startupAttempts = 40,
        TimeSpan? pollDelay = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _processStarter = processStarter ?? StartSystemProcess;
        _startupAttempts = Math.Max(1, startupAttempts);
        _pollDelay = pollDelay ?? TimeSpan.FromMilliseconds(500);
    }

    public bool IsBundlePresent => _service.IsBundlePresent;
    public bool HasOwnedProcess
    {
        get
        {
            lock (_gate) return _ownedProcess != null && !_ownedProcess.HasExited;
        }
    }
    public string BackendDirectory => _service.BundleDirectory;

    public async Task<UniGetUiSessionResult> EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return SessionFail("UniGetUI 会话管理器已释放。");
        if (!_service.IsBundlePresent)
        {
            return SessionFail(
                "未找到内置 UniGetUI 聚合后端（unigetui\\uniget.exe 与 unigetui\\UniGetUI.exe）；不会运行 PATH 上的其他程序，也不会自动联网下载。");
        }

        bool ownsRunningProcess;
        lock (_gate)
        {
            ownsRunningProcess = _ownedProcess != null && !_ownedProcess.HasExited;
        }
        var existing = await TryStatusAsync(cancellationToken).ConfigureAwait(false);
        if (existing != null && existing.Running)
        {
            if (IsDisposed) return SessionFail("UniGetUI 会话管理器已释放。");
            return ownsRunningProcess
                ? new UniGetUiSessionResult(true, true, false,
                    "已连接到本次工具启动的内置 UniGetUI 后端（退出对话框时会结束本次自启的进程）。",
                    existing.Version, null)
                : new UniGetUiSessionResult(true, false, true,
                    "已连接到现有的 UniGetUI 后端会话（退出时不会关闭它）。", existing.Version, null);
        }

        // Retire a previous own process that has exited or no longer serves status. If Dispose
        // already detached it, StopOwnedProcess is a no-op and must not touch another instance.
        StopOwnedProcess();
        if (IsDisposed)
            return SessionFail("UniGetUI 会话管理器已释放。");
        cancellationToken.ThrowIfCancellationRequested();

        IUniGetUiProcessHandle? started;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _service.GuiExecutablePath,
                WorkingDirectory = _service.BundleDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--headless");
            started = _processStarter(psi);
            if (started == null)
                return SessionFail("UniGetUI 后端启动失败：未获得进程句柄。");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return SessionFail("UniGetUI 后端启动失败：" + ex.Message);
        }
        bool disposedDuringStart;
        lock (_gate)
        {
            disposedDuringStart = _disposed;
            if (!disposedDuringStart) _ownedProcess = started;
        }
        if (disposedDuringStart)
        {
            StopHandle(started);
            return SessionFail("UniGetUI 会话管理器在启动期间已释放；本次自启的进程已结束。");
        }

        try
        {
            for (var attempt = 0; attempt < _startupAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (started.HasExited)
                {
                    CleanupStarted(started);
                    return SessionFail("UniGetUI headless 进程启动后提前退出，无法连接后端。");
                }
                var status = await TryStatusAsync(cancellationToken).ConfigureAwait(false);
                if (status != null && status.Running)
                {
                    if (IsDisposed)
                    {
                        CleanupStarted(started);
                        return SessionFail("UniGetUI 会话管理器已释放。");
                    }
                    return new UniGetUiSessionResult(true, true, false,
                        "已启动内置 UniGetUI 后端（官方 headless；退出对话框时会结束本次自启的后端进程）。",
                        status.Version, null);
                }
                if (attempt + 1 < _startupAttempts)
                    await Task.Delay(_pollDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            CleanupStarted(started);
            throw;
        }
        catch (Exception ex)
        {
            CleanupStarted(started);
            return SessionFail("等待 UniGetUI 后端启动时发生错误：" + ex.Message);
        }

        CleanupStarted(started);
        return SessionFail("UniGetUI 后端在限定时间内没有响应，启动失败；未执行任何安装或升级。");
    }

    private async Task<UniGetUiStatusInfo?> TryStatusAsync(CancellationToken cancellationToken)
    {
        var status = await _service.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        return status.Success ? status.Data : null;
    }

    private static UniGetUiSessionResult SessionFail(string reason) =>
        new(false, false, false, reason, string.Empty, reason);

    private bool IsDisposed
    {
        get
        {
            lock (_gate) return _disposed;
        }
    }

    private void CleanupStarted(IUniGetUiProcessHandle started)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_ownedProcess, started)) return;
            _ownedProcess = null;
        }
        StopHandle(started);
    }

    private void StopOwnedProcess()
    {
        IUniGetUiProcessHandle? process;
        lock (_gate)
        {
            process = _ownedProcess;
            _ownedProcess = null;
        }
        StopHandle(process);
    }

    private static void StopHandle(IUniGetUiProcessHandle? process)
    {
        if (process == null) return;
        try
        {
            if (!process.HasExited) process.StopOwnedProcess();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally
        {
            try { process.Dispose(); } catch (InvalidOperationException) { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        StopOwnedProcess();
    }

    private static IUniGetUiProcessHandle StartSystemProcess(ProcessStartInfo psi)
    {
        var process = Process.Start(psi) ?? throw new InvalidOperationException("UniGetUI 进程未能启动。");
        return new SystemProcessHandle(process);
    }

    private sealed class SystemProcessHandle : IUniGetUiProcessHandle
    {
        private readonly Process _process;
        public SystemProcessHandle(Process process) => _process = process;
        public int Id => _process.Id;
        public bool HasExited
        {
            get
            {
                try { return _process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }
        public void StopOwnedProcess()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        }
        public void Dispose() => _process.Dispose();
    }
}
