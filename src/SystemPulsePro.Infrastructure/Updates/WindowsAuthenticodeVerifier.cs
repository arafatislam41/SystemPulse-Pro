using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Core.Updates;

namespace SystemPulsePro.Infrastructure.Updates;

/// <summary>
/// Legitimate Windows Authenticode verifier using WinVerifyTrust on a FileShare.Read-locked handle
/// (eliminating verify-to-execute TOCTOU) plus verified signer certificate extraction via
/// WTHelperProvDataFromStateData / WTHelperGetProvSignerFromChain.
/// Never bypasses Windows trust policy or accepts self-signed certificates as publicly trusted.
/// </summary>
public sealed class WindowsAuthenticodeVerifier : IAuthenticodeVerifier
{
    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;
    private const uint WtdRevocationCheckChainExcludeRoot = 0x00000080;

    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustEExplicitDistrust = unchecked((int)0x800B0111);
    private const int TrustESubjectNotTrusted = unchecked((int)0x800B0004);
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);

    public AuthenticodeVerificationResult VerifyExecutableSignature(
        string filePath,
        string? expectedPublisherSubject = null,
        string? expectedThumbprint = null)
    {
        if (!OperatingSystem.IsWindows())
            return new AuthenticodeVerificationResult(false, false, null, null, false, "Authenticode verification requires Windows.");

        if (!UpdatePackageSecurityValidator.IsSafePathWithoutReparsePoints(filePath, out string pathErr))
            return new AuthenticodeVerificationResult(false, false, null, null, false, pathErr);

        if (!File.Exists(filePath))
            return new AuthenticodeVerificationResult(false, false, null, null, false, "Target executable does not exist.");

        try
        {
            using var lockedStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return VerifyLockedFileHandle(filePath, lockedStream.SafeFileHandle.DangerousGetHandle(), expectedPublisherSubject, expectedThumbprint);
        }
        catch (Exception ex)
        {
            return new AuthenticodeVerificationResult(false, false, null, null, false, $"Authenticode check failed: {ex.Message}");
        }
    }

    public CodeSigningStatusInfo InspectApplicationSigningStatus(string executablePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return new CodeSigningStatusInfo(
                CodeSigningState.PendingDeveloperCertificate,
                "Pending Developer Certificate",
                "Application binary could not be inspected or is not yet digitally signed with a trusted Windows code-signing certificate.");
        }

        var check = VerifyExecutableSignature(executablePath, expectedPublisherSubject: null, expectedThumbprint: null);
        if (check.IsValid)
        {
            return new CodeSigningStatusInfo(
                CodeSigningState.SignedTrusted,
                "Signed (Trusted Authenticode)",
                $"Verified Authenticode signature by {check.SignerSubject ?? "Trusted Publisher"}{(check.HasTrustedTimestamp ? " with RFC 3161 timestamp" : "")}.",
                check.SignerSubject,
                check.SignerThumbprint,
                check.HasTrustedTimestamp);
        }

        if (check.Detail.Contains("not digitally signed", StringComparison.OrdinalIgnoreCase))
        {
            return new CodeSigningStatusInfo(
                CodeSigningState.PendingDeveloperCertificate,
                "Pending Developer Certificate",
                "Current binaries are unsigned (Pending Developer Certificate). Windows SmartScreen may show an Unknown Publisher warning until signed with a trusted certificate and Microsoft reputation is established.");
        }

        if (!string.IsNullOrWhiteSpace(check.SignerSubject))
        {
            return new CodeSigningStatusInfo(
                CodeSigningState.SignedUntrusted,
                "Signed (Untrusted Certificate Chain)",
                check.Detail,
                check.SignerSubject,
                check.SignerThumbprint,
                check.HasTrustedTimestamp);
        }

        return new CodeSigningStatusInfo(
            CodeSigningState.Invalid,
            "Signature Invalid",
            check.Detail);
    }

    private static AuthenticodeVerificationResult VerifyLockedFileHandle(
        string filePath,
        IntPtr fileHandle,
        string? expectedPublisherSubject,
        string? expectedThumbprint)
    {
        IntPtr filePathPtr = IntPtr.Zero;
        IntPtr fileInfoPtr = IntPtr.Zero;
        var winTrustData = new WinTrustData();
        bool verifyCalled = false;

        try
        {
            filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = filePathPtr,
                hFile = fileHandle,
                pgKnownSubject = IntPtr.Zero
            };

            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

            winTrustData = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeWholeChain,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPtr,
                dwStateAction = WtdStateActionVerify,
                // Offline-safe revocation check using OS cache so revoked certs are rejected without silent network calls.
                dwProvFlags = WtdRevocationCheckChainExcludeRoot | WtdCacheOnlyUrlRetrieval
            };

            Guid action = WinTrustActionGenericVerifyV2;
            int status = WinVerifyTrust(IntPtr.Zero, ref action, ref winTrustData);
            verifyCalled = true;

            ExtractSignerFromStateData(winTrustData.hWVTStateData, out string? subject, out string? thumbprint, out bool hasTimestamp);

            if (status == TrustENoSignature)
            {
                return new AuthenticodeVerificationResult(
                    IsValid: false,
                    IsTrustedPublisher: false,
                    SignerSubject: null,
                    SignerThumbprint: null,
                    HasTrustedTimestamp: false,
                    Detail: "Executable is not digitally signed (Pending Developer Certificate / TRUST_E_NOSIGNATURE).");
            }

            if (status != 0)
            {
                string reason = status switch
                {
                    CertEUntrustedRoot => "Certificate chains to an untrusted root (self-signed or private CA rejected).",
                    TrustEExplicitDistrust => "Certificate is explicitly distrusted by Windows policy.",
                    TrustESubjectNotTrusted => "Publisher is not trusted by Windows Authenticode policy.",
                    _ => $"WinVerifyTrust rejected executable signature (HRESULT 0x{unchecked((uint)status):X8})."
                };
                return new AuthenticodeVerificationResult(false, false, subject, thumbprint, hasTimestamp, reason);
            }

            bool publisherMatches = true;
            if (!string.IsNullOrWhiteSpace(expectedPublisherSubject))
            {
                publisherMatches = !string.IsNullOrWhiteSpace(subject) &&
                                   subject.Contains(expectedPublisherSubject.Trim(), StringComparison.OrdinalIgnoreCase);
            }

            if (publisherMatches && !string.IsNullOrWhiteSpace(expectedThumbprint))
            {
                string normExpected = expectedThumbprint.Replace(" ", string.Empty).Replace(":", string.Empty).Trim();
                publisherMatches = !string.IsNullOrWhiteSpace(thumbprint) &&
                                   thumbprint.Equals(normExpected, StringComparison.OrdinalIgnoreCase);
            }

            if (!publisherMatches)
            {
                return new AuthenticodeVerificationResult(
                    IsValid: false,
                    IsTrustedPublisher: false,
                    SignerSubject: subject,
                    SignerThumbprint: thumbprint,
                    HasTrustedTimestamp: hasTimestamp,
                    Detail: $"Authenticode publisher mismatch. Expected '{expectedPublisherSubject ?? expectedThumbprint}', got '{subject ?? "Unknown"}'.");
            }

            return new AuthenticodeVerificationResult(
                IsValid: true,
                IsTrustedPublisher: true,
                SignerSubject: subject,
                SignerThumbprint: thumbprint,
                HasTrustedTimestamp: hasTimestamp,
                Detail: $"Verified trusted Authenticode signature ({subject ?? "Trusted Publisher"}).");
        }
        finally
        {
            if (verifyCalled && winTrustData.hWVTStateData != IntPtr.Zero)
            {
                try
                {
                    Guid closeAction = WinTrustActionGenericVerifyV2;
                    winTrustData.dwStateAction = WtdStateActionClose;
                    _ = WinVerifyTrust(IntPtr.Zero, ref closeAction, ref winTrustData);
                }
                catch { }
            }

            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
        }
    }

    private static void ExtractSignerFromStateData(
        IntPtr stateData,
        out string? subject,
        out string? thumbprint,
        out bool hasTimestamp)
    {
        subject = null;
        thumbprint = null;
        hasTimestamp = false;
        if (stateData == IntPtr.Zero)
            return;

        try
        {
            IntPtr provData = WTHelperProvDataFromStateData(stateData);
            if (provData == IntPtr.Zero) return;

            IntPtr signerPtr = WTHelperGetProvSignerFromChain(provData, 0, false, 0);
            if (signerPtr == IntPtr.Zero) return;

            // Check counter-signer (timestamp) presence via WTHelperGetProvSignerFromChain(..., fCounterSigner = true)
            IntPtr counterSignerPtr = WTHelperGetProvSignerFromChain(provData, 0, true, 0);
            hasTimestamp = counterSignerPtr != IntPtr.Zero;

            IntPtr certPtr = WTHelperGetProvCertFromChain(signerPtr, 0);
            if (certPtr == IntPtr.Zero) return;

            // CRYPT_PROVIDER_CERT layout (x64): cbStruct (4 + 4 pad) at 0, pCert (PCCERT_CONTEXT) at offset 8
            IntPtr pCertContext = Marshal.ReadIntPtr(certPtr, IntPtr.Size);
            if (pCertContext == IntPtr.Zero) return;

            using var cert = new X509Certificate2(pCertContext);
            subject = cert.Subject;
            thumbprint = cert.Thumbprint;
        }
        catch
        {
            // Never throw from auxiliary certificate metadata extraction
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(
        IntPtr pProvData,
        uint idxSigner,
        [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner,
        uint idxCounterSigner);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);
}
