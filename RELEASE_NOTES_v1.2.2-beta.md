# SystemPulse Pro v1.2.2 — Public Beta

**Release Tag:** `v1.2.2-beta`  
**Release Type:** Pre-release (Public Beta)  
**Developer:** Md. Arafat Islam — Computer Science and Engineering (CSE) Student, United International University (UIU), Bangladesh  
**Affiliation Notice:** Independent student project. United International University (UIU) is listed solely as the developer's academic affiliation and does not own, sponsor, or officially endorse this software.  
**License:** MIT License for first-party source code (`LICENSE`). Third-party libraries, bundled `smartctl.exe` (GPLv2), and optional external `PawnIO` (not bundled) remain under their respective licenses (`THIRD_PARTY_LICENSES.txt`).

---

## Highlights & Major Improvements

- **All 27 Modules Preserved** in a clean 9-root collapsible tree navigation (`Overview`, `Hardware`, `Storage`, `Performance`, `Diagnostics`, `System and Power`, `History, Alerts and Reports`, `Settings`, `About`).
- **Secure In-App Application Updater:** Checks official GitHub Releases (`Stable` and `Beta` channels) over HTTPS with SemVer comparison, SHA-256 verification, signed manifest verification, Authenticode trust checks, atomic portable rollback, and zero telemetry uploads.
- **Native Window Management & Zero-Deadlock Async Shutdown:** Persistent multi-monitor window placement, off-screen & disconnected-monitor recovery, DPI-aware clamping, and a thread-safe idempotent `WindowShutdownCoordinator` eliminating WPF UI-thread shutdown deadlocks.
- **Hardened Windows Installer:** Per-user installation, clean install / upgrade / repair / manifest-bounded uninstall, protected Windows root & non-empty third-party directory guards, settings/history preservation on upgrade, and strict Finish-only launch gating (`SetupCompletionController`).
- **Hardware Safety & Sensor Accuracy:** Fail-closed physical-disk benchmark blocking via `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` (protecting deteriorating HDDs), 6s/8s stale-telemetry abort, strict multi-GPU adapter matching, `Win32JobObject` worker isolation, canonical WDK PCIe link readout, zero fabricated HDD health percentages, D3D Shared Memory exclusion from dedicated VRAM, SMBIOS 29/30 (`LPDDR3`/`LPDDR4`) fix, official-Provider Event Log XPath, USB/Removable exclusion from PC age, and locale-invariant WHEA XPath.
- **Security, Privacy & Compliance:** Machine-readable CycloneDX 1.5 SBOM (`SBOM-1.2.2-beta.cdx.json`, 27 shipped components), SHA-256 pinned `smartctl.exe`, `DefaultDllImportSearchPaths(System32)`, greedy privacy redaction + 256 KiB rotating `error.log`, CSV/TSV formula neutralization, exact `Uri.Host` URL allowlist, and 64-bit NVMe IOCTL payload bounds.

---

## Verified Performance & Stability (30-Minute Passive Soak)

Measured on the `v1.2.2` Release build during an uninterrupted 30-minute passive monitoring run (`2000 ms` polling, read-only):

- **Active Average CPU:** `0.10%` (`0.06–0.09%` steady-state) · **Minimized Average CPU:** `0.07%`
- **Private Memory:** `120.0 → 124.1 MB` (`+4.2 MB`) · **Managed Heap:** `7.8 → 8.2 MB` (`+0.3 MB`)
- **OS Handles:** `901 → 899` (`-2`, zero handle leak) · **Threads:** `38 → 26`
- **Polling Latency:** `68.6 ms` average (`857 ms` max across `871` organic polls)
- **UI Thread Responsiveness:** `0.09 ms` average ping (`0.39 ms` max)
- **SQLite Storage:** `+40.0 KB` over 30 minutes, `0 B` WAL after clean checkpoint
- **Graceful Shutdown:** `115 ms`, exit code `0`, `0` orphaned subprocesses, `0` unhandled errors

---

## Code-Signing & SmartScreen Status

- **Authenticode Status:** **`Pending Developer Certificate` (Unsigned Beta Binaries)**
- Windows Defender SmartScreen may display an *"Unknown publisher"* warning because these beta packages are not yet signed with an external commercial/Microsoft Artifact Signing certificate.
- SystemPulse Pro **never** bypasses SmartScreen, Windows Defender, UAC, Secure Boot, HVCI Memory Integrity, or Driver Signature Enforcement.
- **Updater Restriction:** Because production signature verification is strictly enforced and never weakened, automatic in-app installation of unsigned beta packages remains blocked until trusted signing credentials are configured.

---

## Known Limitations & Honest Disclosures

- **Public Beta Status:** Tested on Windows 10/11 x64 (`166/166` CI-safe automated tests passing, `0` build warnings/errors). Universal physical hardware validation across all OEMs, motherboards, RAID controllers, and GPUs is **not** claimed.
- **Partial Bengali Localization:** `LocalizationCatalog` maintains 100% EN/BN key parity and the main shell, navigation, Dashboard, Settings, About, and Advanced Hardware Access panel switch cleanly to Bengali; however, `491` secondary technical XAML labels (`32.2%` overall XAML coverage) remain English in this beta.
- **Untested Physical Scenarios:** Physical CPU/GPU stress runs, physical disk benchmarks on unhealthy drives, live elevated PawnIO installation, live multi-monitor disconnect / Per-Monitor DPI dragging, and interactive clean-VM Setup wizard execution were not run during automated beta validation.
- **Optional Administrator & PawnIO Access:** Launches in Standard Mode by default without triggering UAC. Optional low-level sensors require explicit user elevation and (where missing) informed user approval to install the official Microsoft-signed PawnIO driver.

---

## Supported Operating Systems

- Windows 10 (64-bit, version 1903+) and Windows 11 (64-bit, x64)
- Self-contained `.NET 10` runtime included in both Installer and Portable packages (no separate .NET installation required).

---

## Installation & SHA-256 Verification

### Installer (`SystemPulsePro-Setup-1.2.2-beta-win-x64.exe`)
1. Download `SystemPulsePro-Setup-1.2.2-beta-win-x64.exe` and `SHA256SUMS-1.2.2-beta.txt`.
2. Verify integrity in PowerShell before running:
   ```powershell
   Get-FileHash .\SystemPulsePro-Setup-1.2.2-beta-win-x64.exe -Algorithm SHA256
   ```
3. Run the installer, review the destination folder, and click **Finish** to complete setup.

### Portable Edition (`SystemPulsePro-1.2.2-beta-win-x64-portable.zip`)
1. Verify SHA-256 against `SHA256SUMS-1.2.2-beta.txt`.
2. Extract to any user-writable folder and run `SystemPulsePro.exe`. Settings and history are stored locally in `.\data\`.

---

## Third-Party Licensing

See `THIRD_PARTY_LICENSES.txt` and `SBOM-1.2.2-beta.cdx.json` for complete attribution, including LibreHardwareMonitorLib (MPL-2.0), Smartmontools `smartctl.exe` 7.5 (GPLv2, bundled unmodified with `COPYING.txt` and `SOURCE_OFFER.txt`), Vortice.Windows / SharpGen.Runtime (MIT), SQLitePCLRaw (Apache-2.0), and HidSharp (Apache-2.0).
