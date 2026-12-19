<#
.SYNOPSIS
    Legitimate Windows Authenticode signing and verification pipeline for SystemPulse Pro first-party binaries.
.DESCRIPTION
    Supports:
      1. Microsoft Artifact Signing (Azure Trusted Signing via Azure.CodeSigning.Dlib.dll + metadata JSON)
      2. Windows SDK SignTool with an OV/EV code-signing certificate (PFX/KSP/HSM via thumbprint or secure env)

    Security & Compliance Rules Enforced:
      - Signs ONLY first-party SystemPulse Pro binaries (SystemPulsePro.exe, SystemPulsePro.Worker.exe,
        SystemPulsePro.Updater.exe, SystemPulsePro.dll, SystemPulsePro.Core.dll,
        SystemPulsePro.Infrastructure.dll, and the final SystemPulsePro-Setup-*.exe).
      - NEVER re-signs third-party binaries (smartctl.exe, LibreHardwareMonitorLib.dll, Vortice.*, e_sqlite3.dll).
      - Uses SHA-256 digest (/fd SHA256) + RFC 3161 trusted timestamp (/tr ... /td SHA256).
      - NEVER creates self-signed certificates for public trust, NEVER removes Mark of the Web,
        and NEVER disables Defender, SmartScreen, Smart App Control, or UAC.
      - If no authorized signing credentials are provided, exits cleanly reporting
        "Pending Developer Certificate" without fabricating a signature.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$TargetDirectory,

    [string]$SetupExecutablePath = "",

    [ValidateSet("Auto", "ArtifactSigning", "SignToolCertificate", "VerifyOnly")]
    [string]$Provider = "Auto",

    [string]$TimestampServer = "http://timestamp.digicert.com",

    [string]$ArtifactSigningDlibPath = $env:AZURE_CODESIGNING_DLIB,
    [string]$ArtifactSigningMetadataPath = $env:AZURE_CODESIGNING_METADATA,
    [string]$CertificateSha1Thumbprint = $env:CODESIGN_CERT_THUMBPRINT,
    [string]$CertificatePfxPath = $env:CODESIGN_CERT_PFX_PATH,
    [string]$CertificatePfxPassword = $env:CODESIGN_CERT_PFX_PASSWORD
)

$ErrorActionPreference = "Stop"

# Strict first-party allowlist — third-party binaries are intentionally excluded to preserve upstream trust & licensing.
$FirstPartyFiles = @(
    "SystemPulsePro.exe",
    "SystemPulsePro.Worker.exe",
    "SystemPulsePro.Updater.exe",
    "SystemPulsePro.dll",
    "SystemPulsePro.Core.dll",
    "SystemPulsePro.Infrastructure.dll"
)

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $kitRoots = @(
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin",
        "${env:ProgramFiles}\Windows Kits\10\bin"
    )
    foreach ($root in $kitRoots) {
        if (Test-Path $root) {
            $found = Get-ChildItem -Path $root -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match "\\x64\\signtool\.exe$" } |
                Sort-Object FullName -Descending |
                Select-Object -First 1
            if ($found) { return $found.FullName }
        }
    }
    return $null
}

$targets = [System.Collections.Generic.List[string]]::new()
foreach ($name in $FirstPartyFiles) {
    $full = Join-Path $TargetDirectory $name
    if (Test-Path $full) {
        $targets.Add((Resolve-Path $full).Path)
    }
}
if (-not [string]::IsNullOrWhiteSpace($SetupExecutablePath) -and (Test-Path $SetupExecutablePath)) {
    $targets.Add((Resolve-Path $SetupExecutablePath).Path)
}

if ($targets.Count -eq 0) {
    throw "No first-party SystemPulse Pro binaries found under '$TargetDirectory'."
}

$resolvedProvider = $Provider
if ($resolvedProvider -eq "Auto") {
    if (-not [string]::IsNullOrWhiteSpace($ArtifactSigningDlibPath) -and -not [string]::IsNullOrWhiteSpace($ArtifactSigningMetadataPath)) {
        $resolvedProvider = "ArtifactSigning"
    }
    elseif (-not [string]::IsNullOrWhiteSpace($CertificateSha1Thumbprint) -or -not [string]::IsNullOrWhiteSpace($CertificatePfxPath)) {
        $resolvedProvider = "SignToolCertificate"
    }
    else {
        $resolvedProvider = "VerifyOnly"
    }
}

