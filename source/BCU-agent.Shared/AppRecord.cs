/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Klocman.Tools;
using UninstallTools;

namespace BCU_agent;

/// <summary>
/// A JSON-stable projection of an ApplicationUninstallerEntry. It contains only what is needed
/// to display an application, re-identify it after a fresh scan, and reconstruct a scan target.
/// </summary>
public sealed class AppRecord
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? DisplayVersion { get; init; }
    public string? Publisher { get; init; }
    public string? Comment { get; init; }
    public string? AboutUrl { get; init; }
    public string? InstallLocation { get; init; }
    public string? InstallSource { get; init; }
    public string? InstallDate { get; init; }
    public long EstimatedSizeKb { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public string? UninstallerKind { get; init; }
    public string? UninstallerLocation { get; init; }
    public string? UninstallerFullFilename { get; init; }
    public string? Is64Bit { get; init; }
    public bool IsProtected { get; init; }
    public bool IsRegistered { get; init; }
    public bool IsOrphaned { get; init; }
    public bool IsUpdate { get; init; }
    public bool IsValid { get; init; }
    public bool IsWebBrowser { get; init; }
    public bool SystemComponent { get; init; }
    public string? RegistryKeyName { get; init; }
    public string? RegistryPath { get; init; }
    public string? ParentKeyName { get; init; }
    public string? BundleProviderKey { get; init; }
    public bool QuietUninstallPossible { get; init; }
    public bool UninstallPossible { get; init; }

    public static AppRecord FromEntry(ApplicationUninstallerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new AppRecord
        {
            Id = AppIdentity.Create(entry),
            DisplayName = entry.DisplayName ?? string.Empty,
            DisplayVersion = entry.DisplayVersion,
            Publisher = entry.Publisher,
            Comment = entry.Comment,
            AboutUrl = entry.AboutUrl,
            InstallLocation = entry.InstallLocation,
            InstallSource = entry.InstallSource,
            InstallDate = entry.InstallDate == default
                ? null
                : entry.InstallDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EstimatedSizeKb = entry.EstimatedSize.GetKbSize(),
            UninstallString = entry.UninstallString,
            QuietUninstallString = entry.QuietUninstallString,
            UninstallerKind = entry.UninstallerKind.ToString(),
            UninstallerLocation = entry.UninstallerLocation,
            UninstallerFullFilename = entry.UninstallerFullFilename,
            Is64Bit = entry.Is64Bit.ToString(),
            IsProtected = entry.IsProtected,
            IsRegistered = entry.IsRegistered,
            IsOrphaned = entry.IsOrphaned,
            IsUpdate = entry.IsUpdate,
            IsValid = entry.IsValid,
            IsWebBrowser = entry.IsWebBrowser,
            SystemComponent = entry.SystemComponent,
            RegistryKeyName = entry.RegistryKeyName,
            RegistryPath = entry.RegistryPath,
            ParentKeyName = entry.ParentKeyName,
            BundleProviderKey = entry.BundleProviderKey == Guid.Empty ? null : entry.BundleProviderKey.ToString(),
            QuietUninstallPossible = entry.QuietUninstallPossible,
            UninstallPossible = entry.UninstallPossible
        };
    }

    /// <summary>
    /// Revalidates that the entry currently discovered by BCU is the same target the user planned.
    /// A matching display name alone is never sufficient.
    /// </summary>
    public bool FingerprintEquals(AppRecord current)
    {
        return string.Equals(Id, current.Id, StringComparison.Ordinal)
               && Same(DisplayName, current.DisplayName)
               && Same(DisplayVersion, current.DisplayVersion)
               && Same(InstallLocation, current.InstallLocation, pathLike: true)
               && Same(UninstallString, current.UninstallString, pathLike: true)
               && Same(QuietUninstallString, current.QuietUninstallString, pathLike: true)
               && Same(RegistryPath, current.RegistryPath)
               && Same(RegistryKeyName, current.RegistryKeyName)
               && Same(UninstallerKind, current.UninstallerKind)
               && Same(BundleProviderKey, current.BundleProviderKey);
    }

    private static bool Same(string? left, string? right, bool pathLike = false)
    {
        if (pathLike)
        {
            left = NormalizePath(left);
            right = NormalizePath(right);
        }
        else
        {
            left = left?.Trim();
            right = right?.Trim();
        }

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return path.Trim().TrimEnd('\\', '/');
    }
}

public static class AppIdentity
{
    /// <summary>
    /// Creates a deterministic, non-reversible local identifier. Registry-backed applications use
    /// their registry identity; directory-detected applications include version and uninstall string
    /// so a plan created for one build does not silently apply to another.
    /// </summary>
    public static string Create(ApplicationUninstallerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var hasRegistryIdentity = !string.IsNullOrWhiteSpace(entry.RegistryPath)
                                  || !string.IsNullOrWhiteSpace(entry.RegistryKeyName)
                                  || entry.BundleProviderKey != Guid.Empty;

        var canonical = hasRegistryIdentity
            ? string.Join('\u001f',
                "registered",
                AppRecord.NormalizePath(entry.RegistryPath)?.ToLowerInvariant(),
                entry.RegistryKeyName?.Trim().ToLowerInvariant(),
                entry.BundleProviderKey == Guid.Empty ? null : entry.BundleProviderKey.ToString("N"))
            : string.Join('\u001f',
                "detected",
                entry.UninstallerKind.ToString(),
                AppRecord.NormalizePath(entry.InstallLocation)?.ToLowerInvariant(),
                AppRecord.NormalizePath(entry.UninstallString)?.ToLowerInvariant(),
                entry.DisplayName?.Trim().ToLowerInvariant(),
                entry.DisplayVersion?.Trim().ToLowerInvariant());

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "app-" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }
}
