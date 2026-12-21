namespace SystemPulsePro.Core.Updates;

public enum UpdateChannel
{
    Stable,
    Beta
}

public enum UpdateCheckFrequency
{
    OnStartup,
    Daily,
    Weekly,
    ManualOnly
}

public enum UpdateStatusKind
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Paused,
    Verifying,
    ReadyToInstall,
    Installing,
    BlockedByActiveDiagnostic,
    Offline,
    RateLimited,
    VerificationFailed,
    RollbackRecovered,
    Error
}

public enum CodeSigningState
{
    PendingDeveloperCertificate,
    SignedTrusted,
    SignedUntrusted,
    Invalid
}

public sealed record CodeSigningStatusInfo(
    CodeSigningState State,
    string StatusLabel,
    string Detail,
    string? SignerSubject = null,
    string? SignerThumbprint = null,
    bool HasTrustedTimestamp = false);

public sealed record UpdateAssetDescriptor
{
    public string FileName { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = string.Empty;
    public string PackageKind { get; init; } = "installer"; // "installer" or "portable"
    public string Architecture { get; init; } = "win-x64";
    public string? ExpectedPublisherSubject { get; init; }
    public string? ExpectedSignerThumbprint { get; init; }
}

public sealed record UpdateManifest
{
    public int SchemaVersion { get; init; } = 1;
    public string ProductName { get; init; } = "SystemPulse Pro";
    public string Version { get; init; } = string.Empty;
    public UpdateChannel Channel { get; init; } = UpdateChannel.Stable;
    public DateTime PublishedAtUtc { get; init; }
    public string MinimumSupportedOs { get; init; } = "Windows 10 x64 (1903+)";
    public string Architecture { get; init; } = "win-x64";
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public UpdateAssetDescriptor? InstallerAsset { get; init; }
    public UpdateAssetDescriptor? PortableAsset { get; init; }
    public bool RequiresKernelDriverInstall { get; init; } // Always false — never silently install drivers
}

/// <summary>
/// Signed manifest envelope distributed alongside GitHub Release assets.
/// Signature is computed over the exact UTF-8 bytes of ManifestJson using a dedicated offline signing key
/// whose corresponding public key is pinned separately in the application.
/// </summary>
public sealed record SignedUpdateManifestEnvelope
{
    public int EnvelopeVersion { get; init; } = 1;
    public string Algorithm { get; init; } = "ECDSA-P256-SHA256";
    public string KeyId { get; init; } = "systempulsepro-release-v1";
    public string ManifestJson { get; init; } = string.Empty;
    public string SignatureBase64 { get; init; } = string.Empty;
}

public sealed record ManifestVerificationResult(
    bool IsValid,
    UpdateManifest? Manifest,
    SemanticVersion? ParsedVersion,
    string Reason,
    string? VerifiedKeyId = null,
    bool IsDowngradeBlocked = false);

public sealed record AuthenticodeVerificationResult(
    bool IsValid,
    bool IsTrustedPublisher,
    string? SignerSubject,
    string? SignerThumbprint,
    bool HasTrustedTimestamp,
    string Detail);

public sealed record PackageVerificationResult(
    bool IsValid,
    bool ManifestSignatureValid,
    bool Sha256Matches,
    bool AuthenticodeValid,
    bool PublisherMatches,
    string ComputedSha256,
    string Summary,
    string? FailureReason = null,
    string? SignerSubject = null);

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long TotalBytes,
    double PercentComplete,
    double? BytesPerSecond,
    TimeSpan? EstimatedRemaining,
    string StatusText);

