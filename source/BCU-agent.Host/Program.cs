/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent.Host;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        FileStream? hostLock = null;
        try
        {
            HostRuntimeGuard.VerifyInstalledHost();
            hostLock = HostRuntimeGuard.AcquireSingleInstanceLock();
        }
        catch (HostSecurityException ex)
        {
            ShowFatal(ex.Code + ": " + ex.Message);
            return 10;
        }
        catch (Exception)
        {
            ShowFatal("HOST_UNVERIFIED: The protected host could not establish its trust boundary.");
            return 10;
        }

        try
        {
            if (args.Length == 3 && args[0] == "uninstall" && args[1] == "--app-id")
            {
                var quarantine = new FileQuarantineEngine();
                var registryQuarantine = new RegistryQuarantineEngine();
                var host = new ProtectedHost(
                    new HostFreshScanner(),
                    new WindowsUninstallLauncher(),
                    new WinFormsApprovalUi(),
                    new FileHostAudit(),
                    residualScanner: new UpstreamResidualScanner(quarantine, registryQuarantine),
                    cleanupReviewUi: new WinFormsCleanupReviewUi(),
                    quarantine: quarantine,
                    registry: registryQuarantine);
                var report = host.UninstallAsync(args[2]).GetAwaiter().GetResult();
                ShowResult(report);
                return ExitCode(report);
            }
            if (args.Length >= 5 && args[0] == "install" && args[1] == "--url" && args[3] == "--source")
            {
                string? expected = null;
                if (args.Length == 7 && args[5] == "--sha256") expected = args[6];
                else if (args.Length != 5)
                {
                    ShowFatal("Usage: bcu-agent-host install --url <https-url> --source <github|vendor> [--sha256 <64hex>].");
                    return 2;
                }
                var host = new ProtectedHost(new HostFreshScanner(), new WindowsUninstallLauncher(), new ProtectedInstallerAcquirer(), new WindowsInstallerLauncher(), new WinFormsApprovalUi(), new FileHostAudit());
                var report = host.InstallFileAsync(args[2], args[4], expected).GetAwaiter().GetResult();
                ShowResult(report);
                return ExitCode(report);
            }
            if ((args.Length == 5 || (args.Length == 7 && args[5] == "--source")) && args[0] == "install-winget" && args[1] == "--id" && args[3] == "--version")
            {
                var host = new WingetInstallHost(new HostFreshScanner(), new WingetCliGateway(), new WinFormsApprovalUi(), new FileHostAudit());
                var source = args.Length == 7 ? args[6] : "winget";
                var report = host.InstallAsync(args[2], args[4], source).GetAwaiter().GetResult();
                ShowResult(report);
                return ExitCode(report);
            }
            ShowFatal("Usage: bcu-agent-host uninstall --app-id <app-id> | install --url <https-url> --source <github|vendor> [--sha256 <64hex>] | install-winget --id <exact-id> --version <exact-version> [--source <registered-source>]. No raw commands or arbitrary arguments are accepted.");
            return 2;
        }
        catch (Exception)
        {
            ShowFatal("HOST_ERROR: The host stopped unexpectedly. Check the protected audit; do not retry blindly.");
            return 13;
        }
        finally
        {
            hostLock.Dispose();
        }
    }

    private static void ShowFatal(string message)
    {
        try
        {
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.SystemAware);
            System.Windows.Forms.MessageBox.Show(message, "BCU protected host — stopped", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
        }
        catch
        {
            // No interactive desktop: never continue an action because the UI failed.
        }
    }

    private static int ExitCode(HostReport report)
    {
        if (report.Cleanup?.Status is CleanupSessionStatus.Partial or CleanupSessionStatus.Failed or CleanupSessionStatus.Rejected)
            return 8;
        return report.Status == HostFinalStatus.Verified ? 0 : report.Status == HostFinalStatus.Unverified ? 8 : 5;
    }

    private static void ShowResult(HostReport report)
    {
        var text = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        try
        {
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.SystemAware);
            System.Windows.Forms.MessageBox.Show(text, "BCU protected host — " + report.Status, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
        }
        catch
        {
            // Result is already in the protected audit.
        }
    }
}
