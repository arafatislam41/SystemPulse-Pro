# SystemPulse Pro `v1.1.3` — Release Notes (Local Development Branch — Pending Review)

**Date**: 2026-12-09  
**Branch**: `dev/v1.1.3` *(public `v1.1.2-beta` release on `main` preserved untouched)*  
**Product**: SystemPulse Pro (`v1.1.3`)  
**Developer**: Md. Arafat Islam ([iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)) — Student, Computer Science and Engineering (CSE), United International University (UIU), Bangladesh  
**Copyright**: © 2026 Md. Arafat Islam  
*(Independent student project — UIU is listed solely as academic affiliation and does not own, sponsor, or officially endorse this software.)*

---

## Highlights of `v1.1.3`

### 1. Official CrystalDiskInfo `v9.9.5` & CrystalDiskMark `v9.0.3` Upstream Integration
- **CrystalDiskInfo-Equivalent Storage Diagnostics** (clean-room C#, MIT reference): Native Windows read-only `IOCTL_STORAGE_QUERY_PROPERTY` NVMe SMART Log (`LID=0x02`) & Identify Controller (`CNS=0x01`) probing, native `CfgMgr32` + `SetupAPI` PCIe transfer mode detection (`PCIe 4.0 x4 | PCIe 4.0 x4`), vendor-calibrated SSD wear/write decoding, and exact `CheckDiskStatus` (`Good` / `Caution` / `Bad` / `Unknown`) evaluation.
- **CrystalDiskMark-Compatible Benchmarking & Strict Read-Only Safety**: Official `CrystalDiskMarkDefault`, `CrystalDiskMarkNvme`, and `CrystalDiskMarkRealWorld` profiles, individual single-workload execution with configurable Block Size / Queue Depth (`Q`) / Threads (`T`), Microsoft DiskSpd `v2.3` XML compatibility (matched official CrystalDiskMark 9.0.3 within `0.05%–4.75%` across all 8 phases on healthy `C:` NVMe), upgraded built-in unbuffered async overlapped I/O fallback (`FILE_FLAG_NO_BUFFERING`), and strict **Read-Only Disclosure & Consent** (zero silent scratch file creation; supports strictly zero-write benchmarking against an existing `>= 32 MiB` file; unhealthy drives remain hard-blocked). See [docs/UPSTREAM_COMPARISON_v1.1.3.md](docs/UPSTREAM_COMPARISON_v1.1.3.md).

### 2. Unified 3-Level Information Architecture & Progressive Disclosure
- **Maximum Functionality, Minimum Visible Clutter**: Refactored all **17 modules** to a consistent 3-level hierarchy:
  - **Level 1 (Summary)**: Essential health, KPIs, primary actions, and **always-visible critical warnings** (never hidden inside collapsed sections).
  - **Level 2 (Details)**: Persisted internal tabs (`AppSettings.SelectedModuleTabs`), compact Key-Value specification tables, GPT/MBR partition maps, per-core telemetry, and history.
  - **Level 3 (Technical)**: Searchable, sortable, right-click copyable (`Copy Cell`, `Copy Row`, `Copy Full Table (TSV)`) raw sensor tables, SMART attributes, category-filtered WMI inventory, and collapsed-by-default advanced benchmark/settings expanders (`AppSettings.ExpandedSections`).
- **Exact IEC (`GiB`/`TiB`) vs SI (`GB`/`TB`) Units & Privacy-Masked Serials**: Strict base-1024 vs base-1000 unit formatting (e.g., `476.94 GiB (512.11 GB)`, `931.51 GiB (1.00 TB)`), user-selectable Storage Unit Standard in Settings, and privacy-masked UI serial numbers by default (`S64J••••7283`, `ZN••••Z1`) with one-click **Reveal / Copy**.
- **Restrained Visual Polish**: Removed decorative slide/fade transitions and oversized radial gauges; preserved collapsible 7-root tree navigation, Dark/Light themes, and full English/Bengali (`en`/`bn`) localization.

### 3. Single Centralized Advanced Access Workflow & Stability Hardening
- Removed all duplicate/competing Advanced Mode activation controls; the header pill (`Standard Mode ⌄` / `Advanced Mode Active ⌄`), Dashboard chip, Settings, and Sensor Diagnostics all cleanly reopen the single centralized Hardware Access Panel without duplicate buttons.
- Fixed WMI COM `ManagementObjectCollection` disposal leaks across 4 services, resolved a cross-thread `ObservableCollection` race in `AdvancedHardwareAccessViewModel`, cached `DiskPartitionService` (`5m`) & `smartctl --scan` (`10m`), and capped SQLite cache + WAL truncate on exit (`-0.3 MB` private memory delta across 25-poll live soak, `0` lingering `smartctl` processes).

---

## Verification Summary (`v1.1.3`)

- **Builds**: Debug, Release, and Compressed Single-File Setup EXE — **`0 Warning(s), 0 Error(s)`**.
- **Automated Tests**: **`91 / 91` PASSED** (`86 / 86` CI-safe unit, regression, progressive-disclosure & STA-thread WPF UI tests + `5 / 5` physical-hardware integration checks; all `68` v1.1.2 + `10` v1.1.3 audit + `7` CrystalDisk upstream + `6` Information Architecture tests).
- **Live Self-Check & 25-Poll Steady-State Soak**: `InitMs = 1,929 ms`, `AvgPollMs = 69.4 ms`, `SoakPrivateMemMB = 146.1 → 145.8 MB (Delta = -0.3 MB)`, `SoakManagedHeapMB = 9.3 → 9.3 MB`, `LingeringSmartCtl = 0`, `UnhandledErrors = 0`, `D:` unhealthy Seagate HDD hard-blocked (`CanStart = False`), Read-Only silent write blocked (`CanStart = False`).
- **Licensing & Dependencies**: `0` vulnerable NuGet packages; Smartmontools 7.5 GPLv2 files (`COPYING.txt`, `AUTHORS.txt`, `SOURCE_OFFER.txt`, `drivedb.h`, `README.txt`, `NEWS.txt`) intact; CrystalDiskInfo `v9.9.5` (MIT), CrystalDiskMark `v9.0.3` (MIT), and Microsoft DiskSpd binary non-redistribution explicitly documented in `THIRD_PARTY_LICENSES.txt` and **About**.
- **Packaging Hygiene**: `0` `.pdb` files, silent Setup Clean Install → Repair → Uninstall **`0 / 0 / 0`**, all prior `v1.0.0`–`v1.1.2` local release artifacts preserved intact.

---

## Verified Local `v1.1.3` Packages & SHA-256 Checksums

All checksums match `dist/SHA256SUMS-1.1.3.txt`:

| Artifact | Size | SHA-256 |
|---|---:|---|
| `dist/SystemPulsePro-Setup-1.1.3-win-x64.exe` | `132,659,063` bytes (`126.5 MB`) | `4f4512345733db9f4738b454c2f77687aee357334bb4f706cd63ff0f11488014` |
| `dist/SystemPulsePro-1.1.3-win-x64-portable.zip` | `67,663,856` bytes (`64.5 MB`) | `4b93fdcf867e1c192002c1ff329b4a8513118c716fb5f1421fb57c0a03a02a80` |
| `dist/self-contained/SystemPulsePro-1.1.3-win-x64/SystemPulsePro.exe` | `196,608` bytes | `a69b3ebc685f3194a38b85b9d0221611ce04465e6c1247a0c32fb248378112b3` |
| `dist/self-contained/SystemPulsePro-1.1.3-win-x64/tools/smartmontools/smartctl.exe` | `1,165,312` bytes | `b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d` |
| `dist/portable/SystemPulsePro-1.1.3-win-x64-portable/SystemPulsePro.exe` | `196,608` bytes | `a69b3ebc685f3194a38b85b9d0221611ce04465e6c1247a0c32fb248378112b3` |

---

## Remaining Limitations (Honest Disclosure)

- **Interactive Desktop UAC Validation Pending**: Because non-interactive automation shells cannot click Windows UAC consent dialogs without violating OS security boundaries, live interactive click-through of **Enable Advanced Mode** (UAC elevation + PawnIO sensor unlock on `v1.1.3`) and live `DiskInfo64.exe /CopyExit` binary diff should be confirmed interactively by the developer on the desktop before merging or publishing.
- **Unsigned Beta Binaries**: Local `v1.1.3` binaries are not yet EV Authenticode code-signed; verify downloads via `SHA256SUMS-1.1.3.txt`.
- **Untested Physical Hardware Classes**: Physical validation remains desktop Windows 11 x64 (`AMD Ryzen 5 5600` / `ASUS PRIME B550M-K ARGB` / `NVIDIA GTX 960` / Samsung NVMe + Seagate SATA HDD); other CPU/GPU vendors, laptops, UPS units, SATA SSDs, and Windows 10 are verified via automated simulated fixtures only.