if ($resolvedProvider -eq "VerifyOnly") {
    Write-Host "CODE_SIGNING_STATUS=Pending Developer Certificate"
    Write-Host "No trusted developer signing certificate or Microsoft Artifact Signing credentials configured."
    Write-Host "Inspecting current Authenticode status of $($targets.Count) first-party binaries:"
    foreach ($file in $targets) {
        $sig = Get-AuthenticodeSignature -FilePath $file
        $statusLabel = if ($sig.Status -eq "NotSigned") { "Pending Developer Certificate (NotSigned)" } else { "$($sig.Status) ($($sig.SignerCertificate.Subject))" }
        Write-Host "  $(Split-Path $file -Leaf) => $statusLabel"
    }
    exit 0
}

$signTool = Find-SignTool
if (-not $signTool) {
    throw "Windows SDK signtool.exe was not found. Install Windows 10/11 SDK Signing Tools."
}

Write-Host "Using SignTool: $signTool (Provider: $resolvedProvider)"

foreach ($file in $targets) {
    Write-Host "Signing first-party binary: $(Split-Path $file -Leaf)"
    $argsList = [System.Collections.Generic.List[string]]::new()
    $argsList.Add("sign")
    $argsList.Add("/v")
    $argsList.Add("/fd")
    $argsList.Add("SHA256")

    if ($resolvedProvider -eq "ArtifactSigning") {
        if (-not (Test-Path $ArtifactSigningDlibPath)) { throw "Artifact Signing dlib not found: $ArtifactSigningDlibPath" }
        if (-not (Test-Path $ArtifactSigningMetadataPath)) { throw "Artifact Signing metadata JSON not found: $ArtifactSigningMetadataPath" }
        $acsTimestamp = if ($TimestampServer -eq "http://timestamp.digicert.com") { "http://timestamp.acs.microsoft.com" } else { $TimestampServer }
        $argsList.Add("/tr"); $argsList.Add($acsTimestamp)
        $argsList.Add("/td"); $argsList.Add("SHA256")
        $argsList.Add("/dlib"); $argsList.Add($ArtifactSigningDlibPath)
        $argsList.Add("/dmdf"); $argsList.Add($ArtifactSigningMetadataPath)
    }
    elseif ($resolvedProvider -eq "SignToolCertificate") {
        $argsList.Add("/tr"); $argsList.Add($TimestampServer)
        $argsList.Add("/td"); $argsList.Add("SHA256")
        if (-not [string]::IsNullOrWhiteSpace($CertificateSha1Thumbprint)) {
            $argsList.Add("/sha1"); $argsList.Add($CertificateSha1Thumbprint.Trim())
        }
        elseif (-not [string]::IsNullOrWhiteSpace($CertificatePfxPath)) {
            $argsList.Add("/f"); $argsList.Add($CertificatePfxPath)
            if (-not [string]::IsNullOrWhiteSpace($CertificatePfxPassword)) {
                $argsList.Add("/p"); $argsList.Add($CertificatePfxPassword)
            }
        }
        else {
            throw "SignToolCertificate provider requires CertificateSha1Thumbprint or CertificatePfxPath."
        }
    }

    $argsList.Add("/d"); $argsList.Add("SystemPulse Pro")
    $argsList.Add("/du"); $argsList.Add("https://github.com/arafatislam41/SystemPulse-Pro")
    $argsList.Add($file)

    & $signTool @argsList
    if ($LASTEXITCODE -ne 0) {
        throw "SignTool failed for '$file' with exit code $LASTEXITCODE."
    }

    # Immediate independent verification via SignTool /pa AND Windows Get-AuthenticodeSignature
    & $signTool verify /pa /v $file
    if ($LASTEXITCODE -ne 0) {
        throw "SignTool verification failed for '$file'."
    }

    $sig = Get-AuthenticodeSignature -FilePath $file
    if ($sig.Status -ne "Valid") {
        throw "Windows Authenticode verification returned '$($sig.Status)' for '$file'."
    }
    Write-Host "  VERIFIED: $(Split-Path $file -Leaf) | Subject=$($sig.SignerCertificate.Subject) | Timestamp=$($sig.TimeStamperCertificate.Subject)"
}

Write-Host "CODE_SIGNING_STATUS=SignedTrusted"
