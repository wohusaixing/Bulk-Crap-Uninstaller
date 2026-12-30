/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using BCU_agent;

namespace BCU_agent.Host;

public sealed class HostFreshScanner : IHostScanner
{
    public FreshScanResult ScanFresh()
    {
        var entries = new BcuSoftwareScanner().Scan();
        return new FreshScanResult(entries, CurrentProcess.IsElevated());
    }
}

public sealed class WindowsUninstallLauncher : IUninstallLauncher
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(30);
    private readonly TimeSpan _timeout;

    public WindowsUninstallLauncher(TimeSpan? timeout = null) => _timeout = timeout ?? DefaultTimeout;

    public async Task<ChildProcessResult> LaunchAsync(UninstallMechanism mechanism, CancellationToken cancellationToken)
    {
        string executable;
        if (mechanism.Kind == UninstallMechanismKind.WindowsInstaller)
        {
            executable = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            PathSafety.EnsureNoReparse(executable);
            var systemSignature = new AuthenticodeVerifier().Inspect(executable);
            if (systemSignature.Status != "valid" || systemSignature.SignerSubject?.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) != true)
                throw new HostSecurityException("UNTRUSTED_SYSTEM_TOOL", "System msiexec.exe failed the protected path and Microsoft signature checks.");
        }
        else
        {
            executable = mechanism.ExecutablePath;
            if (!Path.IsPathFullyQualified(executable))
                throw new HostSecurityException("UNTRUSTED_PATH", "Direct uninstaller path is not absolute.");
            PathSafety.EnsureNoReparse(executable);
            var signature = new AuthenticodeVerifier().Inspect(executable);
            if (signature.Status == "invalid")
                throw new HostSecurityException("INVALID_SIGNATURE", "Direct uninstaller signature is invalid.");
            if (signature.Status != mechanism.SignatureStatus)
                throw new HostSecurityException("SIGNATURE_CHANGED", "Direct uninstaller signature changed since confirmation.");
        }

        // Keep a read-only handle open without write/delete sharing so the approved executable
        // cannot be replaced before CreateProcess opens it.
        await using var locked = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        var start = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            ErrorDialog = false
        };
        foreach (var argument in mechanism.Arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                return new ChildProcessResult(null, false, "Process.Start returned false.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new ChildProcessResult(null, false, "Could not start the approved uninstaller: " + ex.GetType().Name);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new ChildProcessResult(null, true, cancellationToken.IsCancellationRequested
                ? "Cancellation was requested while the process was running; it was not killed."
                : $"The process was still running after {_timeout}; it was not killed.");
        }
        return new ChildProcessResult(process.ExitCode, false, "Observed process exit code " + process.ExitCode + ".");
    }
}

public sealed class WindowsInstallerLauncher : IInstallLauncher
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(60);
    private readonly TimeSpan _timeout;
    public WindowsInstallerLauncher(TimeSpan? timeout = null) => _timeout = timeout ?? DefaultTimeout;

    public async Task<ChildProcessResult> LaunchAsync(AcquiredInstaller installer, CancellationToken cancellationToken)
    {
        PathSafety.EnsureNoReparse(installer.ProtectedPath);
        if (!PathSafety.IsWithin(installer.ProtectedPath, HostPaths.StagingRoot))
            throw new HostSecurityException("UNTRUSTED_STAGING_PATH", "The installer is not inside the protected staging directory.");
        string executable;
        string[] arguments;
        if (string.Equals(Path.GetExtension(installer.ProtectedPath), ".msi", StringComparison.OrdinalIgnoreCase))
        {
            executable = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            PathSafety.EnsureNoReparse(executable);
            var systemSignature = new AuthenticodeVerifier().Inspect(executable);
            if (systemSignature.Status != "valid" || systemSignature.SignerSubject?.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) != true)
                throw new HostSecurityException("UNTRUSTED_SYSTEM_TOOL", "System msiexec.exe failed the protected path and Microsoft signature checks.");
            arguments = new[] { "/i", installer.ProtectedPath, "/norestart" };
        }
        else
        {
            executable = installer.ProtectedPath;
            arguments = Array.Empty<string>();
        }
        await using var locked = new FileStream(installer.ProtectedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var start = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            WorkingDirectory = string.Equals(Path.GetExtension(installer.ProtectedPath), ".msi", StringComparison.OrdinalIgnoreCase)
                ? Environment.SystemDirectory
                : Path.GetDirectoryName(installer.ProtectedPath)!,
            ErrorDialog = false
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                return new ChildProcessResult(null, false, "Process.Start returned false.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new ChildProcessResult(null, false, "Could not start the verified installer: " + ex.GetType().Name);
        }
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        try { await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            return new ChildProcessResult(null, true, cancellationToken.IsCancellationRequested
                ? "Cancellation was requested while the installer was running; it was not killed."
                : $"The installer was still running after {_timeout}; it was not killed.");
        }
        return new ChildProcessResult(process.ExitCode, false, "Observed installer exit code " + process.ExitCode + ".");
    }
}
