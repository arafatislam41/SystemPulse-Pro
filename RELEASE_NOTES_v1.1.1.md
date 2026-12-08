# SystemPulse Pro `v1.1.1` — Release Notes

**Release Date**: 2026-12-08  
**Product**: SystemPulse Pro (`v1.1.1`)  
**Category**: Hardware Monitoring, Diagnostics & Performance Analysis  
**Developer**: Md. Arafat Islam (Bangladesh)  
**Copyright**: © 2026 Md. Arafat Islam  
**Release Type**: Public-Release Readiness Maintenance Release (published separately alongside preserved `v1.1.0` and `v1.0.0` artifacts in `dist/`)

---

## What's Fixed & Hardened in `v1.1.1`

### 1. Live Elevated Hardware Mode & Signed PawnIO 2.2.0 Physical Validation + Sensor Accuracy Fixes
- Physically validated **Elevated / Advanced Hardware Mode** with official Microsoft-signed **PawnIO 2.2.0** (`STATE: RUNNING`, HVCI Memory Integrity `Enabled` and completely untouched) on Windows 11 Pro x64 (`AMD Ryzen 5 5600` + `ASUS PRIME B550M-K ARGB` `Nuvoton NCT6798D` + `NVIDIA GeForce GTX 960` + `32 GB DDR4-3200` + `Samsung PM9A1 NVMe` + `Seagate ST1000DM010 HDD`), verifying `349` active sensors, `0` unhandled errors across idle and 8-thread CPU load, and full cross-checks against raw `LibreHardwareMonitorLib 0.9.6`, `nvidia-smi`, and `smartctl 7.5`.
- **Fixed False `Peak: 86.0 °C` Thermal Alert Caught During Elevated Validation**: `LibreHardwareMonitorLib 0.9.6` emits static NVMe firmware thresholds (`Warning Temperature` = `76 °C`, `Critical Temperature` = `86 °C`) and DIMM/CPU thermal limit metadata as `SensorType.Temperature`. Added `LibreHardwareMonitorService.IsNonLiveTemperatureSensor` to filter static threshold/limit/delta metadata out of live temperature lists and peak temperature calculations.
- **Fixed AMD Ryzen Per-Core SMU Power Aggregation**: Aggregated measured per-core `Core #1..#N (SMU)` sub-rails into `CpuMetrics.CorePowerWatts` without double-counting into `PackagePowerWatts` or `MeasuredComponentSumWatts`.
- **Hardened Motherboard SuperIO Rail Accuracy**: Prioritized exact `+3.3V` over `AVCC`, classified `+3V Standby` as `Standby Rail`, and labeled generic unmapped SuperIO `Vcore` ADC channels honestly as `Unscaled SuperIO ADC (See CPU SVI2)` instead of claiming board-specific scaling.

