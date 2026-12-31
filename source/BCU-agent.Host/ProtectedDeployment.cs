/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Principal;
using System.Security.AccessControl;
using BCU_agent;

namespace BCU_agent.Host;

public static class HostPaths
{
    public static string InstallRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BCU Agent", "host");
    public static string DataRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BCU Agent");
    public static string AuditDirectory => Path.Combine(DataRoot, "audit");
    public static string AuditFile => Path.Combine(AuditDirectory, "host-events.jsonl");
    public static string ActiveLockFile => Path.Combine(DataRoot, "host.lock");
    public static string StagingRoot => Path.Combine(DataRoot, "staging");
    public static string QuarantineRoot => Path.Combine(DataRoot, "quarantine");
    public static string RegistryQuarantineRoot => Path.Combine(DataRoot, "registry-quarantine");
}

public static class PathSafety
{
    /// <summary>Checks every existing directory segment plus the final file for reparse points.</summary>
    public static void EnsureNoReparse(string fullPath, bool finalMustExist = true)
    {
        if (!Path.IsPathFullyQualified(fullPath))
            throw new HostSecurityException("UNTRUSTED_PATH", "A fully qualified path is required.");
        var normalized = Path.GetFullPath(fullPath);
        var root = Path.GetPathRoot(normalized)!;
        var current = root;
        foreach (var segment in normalized[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) && !File.Exists(current))
                continue;
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new HostSecurityException("REPARSE_POINT", "A reparse point is not allowed in this path: " + current);
        }
        if (finalMustExist && !File.Exists(normalized) && !Directory.Exists(normalized))
            throw new HostSecurityException("PATH_MISSING", "The required path does not exist.");
    }

    public static bool IsWithin(string path, string directory)
    {
        var child = Path.GetFullPath(path).TrimEnd('\\', '/');
        var parent = Path.GetFullPath(directory).TrimEnd('\\', '/');
        return child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Verifies the deployment trust root instead of trusting a spelling like "Program Files".
/// Production never falls back to the repository output directory.
/// </summary>
public static class HostRuntimeGuard
{
    public static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    public static void VerifyInstalledHost(bool requireElevated = true)
    {
        if (!OperatingSystem.IsWindows())
            throw new HostSecurityException("UNSUPPORTED_OS", "The protected host is Windows-only.");
        var identity = WindowsIdentity.GetCurrent();
        var isAdmin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        if (requireElevated && !isAdmin)
            throw new HostSecurityException("NOT_ELEVATED", "The host must be started through UAC with an administrator token.");
        var processPath = Environment.ProcessPath ?? throw new HostSecurityException("SELF_PATH_UNKNOWN", "Cannot determine the running host executable.");
        var full = Path.GetFullPath(processPath);
        if (!PathSafety.IsWithin(full, HostPaths.InstallRoot) || !File.Exists(full))
            throw new HostSecurityException("UNTRUSTED_HOST_LOCATION", "The executing host is not inside the administrator-protected installation root.");
        PathSafety.EnsureNoReparse(full);
        EnsureOnlyTrustedWriters(full);
        EnsureOnlyTrustedWriters(HostPaths.DataRoot);
        if (!Directory.Exists(HostPaths.AuditDirectory))
            throw new HostSecurityException("AUDIT_NOT_PROVISIONED", "The administrator-provisioned audit directory is missing.");
        var signature = new AuthenticodeVerifier().Inspect(full);
        if (signature.Status != "valid")
            throw new HostSecurityException("HOST_NOT_SIGNED", "The protected host executable does not have a valid Authenticode signature.");
    }

    public static FileStream AcquireSingleInstanceLock()
    {
        try
        {
            return new FileStream(HostPaths.ActiveLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            throw new HostSecurityException("HOST_BUSY", "Another protected action host is running, or its lock file is unavailable: " + ex.Message);
        }
    }

    /// <summary>
    /// Rejects a DACL that grants write-like rights to anyone other than SYSTEM, Administrators,
    /// TrustedInstaller, or the inherited CREATOR OWNER placeholder. Read/execute for Users is fine.
    /// </summary>
    public static void EnsureOnlyTrustedWriters(string path)
    {
        FileSystemSecurity security;
        if (Directory.Exists(path))
            security = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        else if (File.Exists(path))
            security = new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        else
            throw new HostSecurityException("PATH_MISSING", "A protected path is missing.");

        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (!IsTrustedPrincipal(owner))
            throw new HostSecurityException("UNTRUSTED_OWNER", "A protected path is not owned by SYSTEM, Administrators, or TrustedInstaller.");

        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || !IsWriteLikeRights(rule.FileSystemRights))
                continue;
            var sid = rule.IdentityReference as SecurityIdentifier;
            if (IsTrustedPrincipal(sid) || sid?.Equals(new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null)) == true)
                continue;
            var inheritedOnly = rule.IsInherited && rule.PropagationFlags.HasFlag(System.Security.AccessControl.PropagationFlags.InheritOnly);
            if (inheritedOnly && Directory.Exists(path))
                continue;
            throw new HostSecurityException("UNTRUSTED_ACL", "A protected path permits a non-administrator to modify it: " + sid);
        }
    }

    /// <summary>
    /// Classifies file-system rights using only atomic write-like bits. Read/execute and
    /// Synchronize are not write-like; Modify/FullControl are detected through their atomic bits.
    /// </summary>
    public static bool IsWriteLikeRights(FileSystemRights rights)
    {
        const FileSystemRights writeLike = FileSystemRights.WriteData | FileSystemRights.AppendData
            | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership
            | FileSystemRights.Write;
        return (rights & writeLike) != 0;
    }

    private static bool IsTrustedPrincipal(SecurityIdentifier? sid)
    {
        if (sid == null)
            return false;
        return sid.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))
               || sid.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))
               || sid.Equals(TrustedInstaller);
    }
}
