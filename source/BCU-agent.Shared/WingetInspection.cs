/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.RegularExpressions;

namespace BCU_agent.Shared;

public sealed record WingetSourceInfo(
    string Name,
    string Type,
    string Argument,
    string? Data,
    string? Identifier,
    string? TrustLevel,
    bool IsOfficialMicrosoftStable);

public sealed record WingetInstallerEvidence(
    string Type,
    string Url,
    string? Sha256,
    string? Architecture,
    string? Scope,
    string? Locale);

public sealed record WingetPackageEvidence(
    string Id,
    string Name,
    string Version,
    string Publisher,
    IReadOnlyList<WingetInstallerEvidence> Installers);

/// <summary>Strict parser for Winget's --output-locale en-US show output.</summary>
public static class WingetShowParser
{
    private static readonly Regex Header = new("^Found\\s+.+?\\s+\\[([^\\]]+)\\]\\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Hash = new("^[0-9A-Fa-f]{64}$", RegexOptions.CultureInvariant);

    public static bool TryParse(string output, string expectedId, string expectedVersion, out WingetPackageEvidence? evidence, out string reason)
    {
        evidence = null;
        reason = string.Empty;
        var lines = (output ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string? foundId = null;
        string? name = null;
        string? version = null;
        string? publisher = null;
        var blocks = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var header = Header.Match(line);
            if (header.Success)
            {
                current = null;
                foundId ??= header.Groups[1].Value.Trim();
                if (name == null && line.StartsWith("Found ", StringComparison.Ordinal))
                {
                    var bracket = line.LastIndexOf(" [", StringComparison.Ordinal);
                    if (bracket > 6) name = line[6..bracket].Trim();
                }
                continue;
            }
            if (!char.IsWhiteSpace(line[0]))
            {
                if (line.Equals("Installer:", StringComparison.OrdinalIgnoreCase))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    blocks.Add(current);
                    continue;
                }
                current = null;
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var key = line[..colon].Trim();
                var value = line[(colon + 1)..].Trim();
                if (key.Equals("Version", StringComparison.OrdinalIgnoreCase) && version == null) version = value;
                else if (key.Equals("Publisher", StringComparison.OrdinalIgnoreCase) && publisher == null) publisher = value;
                continue;
            }
            if (current != null)
            {
                var trimmed = line.Trim();
                var colon = trimmed.IndexOf(':');
                if (colon > 0)
                    current[trimmed[..colon].Trim()] = trimmed[(colon + 1)..].Trim();
            }
        }
        if (foundId == null || !foundId.Equals(expectedId, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Winget show did not resolve the exact requested package id.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(version) || !version.Equals(expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Winget show did not return the exact requested version.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(publisher))
        {
            reason = "Winget show is missing package name or publisher.";
            return false;
        }
        if (blocks.Count == 0)
        {
            reason = "Winget show did not expose any installer entries to display.";
            return false;
        }
        var installers = new List<WingetInstallerEvidence>();
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            b.TryGetValue("Installer Type", out var type);
            b.TryGetValue("Installer Url", out var url);
            b.TryGetValue("Installer SHA256", out var sha);
            b.TryGetValue("Installer Architecture", out var arch);
            b.TryGetValue("Installer Scope", out var scope);
            b.TryGetValue("Installer Locale", out var locale);
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(url))
            {
                reason = $"Installer entry {i + 1} is missing its type or URL.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(sha) && !Hash.IsMatch(sha.Trim()))
            {
                reason = $"Installer entry {i + 1} has malformed SHA256 metadata.";
                return false;
            }
            installers.Add(new WingetInstallerEvidence(type.Trim(), url.Trim(), string.IsNullOrWhiteSpace(sha) ? null : sha.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(arch) ? null : arch.Trim(), string.IsNullOrWhiteSpace(scope) ? null : scope.Trim(), string.IsNullOrWhiteSpace(locale) ? null : locale.Trim()));
        }
        evidence = new WingetPackageEvidence(foundId, name, version, publisher, installers);
        return true;
    }
}

/// <summary>Parses the field/value table emitted by winget source list for any registered source.</summary>
public static class WingetSourceParser
{
    private static readonly string[] Keys = { "Trust Level", "Identifier", "Argument", "Priority", "Updated", "Explicit", "Type", "Name", "Data" };

    public static WingetSourceInfo? Parse(string output, string expectedName)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (output ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('-')) continue;
            foreach (var key in Keys)
            {
                if (line.StartsWith(key + " ", StringComparison.OrdinalIgnoreCase))
                {
                    fields[key] = line[(key.Length + 1)..].Trim();
                    break;
                }
            }
        }
        if (!fields.TryGetValue("Name", out var name) || !name.Equals(expectedName, StringComparison.OrdinalIgnoreCase)
            || !fields.TryGetValue("Type", out var type) || string.IsNullOrWhiteSpace(type)
            || !fields.TryGetValue("Argument", out var argument) || string.IsNullOrWhiteSpace(argument))
            return null;
        fields.TryGetValue("Data", out var data);
        fields.TryGetValue("Identifier", out var identifier);
        fields.TryGetValue("Trust Level", out var trust);
        var official = name.Equals("winget", StringComparison.OrdinalIgnoreCase)
                       && type.Equals("Microsoft.PreIndexed.Package", StringComparison.Ordinal)
                       && argument.Equals("https://cdn.winget.microsoft.com/cache", StringComparison.OrdinalIgnoreCase)
                       && string.Equals(data, "Microsoft.Winget.Source_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
                       && string.Equals(identifier, "Microsoft.Winget.Source_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
                       && trust?.Contains("Trusted", StringComparison.OrdinalIgnoreCase) == true
                       && trust?.Contains("StoreOrigin", StringComparison.OrdinalIgnoreCase) == true;
        return new WingetSourceInfo(name, type, argument, NullIfBlank(data), NullIfBlank(identifier), NullIfBlank(trust), official);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Reads registered source names from the official read-only source-list table.</summary>
public static class WingetSourceListParser
{
    private static readonly Regex NamePattern = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> ParseNames(string output)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (output ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var tokens = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3 || !bool.TryParse(tokens[^1], out _))
                continue;
            var name = tokens[0];
            if (NamePattern.IsMatch(name) && seen.Add(name))
                names.Add(name);
        }
        return names;
    }
}

/// <summary>Reads the installed version token from en-US winget list output; never guesses a version.</summary>
public static class WingetInstalledListParser
{
    private static readonly Regex VersionPattern = new("^[0-9A-Za-z][0-9A-Za-z._+~-]{0,99}$", RegexOptions.CultureInvariant);

    public static bool TryParseVersion(string output, string expectedId, out string version, out string reason)
    {
        version = string.Empty;
        reason = string.Empty;
        var matches = new List<string>();
        foreach (var raw in (output ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var tokens = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < tokens.Length; i++)
            {
                if (!tokens[i].Equals(expectedId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (i + 1 >= tokens.Length || !VersionPattern.IsMatch(tokens[i + 1]))
                {
                    reason = "Winget list reported the package id but the installed version token is missing or malformed.";
                    return false;
                }
                matches.Add(tokens[i + 1]);
                break;
            }
        }
        if (matches.Count == 0)
        {
            reason = "Winget list did not report the exact installed package id.";
            return false;
        }
        if (matches.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
        {
            reason = "Winget list reported conflicting installed versions for the package id.";
            return false;
        }
        version = matches[0];
        return true;
    }
}
