# Changelog

All notable changes to **SystemPulse Pro** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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
