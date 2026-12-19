# SystemPulse Pro v1.2.2 — Security, Licensing & SBOM Audit

## 1. Machine-Readable SBOM (`AUD-033` — VERIFIED)

- **Artifact:** `docs/compliance/SBOM_v1.2.2.cdx.json` (CycloneDX 1.5 JSON)
- **Generation Method:** Extracted directly from `obj/project.assets.json` across `SystemPulsePro.App`, `SystemPulsePro.Worker`, `SystemPulsePro.Updater`, and `SystemPulsePro.Setup` (excluding non-Windows `runtime.android/linux/osx/maccatalyst` RID packages), plus bundled `tools/smartmontools/smartctl.exe` (`7.5-r5714`, SHA-256 `b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d`).
- **Total Shipped Components Inventoried:** **27** (26 Windows NuGet libraries with SHA-512 hashes + 1 bundled CLI executable with SHA-256 hash).
- **Automated Verification:** `V122Phase6AuditAndComplianceTests.Aud033_CycloneDxSbom_ContainsAllCriticalShippedComponentsAndValidSmartCtlHash` asserts CycloneDX 1.5 format, presence of `LibreHardwareMonitorLib`, `SharpGen.Runtime`, `SharpGen.Runtime.COM`, `Vortice.Direct3D11`, `Vortice.Mathematics`, `SQLitePCLRaw.bundle_e_sqlite3`, `HidSharp`, `DiskInfoToolkit`, and 64-hex `smartctl.exe` SHA-256.

## 2. Third-Party Licensing & Redistribution Compliance

- **First-Party Code (`src/`, `installer/`, `tests/`):** Copyright © 2026 Md. Arafat Islam, **MIT License** (`LICENSE`).
- **LibreHardwareMonitorLib (`0.9.6`):** **MPL-2.0** (consumed unmodified via NuGet; uses signed PawnIO instead of legacy WinRing0).
- **Smartmontools (`smartctl.exe` 7.5 r5714):** **GPL-2.0-or-later** — bundled strictly as an unmodified standalone CLI process alongside `COPYING.txt`, `AUTHORS.txt`, `README.txt`, `NEWS.txt`, `drivedb.h`, and `SOURCE_OFFER.txt` (3-year written source offer + official GitHub release tarball URL).
- **Vortice.Windows (`3.8.3`) & SharpGen.Runtime (`2.4.2-beta`):** **MIT** — added to `THIRD_PARTY_LICENSES.txt` in Phase 6.
- **SQLitePCLRaw (`2.1.14`) & HidSharp (`2.6.4`):** **Apache-2.0** — documented in `THIRD_PARTY_LICENSES.txt`.
- **PawnIO Signed Kernel Driver (`2.2.0`):** **NOT bundled** in repo, installer, or portable ZIP. Optional external download with explicit informed user consent, SHA-256 pinning, and Authenticode verification in an admin-owned staging directory.

## 3. Security Controls Audit

- **Windows Security Boundaries:** UAC, Windows Defender, SmartScreen, Secure Boot, HVCI Memory Integrity, and Driver Signature Enforcement are strictly preserved; zero bypasses exist.
- **Updater Trust (`Phase 5B`):** Enforces HTTPS official GitHub Releases endpoints, SemVer downgrade protection, SHA-256 digest matching, signed manifest checks, Authenticode trust verification, atomic portable rollback, and rejection of unsigned/tampered packages.
- **Installer Safety (`AUD-004`, `AUD-022`):** Manifest-bounded uninstall, protected Windows root & non-empty third-party directory rejection, removal of unqualified `cmd.exe` shell interpolation, Finish-only launch gating (`SetupCompletionController`).
- **Privacy & Export Sanitization (`AUD-007`, `AUD-024`, `AUD-037`):** Greedy username/path redaction in HTML/CSV/JSON exports and `error.log` (256 KiB rotating cap), spreadsheet formula injection neutralization (`=`, `+`, `-`, `@`) in CSV and TSV while preserving negative numbers, and `0` tracked secret/path hits across `src/`, `installer/`, `tests/`, `.github/`, and remediation docs.
- **Exact URL Host Allowlist (`AUD-036`) & Native IOCTL Bounds (`AUD-037`):** `SystemPrivilegeService.IsAllowedOfficialUrl` validates exact `https` scheme and hostnames (rejecting `pawnio.eu.evil.com`); `CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds` uses 64-bit arithmetic to reject `int` overflows.

## 4. Code Signing Readiness (`AUD-035` — BLOCKED Externally)

- **Status:** **`Pending Developer Certificate`**
- `.github/workflows/release-sign.yml` (with verified `actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9`) and `scripts/sign-release.ps1` support SHA-256 Authenticode + RFC 3161 trusted timestamping once signing secrets are provisioned. No private keys exist in the repository.
