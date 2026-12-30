/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace BCU_agent;

public sealed class InstallerService
{
    public const long MaximumInstallerBytes = 2L * 1024 * 1024 * 1024;
    private readonly AgentPaths _paths;
    private readonly AuditLog _audit;
    private readonly ISignatureVerifier _signatures;
    private readonly Func<HttpClient> _httpClientFactory;

    public InstallerService(AgentPaths paths, AuditLog audit, ISignatureVerifier? signatures = null, Func<HttpClient>? httpClientFactory = null)
    {
        _paths = paths;
        _audit = audit;
        _signatures = signatures ?? new AuthenticodeVerifier();
        _httpClientFactory = httpClientFactory ?? CreateHttpClient;
    }

    public string GetArtifactMetadataPath(string artifactId) => Path.Combine(_paths.ArtifactsDir, artifactId + ".json");
    public string GetArtifactDirectory(string artifactId) => Path.Combine(_paths.ArtifactsDir, artifactId);

    public InstallerArtifact LoadArtifact(string artifactId)
    {
        ValidateArtifactId(artifactId);
        var artifact = AtomicFile.TryReadJson<InstallerArtifact>(GetArtifactMetadataPath(artifactId));
        if (artifact == null)
            throw new AgentException("ARTIFACT_NOT_FOUND", $"No inspected installer artifact '{artifactId}'.", ExitCodes.NotFoundOrAmbiguous);
        EnsureSafeArtifact(artifact);
        ValidateArtifactMetadata(artifact);
        return artifact;
    }

    public string GetInstallerPath(InstallerArtifact artifact)
    {
        EnsureSafeArtifact(artifact);
        return Path.Combine(GetArtifactDirectory(artifact.Id), artifact.FileName);
    }

