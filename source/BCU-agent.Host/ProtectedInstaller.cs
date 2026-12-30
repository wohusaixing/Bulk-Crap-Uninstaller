/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BCU_agent;

namespace BCU_agent.Host;

public sealed record AcquiredInstaller(
    string ProtectedPath,
    string FileName,
    string Sha256,
    string SourceUrl,
    string FinalUrl,
    string SignatureStatus,
    string? SignerSubject,
    string? ProductName,
    string? CompanyName,
    long Size);

public interface IHostInstallerAcquirer
{
    Task<AcquiredInstaller> AcquireAsync(string url, string sourceKind, string? expectedSha256, CancellationToken cancellationToken);
}

public interface IInstallLauncher
{
    Task<ChildProcessResult> LaunchAsync(AcquiredInstaller installer, CancellationToken cancellationToken);
}

public interface IInstallerRevalidator
{
    Task<bool> UnchangedAsync(AcquiredInstaller installer, CancellationToken cancellationToken);
}

/// <summary>Rechecks the protected staged bytes/signature before the installer is launched.</summary>
public sealed class HostInstallerRevalidator : IInstallerRevalidator
{
    public async Task<bool> UnchangedAsync(AcquiredInstaller installer, CancellationToken cancellationToken)
    {
        if (!PathSafety.IsWithin(installer.ProtectedPath, HostPaths.StagingRoot))
            return false;
        var hash = await InstallerService.ComputeSha256Async(installer.ProtectedPath, cancellationToken).ConfigureAwait(false);
        var signature = new AuthenticodeVerifier().Inspect(installer.ProtectedPath);
        return string.Equals(hash, installer.Sha256, StringComparison.Ordinal)
               && string.Equals(signature.Status, installer.SignatureStatus, StringComparison.Ordinal)
               && string.Equals(signature.SignerSubject, installer.SignerSubject, StringComparison.Ordinal);
    }
}

public sealed class ProtectedInstallerAcquirer : IHostInstallerAcquirer
{
    public const long MaximumBytes = 2L * 1024 * 1024 * 1024;
    private readonly Func<HttpClient> _clientFactory;
    private readonly ISignatureVerifier _signatures;
    private readonly string _stagingRoot;

    public ProtectedInstallerAcquirer(string? stagingRoot = null, Func<HttpClient>? clientFactory = null, ISignatureVerifier? signatures = null)
    {
        _stagingRoot = stagingRoot ?? HostPaths.StagingRoot;
        _clientFactory = clientFactory ?? CreateClient;
        _signatures = signatures ?? new AuthenticodeVerifier();
    }

