# Changelog

All notable changes to **SystemPulse Pro** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [1.1.3] — 2026-12-09 (Development Branch — Stability, Functional Audit & UI/UX Refinement)

### Changed & Redesigned
- **Single Centralized Advanced Hardware Access Workflow**: Removed all redundant and conflicting Advanced Mode activation paths (broken left-sidebar duplicate button, `MainWindowViewModel.RequestElevationCommand`, all 5 competing activation/installer buttons in **Sensor Diagnostics**, and the misleading `PreferredAccessMode` dropdown in **Settings**). **Hardware Access Panel** (`AdvancedHardwareAccessPanel`) is now the single primary activation point using `AdvancedHardwareAccessViewModel` as the single source of truth; once active, the activation button is replaced with an **Advanced Mode Active** status banner.
- **Collapsible Tree Navigation (`MainWindow`)**: Replaced the flat 17-item sidebar with a clean two-level collapsible tree (`Overview`, `Hardware`, `Storage`, `System`, `Analytics`, `Settings`, `About`) preserving all 17 modules with persistent expanded categories (`AppSettings.ExpandedNavigationGroups`), automatic parent category expansion for the active page, collapsed alert badges on `Analytics`, `Up/Down/Left/Right` keyboard navigation, full English/Bengali (`en`/`bn`) localization, and Dark/Light theme support.
- **Simple Dashboard, Detailed Subpages**: Streamlined **Overview (`DashboardView`)** to display only essential information (overall status, CPU/GPU/RAM utilization, key temperatures, SSD/HDD health summary, available power reading with provenance, active hardware warnings, and current access mode), leaving deep subsystem breakdowns in their dedicated subpages.
- **Restrained UI/UX Standardization**: Refined card geometry, spacing, typography, focus indicators, and added a slim Dark/Light-adaptive `ScrollBar` style in `Controls.xaml`; verified layouts at `1366×768`, `1920×1080`, and `100%–200%` DPI-equivalent viewports (`1280×720`, `960×540`).

### Fixed
- **Benchmark `ThoroughReadOnly` Write Bug**: Fixed `DiskSpdBenchmarkService.BuildWorkloadPlan` and `BenchmarkViewModel` so selecting `ThoroughReadOnly` strictly enforces read-only execution (zero write phases) and syncs UI preset parameters; fixed `BenchmarkView` `"Queue / Threads"` column to show `Q{QueueDepth}T{Threads}`.
- **Health Score Evidence Integrity**: Tightened `HealthScoreCalculator` so it never generates an arbitrary `100 / 100` overall health percentage when physical thermal, SMART, or battery health evidence is insufficient.
- **Fahrenheit Temperature Chart Clipping & Multi-Day Axes**: Bound dynamic Celsius/Fahrenheit Y-axis scaling (`20..105 °C` vs `68..221 °F`) on both **Dashboard** and **Performance History** charts; converted historical temperature series for Fahrenheit; updated `LiveChartControl` to show `MM-dd HH:mm` on multi-day windows (`>= 18h`).
- **Currency Preset Tariff Sync**: Fixed `PowerViewModel` and `SettingsViewModel` so switching Currency presets updates the default tariff rate without overwriting saved custom user rates on page activation.
- **Alert Rule Isolation & Validation**: Cloned `AlertRule` instances on activation in `AlertsViewModel` so unsaved edits never mutate live alert evaluation, and added validation (`Critical >= Warning`, `Cooldown >= 5s`).
- **Diagnostic Export Filename Privacy**: Fixed `SensorDiagnosticsViewModel.ExportDiagnosticReportAsync` so default filenames redact `Environment.MachineName` when Privacy Redaction is enabled.
- **Background HDD Standby Protection & Performance**: Updated `LibreHardwareMonitorService.UpdateVisitor` to honor `AvoidWakingIdleHdds` on spinning mechanical HDDs and isolate per-hardware exceptions; cached `SystemPrivilegeService.GetDiagnosticStatus` (`10s` TTL with explicit invalidation); batched SQLite telemetry/energy commits (`>= 5s`) with deterministic shutdown flush; eliminated per-frame `Pen`/`Typeface` allocations in `RadialGaugeControl` and `LiveChartControl`; fixed elevated PawnIO stdout/stderr redirection deadlock risk and improved offline error messaging.
- **Header Telemetry Indicator & Shutdown Cleanup**: Bound header telemetry dot to live/stale/paused state, localized pause/reset labels, guarded `async void OnAlertsTriggered`, and disposed `MainWindowViewModel` cleanly on exit.

### Testing & Documentation
- Added **10 new regression, workflow, and STA-thread WPF UI interaction tests** (`V113AuditAndUiTests`), bringing total automated coverage to **78 tests** (`74` CI-safe + `4` physical-hardware integration checks, `0` warnings, `0` errors).
- Created the complete [**Functional Audit Matrix**](docs/FUNCTIONAL_AUDIT_MATRIX_v1.1.3.md), updated curated privacy-audited screenshots in `docs/images/`, and prepared `v1.1.3` Installer & Portable packages with `SHA256SUMS-1.1.3.txt`.

---

## [1.1.2-beta] — 2026-12-08 (Initial Public Beta)

