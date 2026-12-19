using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SystemPulsePro.Core.Updates;

/// <summary>
/// Cryptographically verifies signed release update manifests and enforces schema,
/// architecture, HTTPS origin, channel, and anti-downgrade / anti-rollback policies.
/// Never accepts unsigned SHA-256 text files as trusted update metadata.
/// </summary>
public static class UpdateManifestVerifier
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static SignedUpdateManifestEnvelope CreateSignedEnvelope(
        UpdateManifest manifest,
        ECDsa signingKey,
        string keyId = "systempulsepro-release-v1")
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(signingKey);
        if (string.IsNullOrWhiteSpace(keyId))
            throw new ArgumentException("Key ID is required.", nameof(keyId));

        string manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            WriteIndented = false
        });
        byte[] payloadBytes = Encoding.UTF8.GetBytes(manifestJson);
        byte[] sig = signingKey.SignData(payloadBytes, HashAlgorithmName.SHA256);

        return new SignedUpdateManifestEnvelope
        {
            EnvelopeVersion = 1,
            Algorithm = "ECDSA-P256-SHA256",
            KeyId = keyId.Trim(),
            ManifestJson = manifestJson,
            SignatureBase64 = Convert.ToBase64String(sig)
        };
    }

    public static ManifestVerificationResult VerifySignedEnvelope(
        string envelopeJson,
        SemanticVersion installedVersion,
        UpdateChannel selectedChannel,
        UpdateSecurityPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (string.IsNullOrWhiteSpace(envelopeJson))
            return Fail("Signed update manifest envelope is empty.");

        if (Encoding.UTF8.GetByteCount(envelopeJson) > policy.MaxManifestBytes)
            return Fail("Signed update manifest exceeds maximum allowed size.");

        SignedUpdateManifestEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<SignedUpdateManifestEnvelope>(envelopeJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return Fail($"Update manifest envelope JSON is malformed: {ex.Message}");
        }

        if (envelope is null)
            return Fail("Update manifest envelope could not be parsed.");

        return VerifySignedEnvelope(envelope, installedVersion, selectedChannel, policy);
    }

    public static ManifestVerificationResult VerifySignedEnvelope(
        SignedUpdateManifestEnvelope envelope,
        SemanticVersion installedVersion,
        UpdateChannel selectedChannel,
        UpdateSecurityPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(policy);

        if (envelope.EnvelopeVersion != 1)
            return Fail($"Unsupported manifest envelope version {envelope.EnvelopeVersion}.");

        if (string.IsNullOrWhiteSpace(envelope.ManifestJson))
            return Fail("Signed manifest envelope contains no manifest payload.");

        if (policy.RequireSignedManifest)
        {
            if (!string.Equals(envelope.Algorithm, "ECDSA-P256-SHA256", StringComparison.OrdinalIgnoreCase))
                return Fail($"Unsupported manifest signature algorithm '{envelope.Algorithm}'.");

            if (string.IsNullOrWhiteSpace(envelope.KeyId))
                return Fail("Signed manifest envelope is missing KeyId.");

            if (string.IsNullOrWhiteSpace(envelope.SignatureBase64))
                return Fail("Update manifest is unsigned. Unsigned manifests and plain SHA-256 text files are rejected.");

            if (!policy.TrustedManifestPublicKeysSpkiBase64.TryGetValue(envelope.KeyId, out string? spkiBase64) ||
                string.IsNullOrWhiteSpace(spkiBase64))
            {
                return Fail(policy.TrustedManifestPublicKeysSpkiBase64.Count == 0
                    ? "Trusted manifest verification key is pending developer release signing configuration."
                    : $"Manifest signing key '{envelope.KeyId}' is not in the trusted verification keyring.");
            }

            byte[] signatureBytes;
            byte[] spkiBytes;
            try
            {
                signatureBytes = Convert.FromBase64String(envelope.SignatureBase64);
                spkiBytes = Convert.FromBase64String(spkiBase64);
            }
            catch (FormatException)
            {
                return Fail("Manifest signature or verification key is not valid Base64.");
            }

            bool sigValid;
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(spkiBytes, out _);
                byte[] payloadBytes = Encoding.UTF8.GetBytes(envelope.ManifestJson);
                sigValid = ecdsa.VerifyData(payloadBytes, signatureBytes, HashAlgorithmName.SHA256);
            }
            catch (CryptographicException ex)
            {
                return Fail($"Cryptographic signature verification failed: {ex.Message}");
            }

            if (!sigValid)
                return Fail("Update manifest cryptographic signature is INVALID (payload may have been modified or forged).");
        }

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(envelope.ManifestJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return Fail($"Inner update manifest JSON is malformed: {ex.Message}");
        }

        if (manifest is null)
            return Fail("Inner update manifest could not be parsed.");

        return ValidateManifestStructureAndPolicy(manifest, installedVersion, selectedChannel, policy, envelope.KeyId);
    }

    public static ManifestVerificationResult ValidateManifestStructureAndPolicy(
        UpdateManifest manifest,
        SemanticVersion installedVersion,
        UpdateChannel selectedChannel,
        UpdateSecurityPolicy policy,
        string? verifiedKeyId)
    {
        if (manifest.SchemaVersion != 1)
            return Fail($"Unsupported update manifest schema version {manifest.SchemaVersion}.");

        if (!string.Equals(manifest.ProductName, policy.ExpectedProductName, StringComparison.Ordinal))
            return Fail($"Manifest product mismatch: expected '{policy.ExpectedProductName}', got '{manifest.ProductName}'.");

        if (!string.Equals(manifest.Architecture, policy.ExpectedArchitecture, StringComparison.OrdinalIgnoreCase))
            return Fail($"Manifest architecture mismatch: expected '{policy.ExpectedArchitecture}', got '{manifest.Architecture}'.");

        if (manifest.RequiresKernelDriverInstall)
            return Fail("Update manifest requests silent kernel driver installation, which is prohibited.");

        if (!SemanticVersion.TryParse(manifest.Version, out var candidateVersion))
            return Fail($"Manifest version '{manifest.Version}' is not a valid semantic version.");

        // Channel filtering: Stable channel must never accept pre-release/Beta manifests.
        if (selectedChannel == UpdateChannel.Stable &&
            (candidateVersion.IsPrerelease || manifest.Channel == UpdateChannel.Beta))
        {
            return Fail($"Release v{candidateVersion} belongs to the Beta channel and is excluded by the Stable update channel.");
        }

        // Anti-downgrade / anti-rollback protection: reject older or equal versions cleanly.
        int cmp = candidateVersion.CompareTo(installedVersion);
        if (cmp < 0)
        {
            return new ManifestVerificationResult(
                IsValid: false,
                Manifest: manifest,
                ParsedVersion: candidateVersion,
                Reason: $"Downgrade/rollback blocked: manifest version v{candidateVersion} is older than installed v{installedVersion}.",
                VerifiedKeyId: verifiedKeyId,
                IsDowngradeBlocked: true);
        }

        if (manifest.InstallerAsset is null && manifest.PortableAsset is null)
            return Fail("Manifest declares neither an installer nor a portable update package.");

        if (manifest.InstallerAsset is not null)
        {
            string? err = ValidateAssetDescriptor(manifest.InstallerAsset, expectedKind: "installer", expectedExtension: ".exe", policy);
            if (err is not null) return Fail(err);
        }

        if (manifest.PortableAsset is not null)
        {
            string? err = ValidateAssetDescriptor(manifest.PortableAsset, expectedKind: "portable", expectedExtension: ".zip", policy);
            if (err is not null) return Fail(err);
        }

        return new ManifestVerificationResult(
            IsValid: true,
            Manifest: manifest,
            ParsedVersion: candidateVersion,
            Reason: "Manifest signature and policy checks passed.",
            VerifiedKeyId: verifiedKeyId,
            IsDowngradeBlocked: false);
    }

    public static string? ValidateAssetDescriptor(
        UpdateAssetDescriptor asset,
        string expectedKind,
        string expectedExtension,
        UpdateSecurityPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(asset.FileName) ||
            asset.FileName.Contains("..", StringComparison.Ordinal) ||
            asset.FileName.Contains('\\') ||
            asset.FileName.Contains('/') ||
            Path.IsPathRooted(asset.FileName))
        {
            return $"Asset filename '{asset.FileName}' is unsafe or contains path traversal characters.";
        }

        if (!asset.FileName.EndsWith(expectedExtension, StringComparison.OrdinalIgnoreCase))
            return $"Asset '{asset.FileName}' does not have expected extension '{expectedExtension}'.";

        if (!string.Equals(asset.PackageKind, expectedKind, StringComparison.OrdinalIgnoreCase))
            return $"Asset '{asset.FileName}' kind '{asset.PackageKind}' does not match '{expectedKind}'.";

        if (!string.Equals(asset.Architecture, policy.ExpectedArchitecture, StringComparison.OrdinalIgnoreCase))
            return $"Asset '{asset.FileName}' architecture '{asset.Architecture}' does not match '{policy.ExpectedArchitecture}'.";

        if (asset.SizeBytes <= 0 || asset.SizeBytes > policy.MaxPackageBytes)
            return $"Asset '{asset.FileName}' size {asset.SizeBytes} bytes is outside permitted bounds.";

        if (!IsValidSha256Hex(asset.Sha256))
            return $"Asset '{asset.FileName}' does not declare a valid 64-character SHA-256 digest.";

        if (!IsAllowedHttpsDownloadUrl(asset.DownloadUrl, policy))
            return $"Asset download URL '{asset.DownloadUrl}' is not on an allowed official HTTPS endpoint.";

        return null;
    }

    public static bool IsAllowedHttpsDownloadUrl(string? url, UpdateSecurityPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        string normalized = uri.AbsoluteUri;
        return policy.AllowedDownloadPrefixes.Any(prefix =>
            normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsValidSha256Hex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 64)
            return false;

        foreach (char c in hex)
        {
            bool isHex = (c is >= '0' and <= '9') || (c is >= 'a' and <= 'f') || (c is >= 'A' and <= 'F');
            if (!isHex) return false;
        }
        return true;
    }

    private static ManifestVerificationResult Fail(string reason) =>
        new(false, null, null, reason, null, false);
}
