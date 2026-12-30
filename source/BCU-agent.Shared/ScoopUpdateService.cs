/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent;

public enum ScoopUpdateStatus
{
    UpToDate,
    UpdateAvailable,
    Unknown
}

/// <summary>
/// Read-only evidence from local Scoop metadata. Paths and versions are returned for display;
/// no command is run, nothing is written, and no upgrade is prepared or started.
/// </summary>
public sealed record ScoopUpdateResult
{
    public ScoopUpdateStatus Status { get; init; }
    public string? Reason { get; init; }
    public string? AppName { get; init; }
    public string? ScoopRoot { get; init; }
    public string? Bucket { get; init; }
    public string? InstalledVersion { get; init; }
    public string? AvailableVersion { get; init; }
    public string? InstalledManifestPath { get; init; }
    public string? AvailableManifestPath { get; init; }
}

/// <summary>
/// Conservatively checks locally installed Scoop apps against their bucket manifests.
/// The mapping is derived only from an absolute InstallLocation under &lt;root&gt;\apps\&lt;app&gt;;
/// display names are never used to guess an app or bucket. Any missing, ambiguous or conflicting
/// metadata produces Unknown instead of a guessed comparison.
/// </summary>
public sealed class ScoopUpdateService
{
    private const long MaxMetadataBytes = 8 * 1024 * 1024;
    private const long MaxVersionFileBytes = 4096;

    public string? Root { get; }
    public string? RootUnavailableReason { get; }

