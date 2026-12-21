using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Serialization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Core.Updates;

namespace SystemPulsePro.Infrastructure.Updates;

/// <summary>
/// Secure GitHub Releases auto-update service for SystemPulse Pro.
/// Enforces HTTPS, public-key signed manifest verification, SHA-256 open-stream digest checks,
/// Windows Authenticode &amp; publisher checks, anti-downgrade guards, active-diagnostic blocking,
/// resumable downloads (pause/resume/retry/cancel), and transactional Portable/Installer rollback.
/// Never sends telemetry, never requires a GitHub token, and never installs kernel drivers silently.
/// </summary>
public sealed class GitHubReleaseUpdateService : IApplicationUpdateService, IDisposable
{
    private const int MaxHttpRetries = 3;
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadAttemptTimeout = TimeSpan.FromMinutes(10);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly IAuthenticodeVerifier _authenticodeVerifier;
    private readonly ISafetySupervisor _safetySupervisor;
    private readonly ISettingsService _settingsService;
    private readonly Func<bool> _isDiskBenchmarkActive;
    private readonly Func<string, string[], bool> _processStarter;
    private readonly string _applicationDirectory;
    private readonly string _stagingRootDirectory;
    private readonly string _dataDirectory;
    private readonly SemanticVersion _installedVersion;

    private CancellationTokenSource? _pauseCts;
    private readonly object _downloadLock = new();

    public UpdateSecurityPolicy Policy { get; }
    public bool IsPortableMode { get; }
    public UpdateCheckResult? LatestCheckResult { get; private set; }
    public string? StagedPackagePath { get; private set; }
    public PackageVerificationResult? LatestPackageVerification { get; private set; }

