/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using UninstallTools;

namespace BCU_agent.Host;

public enum UninstallMechanismKind
{
    WindowsInstaller,
    DirectExecutable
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
    string? SignerSubject);

public static class UninstallMechanismSelector
{
    public static bool TrySelect(ApplicationUninstallerEntry entry, out UninstallMechanism? mechanism, out string reason)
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

        reason = $"uninstaller kind {entry.UninstallerKind} is not enabled in the trusted host";
        return false;
    }
}
