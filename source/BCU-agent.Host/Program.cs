/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;
using BCU_agent.Shared;

namespace BCU_agent.Host;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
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
            if (args.Length == 1 && args[0] == "host-audit")
                return ExportAudit(HostAuditExporter.DefaultLimit);
            if (args.Length == 3 && args[0] == "host-audit" && args[1] == "--limit"
                && int.TryParse(args[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var auditLimit)
                && auditLimit is >= 1 and <= HostAuditExporter.MaximumLimit)
                return ExportAudit(auditLimit);
            if (args.Length == 1 && args[0] == "list-backups")
            {
                var quarantine = new FileQuarantineEngine();
                var registryQuarantine = new RegistryQuarantineEngine();
                var view = new HostBackupService(quarantine, registryQuarantine).BuildListView();
                ShowReviewSummary("Backup list exported", $"{view.Backups.Count} backup record(s); {view.Backups.Count(x => x.Restorable)} restorable; {view.UnreadableRecords} unreadable. This display copy is not authorization.");
                return 0;
            }
            if (args.Length == 3 && args[0] == "restore-backup" && args[1] == "--id"
                && Guid.TryParseExact(args[2], "N", out var backupId) && backupId != Guid.Empty)
            {
                var audit = new FileHostAudit();
                var quarantine = new FileQuarantineEngine();
                var registryQuarantine = new RegistryQuarantineEngine();
                var backupService = new HostBackupService(quarantine, registryQuarantine);
                var report = backupService.Restore(backupId, new WinFormsApprovalUi(), audit);
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                try { backupService.BuildListView(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { projectionWarning = (projectionWarning ?? string.Empty) + " Backup list projection could not be refreshed."; }
                ShowResult(report, projectionWarning);
                return ExitCode(report);
            }
            if (args.Length == 3 && args[0] == "uninstall" && args[1] == "--app-id")
            {
                var quarantine = new FileQuarantineEngine();
                var registryQuarantine = new RegistryQuarantineEngine();
                var audit = new FileHostAudit();
                var host = new ProtectedHost(
                    new HostFreshScanner(),
                    new WindowsUninstallLauncher(),
                    new WinFormsApprovalUi(),
                    audit,
                    residualScanner: new UpstreamResidualScanner(quarantine, registryQuarantine),
                    cleanupReviewUi: new WinFormsCleanupReviewUi(),
                    quarantine: quarantine,
                    registry: registryQuarantine);
                var report = host.UninstallAsync(args[2]).GetAwaiter().GetResult();
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                ShowResult(report, projectionWarning);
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
                var audit = new FileHostAudit();
                var host = new ProtectedHost(new HostFreshScanner(), new WindowsUninstallLauncher(), new ProtectedInstallerAcquirer(), new WindowsInstallerLauncher(), new WinFormsApprovalUi(), audit);
                var report = host.InstallFileAsync(args[2], args[4], expected).GetAwaiter().GetResult();
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                ShowResult(report, projectionWarning);
                return ExitCode(report);
            }
            if ((args.Length == 5 || (args.Length == 7 && args[5] == "--source")) && args[0] == "install-winget" && args[1] == "--id" && args[3] == "--version")
            {
                var audit = new FileHostAudit();
                var host = new WingetInstallHost(new HostFreshScanner(), new WingetCliGateway(), new WinFormsApprovalUi(), audit);
                var source = args.Length == 7 ? args[6] : "winget";
                var report = host.InstallAsync(args[2], args[4], source).GetAwaiter().GetResult();
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                ShowResult(report, projectionWarning);
                return ExitCode(report);
            }
            if ((args.Length == 5 || (args.Length == 7 && args[5] == "--version")) && args[0] == "uninstall-winget" && args[1] == "--id" && args[3] == "--source")
            {
                var audit = new FileHostAudit();
                var host = new WingetUninstallHost(new HostFreshScanner(), new WingetCliGateway(), new WinFormsApprovalUi(), audit);
                var requestedVersion = args.Length == 7 ? args[6] : null;
                var report = host.UninstallAsync(args[2], args[4], requestedVersion).GetAwaiter().GetResult();
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                ShowResult(report, projectionWarning);
                return ExitCode(report);
            }
            if (args.Length == 7 && args[0] == "upgrade-winget" && args[1] == "--id" && args[3] == "--source" && args[5] == "--version")
            {
                var audit = new FileHostAudit();
                var host = new WingetUpgradeHost(new HostFreshScanner(), new WingetCliGateway(), new WinFormsApprovalUi(), audit);
                var report = host.UpgradeAsync(args[2], args[4], args[6]).GetAwaiter().GetResult();
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                ShowResult(report, projectionWarning);
                return ExitCode(report);
            }
            if (args.Length == 9 && args[0] == "upgrade-github" && args[1] == "--app-id" && args[3] == "--repo" && args[5] == "--tag" && args[7] == "--asset")
            {
                var audit = new FileHostAudit();
                var host = new GitHubUpgradeHost(new HostFreshScanner(), new GitHubReleaseGateway(), new ProtectedInstallerAcquirer(), new WindowsInstallerLauncher(), new HostInstallerRevalidator(), new WinFormsApprovalUi(), audit);
                var report = host.UpgradeAsync(args[2], args[4], args[6], args[8]).GetAwaiter().GetResult();
                var projectionWarning = WriteProjection(report, audit, startedAtUtc);
                ShowResult(report, projectionWarning);
                return ExitCode(report);
            }
            ShowFatal("Usage: bcu-agent-host uninstall --app-id <app-id> | install --url <https-url> --source <github|vendor> [--sha256 <64hex>] | install-winget --id <exact-id> --version <exact-version> [--source <registered-source>] | uninstall-winget --id <exact-id> --source <registered-source> [--version <installed-version>] | upgrade-winget --id <exact-id> --source <registered-source> --version <exact-target-version> | upgrade-github --app-id <app-id> --repo <owner/repo> --tag <exact-tag> --asset <exact-asset.msi|exe> | host-audit [--limit 1..500] | list-backups | restore-backup --id <32hex>. No raw commands or arbitrary arguments are accepted.");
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

    private static int ExportAudit(int limit)
    {
        var audit = new FileHostAudit();
        var view = HostAuditExporter.Export(audit, limit);
        ShowReviewSummary("Audit view exported", $"{view.Events.Count} event(s); truncated={view.Truncated}; unreadable lines={view.UnreadableLines}. This local display copy is not the authoritative audit.");
        return 0;
    }

    private static void ShowReviewSummary(string title, string message)
    {
        try
        {
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.SystemAware);
            System.Windows.Forms.MessageBox.Show(message, "BCU protected host — " + title, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
        }
        catch
        {
            // A display-only summary failure never causes a fallback write/restore.
        }
    }

    private static int ExitCode(HostReport report)
    {
        if (report.Cleanup?.Status is CleanupSessionStatus.Partial or CleanupSessionStatus.Failed or CleanupSessionStatus.Rejected)
            return 8;
        return report.Status == HostFinalStatus.Verified ? 0 : report.Status == HostFinalStatus.Unverified ? 8 : 5;
    }

    private static string? WriteProjection(HostReport report, FileHostAudit audit, DateTimeOffset startedAtUtc)
    {
        try
        {
            HostResultProjection.TryWrite(new HostResultStore(), report, audit, startedAtUtc, out var warning);
            return warning;
        }
        catch (Exception)
        {
            return "The display-only result projection could not be written. The protected audit and action result are unchanged.";
        }
    }

    private static void ShowResult(HostReport report, string? projectionWarning = null)
    {
        var text = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        if (!string.IsNullOrWhiteSpace(projectionWarning))
            text += Environment.NewLine + Environment.NewLine + "PROJECTION WARNING: " + projectionWarning;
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
