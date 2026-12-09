# SystemPulse Pro `v1.1.3` — Release Notes (Development Branch — Pending Review)

**Date**: 2026-12-09  
**Branch**: `dev/v1.1.3` *(existing public `v1.1.2-beta` release on `main` preserved untouched)*  
**Product**: SystemPulse Pro (`v1.1.3`)  
**Developer**: Md. Arafat Islam ([iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)) — Student, Computer Science and Engineering (CSE), United International University (UIU), Bangladesh  
**Copyright**: © 2026 Md. Arafat Islam  
*(Independent student project — UIU is listed solely as academic affiliation and does not own, sponsor, or officially endorse this software.)*

---

## Summary of `v1.1.3` — Stability, Functional Audit & UI/UX Refinement

`v1.1.3` focuses on reliability, accuracy, consistency, performance, and usability across all **17 modules** based on a complete end-to-end functional audit ([docs/FUNCTIONAL_AUDIT_MATRIX_v1.1.3.md](docs/FUNCTIONAL_AUDIT_MATRIX_v1.1.3.md)).

### 1. Single Centralized Advanced Hardware Access Workflow
- Eliminated all duplicate and conflicting Advanced Mode activation controls:
  - Removed the broken left-sidebar footer `Enable Advanced Mode` button (which only opened the panel and appeared non-functional when the panel was already open).
  - Removed `MainWindowViewModel.RequestElevationCommand`, all 5 competing elevation/PawnIO commands in **Sensor Diagnostics**, and the misleading `PreferredAccessMode` dropdown in **Settings**.
- **Single Source of Truth**: `AdvancedHardwareAccessViewModel` + `HardwareAccessWorkflow` now drive the top header permission pill, Dashboard access chip, Settings status card, Sensor Diagnostics status card, and the single primary **Enable Advanced Mode** button inside the right-side **Hardware Access Panel**.
- When Advanced Mode is active and functioning, the activation button and dismiss prompts are replaced with an explicit **Advanced Mode Active** status banner.
- Hardened offline/timeout messaging during official PawnIO downloads and eliminated a potential stdout/stderr pipe deadlock in elevated silent installer execution. Windows security protections (UAC, Driver Signature Enforcement, Secure Boot, HVCI Memory Integrity, and Windows Defender) remain strictly preserved and are never bypassed or disabled.

### 2. Collapsible Tree Navigation
- Replaced the flat 17-item sidebar with a clean two-level collapsible tree:
  - **Overview**
  - **Hardware**: `CPU`, `GPU`, `Memory`, `Motherboard & Cooling`, `Battery & UPS`
  - **Storage**: `SSD & NVMe`, `HDD & SMART`, `Disk Benchmark`
  - **System**: `Hardware Information`, `Power Consumption`, `Sensor Diagnostics`
  - **Analytics**: `Performance History`, `Alerts`, `Export Reports`
  - **Settings**
  - **About**
- Persists expanded categories in `AppSettings.ExpandedNavigationGroups`, automatically expands the active page's parent category, displays collapsed alert badges on `Analytics`, supports `Up/Down/Left/Right` keyboard navigation, and supports both English/Bengali (`en`/`bn`) and Dark/Light themes.

### 3. Simplified Dashboard & Standardized UI/UX
- Streamlined **Overview** (`DashboardView`) to show only essential information: overall status, CPU/GPU/RAM utilization, key temperatures, SSD/HDD health summary, available power reading with provenance, active hardware warnings, and current access mode.
- Tightened `HealthScoreCalculator` so it never fabricates an arbitrary `100 / 100` overall health score when physical thermal, SMART, or battery health evidence is insufficient.
- Refined card geometry, spacing, keyboard focus rings, and added a slim Dark/Light-adaptive `ScrollBar` template in `Controls.xaml`.
- Verified layouts across `1366×768`, `1920×1080`, `1280×720` (`150% DPI`), and `960×540` (`200% DPI`) without text clipping or overlapping controls.

