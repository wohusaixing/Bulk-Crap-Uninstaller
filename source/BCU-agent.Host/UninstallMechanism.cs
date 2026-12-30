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
    WindowsFeature,
    StoreApp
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
    private static readonly HashSet<UninstallerType> SupportedDirectExecutableKinds = new()
    {
        UninstallerType.InnoSetup,
        UninstallerType.Nsis,
        UninstallerType.InstallShield,
        UninstallerType.Unknown
    };

    /// <summary>
    /// Generic command hosts/interpreters are never legitimate targets for an unattended direct
    /// uninstaller invocation. This complements the kind/path checks; it is not the only check.
    /// </summary>
    private static readonly HashSet<string> UnsafeDirectExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe",
        "rundll32.exe", "regsvr32.exe", "reg.exe", "regedit.exe", "explorer.exe", "msiexec.exe",
        "sdbinst.exe", "dism.exe", "wsl.exe", "bash.exe", "certutil.exe", "netsh.exe", "sc.exe",
        "installutil.exe", "python.exe", "pythonw.exe", "node.exe", "java.exe", "javaw.exe"
    };

    private static readonly Regex SdbUninstallRegex = new(
        @"^\s*(?:""[^""\r\n]+\\sdbinst\.exe""|[A-Za-z]:\\[^""\r\n]*\\sdbinst\.exe|sdbinst(?:\.exe)?)\s+-u\s+(?:""(?<quoted>[A-Za-z]:\\[^""\r\n]+\.sdb)""|(?<bare>[A-Za-z]:\\[^\s""\r\n]+\.sdb))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FeatureNameRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public const string StoreAppApiMarker = "Windows.Management.Deployment.PackageManager.RemovePackageAsync";

    // UWP/MSIX PackageFullName with an empty resource-id segment:
    // <Name>_<Major.Minor.Build.Revision>_<Arch>__<13-char PublisherId>.
    // The uninstall string is never parsed or executed for StoreApp entries.
    private static readonly Regex StoreAppFullNameRegex = new(
        @"^(?<name>[A-Za-z0-9][A-Za-z0-9.\-]{0,63})_(?<version>[0-9]+(?:\.[0-9]+){3})_(?<arch>neutral|x86|x64|arm|arm64)__(?<publisher>[a-z0-9]{13})$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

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

    public static bool TrySelect(ApplicationUninstallerEntry entry, out UninstallMechanism? mechanism, out string reason, string? windowsDirectoryOverrideForTests = null, ISignatureVerifier? signatureVerifier = null)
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

        if (SupportedDirectExecutableKinds.Contains(entry.UninstallerKind))
        {
            var raw = entry.UninstallerFullFilename;
            var windowsRoot = Path.GetFullPath(windowsDirectoryOverrideForTests ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (!TryValidateDirectExecutablePath(raw, windowsRoot, out var full, out reason))
                return false;
            var signature = (signatureVerifier ?? new AuthenticodeVerifier()).Inspect(full!);
            if (signature.Status == "invalid")
            {
                reason = "direct uninstaller has invalid signature evidence";
                return false;
            }
            // Deliberately no arguments from UninstallString/QuietUninstallString. Those strings are
            // untrusted registry text and may contain shell syntax. The vendor UI remains available.
            mechanism = new UninstallMechanism(UninstallMechanismKind.DirectExecutable, full!, Array.Empty<string>(), null, signature.Status, signature.SignerSubject);
            return true;
        }

        if (entry.UninstallerKind == UninstallerType.StoreApp)
        {
            if (!TryValidateStoreAppEntry(entry, out var fullName, out reason, windowsDirectoryOverrideForTests))
                return false;
            mechanism = new UninstallMechanism(
                UninstallMechanismKind.StoreApp,
                StoreAppApiMarker,
                Array.Empty<string>(),
                null,
                "windows-api-in-process",
                "Windows PackageManager.RemovePackageAsync",
                fullName,
                false);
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

    /// <summary>Strictly validates the upstream StoreApp Comment field as a package full name.</summary>
    public static bool TryParseStoreAppFullName(string? fullName, out string? normalized, out string reason)
    {
        normalized = null;
        reason = string.Empty;
        if (string.IsNullOrEmpty(fullName) || fullName.Length > 200)
        {
            reason = "StoreApp package full name is missing or too long";
            return false;
        }
        var match = StoreAppFullNameRegex.Match(fullName);
        if (!match.Success)
        {
            reason = "StoreApp package full name must match <Name>_<a.b.c.d>_<arch>__<13-char publisher id> with safe characters";
            return false;
        }
        normalized = fullName;
        return true;
    }

    /// <summary>
    /// StoreApp entries are identified only from the upstream Comment package full name. The
    /// upstream helper/powershell uninstall strings are ignored. Core/protected packages and
    /// packages installed below the Windows directory are refused here even if upstream flags
    /// are absent.
    /// </summary>
    public static bool TryValidateStoreAppEntry(ApplicationUninstallerEntry entry, out string? fullName, out string reason, string? windowsDirectoryOverrideForTests = null)
    {
        fullName = null;
        if (entry.UninstallerKind != UninstallerType.StoreApp)
        {
            reason = "entry is not a StoreApp record";
            return false;
        }
        if (entry.IsProtected || entry.SystemComponent || entry.IsUpdate)
        {
            reason = "protected, system or update StoreApp packages are not removable by this host";
            return false;
        }
        if (!TryParseStoreAppFullName(entry.Comment, out var normalized, out reason))
            return false;
        // Upstream writes the package Name (before the first underscore) into RatingId.
        var expectedName = normalized![..normalized.IndexOf('_')];
        if (!string.IsNullOrEmpty(entry.RatingId) && !string.Equals(entry.RatingId, expectedName, StringComparison.OrdinalIgnoreCase))
        {
            reason = "StoreApp rating id does not match the package full name identity";
            return false;
        }
        var windowsRoot = Path.GetFullPath(windowsDirectoryOverrideForTests ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(entry.InstallLocation))
        {
            reason = "StoreApp install location is missing; a protected package cannot be identified safely";
            return false;
        }
        string installLocation;
        try { installLocation = Path.GetFullPath(entry.InstallLocation).TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "StoreApp install location is not a valid path";
            return false;
        }
        if (string.Equals(installLocation, windowsRoot, StringComparison.OrdinalIgnoreCase)
            || installLocation.StartsWith(windowsRoot + "\\", StringComparison.OrdinalIgnoreCase))
        {
            reason = "StoreApp installed under the Windows directory is treated as a protected system package";
            return false;
        }
        fullName = normalized;
        return true;
    }

    /// <summary>
    /// Accepts only a drive-rooted existing .exe outside the Windows installation tree, with no
    /// UNC/device/alternate-stream form and no generic interpreter/command-host filename.
    /// Callers must still open/lock the file and revalidate identity before execution.
    /// </summary>
    public static bool TryValidateDirectExecutablePath(string? raw, string windowsDirectory, out string? fullPath, out string reason)
    {
        fullPath = null;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 4096 || raw.IndexOfAny(new[] { '\r', '\n', '\0', '"', '*', '?' }) >= 0)
        {
            reason = "direct uninstaller path is missing or contains invalid characters";
            return false;
        }
        if (raw.Length < 4 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':' || raw[2] != '\\')
        {
            reason = "direct uninstaller path must be a drive-rooted absolute path (no UNC, device or relative paths)";
            return false;
        }
        if (raw.IndexOf(':', 2) >= 0)
        {
            reason = "direct uninstaller path contains an alternate-stream or unsupported colon";
            return false;
        }
        string full;
        try { full = Path.GetFullPath(raw); }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            reason = "direct uninstaller path is invalid";
            return false;
        }
        if (!string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "direct uninstaller path is not an .exe";
            return false;
        }
        var fileName = Path.GetFileName(full);
        if (UnsafeDirectExecutableNames.Contains(fileName))
        {
            reason = "generic command hosts, interpreters and unrelated system tools are not allowed as direct uninstallers";
            return false;
        }
        var normalizedWindows = Path.GetFullPath(windowsDirectory).TrimEnd('\\');
        if (string.Equals(full.TrimEnd('\\'), normalizedWindows, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(normalizedWindows + "\\", StringComparison.OrdinalIgnoreCase))
        {
            reason = "direct uninstaller executable must not be inside the Windows installation directory";
            return false;
        }
        if (!File.Exists(full))
        {
            reason = "direct uninstaller file does not exist";
            return false;
        }
        fullPath = full;
        return true;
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