    public async Task<AcquiredInstaller> AcquireAsync(string url, string sourceKind, string? expectedSha256, CancellationToken cancellationToken)
    {
        if (sourceKind is not ("github" or "vendor"))
            throw new HostSecurityException("INVALID_SOURCE_KIND", "Source must be github or vendor.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(source.UserInfo) || string.IsNullOrWhiteSpace(source.Host))
            throw new HostSecurityException("UNTRUSTED_URL", "An absolute HTTPS URL without credentials is required.");
        if (sourceKind == "github" && !IsGitHubHost(source.Host))
            throw new HostSecurityException("UNTRUSTED_GITHUB_HOST", "GitHub sources must use github.com or githubusercontent.com.");
        string? pin = null;
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            pin = expectedSha256.Trim().ToLowerInvariant();
            if (pin.Length != 64 || pin.Any(c => !Uri.IsHexDigit(c)))
                throw new HostSecurityException("INVALID_SHA256", "Expected SHA256 must contain exactly 64 hexadecimal characters.");
        }

        Directory.CreateDirectory(_stagingRoot);
        HostRuntimeGuard.EnsureOnlyTrustedWriters(_stagingRoot);
        var directory = Path.Combine(_stagingRoot, "fetch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string? temporary = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            var token = timeout.Token;
            using var client = _clientFactory();
            var followed = await FollowAsync(client, source, sourceKind, token).ConfigureAwait(false);
            using var response = followed.Response;
            if (!response.IsSuccessStatusCode)
                throw new HostSecurityException("DOWNLOAD_FAILED", "The server returned HTTP " + (int)response.StatusCode + ".");
            if (response.Content.Headers.ContentLength is > MaximumBytes)
                throw new HostSecurityException("INSTALLER_TOO_LARGE", "The installer exceeds 2 GiB.");
            var fileName = ChooseName(response.Content.Headers.ContentDisposition, followed.Final);
            var extension = Path.GetExtension(fileName);
            if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                throw new HostSecurityException("UNSUPPORTED_INSTALLER_TYPE", "Only .exe and .msi files are enabled for the protected installer.");
            var protectedPath = Path.Combine(directory, fileName);
            temporary = protectedPath + ".partial";
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaximumBytes)
                        throw new HostSecurityException("INSTALLER_TOO_LARGE", "The installer exceeds 2 GiB.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
                await output.FlushAsync(token).ConfigureAwait(false);
                await Task.Run(() => output.Flush(flushToDisk: true), token).ConfigureAwait(false);
            }
            File.Move(temporary, protectedPath);
            temporary = null;
            var sha = await InstallerService.ComputeSha256Async(protectedPath, token).ConfigureAwait(false);
            if (pin != null && !string.Equals(pin, sha, StringComparison.Ordinal))
                throw new HostSecurityException("SHA256_MISMATCH", "The downloaded bytes do not match the SHA256 supplied to the host.");
            var signature = _signatures.Inspect(protectedPath);
            if (signature.Status != "valid")
                throw new HostSecurityException("UNTRUSTED_INSTALLER", "The protected host requires a valid Authenticode result for file installation; observed: " + signature.Status + ".");
            var version = TryReadVersionInfo(protectedPath);
            return new AcquiredInstaller(protectedPath, fileName, sha, source.AbsoluteUri, followed.Final.AbsoluteUri,
                signature.Status, signature.SignerSubject, version?.ProductName, version?.CompanyName, new FileInfo(protectedPath).Length);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeleteDirectory(directory);
            throw new HostSecurityException("DOWNLOAD_TIMEOUT", "The installer download timed out.");
        }
        catch (HttpRequestException)
        {
            TryDeleteDirectory(directory);
            throw new HostSecurityException("DOWNLOAD_FAILED", "The installer could not be downloaded. Check network/TLS and the URL.");
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
    }

    private static async Task<(HttpResponseMessage Response, Uri Final)> FollowAsync(HttpClient client, Uri source, string kind, CancellationToken token)
    {
        var current = source;
        for (var hop = 0; hop <= 8; hop++)
        {
            if (current.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(current.UserInfo) || string.IsNullOrWhiteSpace(current.Host))
                throw new HostSecurityException("UNTRUSTED_DOWNLOAD_REDIRECT", "Installer download left HTTPS or contains credentials.");
            if (kind == "github" && !IsGitHubHost(current.Host))
                throw new HostSecurityException("UNTRUSTED_GITHUB_HOST", "A GitHub download redirected to a non-GitHub host.");
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("bcu-agent-host/0.2");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
                return (response, current);
            var location = response.Headers.Location;
            response.Dispose();
            if (location == null)
                throw new HostSecurityException("DOWNLOAD_FAILED", "Redirect had no Location header.");
            if (hop == 8)
                throw new HostSecurityException("DOWNLOAD_FAILED", "Download exceeded 8 redirects.");
            current = location.IsAbsoluteUri ? location : new Uri(current, location);
        }
        throw new HostSecurityException("DOWNLOAD_FAILED", "Invalid redirect chain.");
    }

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static bool IsGitHubHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private static string ChooseName(ContentDispositionHeaderValue? disposition, Uri final)
    {
        var candidate = disposition?.FileNameStar ?? disposition?.FileName;
        if (string.IsNullOrWhiteSpace(candidate)) candidate = Path.GetFileName(final.AbsolutePath);
        var name = Path.GetFileName((candidate ?? string.Empty).Trim().Trim('"'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(name)) name = "installer.bin";
        if (name.Length > 120) name = name[..(120 - Path.GetExtension(name).Length)] + Path.GetExtension(name);
        return name;
    }

    private static FileVersionInfo? TryReadVersionInfo(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static HttpClient CreateClient()
    {
        var proxy = SystemProxyResolver.GetCurrentProxy();
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = proxy != null, Proxy = proxy };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