### 4. Functional Defect Fixes & Performance Hardening
- **Benchmark Read-Only Safety**: Enforced read-only execution for `BenchmarkPreset.ThoroughReadOnly` in both `DiskSpdBenchmarkService` and `BenchmarkViewModel`, and updated the phase table to display `Q{QueueDepth}T{Threads}`.
- **Fahrenheit Temperature Charts & Multi-Day History**: Fixed Fahrenheit Y-axis clipping (`68..221 °F`) on Dashboard and Performance History charts, converted historical temperatures for Fahrenheit, added async cancellation on rapid range switches, and formatted multi-day X-axes (`>= 18h`) as `MM-dd HH:mm`.
- **Currency Tariff Presets**: Switching currency presets in **Power Consumption** and **Settings** now updates default tariff rates cleanly without overwriting saved custom user rates.
- **Alert Rule Safety**: Cloned `AlertRule` instances on page load so unsaved edits never mutate live evaluation, and added validation (`Critical >= Warning`, `Cooldown >= 5s`).
- **Diagnostic Export Redaction**: Fixed `SensorDiagnosticsViewModel` default export filename to redact `Environment.MachineName` when Privacy Redaction is enabled.
- **Background HDD Standby & Performance**: Honored `AvoidWakingIdleHdds` inside `LibreHardwareMonitorService.UpdateVisitor` (preventing 30s background LHM wake-ups on mechanical HDDs), cached `SystemPrivilegeService.GetDiagnosticStatus` (`10s` TTL with explicit invalidation), batched SQLite commits (`>= 5s`) with deterministic shutdown flush, cached frozen `Pen`/`Typeface` instances in custom charts/gauges, isolated per-hardware LHM exceptions, and disposed `MainWindowViewModel` cleanly on exit.

---

## Verification Summary (`v1.1.3`)

- **Builds**: Debug, Release, and Setup Installer Release — `0 Warning(s), 0 Error(s)`.
- **Automated Tests**: **`78 / 78` passed** (`74 / 74` CI-safe unit/regression/STA-thread WPF UI tests + `4 / 4` physical-hardware integration checks; all `68` existing tests preserved + `10` new `v1.1.3` tests in `V113AuditAndUiTests`).
- **Localization Parity**: `166 / 166` XAML `Loc.*` bindings verified (`0` missing/unpaired EN/BN keys).
- **NuGet Vulnerability Audit**: `0` vulnerable direct or transitive packages.
- **Live Runtime Performance (Standard Mode, All 17 Views Cycled)**: `InitMs = 2,298 ms`, `AvgPollMs = 80.7 ms`, `ManagedHeap = 19.1 MB`, `WorkingSet = 179.5 MB` (startup) / `229.5 MB` (post-32-captures), `UnhandledErrors = 0`, unhealthy-drive benchmark guard verified (`Blocked = True`, zero disk I/O).
- **Packaging Hygiene**: `0` `.pdb` files, `0` developer path/email leaks in binaries, silent Setup Clean Install → Repair → Uninstall `0 / 0 / 0`, and all prior `v1.1.2`, `v1.1.1`, `v1.1.0`, and `v1.0.0` local artifacts preserved intact.

---

## Verified `v1.1.3` Local Packages & SHA-256 Checksums

All checksums match `dist/SHA256SUMS-1.1.3.txt`:

| Artifact | Size | SHA-256 |
|---|---:|---|
| `dist/SystemPulsePro-Setup-1.1.3-win-x64.exe` | `132,581,751` bytes (`126.4 MB`) | `efcb8f77b664f2c8c9cd34d82dfa5b2ccad94ad50373a825fa20110ab07e06a6` |
| `dist/SystemPulsePro-1.1.3-win-x64-portable.zip` | `67,586,411` bytes (`64.5 MB`) | `b4b348f8a4bf0917f603bf73a36afd77e518926de1138384855554a21aaed024` |
| `dist/self-contained/SystemPulsePro-1.1.3-win-x64/SystemPulsePro.exe` | `196,608` bytes | `a69b3ebc685f3194a38b85b9d0221611ce04465e6c1247a0c32fb248378112b3` |
| `dist/self-contained/SystemPulsePro-1.1.3-win-x64/tools/smartmontools/smartctl.exe` | `1,165,312` bytes | `b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d` |
| `dist/portable/SystemPulsePro-1.1.3-win-x64-portable/SystemPulsePro.exe` | `196,608` bytes | `a69b3ebc685f3194a38b85b9d0221611ce04465e6c1247a0c32fb248378112b3` |

---

## Remaining Limitations

- **Interactive UAC Elevation Execution**: Headless/non-interactive standard-user shells cannot interactively approve a live Windows UAC desktop prompt without bypassing OS controls; live elevated Admin+PawnIO runtime execution on `v1.1.3` should be reviewed directly by the developer on the desktop before merging and publishing.
- **Unsigned Beta Binaries**: `SystemPulsePro.exe` and `SystemPulsePro-Setup-1.1.3-win-x64.exe` are not EV Authenticode code-signed yet; verify downloads via `SHA256SUMS-1.1.3.txt`.
- **Untested Physical Hardware Classes**: Physical validation remains desktop Windows 11 x64 (AMD Ryzen 5 5600 / ASUS PRIME B550M-K ARGB / NVIDIA GTX 960 / NVMe + SATA HDD); Windows 10, Intel/AMD GPU/laptop/UPS/SAS configurations are validated via simulated fixtures only.
