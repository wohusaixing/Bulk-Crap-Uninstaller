/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.RegularExpressions;

namespace BCU_agent;

public sealed class WingetService
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9][A-Za-z0-9._+-]{0,199}$", RegexOptions.CultureInvariant);
    private static readonly Regex SourcePattern = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new("^[0-9A-Za-z][0-9A-Za-z._+~-]{0,99}$", RegexOptions.CultureInvariant);
    private readonly IProcessRunner _runner;
    private readonly IWingetLocator _locator;

    public WingetService(IProcessRunner? runner = null, IWingetLocator? locator = null)
    {
        _runner = runner ?? new ProcessRunner();
        _locator = locator ?? new TrustedWingetLocator();
    }

    public static void ValidatePackageId(string id)
    {
        if (!IdPattern.IsMatch(id))
            throw new AgentException("INVALID_WINGET_ID", "Winget package id must be a non-empty identifier using letters, digits, dot, underscore, plus or hyphen.", ExitCodes.Usage);
    }

    public static void ValidateSource(string source)
    {
        if (!SourcePattern.IsMatch(source))
            throw new AgentException("INVALID_WINGET_SOURCE", "Winget source name is invalid.", ExitCodes.Usage);
    }

    public static void ValidateVersion(string? version)
    {
        if (version != null && !VersionPattern.IsMatch(version))
            throw new AgentException("INVALID_VERSION", "Version contains unsupported characters.", ExitCodes.Usage);
    }

    public Task<ProcessOutput> ShowAsync(string packageId, string source, CancellationToken cancellationToken = default)
    {
        ValidatePackageId(packageId);
        ValidateSource(source);
        var args = new List<string> { "show", "--id", packageId, "--exact", "--source", source, "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        return _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(90), cancellationToken: cancellationToken);
    }

    public Task<ProcessOutput> ShowExactAsync(string packageId, string source, string version, CancellationToken cancellationToken = default)
    {
        ValidatePackageId(packageId);
        ValidateSource(source);
        ValidateVersion(version);
        var args = new List<string> { "show", "--id", packageId, "--exact", "--source", source, "--version", version, "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        return _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(90), cancellationToken: cancellationToken);
    }

    public Task<ProcessOutput> GetSourceAsync(string source, CancellationToken cancellationToken = default)
    {
        ValidateSource(source);
        var args = new List<string> { "source", "list", "--name", source, "--disable-interactivity", "--output-locale", "en-US" };
        return _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
    }

    public async Task<WingetInstalledState> GetInstalledStateAsync(string packageId, string source, CancellationToken cancellationToken = default)
    {
        ValidatePackageId(packageId);
        ValidateSource(source);
        var args = new List<string> { "list", "--id", packageId, "--exact", "--source", source, "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        var output = await _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(90), cancellationToken: cancellationToken).ConfigureAwait(false);
        var installed = output.ExitCode == 0 && output.StdOut.Split('\n')
            .Any(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Any(token => token.Equals(packageId, StringComparison.OrdinalIgnoreCase)));
        return new WingetInstalledState(installed, output);
    }

    public Task<ProcessOutput> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200 || query.Contains('\r') || query.Contains('\n') || query.StartsWith('-'))
            throw new AgentException("INVALID_QUERY", "Search query must be a non-empty single-line value of at most 200 characters.", ExitCodes.Usage);
        var args = new List<string> { "search", "--query", query.Trim(), "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        return _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(90), cancellationToken: cancellationToken);
    }

    public Task<ProcessOutput> SearchAsync(string query, string source, CancellationToken cancellationToken = default)
    {
        ValidateSource(source);
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200 || query.Contains('\r') || query.Contains('\n') || query.StartsWith('-'))
            throw new AgentException("INVALID_QUERY", "Search query must be a non-empty single-line value of at most 200 characters.", ExitCodes.Usage);
        var args = new List<string> { "search", "--query", query.Trim(), "--source", source, "--accept-source-agreements", "--disable-interactivity", "--output-locale", "en-US" };
        return _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(90), cancellationToken: cancellationToken);
    }

    /// <summary>Lists registered Winget sources, including custom/third-party ones, without changing any source.</summary>
    public Task<ProcessOutput> ListSourcesAsync(CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "source", "list", "--disable-interactivity", "--output-locale", "en-US" };
        return _runner.RunAsync(_locator.ResolveExecutable(), args, timeout: TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
    }

    public static string? ParseVersion(string showOutput)
    {
        foreach (var line in showOutput.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Version:", StringComparison.OrdinalIgnoreCase))
                return trimmed["Version:".Length..].Trim();
        }
        return null;
    }

    public static IReadOnlyList<string> EvidenceLines(string showOutput)
    {
        var wanted = new[] { "Version:", "Publisher:", "Publisher Url:", "Homepage:", "Installer Url:", "Installer SHA256:" };
        return showOutput.Split('\n')
            .Select(x => x.TrimEnd())
            .Where(x => wanted.Any(prefix => x.TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .Take(12)
            .ToList();
    }
}

public sealed record WingetInstalledState(bool IsInstalled, ProcessOutput Output)
{
    public string DetectionMethod => "heuristic: a whitespace-delimited stdout token equals the requested package id";
}