    public ScoopUpdateService(string? scoopRootOverride = null)
    {
        if (scoopRootOverride != null)
        {
            if (string.IsNullOrWhiteSpace(scoopRootOverride))
            {
                RootUnavailableReason = "Configured Scoop root is empty.";
                return;
            }
            if (!TryNormalizeRoot(scoopRootOverride, out var normalized))
            {
                RootUnavailableReason = "Configured Scoop root is not an absolute directory path.";
                return;
            }
            Root = normalized;
            return;
        }

        var scoopEnvironment = Environment.GetEnvironmentVariable("SCOOP");
        if (!string.IsNullOrWhiteSpace(scoopEnvironment))
        {
            if (!TryNormalizeRoot(scoopEnvironment, out var normalized))
            {
                RootUnavailableReason = "SCOOP is set but is not an absolute directory path.";
                return;
            }
            Root = normalized;
            return;
        }

        var userProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrWhiteSpace(userProfile) || !TryNormalizeRoot(userProfile, out var profileRoot))
        {
            RootUnavailableReason = "Scoop root is unavailable: SCOOP and USERPROFILE are not usable.";
            return;
        }
        Root = Path.Combine(profileRoot, "scoop");
    }

    public bool TryMapApp(AppRecord app, out string? appName, out string reason)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (Root == null)
        {
            appName = null;
            reason = RootUnavailableReason ?? "Scoop root is unavailable.";
            return false;
        }
        return TryMapInstallLocation(Root, app.InstallLocation, out appName, out reason);
    }

    /// <summary>
    /// Maps only an absolute install location below &lt;scoopRoot&gt;\apps\&lt;single app segment&gt;.
    /// This is a lexical mapping check; it does not require the directory to exist.
    /// </summary>
    public static bool TryMapInstallLocation(string scoopRoot, string? installLocation, out string? appName, out string reason)
    {
        appName = null;
        if (string.IsNullOrWhiteSpace(scoopRoot) || !TryNormalizeRoot(scoopRoot, out var root))
        {
            reason = "Scoop root is unavailable.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(installLocation))
        {
            reason = "The application has no recorded install location; Scoop app mapping cannot be inferred from its name.";
            return false;
        }
        var rawLocation = installLocation.Trim();
        if (!Path.IsPathFullyQualified(rawLocation))
        {
            reason = "The application install location is not an absolute path.";
            return false;
        }

        string fullLocation;
        try
        {
            fullLocation = Path.GetFullPath(rawLocation);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "The application install location is not a valid path.";
            return false;
        }

        var appsRoot = Path.Combine(root, "apps");
        var prefix = appsRoot + Path.DirectorySeparatorChar;
        if (!fullLocation.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            reason = "The application install location is not under <Scoop root>\\apps\\<app>; no mapping is guessed from the display name.";
            return false;
        }
        var remainder = fullLocation[prefix.Length..];
        if (remainder.Length == 0)
        {
            reason = "The application install location does not identify a single app directory.";
            return false;
        }
        var separatorIndex = remainder.IndexOfAny(new[] { '\\', '/' });
        var candidate = separatorIndex >= 0 ? remainder[..separatorIndex] : remainder;
        if (!IsSafeSegment(candidate, 128))
        {
            reason = "The Scoop app directory name is not a single safe path segment.";
            return false;
        }
        appName = candidate;
        reason = "Install location maps to Scoop app '" + candidate + "'.";
        return true;
    }

    public ScoopUpdateResult Check(AppRecord app)
    {
        ArgumentNullException.ThrowIfNull(app);
        string? appName = null;
        string? bucket = null;
        string? installedVersion = null;
        string? availableVersion = null;
        string? installedMetadataPath = null;
        string? availableManifestPath = null;

        ScoopUpdateResult Unknown(string reason) => new()
        {
            Status = ScoopUpdateStatus.Unknown,
            Reason = reason,
            AppName = appName,
            ScoopRoot = Root,
            Bucket = bucket,
            InstalledVersion = installedVersion,
            AvailableVersion = availableVersion,
            InstalledManifestPath = installedMetadataPath,
            AvailableManifestPath = availableManifestPath
        };

        if (Root == null)
            return Unknown(RootUnavailableReason ?? "Scoop root is unavailable.");
        if (!TryMapApp(app, out appName, out var mappingReason))
            return Unknown(mappingReason);
        if (!Directory.Exists(Root))
            return Unknown("Scoop root directory does not exist.");

        try
        {
            var currentDirectory = Path.Combine(Root, "apps", appName!, "current");
            var manifestPath = Path.Combine(currentDirectory, "manifest.json");
            var installMetadataPath = Path.Combine(currentDirectory, "install.json");
            var plainVersionPath = Path.Combine(currentDirectory, "version");

            string? manifestVersion = null;
            if (File.Exists(manifestPath))
            {
                if (!TryReadVersionProperty(manifestPath, MaxMetadataBytes, "current manifest.json", required: true, out manifestVersion, out var error))
                    return Unknown(error);
                if (!GitHubReleaseVersion.TryCompare(manifestVersion, manifestVersion, out _))
                    return Unknown("Installed version from current manifest.json is not a supported comparable version.");
                installedVersion = manifestVersion;
                installedMetadataPath = manifestPath;
            }

            string? installVersion = null;
            string? bucketHint = null;
            if (File.Exists(installMetadataPath))
            {
                if (!TryReadInstallMetadata(installMetadataPath, out bucketHint, out installVersion, out var error))
                    return Unknown(error);
                if (installedMetadataPath == null)
                    installedMetadataPath = installMetadataPath;
            }

            string? plainVersion = null;
            if (File.Exists(plainVersionPath))
            {
                if (!TryReadPlainVersion(plainVersionPath, out plainVersion, out var error))
                    return Unknown(error);
                if (installedMetadataPath == null)
                    installedMetadataPath = plainVersionPath;
            }

            var candidates = new List<(string Source, string Value)>();
            if (manifestVersion != null) candidates.Add(("current manifest.json", manifestVersion));
            if (installVersion != null) candidates.Add(("install.json", installVersion));
            if (plainVersion != null) candidates.Add(("current version file", plainVersion));
            if (candidates.Count == 0)
                return Unknown("Installed Scoop version metadata is missing: neither manifest.json nor a supported version fallback was found.");
            foreach (var candidate in candidates)
            {
                if (!GitHubReleaseVersion.TryCompare(candidate.Value, candidate.Value, out _))
                    return Unknown("Installed version from " + candidate.Source + " is not a supported comparable version.");
            }
            var distinctInstalled = candidates
                .Select(x => x.Value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (distinctInstalled.Count != 1)
            {
                installedVersion = null;
                return Unknown("Installed Scoop version metadata sources disagree: " + string.Join(", ", candidates.Select(x => x.Source + "=" + x.Value)) + ".");
            }
            installedVersion = distinctInstalled[0];

            if (!TryFindAvailableManifest(Root, appName!, bucketHint, out var resolvedBucket, out availableManifestPath, out var bucketError))
            {
                bucket = bucketHint;
                return Unknown(bucketError);
            }
            bucket = resolvedBucket;

            if (!TryReadVersionProperty(availableManifestPath!, MaxMetadataBytes, "bucket manifest", required: true, out availableVersion, out var availableError))
                return Unknown(availableError);
            if (!GitHubReleaseVersion.TryCompare(installedVersion, availableVersion, out var comparison))
                return Unknown("Installed version '" + installedVersion + "' and bucket version '" + availableVersion + "' cannot be reliably compared.");

            var status = comparison < 0 ? ScoopUpdateStatus.UpdateAvailable : ScoopUpdateStatus.UpToDate;
            var reason = status == ScoopUpdateStatus.UpdateAvailable
                ? "Bucket '" + bucket + "' reports version " + availableVersion + ", newer than installed version " + installedVersion + "."
                : "Installed version " + installedVersion + " is equal to or newer than bucket '" + bucket + "' version " + availableVersion + ".";
            return new ScoopUpdateResult
            {
                Status = status,
                Reason = reason,
                AppName = appName,
                ScoopRoot = Root,
                Bucket = bucket,
                InstalledVersion = installedVersion,
                AvailableVersion = availableVersion,
                InstalledManifestPath = installedMetadataPath,
                AvailableManifestPath = availableManifestPath
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            return Unknown("Unable to read local Scoop metadata: " + ex.GetType().Name + ".");
        }
    }

    private static bool TryFindAvailableManifest(string root, string appName, string? bucketHint, out string? bucket, out string? availablePath, out string error)
    {
        bucket = null;
        availablePath = null;
        var bucketsRoot = Path.Combine(root, "buckets");
        if (bucketHint != null)
        {
            var hintedPath = Path.Combine(bucketsRoot, bucketHint, "bucket", appName + ".json");
            if (!File.Exists(hintedPath))
            {
                error = "The recorded bucket '" + bucketHint + "' has no manifest for Scoop app '" + appName + "'.";
                return false;
            }
            bucket = bucketHint;
            availablePath = hintedPath;
            error = string.Empty;
            return true;
        }

        if (!Directory.Exists(bucketsRoot))
        {
            error = "No Scoop buckets directory was found under the Scoop root.";
            return false;
        }

        var candidates = new List<(string Bucket, string Path)>();
        try
        {
            foreach (var bucketDirectory in Directory.EnumerateDirectories(bucketsRoot))
            {
                var name = Path.GetFileName(bucketDirectory);
                if (!IsSafeSegment(name, 64))
                    continue;
                var manifestDirectory = Path.Combine(bucketDirectory, "bucket");
                if (!Directory.Exists(manifestDirectory))
                    continue;
                var candidate = Path.Combine(manifestDirectory, appName + ".json");
                if (File.Exists(candidate))
                    candidates.Add((name, candidate));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            error = "Unable to enumerate local Scoop buckets: " + ex.GetType().Name + ".";
            return false;
        }

        if (candidates.Count == 0)
        {
            error = "No bucket manifest was found for Scoop app '" + appName + "'.";
            return false;
        }
        if (candidates.Count > 1)
        {
            error = "Multiple Scoop buckets contain a manifest for '" + appName + "' (" + string.Join(", ", candidates.Select(x => x.Bucket)) + "); the bucket is ambiguous and is not guessed.";
            return false;
        }
        bucket = candidates[0].Bucket;
        availablePath = candidates[0].Path;
        error = string.Empty;
        return true;
    }

    private static bool TryReadVersionProperty(string path, long maxBytes, string label, bool required, out string? version, out string error)
    {
        version = null;
        if (!TryLoadJsonText(path, maxBytes, label, out var json, out error))
            return false;
        try
        {
            using var document = JsonDocument.Parse(json!);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Local " + label + " is not a JSON object.";
                return false;
            }
            if (!root.TryGetProperty("version", out var property))
            {
                if (required)
                {
                    error = "Local " + label + " has no top-level version string.";
                    return false;
                }
                error = string.Empty;
                return true;
            }
            if (property.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.GetString()))
            {
                error = "Local " + label + " has an empty or non-string version.";
                return false;
            }
            version = property.GetString()!.Trim();
            error = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            error = "Local " + label + " is not valid JSON.";
            return false;
        }
    }

    private static bool TryReadInstallMetadata(string path, out string? bucket, out string? version, out string error)
    {
        bucket = null;
        version = null;
        if (!TryLoadJsonText(path, MaxMetadataBytes, "current install.json", out var json, out error))
            return false;
        try
        {
            using var document = JsonDocument.Parse(json!);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Local current install.json is not a JSON object.";
                return false;
            }
            if (root.TryGetProperty("bucket", out var bucketProperty) && bucketProperty.ValueKind != JsonValueKind.Null)
            {
                if (bucketProperty.ValueKind != JsonValueKind.String)
                {
                    error = "Local current install.json has a non-string bucket.";
                    return false;
                }
                var rawBucket = bucketProperty.GetString();
                if (string.IsNullOrWhiteSpace(rawBucket) || !IsSafeSegment(rawBucket.Trim(), 64))
                {
                    error = "Local current install.json has an invalid bucket name.";
                    return false;
                }
                bucket = rawBucket.Trim();
            }
            if (root.TryGetProperty("version", out var versionProperty) && versionProperty.ValueKind != JsonValueKind.Null)
            {
                if (versionProperty.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(versionProperty.GetString()))
                {
                    error = "Local current install.json has an empty or non-string version.";
                    return false;
                }
                version = versionProperty.GetString()!.Trim();
            }
            error = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            error = "Local current install.json is not valid JSON.";
            return false;
        }
    }

    private static bool TryReadPlainVersion(string path, out string? version, out string error)
    {
        version = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                error = "Local current version file is missing.";
                return false;
            }
            if (info.Length > MaxVersionFileBytes)
            {
                error = "Local current version file is too large.";
                return false;
            }
            var text = File.ReadAllText(path).Trim();
            if (text.Length == 0)
            {
                error = "Local current version file is empty.";
                return false;
            }
            version = text;
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            error = "Local current version file could not be read: " + ex.GetType().Name + ".";
            return false;
        }
    }

    private static bool TryLoadJsonText(string path, long maxBytes, string label, out string? json, out string error)
    {
        json = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                error = "Local " + label + " is missing.";
                return false;
            }
            if (info.Length > maxBytes)
            {
                error = "Local " + label + " exceeds the safe metadata size limit.";
                return false;
            }
            json = File.ReadAllText(path);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            error = "Local " + label + " could not be read: " + ex.GetType().Name + ".";
            return false;
        }
    }

    private static bool TryNormalizeRoot(string raw, out string normalized)
    {
        normalized = string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || !Path.IsPathFullyQualified(trimmed))
            return false;
        try
        {
            var full = Path.GetFullPath(trimmed);
            normalized = Path.TrimEndingDirectorySeparator(full);
            return normalized.Length > 0;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsSafeSegment(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || value.EndsWith('.'))
            return false;
        var first = value[0];
        if (!char.IsAsciiLetterOrDigit(first))
            return false;
        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '.' && c != '_' && c != '-')
                return false;
        }
        return true;
    }
}