### 2. Package Hygiene, Zero PII / Dev-Path Leakage & Complete License Bundling
- Enabled `<Deterministic>true</Deterministic>`, `<PathMap>` source-path normalization, and Release `<DebugType>none</DebugType>` / `<DebugSymbols>false</DebugSymbols>` across all solution projects and the Setup installer.
- Eliminated all `.pdb` files (`0` PDBs) and all developer username/machine build paths (`0` leakage hits across self-contained binaries, Portable ZIP, Setup EXE, source tree, test suite, and public docs).
- Bundled `LICENSE` (MIT) and `THIRD_PARTY_LICENSES.txt` directly inside every `v1.1.1` self-contained build, Portable ZIP, and Setup installer alongside unmodified GPLv2 `tools\smartmontools\` notices (`COPYING.txt`, `AUTHORS.txt`, `NEWS.txt`, `README.txt`, `SOURCE_OFFER.txt`).

### 3. Unhealthy-Drive Benchmark Protection (Enabled by Default)
- Added `DriveBenchmarkSafetyPolicy` enforced in both `BenchmarkViewModel` and `DiskSpdBenchmarkService` before any temporary file or directory is created.
- Automatically pre-selects the first healthy drive and blocks intensive storage benchmarks by default on drives reporting SMART failures, NVMe critical warnings, pending/uncorrectable/reallocated sectors, media errors, critical SSD wear (`>= 92%`), or `Warning`/`Critical` health.

### 4. Complete English (`en`) & Bengali (`bn` / বাংলা) UI Coverage & Stale Indicator Fix
- Expanded `LocalizationCatalog` to **204 keys** (`en` and `bn`, 100% key parity, `0` missing XAML bindings) covering all **17 module views**, `MainWindow`, and `SplashWindow`, with instant status-pill localization on language toggle.
- Fixed the top shell header status indicator so stale snapshots display **`Stale`** (`পুরনো ডেটা`) instead of `Live`.

### 5. SMART Health Classification & Installer Security / Rollback Hardening
- Aligned `SmartCtlJsonParser.EvaluateAtaAttributeHealth` so SATA SSDs use SSD thermal thresholds (`62 °C` / `75 °C`) rather than HDD thresholds (`48 °C` / `58 °C`) and masked low-32-bit counters on ATA sector attributes (`0x05`, `0xC5`, `0xC6`).
- Hardened `InstallerEngine` with canonical trailing-separator **Zip-Slip** validation, drive-root guards, pre-commit payload verification (`SystemPulsePro.exe`, `smartctl.exe`, `LICENSE`, `THIRD_PARTY_LICENSES.txt`), and atomic **Stage → Verify → Backup → Swap → Automatic Rollback** preserving `%LOCALAPPDATA%\SystemPulsePro` settings and SQLite history.
- Added **9 new regression tests** (`ReleaseReadinessRegressionTests`), bringing the suite to **57 / 57 passing tests** (`0 Warnings, 0 Errors` in Debug & Release).

---

## Verified Compatibility & Unsupported / Unverified Sensors

See [docs/COMPATIBILITY_MATRIX.md](docs/COMPATIBILITY_MATRIX.md) for the complete matrix strictly separating:
- **Physically Verified (`Windows 11 Pro x64`, HVCI Enabled — BOTH Standard Mode & Elevated Admin + PawnIO 2.2.0 Mode)**:
  - **AMD Ryzen 5 5600**: Live utilization, `Core (Tctl/Tdie)` (`43.8 → 46.0 °C`), `CCD1 (Tdie)` (`40.8 → 46.3 °C`), Package Power (`31.6 → 41.9 W`), Reported Clock (`3699–3700 MHz`), Effective Clock (`321 → 2664 MHz` under load), SVI2 Core Voltage (`1.294 V`), Requested VID (`1.294 V`), SVI2 SoC Voltage (`1.000 V`), and Bus Speed (`100.0 MHz`).
  - **ASUS PRIME B550M-K ARGB (`Nuvoton NCT6798D` SuperIO, Read-Only)**: `6` live board temperature probes (`25.0–36.0 °C`), `7` fan channels (`Fan #1`: `1709 → 1742 RPM`, `Fan #2`: `973 → 1004 RPM` ramping under CPU load; `Fan #3..#7`: `0 RPM` unconnected), and `15` ADC voltage channels (`+3.3V = 3.360–3.376 V`, `AVCC = 3.392 V`, `+3V Standby = 3.392 V`, `CMOS Battery = 3.344 V`, `CPU Termination = 0.912 V`).
  - **NVIDIA GeForce GTX 960 (`LHM 0.9.6 + nvml.dll`)**: Core/HotSpot temp, board power, `130 W` power cap, `PCIe Gen 3 x16`, throttle status, fan RPM/duty, and VRAM usage (works in both Standard & Elevated modes).
  - **Storage (`smartctl 7.5`)**: Samsung PM9A1 NVMe (Healthy, GPT) & Seagate ST1000DM010 SATA HDD (Critical SMART alerts & `7,200 RPM` spindle unlocked elevated; benchmark blocked by default).