    public async Task<InstallerArtifact> InspectAsync(string? url, string? localPath, string? sourceKind, string? expectedSha256, CancellationToken cancellationToken = default)
    {
        if ((url == null) == (localPath == null))
            throw new AgentException("INVALID_ARGUMENT", "Specify exactly one of --url or --file.", ExitCodes.Usage);

        var normalizedExpected = NormalizeSha256(expectedSha256);
        var rawKind = string.IsNullOrWhiteSpace(sourceKind) ? (localPath != null ? "local" : "vendor") : sourceKind.Trim().ToLowerInvariant();
        if (rawKind is not ("github" or "vendor" or "local"))
            throw new AgentException("INVALID_SOURCE_KIND", "source kind must be github, vendor, or local.", ExitCodes.Usage);
        if (localPath != null && rawKind != "local")
            throw new AgentException("INVALID_SOURCE_KIND", "A local file must use source kind 'local'.", ExitCodes.Usage);
        if (url != null && rawKind == "local")
            throw new AgentException("INVALID_SOURCE_KIND", "A downloaded URL must use source kind github or vendor.", ExitCodes.Usage);

        _paths.EnsureCreated();
        var temporary = Path.Combine(_paths.ArtifactsDir, ".download-" + Guid.NewGuid().ToString("N") + ".tmp");
        string fileName;
        string? finalUrl = null;
        try
        {
            if (url != null)
            {
                var sourceUri = ParseSourceUri(url);
                if (rawKind == "github" && !IsGitHubHost(sourceUri.Host))
                    throw new AgentException("UNTRUSTED_GITHUB_HOST", "GitHub installations must originate from a github.com or githubusercontent.com host.", ExitCodes.VerificationFailed);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(15));
                var downloadToken = timeoutCts.Token;
                try
                {
                    using var client = _httpClientFactory();
                    var followed = await SendFollowingRedirectsAsync(client, sourceUri, rawKind, downloadToken).ConfigureAwait(false);
                    using var response = followed.Response;
                    finalUrl = followed.FinalUri.ToString();
                    if (!response.IsSuccessStatusCode)
                        throw new AgentException("DOWNLOAD_FAILED", $"Installer download returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).", ExitCodes.OperationIncomplete);
                    if (response.Content.Headers.ContentLength is > MaximumInstallerBytes)
                        throw new AgentException("INSTALLER_TOO_LARGE", "Installer exceeds the 2 GiB safety limit.", ExitCodes.VerificationFailed);

                    fileName = ChooseFileName(response.Content.Headers.ContentDisposition, followed.FinalUri, sourceUri);
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await using (var input = await response.Content.ReadAsStreamAsync(downloadToken).ConfigureAwait(false))
                    {
                        var buffer = new byte[81920];
                        long total = 0;
                        int read;
                        while ((read = await input.ReadAsync(buffer, downloadToken).ConfigureAwait(false)) > 0)
                        {
                            total += read;
                            if (total > MaximumInstallerBytes)
                                throw new AgentException("INSTALLER_TOO_LARGE", "Installer exceeds the 2 GiB safety limit.", ExitCodes.VerificationFailed);
                            await output.WriteAsync(buffer.AsMemory(0, read), downloadToken).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new AgentException("DOWNLOAD_TIMEOUT", "Installer download did not complete within 15 minutes.", ExitCodes.OperationIncomplete);
                }
                catch (HttpRequestException ex)
                {
                    throw new AgentException("DOWNLOAD_FAILED", "Could not download the installer from the source. Check the current network/proxy and source URL, then retry. " + ex.Message, ExitCodes.OperationIncomplete, inner: ex);
                }
                catch (IOException ex)
                {
                    throw new AgentException("DOWNLOAD_FAILED", "Installer download stream failed: " + ex.Message, ExitCodes.OperationIncomplete, inner: ex);
                }
            }
            else
            {
                var fullPath = Path.GetFullPath(localPath!);
                if (!File.Exists(fullPath))
                    throw new AgentException("INSTALLER_NOT_FOUND", $"Local installer does not exist: {fullPath}", ExitCodes.NotFoundOrAmbiguous);
                var length = new FileInfo(fullPath).Length;
                if (length <= 0 || length > MaximumInstallerBytes)
                    throw new AgentException("INSTALLER_SIZE_INVALID", "Installer is empty or exceeds the 2 GiB safety limit.", ExitCodes.VerificationFailed);
                fileName = Path.GetFileName(fullPath);
                File.Copy(fullPath, temporary, overwrite: false);
            }

            EnsureSupportedInstallerName(fileName);
            var sha256 = await ComputeSha256Async(temporary, cancellationToken).ConfigureAwait(false);
            if (normalizedExpected != null && !string.Equals(sha256, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                throw new AgentException("SHA256_MISMATCH", "Downloaded installer SHA256 does not match the expected value. It was not accepted for installation.", ExitCodes.VerificationFailed, new { actualSha256 = sha256, expectedSha256 = normalizedExpected });

            var signature = _signatures.Inspect(temporary);
            var versionInfo = TryReadVersionInfo(temporary);
            var trustDecision = DecideTrust(signature.Status, normalizedExpected != null, out var reasons);

            var artifactId = "inst-" + sha256[..16];
            var finalDirectory = GetArtifactDirectory(artifactId);
            Directory.CreateDirectory(finalDirectory);
            var finalPath = Path.Combine(finalDirectory, fileName);
            if (File.Exists(finalPath))
            {
                var existingHash = await ComputeSha256Async(finalPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(existingHash, sha256, StringComparison.OrdinalIgnoreCase))
                    throw new AgentException("ARTIFACT_ID_COLLISION", "An artifact with the same id but different content already exists.", ExitCodes.OperationIncomplete);
                File.Delete(temporary);
            }
            else
            {
                File.Move(temporary, finalPath);
            }

            var artifact = new InstallerArtifact
            {
                Id = artifactId,
                FileName = fileName,
                SourceKind = rawKind,
                SourceUrl = url ?? Path.GetFullPath(localPath!),
                FinalUrl = finalUrl,
                ExpectedSha256 = normalizedExpected,
                Sha256 = sha256,
                SizeBytes = new FileInfo(finalPath).Length,
                SignatureStatus = signature.Status,
                SignerSubject = signature.SignerSubject,
                CompanyName = versionInfo?.CompanyName,
                ProductName = versionInfo?.ProductName,
                FileDescription = versionInfo?.FileDescription,
                FileVersion = versionInfo?.FileVersion,
                TrustDecision = trustDecision,
                TrustReasons = reasons,
                InspectedAtUtc = DateTimeOffset.UtcNow
            };
            AtomicFile.WriteJson(GetArtifactMetadataPath(artifactId), artifact);
            _audit.Append("installer_inspected", null, PlanKinds.FileInstall, $"Inspected installer {fileName} ({artifactId}); trust decision: {trustDecision}.", new { artifact.Id, artifact.SourceKind, artifact.Sha256, artifact.SignatureStatus, artifact.TrustDecision });
            return artifact;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length != 64 || normalized.Any(c => !Uri.IsHexDigit(c)))
            throw new AgentException("INVALID_SHA256", "expected SHA256 must contain exactly 64 hexadecimal characters.", ExitCodes.Usage);
        return normalized;
    }

    private static string DecideTrust(string signatureStatus, bool hasExpectedHash, out List<string> reasons)
    {
        reasons = new List<string>();
        if (signatureStatus == "invalid")
            throw new AgentException("INVALID_SIGNATURE", "The installer has an invalid Authenticode signature. It will not be executed or planned.", ExitCodes.VerificationFailed);
        if (signatureStatus == "valid")
        {
            reasons.Add("Authenticode signature verified by WinVerifyTrust (revocation checking was not requested).");
            if (hasExpectedHash)
                reasons.Add("Caller-provided SHA256 matched the inspected file.");
            return "accepted-valid-signature";
        }
        if (hasExpectedHash)
        {
            reasons.Add("Caller-provided SHA256 matched the inspected file; publisher signature is unavailable.");
            return "accepted-integrity-pin";
        }
        reasons.Add("Publisher signature is unavailable and no independent SHA256 was supplied. A preview plan will require explicit risk acknowledgement.");
        return "needs-explicit-approval";
    }

    private async Task<(HttpResponseMessage Response, Uri FinalUri)> SendFollowingRedirectsAsync(HttpClient client, Uri sourceUri, string sourceKind, CancellationToken cancellationToken)
    {
        var current = sourceUri;
        for (var hop = 0; hop <= 8; hop++)
        {
            ValidateHop(current, sourceKind);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("bcu-agent/0.1");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
                return (response, current);
            var location = response.Headers.Location;
            if (location == null)
            {
                response.Dispose();
                throw new AgentException("DOWNLOAD_FAILED", "Redirect response did not include a Location header.", ExitCodes.OperationIncomplete);
            }
            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            response.Dispose();
            if (hop == 8)
                throw new AgentException("DOWNLOAD_FAILED", "Installer download exceeded the limit of 8 redirects.", ExitCodes.OperationIncomplete);
            current = next;
        }
        throw new AgentException("DOWNLOAD_FAILED", "Installer download redirect chain was invalid.", ExitCodes.OperationIncomplete);
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
    }

    private static void ValidateHop(Uri uri, string sourceKind)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new AgentException("UNTRUSTED_DOWNLOAD_REDIRECT", "Installer download left HTTPS.", ExitCodes.VerificationFailed);
        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            throw new AgentException("UNTRUSTED_DOWNLOAD_REDIRECT", "Installer redirect contains credentials or has no host.", ExitCodes.VerificationFailed);
        if (sourceKind == "github" && !IsGitHubHost(uri.Host))
            throw new AgentException("UNTRUSTED_GITHUB_HOST", $"GitHub download redirected to an unexpected host: {uri.Host}", ExitCodes.VerificationFailed);
    }

    private static Uri ParseSourceUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new AgentException("UNTRUSTED_URL", "Installer URL must be an absolute HTTPS URL.", ExitCodes.VerificationFailed);
        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            throw new AgentException("UNTRUSTED_URL", "Installer URL must not contain credentials and must have a host.", ExitCodes.VerificationFailed);
        return uri;
    }

    private static bool IsGitHubHost(string host)
    {
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private static string ChooseFileName(ContentDispositionHeaderValue? disposition, Uri? finalUri, Uri sourceUri)
    {
        var candidate = disposition?.FileNameStar ?? disposition?.FileName;
        if (!string.IsNullOrWhiteSpace(candidate))
            candidate = candidate.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = Path.GetFileName(finalUri?.AbsolutePath);
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = Path.GetFileName(sourceUri.AbsolutePath);
        return SanitizeFileName(candidate);
    }

    private static string SanitizeFileName(string? candidate)
    {
        var name = Path.GetFileName(candidate ?? string.Empty);
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(name))
            name = "installer.bin";
        if (name.Length > 120)
        {
            var extension = Path.GetExtension(name);
            name = name[..(120 - extension.Length)] + extension;
        }
        return name;
    }

    private static void EnsureSupportedInstallerName(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            throw new AgentException("UNSUPPORTED_INSTALLER_TYPE", "BCU-agent can prepare .exe and .msi installers. Portable archives and other formats are not yet supported by the automatic installer.", ExitCodes.VerificationFailed);
    }

    private static void ValidateArtifactId(string artifactId)
    {
        if (artifactId.Length != 21 || !artifactId.StartsWith("inst-", StringComparison.Ordinal) || artifactId.Skip(5).Any(c => !Uri.IsHexDigit(c)))
            throw new AgentException("INVALID_ARTIFACT_ID", "Artifact id has an invalid format.", ExitCodes.Usage);
    }

    private static void EnsureSafeArtifact(InstallerArtifact artifact)
    {
        ValidateArtifactId(artifact.Id);
        if (!string.Equals(Path.GetFileName(artifact.FileName), artifact.FileName, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(artifact.FileName))
            throw new AgentException("CORRUPT_ARTIFACT", "Artifact filename is unsafe.", ExitCodes.VerificationFailed);
        EnsureSupportedInstallerName(artifact.FileName);
    }

    private static void ValidateArtifactMetadata(InstallerArtifact artifact)
    {
        if (artifact.Sha256.Length != 64 || artifact.Sha256.Any(c => !Uri.IsHexDigit(c)))
            throw new AgentException("CORRUPT_ARTIFACT", "Artifact SHA256 metadata is invalid.", ExitCodes.VerificationFailed);
        if (!string.Equals(artifact.Id, "inst-" + artifact.Sha256.ToLowerInvariant()[..16], StringComparison.Ordinal))
            throw new AgentException("CORRUPT_ARTIFACT", "Artifact id does not match its recorded SHA256.", ExitCodes.VerificationFailed);
        if (artifact.SignatureStatus == "invalid")
            throw new AgentException("CORRUPT_ARTIFACT", "Artifact has invalid signature evidence and cannot be used for a preview plan. Re-inspect the installer.", ExitCodes.VerificationFailed);
        if (artifact.ExpectedSha256 != null
            && (artifact.ExpectedSha256.Length != 64 || artifact.ExpectedSha256.Any(c => !Uri.IsHexDigit(c))
                || !string.Equals(artifact.ExpectedSha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase)))
            throw new AgentException("CORRUPT_ARTIFACT", "Artifact integrity-pin metadata does not match its recorded SHA256.", ExitCodes.VerificationFailed);
        var consistent = artifact.TrustDecision switch
        {
            "accepted-valid-signature" => artifact.SignatureStatus == "valid",
            "accepted-integrity-pin" => artifact.ExpectedSha256 != null,
            "needs-explicit-approval" => artifact.ExpectedSha256 == null && artifact.SignatureStatus != "valid",
            _ => false
        };
        if (!consistent)
            throw new AgentException("CORRUPT_ARTIFACT", "Artifact trust metadata is inconsistent. Re-inspect the installer.", ExitCodes.VerificationFailed);
    }

    public SignatureEvidence InspectSignature(string filePath) => _signatures.Inspect(filePath);

    private static FileVersionInfo? TryReadVersionInfo(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static HttpClient CreateHttpClient()
    {
        var proxy = SystemProxyResolver.GetCurrentProxy();
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = proxy != null,
            Proxy = proxy
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
