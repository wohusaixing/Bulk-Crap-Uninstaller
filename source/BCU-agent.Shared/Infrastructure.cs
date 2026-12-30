/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace BCU_agent;

public sealed class AgentPaths
{
    public AgentPaths(string? explicitDataDir = null)
    {
        Root = Path.GetFullPath(explicitDataDir
                                ?? Environment.GetEnvironmentVariable("BCU_AGENT_DATA_DIR")
                                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BCU-Agent"));
        CacheDir = Path.Combine(Root, "cache");
        PlansDir = Path.Combine(Root, "plans");
        ArtifactsDir = Path.Combine(Root, "artifacts");
        LogsDir = Path.Combine(Root, "logs");
        AuditDir = Path.Combine(Root, "audit");
    }

    public string Root { get; }
    public string CacheDir { get; }
    public string PlansDir { get; }
    public string ArtifactsDir { get; }
    public string LogsDir { get; }
    public string AuditDir { get; }

    public string InventoryFile => Path.Combine(CacheDir, "inventory.json");
    public string AuditFile => Path.Combine(AuditDir, "events.jsonl");

    public string PlanFile(string planId) => Path.Combine(PlansDir, planId + ".json");

    public void EnsureCreated()
    {
        foreach (var dir in new[] { Root, CacheDir, PlansDir, ArtifactsDir, LogsDir, AuditDir })
            Directory.CreateDirectory(dir);
    }
}

public static class AtomicFile
{
    public static void WriteJson<T>(string path, T value, JsonSerializerOptions? options = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, options ?? JsonDefaults.Options), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static T? TryReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            throw new AgentException("CORRUPT_STATE_FILE", $"State file is not valid JSON: {path}", ExitCodes.OperationIncomplete, inner: ex);
        }
    }
}

public static class CurrentProcess
{
    public static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

public sealed record ProcessOutput(int ExitCode, string StdOut, string StdErr)
{
    public string Combined => string.IsNullOrEmpty(StdErr) ? StdOut : string.IsNullOrEmpty(StdOut) ? StdErr : StdOut + Environment.NewLine + StdErr;
}

public interface IProcessRunner
{
    Task<ProcessOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null, string? outputLog = null, CancellationToken cancellationToken = default);
}

public sealed class ProcessRunner : IProcessRunner
{
    public Task<ProcessOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory = null, TimeSpan? timeout = null, string? outputLog = null, CancellationToken cancellationToken = default)
    {
        var info = CreateStartInfo(fileName, workingDirectory);
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return ExecuteAsync(info, fileName, timeout, outputLog, cancellationToken);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, string? workingDirectory)
    {
        return new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory
        };
    }

    private static async Task<ProcessOutput> ExecuteAsync(ProcessStartInfo info, string fileName, TimeSpan? timeout, string? outputLog, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = info };
        if (!process.Start())
            throw new AgentException("PROCESS_START_FAILED", $"Could not start process: {fileName}", ExitCodes.OperationIncomplete);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var effectiveTimeout = timeout ?? TimeSpan.FromMinutes(2);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(effectiveTimeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new AgentException("PROCESS_TIMEOUT", $"Process did not exit within {effectiveTimeout}: {fileName}", ExitCodes.OperationIncomplete);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (!string.IsNullOrEmpty(outputLog))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputLog)!);
            await File.WriteAllTextAsync(outputLog, stdout + (string.IsNullOrEmpty(stderr) ? string.Empty : Environment.NewLine + "[stderr]" + Environment.NewLine + stderr), new UTF8Encoding(false), CancellationToken.None).ConfigureAwait(false);
        }
        return new ProcessOutput(process.ExitCode, stdout, stderr);
    }
}

public sealed record AuditEvent(DateTimeOffset TimestampUtc, string Event, string? PlanId, string? Kind, string Message, object? Data = null);

public sealed class AuditLog
{
    private readonly object _gate = new();
    private readonly string _path;

    public AuditLog(AgentPaths paths)
    {
        _path = paths.AuditFile;
    }

    public void Append(string eventName, string? planId, string? kind, string message, object? data = null)
    {
        var record = new AuditEvent(DateTimeOffset.UtcNow, eventName, planId, kind, message, data);
        var line = JsonSerializer.Serialize(record, JsonDefaults.CompactOptions) + "\n";
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, line, new UTF8Encoding(false));
        }
    }

    public IReadOnlyList<AuditEvent> Tail(int limit)
    {
        if (!File.Exists(_path))
            return Array.Empty<AuditEvent>();
        var lines = File.ReadLines(_path, Encoding.UTF8).Where(x => !string.IsNullOrWhiteSpace(x)).TakeLast(limit);
        var result = new List<AuditEvent>();
        foreach (var line in lines)
        {
            try
            {
                var item = JsonSerializer.Deserialize<AuditEvent>(line, JsonDefaults.Options);
                if (item != null)
                    result.Add(item);
            }
            catch (JsonException)
            {
                // One damaged line must not make the rest of the audit trail unreadable.
            }
        }
        return result;
    }
}

public static class SystemProxyResolver
{
    /// <summary>
    /// Resolves the current user's Windows HTTP proxy at call time. This is deliberately not a
    /// stored setting: the user's accelerator owns and can change this port at any time.
    /// </summary>
    public static IWebProxy? GetCurrentProxy()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        if (key?.GetValue("ProxyEnable") is not int enabled || enabled != 1)
            return null;
        var raw = key.GetValue("ProxyServer") as string;
        return ParseProxyServer(raw);
    }

    public static IWebProxy? ParseProxyServer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var value = raw.Trim();
        if (value.Contains('=', StringComparison.Ordinal))
        {
            value = value.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Split('=', 2))
                .Where(x => x.Length == 2)
                .OrderBy(x => x[0].Equals("https", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .Select(x => x[1])
                .FirstOrDefault() ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "http://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) ? new WebProxy(uri) : null;
    }
}