    public GitHubReleaseUpdateService(
        IAuthenticodeVerifier authenticodeVerifier,
        ISafetySupervisor safetySupervisor,
        ISettingsService settingsService,
        UpdateSecurityPolicy? policy = null,
        HttpMessageHandler? customHttpHandler = null,
        string? installedVersionOverride = null,
        string? applicationDirectoryOverride = null,
        string? dataDirectoryOverride = null,
        bool? portableModeOverride = null,
        Func<bool>? isDiskBenchmarkActive = null,
        Func<string, string[], bool>? processStarter = null)
    {
        _authenticodeVerifier = authenticodeVerifier;
        _safetySupervisor = safetySupervisor;
        _settingsService = settingsService;
        Policy = policy ?? new UpdateSecurityPolicy();
        _isDiskBenchmarkActive = isDiskBenchmarkActive ?? (() => false);
        _processStarter = processStarter ?? DefaultStartDetachedProcess;

        _applicationDirectory = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(applicationDirectoryOverride ?? AppContext.BaseDirectory));
        IsPortableMode = portableModeOverride ?? File.Exists(Path.Combine(_applicationDirectory, "portable.mode"));
        _dataDirectory = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(dataDirectoryOverride ?? ResolveDefaultDataDirectory(_applicationDirectory, IsPortableMode)));
        _stagingRootDirectory = Path.Combine(_dataDirectory, "UpdateStaging");

        var entryAsm = global::System.Reflection.Assembly.GetEntryAssembly();
        string? runtimeInfoVer = entryAsm is null
            ? null
            : global::System.Reflection.CustomAttributeExtensions
                .GetCustomAttribute<global::System.Reflection.AssemblyInformationalVersionAttribute>(entryAsm)?
                .InformationalVersion;
        _installedVersion = SemanticVersion.TryParse(installedVersionOverride, out var parsedOverride)
            ? parsedOverride
            : SemanticVersion.TryParse(runtimeInfoVer, out var parsedRuntime)
                ? parsedRuntime
                : SemanticVersion.TryParse(AppIdentity.Version, out var parsedIdentity)
                    ? parsedIdentity
                    : new SemanticVersion(1, 4, 0, "beta");

        if (customHttpHandler is not null)
        {
            _httpClient = new HttpClient(customHttpHandler, disposeHandler: false)
            {
                Timeout = DownloadAttemptTimeout
            };
            _ownsHttpClient = true;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = DownloadAttemptTimeout
            };
            _ownsHttpClient = true;
        }

        _httpClient.DefaultRequestHeaders.UserAgent.Clear();
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("SystemPulsePro", _installedVersion.ToString()));
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public CodeSigningStatusInfo GetCurrentApplicationSigningStatus()
    {
        string exe = Path.Combine(_applicationDirectory, "SystemPulsePro.exe");
        return _authenticodeVerifier.InspectApplicationSigningStatus(exe);
    }

    public bool ShouldPerformAutomaticStartupCheck(
        DateTime? lastCheckedUtc,
        UpdateCheckFrequency frequency,
        bool automaticChecksEnabled,
        DateTime nowUtc)
    {
        if (!automaticChecksEnabled || frequency == UpdateCheckFrequency.ManualOnly)
            return false;

        if (frequency == UpdateCheckFrequency.OnStartup || !lastCheckedUtc.HasValue)
            return true;

        TimeSpan elapsed = nowUtc - lastCheckedUtc.Value;
        return frequency switch
        {
            UpdateCheckFrequency.Daily => elapsed >= TimeSpan.FromHours(24),
            UpdateCheckFrequency.Weekly => elapsed >= TimeSpan.FromDays(7),
            _ => false
        };
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, CancellationToken ct = default)
    {
        DateTime nowUtc = DateTime.UtcNow;

        if (!Uri.TryCreate(Policy.ReleasesApiUrl, UriKind.Absolute, out var apiUri) ||
            !string.Equals(apiUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.Error,
                InstalledVersion = _installedVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = "Update check blocked: configured releases endpoint is not HTTPS.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        HttpResponseMessage? response = null;
        string? body = null;
        try
        {
            response = await SendWithRetryAsync(
                () => new HttpRequestMessage(HttpMethod.Get, apiUri),
                ApiTimeout,
                ct).ConfigureAwait(false);

            if (IsGitHubRateLimited(response, out DateTime? resetUtc))
            {
                string resetDisplay = resetUtc.HasValue
                    ? resetUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                    : "later";
                return StoreCheckResult(new UpdateCheckResult
                {
                    Status = UpdateStatusKind.RateLimited,
                    InstalledVersion = _installedVersion.ToString(),
                    EffectiveChannel = channel,
                    CheckedAtUtc = nowUtc,
                    IsPortableTarget = IsPortableMode,
                    RateLimitResetUtc = resetUtc,
                    StatusMessage = $"GitHub API rate limit reached (no token required for normal checks). Try again after {resetDisplay}.",
                    NetworkEndpointDisclosure = Policy.ReleasesApiUrl
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return StoreCheckResult(new UpdateCheckResult
                {
                    Status = UpdateStatusKind.Error,
                    InstalledVersion = _installedVersion.ToString(),
                    EffectiveChannel = channel,
                    CheckedAtUtc = nowUtc,
                    IsPortableTarget = IsPortableMode,
                    StatusMessage = $"Update check failed (HTTP {(int)response.StatusCode} {response.ReasonPhrase}).",
                    NetworkEndpointDisclosure = Policy.ReleasesApiUrl
                });
            }

            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsOfflineOrNetworkException(ex))
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.Offline,
                InstalledVersion = _installedVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = "Offline or unable to reach GitHub Releases. SystemPulse Pro continues normally offline.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }
        catch (Exception ex)
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.Error,
                InstalledVersion = _installedVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = $"Update check failed: {ex.Message}",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }
        finally
        {
            response?.Dispose();
        }

        return await EvaluateReleasesPayloadAsync(body ?? "[]", channel, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task<UpdateCheckResult> EvaluateReleasesPayloadAsync(
        string releasesJson,
        UpdateChannel channel,
        DateTime nowUtc,
        CancellationToken ct)
    {
        List<GitHubReleaseDto> releases;
        try
        {
            releases = JsonSerializer.Deserialize<List<GitHubReleaseDto>>(releasesJson, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? [];
        }
        catch (JsonException ex)
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.Error,
                InstalledVersion = _installedVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = $"GitHub Releases metadata was malformed: {ex.Message}",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        // Select the highest-version non-draft release permitted by the selected channel,
        // and also track the newest Beta release so Stable users can see an optional Beta availability notice.
        GitHubReleaseDto? bestRelease = null;
        SemanticVersion bestVersion = default;
        SemanticVersion? bestNewerBetaForStable = null;
        bool sawOnlyOlderRelease = false;

        foreach (var rel in releases)
        {
            if (rel.Draft) continue;
            if (!SemanticVersion.TryParse(rel.TagName, out var relVer)) continue;

            bool isBetaRelease = rel.Prerelease || relVer.IsPrerelease;
            if (channel == UpdateChannel.Stable && isBetaRelease)
            {
                if (relVer > _installedVersion && (!bestNewerBetaForStable.HasValue || relVer > bestNewerBetaForStable.Value))
                    bestNewerBetaForStable = relVer;
                continue;
            }

            if (relVer < _installedVersion)
            {
                sawOnlyOlderRelease = true;
                continue;
            }

            if (bestRelease is null || relVer > bestVersion)
            {
                bestRelease = rel;
                bestVersion = relVer;
            }
        }

        if (bestRelease is null || bestVersion <= _installedVersion)
        {
            string? betaNotice = (channel == UpdateChannel.Stable && bestNewerBetaForStable.HasValue)
                ? $"Beta version v{bestNewerBetaForStable.Value} is available if you enable Include Beta Updates."
                : null;
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.UpToDate,
                InstalledVersion = _installedVersion.ToString(),
                AvailableVersion = null,
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                IsDowngradeRejected = sawOnlyOlderRelease && bestRelease is null,
                NewerBetaVersionNotice = betaNotice,
                StatusMessage = $"SystemPulse Pro v{_installedVersion} is up to date ({channel} channel).",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        // Require a cryptographically signed manifest asset — NEVER accept unsigned SHA256SUMS.txt alone.
        var manifestAsset = bestRelease.Assets?
            .FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.Name) &&
                a.Name.EndsWith(".sig.json", StringComparison.OrdinalIgnoreCase) &&
                a.Name.Contains("update-manifest", StringComparison.OrdinalIgnoreCase));

        if (manifestAsset is null || string.IsNullOrWhiteSpace(manifestAsset.BrowserDownloadUrl))
        {
            // Detect actual asset size for current deployment mode (Portable ZIP vs Setup EXE) so the UI displays real package size
            var matchingAsset = bestRelease.Assets?.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.Name) &&
                (IsPortableMode
                    ? a.Name.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase)
                    : (a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))));

            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.VerificationFailed,
                InstalledVersion = _installedVersion.ToString(),
                AvailableVersion = bestVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                PackageSizeBytes = matchingAsset is { Size: > 0 } ? matchingAsset.Size : null,
                ReleaseNotes = bestRelease.Body,
                ReleaseUrl = bestRelease.HtmlUrl,
                IsManifestCryptographicallyVerified = false,
                IsUnsignedManualDownloadRequired = true,
                StatusMessage = $"Version {bestVersion} is available. Automatic installation requires a verified publisher (signed manifest missing). You can download this version manually from GitHub.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        if (!UpdateManifestVerifier.IsAllowedHttpsDownloadUrl(manifestAsset.BrowserDownloadUrl, Policy))
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.VerificationFailed,
                InstalledVersion = _installedVersion.ToString(),
                AvailableVersion = bestVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = "Signed manifest URL rejected: does not originate from an official HTTPS GitHub Releases endpoint.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        string envelopeJson;
        try
        {
            using var manifestResp = await SendWithRetryAsync(
                () => new HttpRequestMessage(HttpMethod.Get, manifestAsset.BrowserDownloadUrl),
                ApiTimeout,
                ct).ConfigureAwait(false);

            if (!manifestResp.IsSuccessStatusCode)
            {
                return StoreCheckResult(new UpdateCheckResult
                {
                    Status = UpdateStatusKind.Error,
                    InstalledVersion = _installedVersion.ToString(),
                    AvailableVersion = bestVersion.ToString(),
                    EffectiveChannel = channel,
                    CheckedAtUtc = nowUtc,
                    IsPortableTarget = IsPortableMode,
                    StatusMessage = $"Failed to download signed update manifest (HTTP {(int)manifestResp.StatusCode}).",
                    NetworkEndpointDisclosure = Policy.ReleasesApiUrl
                });
            }

            if (manifestResp.RequestMessage?.RequestUri is { } finalUri &&
                !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return StoreCheckResult(new UpdateCheckResult
                {
                    Status = UpdateStatusKind.VerificationFailed,
                    InstalledVersion = _installedVersion.ToString(),
                    EffectiveChannel = channel,
                    CheckedAtUtc = nowUtc,
                    IsPortableTarget = IsPortableMode,
                    StatusMessage = "Blocked insecure HTTP redirect while downloading update manifest.",
                    NetworkEndpointDisclosure = Policy.ReleasesApiUrl
                });
            }

            envelopeJson = await manifestResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsOfflineOrNetworkException(ex))
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.Offline,
                InstalledVersion = _installedVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = "Network interrupted while retrieving signed update manifest.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        var verification = UpdateManifestVerifier.VerifySignedEnvelope(envelopeJson, _installedVersion, channel, Policy);
        if (!verification.IsValid || verification.Manifest is null || verification.ParsedVersion is null)
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.VerificationFailed,
                InstalledVersion = _installedVersion.ToString(),
                AvailableVersion = bestVersion.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                ReleaseNotes = bestRelease.Body,
                ReleaseUrl = bestRelease.HtmlUrl,
                IsManifestCryptographicallyVerified = false,
                IsDowngradeRejected = verification.IsDowngradeBlocked,
                StatusMessage = verification.Reason,
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        // Anti-downgrade guard against tag-vs-manifest spoofing: signed manifest version must also exceed installed version.
        if (verification.ParsedVersion.Value <= _installedVersion)
        {
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.VerificationFailed,
                InstalledVersion = _installedVersion.ToString(),
                AvailableVersion = verification.ParsedVersion.Value.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                IsDowngradeRejected = true,
                StatusMessage = $"Blocked rollback/re-offer: signed manifest version v{verification.ParsedVersion.Value} is not newer than installed v{_installedVersion}.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        var selectedAsset = IsPortableMode
            ? verification.Manifest.PortableAsset
            : verification.Manifest.InstallerAsset;

        if (selectedAsset is null)
        {
            string missingKind = IsPortableMode ? "Portable ZIP" : "Windows Installer";
            return StoreCheckResult(new UpdateCheckResult
            {
                Status = UpdateStatusKind.VerificationFailed,
                InstalledVersion = _installedVersion.ToString(),
                AvailableVersion = verification.ParsedVersion.Value.ToString(),
                EffectiveChannel = channel,
                CheckedAtUtc = nowUtc,
                IsPortableTarget = IsPortableMode,
                StatusMessage = $"Signed manifest for v{verification.ParsedVersion.Value} does not include a {missingKind} package for {Policy.ExpectedArchitecture}.",
                NetworkEndpointDisclosure = Policy.ReleasesApiUrl
            });
        }

        return StoreCheckResult(new UpdateCheckResult
        {
            Status = UpdateStatusKind.UpdateAvailable,
            InstalledVersion = _installedVersion.ToString(),
            AvailableVersion = verification.ParsedVersion.Value.ToString(),
            EffectiveChannel = channel,
            CheckedAtUtc = nowUtc,
            IsPortableTarget = IsPortableMode,
            ReleaseNotes = string.IsNullOrWhiteSpace(verification.Manifest.ReleaseNotes)
                ? bestRelease.Body
                : verification.Manifest.ReleaseNotes,
            ReleaseUrl = string.IsNullOrWhiteSpace(verification.Manifest.ReleaseUrl)
                ? bestRelease.HtmlUrl
                : verification.Manifest.ReleaseUrl,
            PackageSizeBytes = selectedAsset.SizeBytes,
            IsManifestCryptographicallyVerified = true,
            VerifiedKeyId = verification.VerifiedKeyId,
            VerifiedManifest = verification.Manifest,
            SelectedAsset = selectedAsset,
            StatusMessage = $"Update v{verification.ParsedVersion.Value} is available and manifest signature verified ({verification.VerifiedKeyId}).",
            NetworkEndpointDisclosure = Policy.ReleasesApiUrl
        });
    }

    public void PauseActiveDownload()
    {
        lock (_downloadLock)
        {
            try { _pauseCts?.Cancel(); } catch { }
        }
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult checkResult,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (checkResult is null || !checkResult.IsManifestCryptographicallyVerified ||
            checkResult.VerifiedManifest is null || checkResult.SelectedAsset is null)
        {
            return new UpdateDownloadResult(false, false, false, null, 0, null,
                "Cannot download update without a cryptographically verified release manifest.");
        }

        var asset = checkResult.SelectedAsset;
        if (!UpdateManifestVerifier.IsAllowedHttpsDownloadUrl(asset.DownloadUrl, Policy))
        {
            return new UpdateDownloadResult(false, false, false, null, 0, null,
                "Rejected download: asset URL is not on an allowed official HTTPS endpoint.");
        }

        string versionStageDir = Path.Combine(_stagingRootDirectory, $"v{checkResult.VerifiedManifest.Version}");
        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(_stagingRootDirectory, out string stageRootErr))
            return new UpdateDownloadResult(false, false, false, null, 0, null, stageRootErr);

        Directory.CreateDirectory(versionStageDir);
        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(versionStageDir, out string stageDirErr))
            return new UpdateDownloadResult(false, false, false, null, 0, null, stageDirErr);

        string finalPath = Path.Combine(versionStageDir, asset.FileName);
        string partPath = finalPath + ".part";

        CancellationTokenSource pauseCts;
        lock (_downloadLock)
        {
            _pauseCts?.Dispose();
            _pauseCts = new CancellationTokenSource();
            pauseCts = _pauseCts;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, pauseCts.Token);
        long downloadedBytes = 0;

        try
        {
            // Reuse already-staged complete package only if it passes full cryptographic verification.
            if (File.Exists(finalPath) && new FileInfo(finalPath).Length == asset.SizeBytes)
            {
                var preVerify = VerifyStagedPackage(finalPath, asset, checkResult.IsPortableTarget, ct);
                if (preVerify.IsValid)
                {
                    StagedPackagePath = finalPath;
                    LatestPackageVerification = preVerify;
                    progress?.Report(new UpdateDownloadProgress(asset.SizeBytes, asset.SizeBytes, 100, null, TimeSpan.Zero, "Verified cached update package."));
                    return new UpdateDownloadResult(true, false, false, finalPath, asset.SizeBytes, preVerify, preVerify.Summary);
                }
                TryDeleteFile(finalPath);
            }

            long resumeOffset = 0;
            if (File.Exists(partPath))
            {
                var fi = new FileInfo(partPath);
                if (fi.Length > 0 && fi.Length < asset.SizeBytes)
                    resumeOffset = fi.Length;
                else
                    TryDeleteFile(partPath);
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
            if (resumeOffset > 0)
                req.Headers.Range = new RangeHeaderValue(resumeOffset, null);

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token)
                .ConfigureAwait(false);

            if (resp.RequestMessage?.RequestUri is { } finalUri &&
                !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateDownloadResult(false, false, false, null, 0, null,
                    "Blocked insecure HTTP redirect during package download.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateDownloadResult(false, false, false, null, resumeOffset, null,
                    $"Package download failed (HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}).");
            }

            bool appendMode = resumeOffset > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
            if (!appendMode)
                resumeOffset = 0;

            long expectedTotal = asset.SizeBytes;
            if (resp.Content.Headers.ContentLength is long contentLen)
            {
                long reportedTotal = appendMode ? resumeOffset + contentLen : contentLen;
                if (reportedTotal != expectedTotal)
                {
                    TryDeleteFile(partPath);
                    return new UpdateDownloadResult(false, false, false, null, 0, null,
                        $"Package size mismatch: manifest declares {expectedTotal:N0} bytes, server returned {reportedTotal:N0} bytes.");
                }
            }

            downloadedBytes = resumeOffset;
            var sw = Stopwatch.StartNew();
            long sessionBytes = 0;

            using (var netStream = await resp.Content.ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false))
            using (var fs = new FileStream(
                       partPath,
                       appendMode ? FileMode.Append : FileMode.Create,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 81920,
                       useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long lastReportMs = -250;
                int read;
                while ((read = await netStream.ReadAsync(buffer, linkedCts.Token).ConfigureAwait(false)) > 0)
                {
                    if (downloadedBytes + read > expectedTotal)
                    {
                        throw new InvalidDataException("Downloaded payload exceeded declared manifest package size.");
                    }

                    await fs.WriteAsync(buffer.AsMemory(0, read), linkedCts.Token).ConfigureAwait(false);
                    downloadedBytes += read;
                    sessionBytes += read;

                    long elapsedMs = sw.ElapsedMilliseconds;
                    if (elapsedMs - lastReportMs >= 150 || downloadedBytes == expectedTotal)
                    {
                        lastReportMs = elapsedMs;
                        double? speed = elapsedMs >= 100 ? sessionBytes / (elapsedMs / 1000.0) : null;
                        TimeSpan? eta = speed is > 100
                            ? TimeSpan.FromSeconds(Math.Max(0, (expectedTotal - downloadedBytes) / speed.Value))
                            : null;
                        double pct = expectedTotal > 0 ? Math.Clamp((double)downloadedBytes / expectedTotal * 100.0, 0, 100) : 0;
                        progress?.Report(new UpdateDownloadProgress(downloadedBytes, expectedTotal, pct, speed, eta,
                            $"Downloading {asset.FileName} ({pct:F0}%)..."));
                    }
                }
                await fs.FlushAsync(linkedCts.Token).ConfigureAwait(false);
            }

            if (downloadedBytes != expectedTotal)
            {
                return new UpdateDownloadResult(false, false, false, null, downloadedBytes, null,
                    $"Download interrupted at {downloadedBytes:N0}/{expectedTotal:N0} bytes. Click Resume or Retry to continue.");
            }

            // Atomic promotion from .part -> final filename ONLY after 100% completion.
            File.Move(partPath, finalPath, overwrite: true);

            progress?.Report(new UpdateDownloadProgress(expectedTotal, expectedTotal, 100, null, TimeSpan.Zero,
                "Verifying SHA-256 digest and Authenticode signature..."));

            var pkgVerification = VerifyStagedPackage(finalPath, asset, checkResult.IsPortableTarget, ct);
            LatestPackageVerification = pkgVerification;
            if (!pkgVerification.IsValid)
            {
                StagedPackagePath = null;
                TryDeleteFile(finalPath);
                return new UpdateDownloadResult(false, false, false, null, downloadedBytes, pkgVerification,
                    pkgVerification.FailureReason ?? pkgVerification.Summary);
            }

            StagedPackagePath = finalPath;
            return new UpdateDownloadResult(true, false, false, finalPath, downloadedBytes, pkgVerification, pkgVerification.Summary);
        }
        catch (OperationCanceledException) when (pauseCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return new UpdateDownloadResult(false, WasPaused: true, WasCancelled: false, null, downloadedBytes, null,
                $"Download paused at {downloadedBytes:N0} bytes. Click Resume to continue.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteFile(partPath);
            return new UpdateDownloadResult(false, WasPaused: false, WasCancelled: true, null, 0, null,
                "Update download canceled and partial staging file removed.");
        }
        catch (Exception ex) when (IsOfflineOrNetworkException(ex))
        {
            return new UpdateDownloadResult(false, false, false, null, downloadedBytes, null,
                $"Download interrupted by network error at {downloadedBytes:N0} bytes: {ex.Message}");
        }
        catch (Exception ex)
        {
            TryDeleteFile(partPath);
            TryDeleteFile(finalPath);
            return new UpdateDownloadResult(false, false, false, null, downloadedBytes, null,
                $"Update download failed: {ex.Message}");
        }
    }

    public PackageVerificationResult VerifyStagedPackage(
        string stagedPath,
        UpdateAssetDescriptor asset,
        bool isPortablePackage,
        CancellationToken ct = default)
    {
        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(stagedPath, out string pathErr))
        {
            return new PackageVerificationResult(false, true, false, false, false, string.Empty,
                "Package path rejected.", pathErr);
        }

        if (!File.Exists(stagedPath))
        {
            return new PackageVerificationResult(false, true, false, false, false, string.Empty,
                "Staged package file missing.", "Staged package file does not exist.");
        }

        string computedSha256;
        using (var lockedStream = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (lockedStream.Length != asset.SizeBytes)
            {
                return new PackageVerificationResult(false, true, false, false, false, string.Empty,
                    "Package size mismatch.",
                    $"Expected {asset.SizeBytes:N0} bytes, found {lockedStream.Length:N0} bytes.");
            }

            computedSha256 = UpdatePackageSecurityValidator.ComputeSha256FromLockedStream(lockedStream);
            if (!computedSha256.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return new PackageVerificationResult(false, true, false, false, false, computedSha256,
                    "SHA-256 verification failed.",
                    $"SHA-256 mismatch (corrupted or modified package). Expected {asset.Sha256[..12]}..., computed {computedSha256[..12]}....");
            }
        }

        string? expectedPublisher = !string.IsNullOrWhiteSpace(asset.ExpectedPublisherSubject)
            ? asset.ExpectedPublisherSubject
            : Policy.ExpectedAuthenticodePublisherSubject;
        string? expectedThumbprint = !string.IsNullOrWhiteSpace(asset.ExpectedSignerThumbprint)
            ? asset.ExpectedSignerThumbprint
            : Policy.ExpectedAuthenticodeThumbprint;

        if (!isPortablePackage)
        {
            if (Policy.RequireAuthenticodeForExecutables)
            {
                var sig = _authenticodeVerifier.VerifyExecutableSignature(stagedPath, expectedPublisher, expectedThumbprint);
                if (!sig.IsValid || !sig.IsTrustedPublisher)
                {
                    return new PackageVerificationResult(false, true, true, sig.IsValid, sig.IsTrustedPublisher,
                        computedSha256, "Authenticode verification failed.", sig.Detail, sig.SignerSubject);
                }

                return new PackageVerificationResult(true, true, true, true, true, computedSha256,
                    $"Verified: Signed manifest + SHA-256 + Authenticode ({sig.SignerSubject ?? "Trusted Publisher"}).",
                    null, sig.SignerSubject);
            }

            return new PackageVerificationResult(true, true, true, false, false, computedSha256,
                "Verified: Signed manifest + SHA-256.");
        }
        else
        {
            // Portable ZIP: extract into isolated temp verification directory and check Zip-Slip + required binaries + Authenticode.
            string verifyExtractDir = Path.Combine(Path.GetDirectoryName(stagedPath)!, "verified_portable_extract");
            TryDeleteDirectory(verifyExtractDir);
            try
            {
                UpdatePackageSecurityValidator.ExtractPortableArchiveSafely(stagedPath, verifyExtractDir, ct: ct);

                string stagedAppExe = Path.Combine(verifyExtractDir, "SystemPulsePro.exe");
                string stagedWorkerExe = Path.Combine(verifyExtractDir, "SystemPulsePro.Worker.exe");
                if (!File.Exists(stagedAppExe) || !File.Exists(stagedWorkerExe))
                {
                    return new PackageVerificationResult(false, true, true, false, false, computedSha256,
                        "Portable archive missing required executables.",
                        "Portable update archive is missing SystemPulsePro.exe or SystemPulsePro.Worker.exe.");
                }

                if (Policy.RequireAuthenticodeForExecutables)
                {
                    var appSig = _authenticodeVerifier.VerifyExecutableSignature(stagedAppExe, expectedPublisher, expectedThumbprint);
                    if (!appSig.IsValid || !appSig.IsTrustedPublisher)
                    {
                        return new PackageVerificationResult(false, true, true, appSig.IsValid, appSig.IsTrustedPublisher,
                            computedSha256, "Portable executable Authenticode check failed.", appSig.Detail, appSig.SignerSubject);
                    }

                    var workerSig = _authenticodeVerifier.VerifyExecutableSignature(stagedWorkerExe, expectedPublisher, expectedThumbprint);
                    if (!workerSig.IsValid || !workerSig.IsTrustedPublisher)
                    {
                        return new PackageVerificationResult(false, true, true, workerSig.IsValid, workerSig.IsTrustedPublisher,
                            computedSha256, "Portable worker Authenticode check failed.", workerSig.Detail, workerSig.SignerSubject);
                    }

                    return new PackageVerificationResult(true, true, true, true, true, computedSha256,
                        $"Verified Portable ZIP: Signed manifest + SHA-256 + Safe archive + Authenticode ({appSig.SignerSubject ?? "Trusted Publisher"}).",
                        null, appSig.SignerSubject);
                }

                return new PackageVerificationResult(true, true, true, false, false, computedSha256,
                    "Verified Portable ZIP: Signed manifest + SHA-256 + Safe archive.");
            }
            catch (Exception ex)
            {
                TryDeleteDirectory(verifyExtractDir);
                return new PackageVerificationResult(false, true, true, false, false, computedSha256,
                    "Portable archive verification failed.", ex.Message);
            }
        }
    }

    public async Task<UpdateInstallResult> PrepareAndInstallUpdateAsync(
        UpdateCheckResult checkResult,
        string verifiedStagedPackagePath,
        bool userApprovedInstall,
        bool authorizeStandardModeRelaunch,
        bool userApprovedInterruptingActiveDiagnostic = false,
        Func<Task>? prepareForShutdownAsync = null,
        CancellationToken ct = default)
    {
        if (!userApprovedInstall)
        {
            return new UpdateInstallResult(false, false, false, false,
                "Update installation requires explicit user approval before proceeding.");
        }

        if ((_safetySupervisor.IsAnyIntensiveToolRunning || _isDiskBenchmarkActive()) &&
            !userApprovedInterruptingActiveDiagnostic)
        {
            return new UpdateInstallResult(false, false, BlockedByActiveDiagnostic: true, false,
                "An active benchmark or stress test is currently running. Wait for it to finish or confirm interruption before installing the update.");
        }

        if (checkResult.VerifiedManifest is null || checkResult.SelectedAsset is null)
        {
            return new UpdateInstallResult(false, false, false, false,
                "No cryptographically verified update manifest is available.");
        }

        // Re-verify immediately before installing to prevent stale/tampered staging substitution.
        var reverify = VerifyStagedPackage(verifiedStagedPackagePath, checkResult.SelectedAsset, checkResult.IsPortableTarget, ct);
        LatestPackageVerification = reverify;
        if (!reverify.IsValid)
        {
            return new UpdateInstallResult(false, false, false, false,
                reverify.FailureReason ?? reverify.Summary);
        }

        // Persist latest settings & back up user settings + SQLite history before stopping monitoring.
        try
        {
            await _settingsService.SaveAsync(_settingsService.Current, ct).ConfigureAwait(false);
        }
        catch { }

        string dataBackupDir = CreateUserDataBackup(_dataDirectory, _installedVersion.ToString());
        string binaryBackupDir = Path.Combine(
            Path.GetDirectoryName(_applicationDirectory) ?? _dataDirectory,
            $".SystemPulsePro_Backup_v{_installedVersion}_{DateTime.UtcNow:yyyyMMddHHmmss}");

        var journal = new PendingUpdateJournal
        {
            FromVersion = _installedVersion.ToString(),
            ToVersion = checkResult.VerifiedManifest.Version,
            IsPortableMode = IsPortableMode,
            InstallDirectory = _applicationDirectory,
            BackupDirectory = binaryBackupDir,
            DataBackupDirectory = dataBackupDir,
            RelaunchStandardModeAuthorized = authorizeStandardModeRelaunch,
            Status = "Pending"
        };
        WritePendingJournal(journal);

        // Stop active diagnostic (only if user explicitly approved interruption) and cleanly stop monitoring / hardware handles.
        if (_safetySupervisor.IsAnyIntensiveToolRunning)
            _safetySupervisor.RequestEmergencyStop("User approved stopping active diagnostic to apply software update.");

        if (prepareForShutdownAsync is not null)
            await prepareForShutdownAsync().ConfigureAwait(false);

        int currentPid = Environment.ProcessId;

        if (!IsPortableMode)
        {
            var args = new List<string>
            {
                "--upgrade",
                "--silent",
                "--wait-for-pid", currentPid.ToString(CultureInfo.InvariantCulture),
                "--install-dir", _applicationDirectory,
                "--journal", GetJournalPath()
            };
            if (authorizeStandardModeRelaunch)
                args.Add("--relaunch-standard");

            bool started = _processStarter(verifiedStagedPackagePath, args.ToArray());
            if (!started)
            {
                TryDeleteFile(GetJournalPath());
                return new UpdateInstallResult(false, false, false, false,
                    "Failed to launch verified update installer.", dataBackupDir);
            }

            return new UpdateInstallResult(true, RequiresApplicationExit: true, false, false,
                $"Verified installer v{checkResult.VerifiedManifest.Version} launched. Settings & history backed up to {dataBackupDir}.",
                dataBackupDir);
        }
        else
        {
            // Portable Mode: NEVER convert to installed edition. Use isolated out-of-process SystemPulsePro.Updater.exe.
            string extractedDir = Path.Combine(Path.GetDirectoryName(verifiedStagedPackagePath)!, "verified_portable_extract");
            string updaterSource = File.Exists(Path.Combine(extractedDir, "SystemPulsePro.Updater.exe"))
                ? Path.Combine(extractedDir, "SystemPulsePro.Updater.exe")
                : Path.Combine(_applicationDirectory, "SystemPulsePro.Updater.exe");

            if (!File.Exists(updaterSource))
            {
                TryDeleteFile(GetJournalPath());
                return new UpdateInstallResult(false, false, false, false,
                    "Portable update helper (SystemPulsePro.Updater.exe) was not found.", dataBackupDir);
            }

            // Copy helper outside application directory so application directory files can be atomically swapped.
            string helperStageDir = Path.Combine(_stagingRootDirectory, $"helper_{journal.TransactionId}");
            Directory.CreateDirectory(helperStageDir);
            string helperExe = Path.Combine(helperStageDir, "SystemPulsePro.Updater.exe");
            File.Copy(updaterSource, helperExe, overwrite: true);

            // Copy required managed runtime/dll neighbor if framework-dependent, or rely on apphost in staging dir.
            string updaterDllSource = Path.ChangeExtension(updaterSource, ".dll");
            if (File.Exists(updaterDllSource))
                File.Copy(updaterDllSource, Path.ChangeExtension(helperExe, ".dll"), overwrite: true);
            string updaterDeps = Path.ChangeExtension(updaterSource, ".deps.json");
            if (File.Exists(updaterDeps))
                File.Copy(updaterDeps, Path.ChangeExtension(helperExe, ".deps.json"), overwrite: true);
            string updaterRuntimeCfg = Path.ChangeExtension(updaterSource, ".runtimeconfig.json");
            if (File.Exists(updaterRuntimeCfg))
                File.Copy(updaterRuntimeCfg, Path.ChangeExtension(helperExe, ".runtimeconfig.json"), overwrite: true);

            var args = new List<string>
            {
                "--apply-portable",
                "--wait-for-pid", currentPid.ToString(CultureInfo.InvariantCulture),
                "--target-dir", _applicationDirectory,
                "--staged-dir", extractedDir,
                "--backup-dir", binaryBackupDir,
                "--journal", GetJournalPath()
            };
            if (authorizeStandardModeRelaunch)
                args.Add("--relaunch-standard");

            bool started = _processStarter(helperExe, args.ToArray());
            if (!started)
            {
                TryDeleteFile(GetJournalPath());
                return new UpdateInstallResult(false, false, false, false,
                    "Failed to start Portable Mode update helper.", dataBackupDir);
            }

            return new UpdateInstallResult(true, RequiresApplicationExit: true, false, false,
                $"Portable update v{checkResult.VerifiedManifest.Version} staged. Preserving portable.mode and data\\; backup created.",
                binaryBackupDir);
        }
    }

    public PendingUpdateJournal? TryReadPendingRecoveryJournal()
    {
        string path = GetJournalPath();
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<PendingUpdateJournal>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch
        {
            return null;
        }
    }

    public Task<string?> RecoverInterruptedUpdateIfPresentAsync(CancellationToken ct = default)
    {
        var journal = TryReadPendingRecoveryJournal();
        if (journal is null)
            return Task.FromResult<string?>(null);

        string journalPath = GetJournalPath();
        if (string.Equals(journal.Status, "Completed", StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(journalPath);
            return Task.FromResult<string?>(null);
        }

        if (string.Equals(journal.Status, "RolledBack", StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(journalPath);
            return Task.FromResult<string?>(
                $"Previous update to v{journal.ToVersion} did not complete and was automatically rolled back to v{journal.FromVersion}.");
        }

        // Interrupted before completion: restore backed-up user settings/DB if missing or corrupted.
        bool restoredAny = false;
        if (!string.IsNullOrWhiteSpace(journal.DataBackupDirectory) && Directory.Exists(journal.DataBackupDirectory))
        {
            foreach (var file in new[] { "settings.json", "systempulse.db", "history.db" })
            {
                string src = Path.Combine(journal.DataBackupDirectory, file);
                string dst = Path.Combine(_dataDirectory, file);
                if (File.Exists(src) && (!File.Exists(dst) || new FileInfo(dst).Length == 0))
                {
                    try
                    {
                        Directory.CreateDirectory(_dataDirectory);
                        File.Copy(src, dst, overwrite: true);
                        restoredAny = true;
                    }
                    catch { }
                }
            }
        }

        TryDeleteFile(journalPath);
        string message = restoredAny
            ? $"Recovered from an interrupted update to v{journal.ToVersion} and restored preserved settings/history."
            : $"Cleared an interrupted update journal for v{journal.ToVersion}; SystemPulse Pro v{_installedVersion} remains intact.";

        return Task.FromResult<string?>(message);
    }

    private string GetJournalPath() => Path.Combine(_dataDirectory, "pending-update.json");

    private void WritePendingJournal(PendingUpdateJournal journal)
    {
        Directory.CreateDirectory(_dataDirectory);
        string tmp = GetJournalPath() + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(journal, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, GetJournalPath(), overwrite: true);
    }

    private static string CreateUserDataBackup(string dataDir, string versionLabel)
    {
        string backupDir = Path.Combine(dataDir, "UpdateBackups", $"v{versionLabel}_{DateTime.UtcNow:yyyyMMddHHmmss}");
        Directory.CreateDirectory(backupDir);
        foreach (string name in new[] { "settings.json", "systempulse.db", "history.db" })
        {
            string src = Path.Combine(dataDir, name);
            if (File.Exists(src))
            {
                try { File.Copy(src, Path.Combine(backupDir, name), overwrite: true); } catch { }
            }
        }
        return backupDir;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> requestFactory,
        TimeSpan perAttemptTimeout,
        CancellationToken ct)
    {
        Exception? lastException = null;
        for (int attempt = 1; attempt <= MaxHttpRetries; attempt++)
        {
            using var req = requestFactory();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(perAttemptTimeout);

            try
            {
                var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token)
                    .ConfigureAwait(false);

                if ((int)resp.StatusCode >= 500 && attempt < MaxHttpRetries)
                {
                    resp.Dispose();
                    await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), ct).ConfigureAwait(false);
                    continue;
                }

                return resp;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < MaxHttpRetries && (IsOfflineOrNetworkException(ex) || ex is TaskCanceledException))
            {
                lastException = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), ct).ConfigureAwait(false);
            }
        }

        throw lastException ?? new HttpRequestException("HTTP request failed after retries.");
    }

    private static bool IsGitHubRateLimited(HttpResponseMessage resp, out DateTime? resetUtc)
    {
        resetUtc = null;
        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            resetUtc = TryParseResetHeader(resp);
            return true;
        }

        if (resp.StatusCode == HttpStatusCode.Forbidden &&
            resp.Headers.TryGetValues("X-RateLimit-Remaining", out var vals) &&
            vals.Any(v => v.Trim() == "0"))
        {
            resetUtc = TryParseResetHeader(resp);
            return true;
        }

        return false;
    }

    private static DateTime? TryParseResetHeader(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("X-RateLimit-Reset", out var vals))
        {
            string? raw = vals.FirstOrDefault();
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixSec) && unixSec > 0)
                return DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime;
        }
        return null;
    }

    private static bool IsOfflineOrNetworkException(Exception ex) =>
        ex is HttpRequestException or SocketException ||
        (ex.InnerException is not null && IsOfflineOrNetworkException(ex.InnerException));

    private static string ResolveDefaultDataDirectory(string appDir, bool portable) =>
        portable
            ? Path.Combine(appDir, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro");

    private static bool DefaultStartDetachedProcess(string exePath, string[] arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
            };
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            return p is not null;
        }
        catch
        {
            return false;
        }
    }

    private UpdateCheckResult StoreCheckResult(UpdateCheckResult result)
    {
        LatestCheckResult = result;
        return result;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    public void Dispose()
    {
        lock (_downloadLock)
        {
            _pauseCts?.Dispose();
            _pauseCts = null;
        }
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }
        [JsonPropertyName("name")]
        public string? Name { get; set; }
        [JsonPropertyName("body")]
        public string? Body { get; set; }
        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }
        [JsonPropertyName("draft")]
        public bool Draft { get; set; }
        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }
        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }
        [JsonPropertyName("size")]
        public long Size { get; set; }
    }
}
