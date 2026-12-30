/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using UninstallTools;
using System.Text.RegularExpressions;

namespace BCU_agent.Host;

public enum UninstallMechanismKind
{
    WindowsInstaller,
    DirectExecutable,
    SdbInst,
    WindowsFeature
}

/// <summary>
/// The only uninstall invocations the host knows how to construct. No member of this type is
/// deserialized from a plan or accepted from a command line.
/// </summary>
public sealed record UninstallMechanism(
    UninstallMechanismKind Kind,
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    Guid? ProductCode,
    string SignatureStatus,
    string? SignerSubject,
    string? TargetIdentifier = null,
    bool MayRequireRestart = false);

public static class UninstallMechanismSelector
{
    private static readonly Regex SdbUninstallRegex = new(
        @"^\s*(?:""[^""\r\n]+\\sdbinst\.exe""|[A-Za-z]:\\[^""\r\n]*\\sdbinst\.exe|sdbinst(?:\.exe)?)\s+-u\s+(?:""(?<quoted>[A-Za-z]:\\[^""\r\n]+\.sdb)""|(?<bare>[A-Za-z]:\\[^\s""\r\n]+\.sdb))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FeatureNameRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Conservative allow-list of well-known optional Windows client features. The upstream
    /// WindowsFeatureFactory does not mark core features as protected, so relying on IsProtected
    /// alone would allow disabling .NET, the installed search stack or the printing foundation.
    /// Core/unknown feature names remain unsupported; the list can grow only with explicit review.
    /// </summary>
    private static readonly HashSet<string> SupportedOptionalWindowsFeatures = new(StringComparer.OrdinalIgnoreCase)
    {
        "Printing-XPSServices-Features",
        "WorkFolders-Client",
        "WCF-Services45",
        "WCF-TCP-PortSharing45",
        "MediaPlayback",
        "WindowsMediaPlayer",
        "SmbDirect",
        "Printing-PrintToPDFServices-Features",
        "MSRDC-Infrastructure",
        "Printing-Foundation-InternetPrinting-Client",
        "TelnetClient",
        "TFTP",
        "Simple-TCPIP",
        "SNMP",
        "Microsoft-Windows-Subsystem-Linux",
        "VirtualMachinePlatform",
        "Containers-DisposableClientVM",
        "Microsoft-Hyper-V",
        "Microsoft-Hyper-V-All",
        "Microsoft-Hyper-V-Management-Clients",
        "Microsoft-Hyper-V-Management-PowerShell"
    };

    public static bool TrySelect(ApplicationUninstallerEntry entry, out UninstallMechanism? mechanism, out string reason, string? windowsDirectoryOverrideForTests = null)
    {
        mechanism = null;
        reason = string.Empty;
        if (entry.IsProtected || entry.SystemComponent)
        {
            reason = "protected or system component";
            return false;
        }
        if (entry.IsUpdate)
        {
            reason = "updates are outside the first release";
            return false;
        }
        if (!entry.UninstallPossible)
        {
            reason = "no uninstall mechanism is registered";
            return false;
        }

        if (entry.UninstallerKind == UninstallerType.Msiexec && entry.BundleProviderKey != Guid.Empty)
        {
            var code = entry.BundleProviderKey;
            mechanism = new UninstallMechanism(
                UninstallMechanismKind.WindowsInstaller,
                "msiexec.exe",
                new[] { "/x" + code.ToString("B"), "/norestart" },
                code,
                "system-tool-verified-at-launch",
                "Microsoft Windows Installer");
            return true;
        }

        if (entry.UninstallerKind is UninstallerType.InnoSetup or UninstallerType.Nsis)
        {
            var raw = entry.UninstallerFullFilename;
            if (string.IsNullOrWhiteSpace(raw) || raw.IndexOfAny(new[] { '\r', '\n', '\0', '"' }) >= 0
                || !Path.IsPathFullyQualified(raw)
                || !string.Equals(Path.GetExtension(raw), ".exe", StringComparison.OrdinalIgnoreCase))
            {
                reason = "direct uninstaller path is not an absolute .exe";
                return false;
            }
            var full = Path.GetFullPath(raw);
            if (!File.Exists(full))
            {
                reason = "direct uninstaller file does not exist";
                return false;
            }
            var signature = new AuthenticodeVerifier().Inspect(full);
            if (signature.Status == "invalid")
            {
                reason = "direct uninstaller has invalid signature evidence";
                return false;
            }
            // Deliberately no arguments from UninstallString/QuietUninstallString. Those strings are
            // untrusted registry text and may contain shell syntax. The vendor UI remains available.
            mechanism = new UninstallMechanism(UninstallMechanismKind.DirectExecutable, full, Array.Empty<string>(), null, signature.Status, signature.SignerSubject);
            return true;
        }

        if (entry.UninstallerKind == UninstallerType.SdbInst)
        {
            if (!TryParseSdbInstaller(entry.UninstallString, out var sdbPath, out reason))
                return false;
            var windowsRoot = Path.GetFullPath(windowsDirectoryOverrideForTests ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (!TryValidateSdbPath(sdbPath!, windowsRoot, out var fullSdb, out reason))
                return false;
            mechanism = new UninstallMechanism(
                UninstallMechanismKind.SdbInst,
                "sdbinst.exe",
                new[] { "-u", fullSdb! },
                null,
                "system-tool-verified-at-launch",
                "Microsoft Windows Compatibility Database Installer",
                fullSdb,
                false);
            return true;
        }

        if (entry.UninstallerKind == UninstallerType.WindowsFeature)
        {
            const string prefix = "WindowsFeature_";
            var rating = entry.RatingId;
            if (string.IsNullOrEmpty(rating) || !rating.StartsWith(prefix, StringComparison.Ordinal))
            {
                reason = "WindowsFeature entry has no stable rating-id feature identifier";
                return false;
            }
            var feature = rating[prefix.Length..];
            if (!FeatureNameRegex.IsMatch(feature))
            {
                reason = "Windows feature identifier has invalid characters or length";
                return false;
            }
            if (!SupportedOptionalWindowsFeatures.Contains(feature))
            {
                reason = "Windows feature is not in the conservative optional-feature allow-list; core/unknown features remain unsupported";
                return false;
            }
            mechanism = new UninstallMechanism(
                UninstallMechanismKind.WindowsFeature,
                "dism.exe",
                new[] { "/Quiet", "/NoRestart", "/Online", "/Disable-Feature", "/FeatureName:" + feature },
                null,
                "system-tool-verified-at-launch",
                "Microsoft Deployment Image Servicing and Management",
                feature,
                true);
            return true;
        }

        reason = $"uninstaller kind {entry.UninstallerKind} is not enabled in the trusted host";
        return false;
    }

    /// <summary>Strictly extracts the .sdb target from the upstream-style uninstall string. The executable text is never executed.</summary>
    public static bool TryParseSdbInstaller(string? uninstallString, out string? sdbPath, out string reason)
    {
        sdbPath = null;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(uninstallString) || uninstallString.Length > 2048)
        {
            reason = "SdbInst uninstall string is missing or too long";
            return false;
        }
        var match = SdbUninstallRegex.Match(uninstallString);
        if (!match.Success)
        {
            reason = "SdbInst uninstall string is not the supported exact '-u <absolute .sdb>' form";
            return false;
        }
        sdbPath = (match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value).Trim();
        reason = string.Empty;
        return true;
    }

    public static bool TryValidateSdbPath(string candidate, string windowsDirectory, out string? fullPath, out string reason)
    {
        fullPath = null;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOfAny(new[] { '\r', '\n', '\0', '"' }) >= 0
            || !Path.IsPathFullyQualified(candidate)
            || !string.Equals(Path.GetExtension(candidate), ".sdb", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Sdb target is not an absolute .sdb path";
            return false;
        }
        string full;
        string windowsRoot;
        try
        {
            full = Path.GetFullPath(candidate);
            windowsRoot = Path.GetFullPath(windowsDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "Sdb target path is invalid";
            return false;
        }
        if (!PathSafety.IsWithin(full, windowsRoot))
        {
            reason = "Sdb target is outside the protected Windows directory";
            return false;
        }
        try
        {
            PathSafety.EnsureNoReparse(full, finalMustExist: true);
        }
        catch (HostSecurityException)
        {
            reason = "Sdb target is missing, is a reparse point, or has an unsafe path component";
            return false;
        }
        if (!File.Exists(full))
        {
            reason = "Sdb target file does not exist";
            return false;
        }
        fullPath = full;
        return true;
    }

    public static bool IsSupportedOptionalFeature(string featureName) =>
        FeatureNameRegex.IsMatch(featureName) && SupportedOptionalWindowsFeatures.Contains(featureName);
}
