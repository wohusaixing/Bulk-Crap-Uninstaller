/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Runtime.InteropServices;
using BCU_agent;
using Windows.Foundation;
using Windows.Management.Deployment;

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
        if (mechanism.Kind == UninstallMechanismKind.StoreApp)
            return await RemoveStoreAppAsync(mechanism, cancellationToken).ConfigureAwait(false);
        string executable;
        if (mechanism.Kind == UninstallMechanismKind.WindowsInstaller)
        {
            executable = ResolveMicrosoftSystemTool("msiexec.exe");
        }
        else if (mechanism.Kind == UninstallMechanismKind.SdbInst)
        {
            executable = ResolveMicrosoftSystemTool("sdbinst.exe");
            ValidateSdbMechanism(mechanism);
        }
        else if (mechanism.Kind == UninstallMechanismKind.WindowsFeature)
        {
            executable = ResolveMicrosoftSystemTool("dism.exe");
            ValidateFeatureMechanism(mechanism);
        }
        else if (mechanism.Kind == UninstallMechanismKind.DirectExecutable)
        {
            var windowsRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!UninstallMechanismSelector.TryValidateDirectExecutablePath(mechanism.ExecutablePath, windowsRoot, out var validated, out var invalidReason)
                || !string.Equals(validated, mechanism.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                throw new HostSecurityException("UNTRUSTED_PATH", "Direct uninstaller failed protected path validation: " + invalidReason);
            if (mechanism.Arguments.Count != 0)
                throw new HostSecurityException("UNEXPECTED_ARGUMENTS", "Direct-executable uninstallers are invoked with an empty argument vector.");
            executable = validated!;
            PathSafety.EnsureNoReparse(executable);
            var signature = new AuthenticodeVerifier().Inspect(executable);
            if (signature.Status == "invalid")
                throw new HostSecurityException("INVALID_SIGNATURE", "Direct uninstaller signature is invalid.");
            if (signature.Status != mechanism.SignatureStatus)
                throw new HostSecurityException("SIGNATURE_CHANGED", "Direct uninstaller signature changed since confirmation.");
        }
        else
        {
            throw new HostSecurityException("UNSUPPORTED_MECHANISM", "The stored uninstall mechanism kind is not supported.");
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

    /// <summary>
    /// Removes exactly one MSIX/UWP package for the current user through the in-process Windows
    /// deployment API. No PowerShell, StoreAppHelper executable, shell or package-managed command
    /// string is launched. The caller still verifies the result with fresh BCU discovery.
    /// </summary>
    private async Task<ChildProcessResult> RemoveStoreAppAsync(UninstallMechanism mechanism, CancellationToken cancellationToken)
    {
        if (mechanism.Arguments.Count != 0 || mechanism.ProductCode != null
            || !string.Equals(mechanism.ExecutablePath, UninstallMechanismSelector.StoreAppApiMarker, StringComparison.Ordinal)
            || !string.Equals(mechanism.SignatureStatus, "windows-api-in-process", StringComparison.Ordinal))
            throw new HostSecurityException("INVALID_STOREAPP_MECHANISM", "The StoreApp mechanism is not the fixed host-constructed PackageManager call.");
        if (!UninstallMechanismSelector.TryParseStoreAppFullName(mechanism.TargetIdentifier, out var fullName, out var invalid)
            || !string.Equals(fullName, mechanism.TargetIdentifier, StringComparison.Ordinal))
            throw new HostSecurityException("INVALID_STOREAPP_PACKAGE", "The StoreApp package full name is invalid: " + invalid);

        PackageManager manager;
        IAsyncOperationWithProgress<DeploymentResult, DeploymentProgress> operation;
        try
        {
            manager = new PackageManager();
            operation = manager.RemovePackageAsync(fullName);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new ChildProcessResult(null, false, "Windows PackageManager could not start removal: " + ex.GetType().Name);
        }

        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        operation.Completed += (_, _) => completed.TrySetResult(true);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        try
        {
            var delay = Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token);
            var winner = await Task.WhenAny(completed.Task, delay).ConfigureAwait(false);
            if (winner != completed.Task)
            {
                var reason = cancellationToken.IsCancellationRequested
                    ? "Cancellation was requested while Windows PackageManager was removing the package; the operation may still complete."
                    : $"Windows PackageManager was still removing the package after {_timeout}; the operation may still complete.";
                return new ChildProcessResult(null, true, reason);
            }
        }
        catch (OperationCanceledException)
        {
            return new ChildProcessResult(null, true, "Timed out waiting for Windows PackageManager removal; the operation may still complete.");
        }

        try
        {
            switch (operation.Status)
            {
                case AsyncStatus.Completed:
                    return new ChildProcessResult(0, false, "Windows PackageManager RemovePackageAsync reported Completed for the exact package. Fresh inventory verification follows.");
                case AsyncStatus.Error:
                    var result = operation.GetResults();
                    var text = string.IsNullOrWhiteSpace(result?.ErrorText) ? "" : " " + result.ErrorText;
                    var hresult = unchecked((int)operation.ErrorCode.HResult);
                    return new ChildProcessResult(hresult, false, "Windows PackageManager removal reported Error (" + hresult + ")." + text);
                case AsyncStatus.Canceled:
                    return new ChildProcessResult(null, true, "Windows PackageManager reported Canceled; removal is not verified.");
                default:
                    return new ChildProcessResult(null, true, "Windows PackageManager returned an unknown asynchronous status; removal is not verified.");
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new ChildProcessResult(null, true, "Windows PackageManager result could not be read: " + ex.GetType().Name + ". Removal is not verified.");
        }
    }

    private static string ResolveMicrosoftSystemTool(string fileName)
    {
        var executable = Path.Combine(Environment.SystemDirectory, fileName);
        PathSafety.EnsureNoReparse(executable);
        var signature = new AuthenticodeVerifier().Inspect(executable);
        if (signature.Status != "valid" || signature.SignerSubject?.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) != true)
            throw new HostSecurityException("UNTRUSTED_SYSTEM_TOOL", "System " + fileName + " failed the protected path and Microsoft signature checks.");
        return executable;
    }

    private static void ValidateSdbMechanism(UninstallMechanism mechanism)
    {
        if (mechanism.Arguments.Count != 2 || mechanism.Arguments[0] != "-u"
            || string.IsNullOrEmpty(mechanism.TargetIdentifier)
            || !string.Equals(mechanism.Arguments[1], mechanism.TargetIdentifier, StringComparison.OrdinalIgnoreCase))
            throw new HostSecurityException("INVALID_SDB_MECHANISM", "The SdbInst mechanism is not the fixed host-constructed form.");
        var windowsRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!UninstallMechanismSelector.TryValidateSdbPath(mechanism.TargetIdentifier, windowsRoot, out var full, out var reason)
            || !string.Equals(full, mechanism.TargetIdentifier, StringComparison.OrdinalIgnoreCase))
            throw new HostSecurityException("SDB_TARGET_CHANGED", "The SDB target is no longer valid: " + reason);
    }

    private static void ValidateFeatureMechanism(UninstallMechanism mechanism)
    {
        var feature = mechanism.TargetIdentifier;
        if (string.IsNullOrEmpty(feature) || !UninstallMechanismSelector.IsSupportedOptionalFeature(feature))
            throw new HostSecurityException("UNSUPPORTED_WINDOWS_FEATURE", "The Windows feature is not in the reviewed optional-feature allow-list.");
        var expected = new[] { "/Quiet", "/NoRestart", "/Online", "/Disable-Feature", "/FeatureName:" + feature };
        if (!mechanism.Arguments.SequenceEqual(expected, StringComparer.Ordinal))
            throw new HostSecurityException("INVALID_FEATURE_MECHANISM", "The Windows feature mechanism is not the fixed host-constructed form.");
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