public sealed record UpdateCheckResult
{
    public UpdateStatusKind Status { get; init; } = UpdateStatusKind.Idle;
    public string InstalledVersion { get; init; } = string.Empty;
    public string? AvailableVersion { get; init; }
    public UpdateChannel EffectiveChannel { get; init; } = UpdateChannel.Stable;
    public DateTime CheckedAtUtc { get; init; } = DateTime.UtcNow;
    public string StatusMessage { get; init; } = string.Empty;
    public string? ReleaseNotes { get; init; }
    public string? ReleaseUrl { get; init; }
    public long? PackageSizeBytes { get; init; }
    public bool IsPortableTarget { get; init; }
    public bool IsUnsignedManualDownloadRequired { get; init; }
    public string? NewerBetaVersionNotice { get; init; }
    public bool IsManifestCryptographicallyVerified { get; init; }
    public string? VerifiedKeyId { get; init; }
    public UpdateManifest? VerifiedManifest { get; init; }
    public UpdateAssetDescriptor? SelectedAsset { get; init; }
    public DateTime? RateLimitResetUtc { get; init; }
    public bool IsDowngradeRejected { get; init; }
    public string NetworkEndpointDisclosure { get; init; } =
        "https://api.github.com/repos/arafatislam41/SystemPulse-Pro/releases";
}

public sealed record UpdateDownloadResult(
    bool Succeeded,
    bool WasPaused,
    bool WasCancelled,
    string? StagedFilePath,
    long BytesDownloaded,
    PackageVerificationResult? Verification,
    string Message);

public sealed record UpdateInstallResult(
    bool Succeeded,
    bool RequiresApplicationExit,
    bool BlockedByActiveDiagnostic,
    bool RolledBack,
    string Message,
    string? BackupDirectory = null);

/// <summary>
/// Persisted journal written before an update swap so interrupted or crashed updates
/// can automatically recover or roll back on the next startup.
/// </summary>
public sealed record PendingUpdateJournal
{
    public string TransactionId { get; init; } = Guid.NewGuid().ToString("N");
    public DateTime StartedAtUtc { get; init; } = DateTime.UtcNow;
    public string FromVersion { get; init; } = string.Empty;
    public string ToVersion { get; init; } = string.Empty;
    public bool IsPortableMode { get; init; }
    public string InstallDirectory { get; init; } = string.Empty;
    public string BackupDirectory { get; init; } = string.Empty;
    public string DataBackupDirectory { get; init; } = string.Empty;
    public bool RelaunchStandardModeAuthorized { get; init; }
    public string Status { get; init; } = "Pending";
}

/// <summary>
/// Verification policy injected into the updater. Production defaults ALWAYS require signed manifests,
/// official HTTPS endpoints, SHA-256 verification, and Authenticode publisher validation.
/// Isolated tests may supply ephemeral test verification public keys and mock transport/Authenticode verifiers
/// without weakening production policy defaults.
/// </summary>
public sealed record UpdateSecurityPolicy
{
    public const string OfficialRepositoryOwner = "arafatislam41";
    public const string OfficialRepositoryName = "SystemPulse-Pro";
    public const string OfficialReleasesApiUrl = "https://api.github.com/repos/arafatislam41/SystemPulse-Pro/releases";
    public const string OfficialDownloadUrlPrefix = "https://github.com/arafatislam41/SystemPulse-Pro/releases/download/";

    public string ReleasesApiUrl { get; init; } = OfficialReleasesApiUrl;
    public IReadOnlyList<string> AllowedDownloadPrefixes { get; init; } =
    [
        OfficialDownloadUrlPrefix,
        "https://objects.githubusercontent.com/"
    ];

    /// <summary>
    /// Map of KeyId -> SubjectPublicKeyInfo (SPKI) Base64-encoded ECDSA P-256 public key.
    /// Production release signing private keys are NEVER shipped in the repository or application.
    /// </summary>
    public IReadOnlyDictionary<string, string> TrustedManifestPublicKeysSpkiBase64 { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string ExpectedArchitecture { get; init; } = "win-x64";
    public string ExpectedProductName { get; init; } = "SystemPulse Pro";
    public string? ExpectedAuthenticodePublisherSubject { get; init; } = "CN=Md. Arafat Islam";
    public string? ExpectedAuthenticodeThumbprint { get; init; }
    public bool RequireSignedManifest { get; init; } = true;
    public bool RequireAuthenticodeForExecutables { get; init; } = true;
    public bool RejectUnsignedSha256OnlyReleases { get; init; } = true;
    public long MaxManifestBytes { get; init; } = 512 * 1024;
    public long MaxPackageBytes { get; init; } = 250L * 1024 * 1024;
}
