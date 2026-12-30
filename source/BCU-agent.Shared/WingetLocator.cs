/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Text;

namespace BCU_agent;

public interface IWingetLocator
{
    /// <summary>
    /// Returns an absolute, verified executable path. Implementations must not search PATH or the
    /// current working directory.
    /// </summary>
    string ResolveExecutable();
}

/// <summary>
/// Resolves Winget from the App Installer package's protected installation directory and verifies
/// its Microsoft Authenticode signature. The only allowed override is an explicit
/// BCU_AGENT_WINGET_PATH whose file must still have a valid Microsoft signature.
/// </summary>
public sealed class TrustedWingetLocator : IWingetLocator
{
    private readonly ISignatureVerifier _signatures;
    private readonly Func<string?> _packageLocationResolver;
    private readonly string _trustedRoot;

    public TrustedWingetLocator(ISignatureVerifier? signatures = null, Func<string?>? packageLocationResolver = null, string? trustedRoot = null)
    {
        _signatures = signatures ?? new AuthenticodeVerifier();
        _packageLocationResolver = packageLocationResolver ?? ResolvePackageInstallLocation;
        _trustedRoot = Path.GetFullPath(trustedRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"));
    }

    public string ResolveExecutable()
    {
        var explicitPath = Environment.GetEnvironmentVariable("BCU_AGENT_WINGET_PATH");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var fullExplicit = Path.GetFullPath(explicitPath);
            VerifyMicrosoftWinget(fullExplicit, requireProtectedRoot: false);
            return fullExplicit;
        }

        var packageLocation = _packageLocationResolver();
        if (string.IsNullOrWhiteSpace(packageLocation))
            throw new AgentException("WINGET_UNAVAILABLE", "The Microsoft.DesktopAppInstaller package location could not be resolved. Winget will not be searched through PATH or the current directory.", ExitCodes.VerificationFailed);
        var candidate = Path.GetFullPath(Path.Combine(packageLocation.Trim(), "winget.exe"));
        VerifyMicrosoftWinget(candidate, requireProtectedRoot: true);
        return candidate;
    }

    private void VerifyMicrosoftWinget(string candidate, bool requireProtectedRoot)
    {
        var rootWithSeparator = _trustedRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (requireProtectedRoot && !candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            throw new AgentException("WINGET_UNAVAILABLE", "The resolved Winget path is outside the protected WindowsApps directory.", ExitCodes.VerificationFailed);
        if (!string.Equals(Path.GetFileName(candidate), "winget.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
            throw new AgentException("WINGET_UNAVAILABLE", "Winget executable was not found at the resolved trusted location.", ExitCodes.VerificationFailed);
        var evidence = _signatures.Inspect(candidate);
        if (evidence.Status != "valid" || string.IsNullOrWhiteSpace(evidence.SignerSubject)
            || !evidence.SignerSubject.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase))
            throw new AgentException("WINGET_UNAVAILABLE", "The resolved winget.exe does not have a valid Microsoft Authenticode signature. Set BCU_AGENT_WINGET_PATH to an explicitly trusted signed winget.exe if needed.", ExitCodes.VerificationFailed);
    }

    /// <summary>
    /// Uses the protected Windows PowerShell binary and a fixed system module path. This avoids
    /// PATH/cwd/PowerShell-profile shadowing; only the returned package location is read.
    /// </summary>
    private static string? ResolvePackageInstallLocation()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var powerShell = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powerShell))
            return null;
        var info = new ProcessStartInfo
        {
            FileName = powerShell,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(powerShell)!,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("$p = Get-AppxPackage -Name 'Microsoft.DesktopAppInstaller' | Select-Object -First 1; if ($null -ne $p) { [Console]::Out.Write($p.InstallLocation) }");
        info.Environment["PSModulePath"] = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "Modules");
        try
        {
            using var process = Process.Start(info);
            if (process == null)
                return null;
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            var location = stdoutTask.GetAwaiter().GetResult().Trim();
            _ = stderrTask.GetAwaiter().GetResult();
            return process.ExitCode == 0 ? location : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