### Added
- **First-Run Non-Blocking Right-Side Advanced Hardware Access Panel**: Appears automatically after the main Dashboard loads in Standard Mode without blocking navigation or triggering UAC automatically; dynamically evaluates 7 Administrator-Access capabilities and 6 Standard-Access capabilities for the current PC.
- **Privacy & Data Safety Notice**: Clear read-only safety disclosures plus transparent caveat that elevated software and kernel drivers cannot be guaranteed to carry zero risk.
- **Seamless Integrated PawnIO Driver Setup Workflow**: When PawnIO is missing and the user selects **Enable Advanced Mode**, dynamically checks OS architecture compatibility, presents an in-app explicit approval card (no raw popup boxes), downloads & verifies official signed PawnIO (`SHA-256` + native Windows `WinVerifyTrust` Authenticode) with live in-app progress, performs silent background installation (`-install -silent`) via a single standard Windows UAC handoff (`--install-pawnio`), verifies `\\.\PawnIO` accessibility, re-initializes `LibreHardwareMonitor` handles (`ReinitializeHardwareAsync`), and activates **Advanced Mode Active**.
- **Persistent Compact Header Permission Status Indicators**: 6 real-time header status states (`Standard Mode`, `Advanced Mode Active`, `Administrator Access Required`, `Optional Driver Missing`, `Partial Hardware Access`, `Driver Blocked or Unavailable`) with localized tooltips; suppresses promotional upgrade prompts when Advanced Mode is active and functioning.
- **Reopen & Persistence Controls**: `SuppressAdvancedAccessPrompt` persistence for **Don't Show Again**, session-only dismissal for **Continue in Standard Mode**, and reopen buttons in **Settings** and **Sensor Diagnostics**.
- **Official Developer Profile Card & Branding**: Dedicated Developer Profile card on **About & Licensing** with typographic monogram emblem, **Copy Email**, privacy-safe **Contact Developer** (`mailto:` without transmitting hardware or personal data), clear UIU academic affiliation distinction, compact Splash branding, report branding footers, and Installer publisher metadata.
- **Open-Source GitHub Infrastructure**: Added `CONTRIBUTING.md`, `SECURITY.md`, `CODE_OF_CONDUCT.md`, `CHANGELOG.md`, GitHub Issue & PR templates, Windows CI workflow (`.github/workflows/ci-windows.yml`) separating `Category=PhysicalHardware` tests from CI-safe unit/simulated tests, SVG brand logo, and curated privacy-audited screenshots.
- **Expanded Regression Suite**: Added 11 new regression tests (`FirstRunAccessAndProfileTests`) bringing total automated coverage to **68 tests** (`64` CI-safe unit/simulated tests + `4` physical-hardware integration checks).

### Security
- **TOCTOU & Temp-File Substitution Hardening**: Elevated PawnIO execution rejects UNC paths, relative paths, device namespaces, and symlinks/reparse points (`IsSafeLocalInstallerPath`), copies the verified binary into an atomically created **Administrator+SYSTEM-only ACL** staging folder under `%ProgramData%\SystemPulsePro\VerifiedDriverStaging\`, re-verifies pinned `SHA-256` + `WinVerifyTrust` Authenticode on the protected copy before execution, and cleans up deterministically.
- **Complete License & Privacy Hygiene**: Updated `THIRD_PARTY_LICENSES.txt` and `tools/smartmontools/SOURCE_OFFER.txt` for all transitive dependencies and GPLv2 Section 3 compliance; verified `0` vulnerable NuGet packages, `0` `.pdb` files, and `0` personal path leaks in release packages.

---

## [1.1.1] — 2026-12-08 (Pre-Public Readiness Release)

### Fixed & Hardened
- Fixed false `Peak: 86.0 °C` thermal alerts caused by static NVMe firmware threshold sensors (`Warning Temperature` / `Critical Temperature`) via `IsNonLiveTemperatureSensor`.
- Aggregated AMD Ryzen per-core SMU power sub-rails into `CpuMetrics.CorePowerWatts` without double counting.
- Refined motherboard SuperIO rail classification (`+3.3V` priority, `Standby Rail`, honest generic ADC labeling).
- Added **SMART Unhealthy-Drive Benchmark Protection** (`DriveBenchmarkSafetyPolicy`) enabled by default across UI and benchmark engine.
- Hardened `InstallerEngine` with canonical Zip-Slip defense, staged license/binary verification, and atomic upgrade auto-rollback.
- Expanded full English (`en`) and Bengali (`bn`) localization across all 17 views and fixed stale header indicator text.
- Eliminated `.pdb` files and local build paths via deterministic builds and `<PathMap>`.

---

## [1.1.0] — 2026-12-08 (Internal Release)

### Added
- Advanced Hardware Mode with 5-state PawnIO lifecycle probing, HVCI & Secure Boot posture checks, and elevated restart handoff (`--wait-for-pid`, `--page`).
- Native `nvml.dll` GPU telemetry enrichment (power limits, PCIe gen/width, throttling reasons).
- Timestamp-aware trapezoidal Wh/kWh energy integration (skipping sleep/hibernate gaps), daily SQLite energy history, and BDT (`৳`) / multi-currency electricity costing.
- Decoupled `SystemPulsePro.Core` to platform-agnostic `net10.0`, added universal chassis/UPS/SAS/USB SAT compatibility, Privacy Redaction by default, English/Bengali localization, and Module 17 (`About & Licensing`).

---

## [1.0.0] — 2026-12-08 (Initial Internal Milestone)

### Added
- Initial 16-module WPF MVVM hardware monitoring desktop application (`Dashboard`, `CPU`, `GPU`, `RAM`, `SSD/NVMe`, `HDD/SMART`, `Benchmark`, `Power`, `Temps & Fans`, `Battery`, `Hardware Info`, `Sensor Diagnostics`, `History Graphs`, `Alerts`, `Export`, `Settings`).
- Bundled unmodified Smartmontools 7.5 (`smartctl.exe`), read-only GPT/MBR partition map control, evidence-based Computer Age estimation, SQLite WAL telemetry history, and per-user Windows Installer & Portable ZIP packaging.