- **Hardware / Firmware Unsupported Sensors Explicitly Reported as `N/A` (`UnsupportedHardware`) on Physical Host**:
  - CPU `PPT / TDC / EDC` limits/currents and `SoC Power` (not exposed by `LHM 0.9.6` on Ryzen 5 5600).
  - GPU `VRAM Temperature` (NVIDIA GTX 960 Maxwell lacks a GDDR5 thermal diode).
  - Motherboard labeled `VRM Temp`, `Chipset Temp`, named `CPU Fan` header, and scaled `+12V`/`+5V` rails (ASUS PRIME B550M-K ARGB maps to generic `NCT6798D` defaults in `LHM 0.9.6`; generic `Vcore` reads unscaled `0.648 V` ADC pin, labeled transparently to defer to CPU `SVI2 TFN`).
  - DDR4 DIMM temperatures & DRAM RAPL power (SMBus SPD timings read cleanly via PawnIO, confirming no thermal diodes on installed DIMMs).
  - Wall / PSU power & internal ACPI battery (desktop ATX workstation without digital PSU or UPS).
- **Simulated Fixtures Only / Untested Physical Platforms**: Windows 10 x64, Windows 11 ARM64, Intel CPUs, AMD Radeon / Intel Arc GPUs, physical multi-GPU setups, physical SATA SSD / SAS / USB enclosures, Legacy BIOS / MBR disks, and physical laptop ACPI batteries / HID UPS units.

---

## Known Limitations

1. **Post-Fix Elevated Re-Capture Optional**: The `Peak: 86.0 °C` NVMe threshold filter, per-core SMU `CorePowerWatts` aggregation, and SuperIO label refinements were implemented directly from the live elevated logs and verified by automated regression tests (`57/57`) plus live Standard Mode execution (`PawnIOState=RunningInsufficientPermissions`); a second manual Administrator run was not forced after the fix.
2. **Unsigned Application Binaries**: `SystemPulsePro.exe` and `SystemPulsePro-Setup-1.1.1-win-x64.exe` are not EV Authenticode code-signed; verify integrity with `dist\SHA256SUMS-1.1.1.txt`.
3. **Optional Microsoft DiskSpd**: `diskspd.exe` is not bundled; built-in safe Async Direct I/O fallback runs when absent.
4. **Windows ARM64 / x86 & Linux / macOS**: ARM64 is experimental/partial; x86 is unsupported; Linux & macOS are architecture-ready in `SystemPulsePro.Core` (`net10.0`) but not yet released.

---

## Verified `v1.1.1` Release Packages & SHA-256 Checksums

All checksums below match [`dist/SHA256SUMS-1.1.1.txt`](dist/SHA256SUMS-1.1.1.txt) verified byte-for-byte. Prior `v1.1.0` (`dist/SHA256SUMS-1.1.0.txt`) and `v1.0.0` (`dist/SHA256SUMS.txt`) release artifacts remain preserved untouched.

| Artifact | Size | SHA-256 |
|---|---|---|
| `dist/SystemPulsePro-Setup-1.1.1-win-x64.exe` | `132,530,039` bytes (`126.4 MB`) | `2bd028ba1dfd4bd7a3ad940f489830aeadb6a74b1e0d68ab71126fcfd7f1a71f` |
| `dist/SystemPulsePro-1.1.1-win-x64-portable.zip` | `67,535,411` bytes (`64.4 MB`) | `c06aec55ea08a59585c5b557b79840721e013f31bceb53e537fef6b8af13b867` |
| `dist/self-contained/SystemPulsePro-1.1.1-win-x64/SystemPulsePro.exe` | `196,608` bytes | `ce1c55cd2b2ef6ae37e9c418d710c9224a216730e0a10c4076bf7ae5fa7bdbae` |
| `dist/self-contained/SystemPulsePro-1.1.1-win-x64/tools/smartmontools/smartctl.exe` | `1,165,312` bytes | `b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d` |
| `dist/portable/SystemPulsePro-1.1.1-win-x64-portable/SystemPulsePro.exe` | `196,608` bytes | `ce1c55cd2b2ef6ae37e9c418d710c9224a216730e0a10c4076bf7ae5fa7bdbae` |

Verify on Windows PowerShell:
```powershell
Get-FileHash -Algorithm SHA256 .\SystemPulsePro-Setup-1.1.1-win-x64.exe, .\SystemPulsePro-1.1.1-win-x64-portable.zip
```
