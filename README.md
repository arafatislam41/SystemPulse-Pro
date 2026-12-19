<div align="center">
  <img src="docs/images/logo.svg" alt="SystemPulse Pro Logo" width="96" height="96" />

  <h1>SystemPulse Pro</h1>
  <p><strong>100% Offline Windows Hardware Monitoring, Diagnostics &amp; Performance Analysis</strong></p>

  <p>
    <a href="../../releases/tag/v1.2.2-beta"><img src="https://img.shields.io/badge/public%20beta-v1.2.2--beta-0284C7?style=flat-square" alt="Public Beta v1.2.2-beta" /></a>
    <img src="https://img.shields.io/badge/branch-dev%2Fv1.2.2-0EA5E9?style=flat-square" alt="Dev v1.2.2" />
    <img src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0EA5E9?style=flat-square" alt="Platform Windows x64" />
    <img src="https://img.shields.io/badge/.NET-10%20LTS%20%2F%20WPF-512BD4?style=flat-square" alt=".NET 10 LTS WPF" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/code%20license-MIT-22C55E?style=flat-square" alt="Project Source License MIT" /></a>
    <img src="https://img.shields.io/badge/telemetry-Zero%20%7C%20100%25%20Offline-14B8A6?style=flat-square" alt="100% Offline Zero Telemetry" />
  </p>

  <p>
    <a href="#download--installation">Download</a> •
    <a href="#screenshots">Screenshots</a> •
    <a href="#standard-mode-vs-advanced-mode">Standard vs. Advanced Mode</a> •
    <a href="#build-from-source">Build from Source</a> •
    <a href="#security--privacy">Security &amp; Privacy</a> •
    <a href="#license--third-party-acknowledgements">Licensing</a>
  </p>
</div>

---

## Overview

**SystemPulse Pro** is an open-source, offline-first Windows desktop application built with **C#**, **.NET 10 LTS**, and **WPF (MVVM)** for transparent hardware monitoring, SMART storage diagnostics, read-only disk partition inspection, energy cost tracking, and safe non-destructive storage benchmarking.

It launches in **Standard Mode** with normal user privileges by default—never triggering automatic UAC prompts—and adheres to strict engineering principles: **real hardware readings only** (never fabricated or randomized), **read-only sensor monitoring**, **intact Windows security protections**, and **zero telemetry**.

> **Public Beta Notice (`v1.2.2-beta`)**: This is a Public Beta pre-release. Core functionality has been verified on live Windows 11 x64 hardware, a 30-minute passive monitoring soak, and 166 CI-safe automated tests, but physical validation does not yet cover every Windows PC configuration, CPU vendor, motherboard SuperIO chip, or laptop platform. Binaries are currently **unsigned (`Pending Developer Certificate`)**, so Windows SmartScreen may show an unknown-publisher prompt and the automatic in-app updater blocks installation of unsigned packages. See [Supported Hardware & Operating Systems](#supported-hardware--operating-systems) and [Known Limitations](#known-limitations).

---

## Developer Information

- **Developer**: Md. Arafat Islam
- **Email**: [iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)
- **Country**: Bangladesh
- **Academic Affiliation**: Student, Computer Science and Engineering (CSE), United International University (UIU), Bangladesh
- **Copyright**: © 2026 Md. Arafat Islam

> *SystemPulse Pro is an independent student project developed by Md. Arafat Islam. United International University (UIU) is listed solely as the developer's academic affiliation and does not own, sponsor, or officially endorse this software.*

---

## Feature Highlights (27 Modules)

| Category | Modules & Capabilities |
|---|---|
| **Overview** | **Overview (`dashboard`)** — Essential system summary showing overall status (numeric score only when thermal/SMART evidence is sufficient), CPU/GPU/RAM utilization (`30/60/90`-sample live range selector), key temperatures, available power reading, SSD/HDD health summary, active warnings, and current hardware access mode. |
| **Hardware** | **CPU** (live load, per-core utilization & effective/reported clock bar charts, Tctl/Tdie & CCD thermals, package & per-core SMU power, SVI2 voltage vs. VID, PPT/TDC/EDC, filterable raw sensors) · **GPU** (LHM + native `nvml.dll`, side-by-side Load+VRAM & Core Temp graphs, hotspot/VRAM temps, board power, PCIe link) · **Memory** (IEC GiB usage, Physical/Virtual Memory distribution bars, SMBIOS DDR3/DDR4/DDR5 inventory) · **Motherboard & Cooling** (read-only SuperIO thermals, live thermal & Fan RPM graphs, ATX rails) · **Battery & UPS** · **Hardware Topology** (`open-mpi/hwloc` Win32 CPU/cache/NUMA/ISA, DIMMs, PCIe negotiated vs max link speeds, USB tree). |
| **Storage** | **SSD & NVMe** & **HDD & SMART** — CrystalDiskInfo-aligned native NVMe IOCTL probing, PCIe transfer mode, `Good`/`Caution`/`Bad` health (`SMART: Passed`), separated Rated Endurance (with non-prediction caveat), Temperature bar, and Live I/O, zero fabricated HDD %, privacy-masked serials, Partition Layout & searchable SMART tabs · **Disk Benchmark** (CrystalDiskMark-compatible profiles, throughput & latency comparison bars, configurable Q/T/individual workloads, optional Microsoft DiskSpd or built-in unbuffered async engine, **SMART unhealthy-drive hard-blocking**, and **strict Read-Only zero-write consent gate**). |
| **Performance** | **CPU Benchmark** (Single/Multi-Core Int, FP64, AVX2/SSE2 SIMD, warmup-synchronized Brotli Compression & SHA-256/AES-GCM, deterministic `SP-CPU v1` scoring) · **GPU Benchmark** (Direct3D 11 shader & texture rendering FPS / 1% Low / P50 / P95 / P99 frame times, Dedicated & Shared VRAM, DirectCompute 5.0 FP32 GFLOP/s, VRAM bandwidth) · **Memory Benchmark** (`microsoft/X-Mem` + `ssvb/tinymembench` MIT adaptations: Sequential Read/Write/Copy GB/s, Sattolo pointer-chasing latency ns, Cache-to-RAM sweep, NUMA pinning) · **Bottleneck Analyzer** (evidence-based live telemetry classifier — zero fabricated percentages). |
| **Diagnostics** | *(All intensive tests isolated inside JobObject worker + Unified Safety Supervisor with live Workload/Thermal graphs, event markers, elapsed time, error counter, sleep/exit emergency stop)*: **CPU Stress Test** (golden-checksum + WHEA correlation + Standard-Mode safety guard) · **GPU Stress Test** (`wilicc/gpu-burn` BSD-2-Clause HLSL SGEMM + atomic epsilon compare + DXGI TDR detection) · **RAM Tester** (user-mode pattern verifier reserving OS headroom to reduce paging risk — never claims zero paging or zero risk) · **VRAM Tester** (`GpuZelenograd/memtest_vulkan` zlib HLSL compute verifier) · **Thermal Throttling** (confirmed hardware vs suspected telemetry + idle downclocking guard) · **Sensor Diagnostics** (8-state availability matrix, PawnIO `2.2.0` probe, HVCI/Secure Boot readout, `smartctl` test). |
| **System and Power** | **Hardware Information** (WMI/SMBIOS inventory, honest evidence-based Computer Age estimation with non-purchase-date caveat, boot/shutdown history) · **Power Consumption** (strictly separates `Measured Component`, `Estimated System`, and `Measured Wall/PSU` draw; multi-series live power graph; sleep-gap-safe trapezoidal Wh/kWh integration; recorded Daily Energy bars; BDT `৳` & international tariff costing). |
| **History, Alerts and Reports** | **Performance History** (SQLite WAL 15m–7d explorer with dynamic °C/°F & multi-day date axes) · **Alerts** (validated warning/critical rules, cooldowns & persisted log) · **Export Reports** (offline HTML5, CSV, JSON & compatibility reports with **Privacy Redaction ON by default**). |
| **Settings & About** | **Settings** (Dark/Light themes, runtime **English / Bengali (`বাংলা`)** switching, polling cadence, HDD standby protection, read-only Access Status) · **About** (dedicated Developer Profile card, Copy Email, privacy-safe `mailto:` contact, live compatibility report, and open-source notices). |

---

## Screenshots

All screenshots below are privacy-audited and contain no private hostnames, drive serial numbers, or personal file paths.

### Dashboard — Dark Mode & Light Mode
| Dark Mode (Standard Mode) | Light Mode (Standard Mode) |
|---|---|
| ![SystemPulse Pro Dashboard Dark Mode](docs/images/dashboard-dark.png) | ![SystemPulse Pro Dashboard Light Mode](docs/images/dashboard-light.png) |

### Bengali (`বাংলা`) Runtime Localization (Primary Shell & Core Views) & First-Run Access Panel
| Bengali (`বাংলা`) Runtime Localization | Non-Blocking Right-Side Access Panel (Dark) |
|---|---|
| ![SystemPulse Pro Bengali UI](docs/images/dashboard-bengali.png) | ![Advanced Hardware Access Panel Dark](docs/images/access-panel-dark.png) |

### Integrated Driver Setup Approval & Progressive Disclosure Storage Views
| SSD & NVMe — 3-Level Progressive Disclosure (Privacy-Masked Serial) | Disk Benchmark — Strict Read-Only Consent Gate |
|---|---|
| ![SSD & NVMe 3-Level View](docs/images/ssd-nvme-dark.png) | ![Disk Benchmark Read-Only Consent](docs/images/benchmark-readonly-consent-dark.png) |

| In-App PawnIO Approval Workflow (When Missing) | Official Developer Profile Card (Light Mode) |
|---|---|
| ![Integrated PawnIO Driver Approval](docs/images/driver-setup-approval-dark.png) | ![Developer Profile Card Light Mode](docs/images/developer-profile-light.png) |

### Advanced Performance & Stability Suite (v1.2.0)
| Hardware Topology Explorer (`open-mpi/hwloc` Win32 Adaptation) | GPU Benchmark (Direct3D 11 & DirectCompute 5.0) |
|---|---|
| ![Hardware Topology Explorer](docs/images/topology-v120.png) | ![GPU Benchmark](docs/images/gpu-benchmark-v120.png) |

| Intelligent Bottleneck Analyzer (Evidence-Based) | CPU Stress Test (Unified Safety Supervisor Guard) |
|---|---|
| ![Intelligent Bottleneck Analyzer](docs/images/bottleneck-v120.png) | ![CPU Stress Test](docs/images/cpu-stress-v120.png) |

---

## Standard Mode vs. Advanced Mode

SystemPulse Pro always starts safely in **Standard Mode** and displays a persistent, color-coded permission status pill in the top header (`Standard Mode`, `Advanced Mode Active`, `Administrator Access Required`, `Optional Driver Missing`, `Partial Hardware Access`, or `Driver Blocked or Unavailable`).

| Capability | Standard Mode (Default — No Admin) | Advanced Mode (Optional Admin + Signed PawnIO) |
|---|---|---|
| Basic CPU load, RAM usage & SMBIOS inventory | Available | Available |
| GPU temperature, load, clocks, power & PCIe (NVML / Driver API) | Available | Available |
| SSD/HDD health, SMART attributes, POH & power cycles | Available *(controller-dependent)* | Enhanced raw SMART IOCTL pass-through |
| Read-only GPT/MBR partition maps & Computer Age estimation | Available | Available |
| Local SQLite history, alerts, HTML/CSV exports & redaction | Available | Available |
| CPU package & CCD temperatures (`Tctl/Tdie` / DTS) | Restricted (`N/A`) | Available *(hardware & firmware dependent)* |
| CPU package & per-core power (RAPL / AMD SMU) | Restricted (`N/A`) | Available *(hardware & firmware dependent)* |
| Supported CPU core voltages & reported/effective clocks | Restricted (`N/A`) | Available *(hardware & firmware dependent)* |
| Motherboard SuperIO temps, voltages & CPU/chassis fan RPM | Restricted (`N/A`) | Available *(board & SuperIO dependent)* |

> **Important**: Administrator privileges and PawnIO do **not** guarantee every sensor on every computer. Hardware-absent or firmware-hidden sensors always display `N/A` honestly.

---

## PawnIO Permission & Integrated Driver Setup

`LibreHardwareMonitorLib 0.9.6` uses the modern Microsoft-signed **PawnIO** kernel driver instead of the legacy vulnerable WinRing0 driver (`CVE-2020-14979`), keeping **Secure Boot**, **HVCI Memory Integrity**, **Driver Signature Enforcement**, and **Windows Defender** fully enabled.

1. **No Automatic UAC on Launch**: The app starts in Standard Mode and opens a non-blocking right-side panel after the Dashboard loads (dismissible via **Continue in Standard Mode** or **Don't Show Again**, and reopenable anytime from **Settings** or **Sensor Diagnostics**).
2. **Explicit User Approval**: Clicking **Enable Advanced Mode** requests elevation only after your explicit click. If PawnIO is already installed, SystemPulse Pro saves your settings, active page, history, and Portable Mode and relaunches elevated via standard Windows UAC.
3. **Seamless Integrated PawnIO Setup (When Missing)**:
   - Dynamically verifies OS architecture compatibility (`Windows x64`).
   - Displays an in-app approval card explaining the official package, verification steps, and security posture—requiring explicit approval before downloading or installing anything.
   - Downloads the official signed PawnIO package with live in-app progress, verifies both exact **SHA-256** and native Windows **`WinVerifyTrust` Authenticode** digital signature, stages it inside an atomically created **Administrator+SYSTEM-only ACL** directory to prevent TOCTOU temp-file substitution, runs silent installation (`-install -silent`, no extra wizard windows) via standard Windows UAC, verifies `\\.\PawnIO` accessibility, re-initializes hardware monitors, and activates **Advanced Mode Active**.
   - If you deny UAC, cancel setup, or if installation fails, SystemPulse Pro continues gracefully in Standard Mode without nagging.

---

## Download & Installation

Download official prebuilt packages from [**GitHub Releases (`v1.2.2-beta`)**](../../releases/tag/v1.2.2-beta):

### Option 1 — Windows Per-User Installer (Recommended)
1. Download `SystemPulsePro-Setup-1.2.2-beta-win-x64.exe` and `SHA256SUMS-1.2.2-beta.txt` from [GitHub Releases](../../releases/tag/v1.2.2-beta).
2. Verify file integrity in PowerShell:
   ```powershell
   Get-FileHash -Algorithm SHA256 .\SystemPulsePro-Setup-1.2.2-beta-win-x64.exe
   ```
3. Run `SystemPulsePro-Setup-1.2.2-beta-win-x64.exe` (installs per-user under `%LOCALAPPDATA%\Programs\SystemPulsePro` with Upgrade, atomic rollback, Repair, manifest-bounded Uninstall, and Finish-only launch — no admin required for installation).

### Option 2 — Portable Edition (ZIP)
1. Download `SystemPulsePro-1.2.2-beta-win-x64-portable.zip` and verify its SHA-256 hash against `SHA256SUMS-1.2.2-beta.txt`.
2. Extract to any writable folder and run `SystemPulsePro.exe`. Portable mode (`portable.mode`) stores settings and SQLite history locally inside `.\data\`.

> **SmartScreen & Code-Signing Notice**: Public Beta binaries are currently **unsigned (`Pending Developer Certificate`)**, so Windows SmartScreen may show an unrecognized-app prompt, and automatic in-app installation of unsigned update packages remains blocked by design. Always verify checksums against `SHA256SUMS-1.2.2-beta.txt`.

---

## Supported Hardware & Operating Systems

See the complete, evidence-separated [**Compatibility Matrix**](docs/COMPATIBILITY_MATRIX.md).

- **Physically Verified**: Windows 11 Pro x64 (HVCI Memory Integrity enabled) on AMD Ryzen 5 5600 + ASUS PRIME B550M-K ARGB (`Nuvoton NCT6798D`) + NVIDIA GeForce GTX 960 + 32 GB DDR4-3200 + Samsung PM9A1 NVMe SSD + Seagate SATA HDD (both Standard Mode and Elevated Admin + PawnIO 2.2.0).
- **API-Compatible / Simulated Fixtures Only (Not Yet Physically Tested by Author)**: Windows 10 x64, Intel CPUs, AMD Radeon / Intel Arc GPUs, multi-GPU systems, SATA SSDs, SAS/SCSI drives, Legacy BIOS / MBR disks, laptop ACPI batteries, and external HID/USB UPS units.
- **Experimental / Unsupported**: Windows 11 ARM64 is experimental/partial (x64 kernel drivers like PawnIO do not apply to ARM64 SoCs); Windows 32-bit (`x86`) is unsupported; Linux and macOS are not yet released (`SystemPulsePro.Core` targets platform-agnostic `net10.0` for future backends).

---

## Build from Source

### Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 10 LTS SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`winget install --id Microsoft.DotNet.SDK.10 --source winget`)

### Build, Test & Run
```powershell
# 1. Restore NuGet packages
dotnet restore SystemPulsePro.sln

# 2. Build Debug and Release
dotnet build SystemPulsePro.sln -c Debug --no-restore
dotnet build SystemPulsePro.sln -c Release --no-restore

# 3. Run CI-safe unit, regression, simulated-hardware & UI tests (95 tests — no physical sensors or admin required)
dotnet test SystemPulsePro.sln -c Release --no-build --filter "Category!=PhysicalHardware"

# 4. Run full local test suite including physical-host integration checks (101 tests)
dotnet test SystemPulsePro.sln -c Debug --no-build

# 5. Launch SystemPulse Pro
dotnet run --project src/SystemPulsePro.App/SystemPulsePro.App.csproj
```

---

## Security & Privacy

- **100% Offline Monitoring**: Zero analytics, zero hidden telemetry uploads, zero external CDNs in HTML reports.
- **Privacy Redaction Enabled by Default**: Exported HTML5, CSV, diagnostic, and compatibility reports automatically redact drive serial numbers, computer hostnames, MAC addresses, and local `C:\Users\<username>` paths.
- **Read-Only Hardware Probing & Safe Benchmarks**: Benchmarks never target raw physical disks (`\\.\PhysicalDrive*`) and automatically block unhealthy/deteriorating drives by default.
- **Privacy-Safe Contact**: Clicking **Contact Developer** opens your local email client with a clean `mailto:` link and never attaches hardware reports or personal data.
- For full architectural controls and private vulnerability reporting instructions, see [**SECURITY.md**](SECURITY.md).

---

## Known Limitations

- **Public Beta Status**: Hardware telemetry behavior across untested Intel/AMD/laptop/OEM configurations may expose fewer sensors than physically verified desktop platforms; community compatibility reports are welcome!
- **Unsigned Executables**: `SystemPulsePro.exe` and `SystemPulsePro-Setup-1.1.2-win-x64.exe` are not EV Authenticode code-signed yet.
- **Board & Firmware Sensor Limits**: Sensors absent in hardware or unmapped in `LibreHardwareMonitorLib 0.9.6` (e.g., VRAM junction temp on older GPUs without memory diodes, DDR4 DIMM thermal diodes, digital PSU wall watts, or generically mapped SuperIO rails) honestly report `N/A`.
- **Optional Microsoft DiskSpd**: Not bundled; SystemPulse Pro uses its built-in safe Async Direct I/O engine when absent.
- **USB Enclosures**: Non-SAT USB storage bridges may hide SMART attributes from both Windows APIs and `smartctl`.

---

## Roadmap

- Community hardware compatibility reports and motherboard/laptop SuperIO mapping feedback
- Optional system tray minimization with live temperature readout
- Windows Toast notifications for critical hardware health alerts
- Additional community-contributed UI languages via `LocalizationCatalog`
- Future cross-platform telemetry backends (Linux `sysfs`/`hwmon` and macOS `IOKit`/`SMC`) built on the platform-agnostic `SystemPulsePro.Core` (`net10.0`) layer

---

## Contributing

Contributions, bug reports, hardware compatibility tests, and translations are welcome! Please read:
- [**CONTRIBUTING.md**](CONTRIBUTING.md) — engineering guidelines, build/test commands, and PR checklist
- [**CODE_OF_CONDUCT.md**](CODE_OF_CONDUCT.md) — community conduct standards
- [**Issue Tracker**](../../issues) — report bugs or request features (remember to keep Privacy Redaction enabled when sharing diagnostic excerpts)

---

## License & Third-Party Acknowledgements

**Not all bundled or interoperating components are MIT licensed.** Project ownership and third-party licenses are strictly separated:

- **SystemPulse Pro Original Source Code (`src/`, `installer/`, `tests/`)**: Licensed under the [**MIT License**](LICENSE) (© 2026 Md. Arafat Islam).
- **LibreHardwareMonitorLib (`0.9.6`)**: Licensed under **MPL-2.0** (unmodified NuGet dependency).
- **Smartmontools (`tools/smartmontools/smartctl.exe` v7.5)**: Licensed under **GPLv2** (NOT MIT). Bundled strictly as an unmodified standalone CLI invoked out-of-process alongside verbatim `COPYING.txt`, `AUTHORS.txt`, `README.txt`, `NEWS.txt`, and our GPLv2 Section 3 written source-code offer ([tools/smartmontools/SOURCE_OFFER.txt](tools/smartmontools/SOURCE_OFFER.txt)). Corresponding upstream source: [smartmontools-7.5.tar.gz](https://github.com/smartmontools/smartmontools/releases/download/RELEASE_7_5/smartmontools-7.5.tar.gz).
- **PawnIO Signed Driver (`v2.2.0`, optional external — NOT bundled)**: Precompiled signed binary is Freeware (NOT MIT); driver source code is GPLv2 ([github.com/namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup/releases)). Not redistributed in this repository or installers.
- **Microsoft .NET 10 / WPF, CommunityToolkit.Mvvm, Microsoft.Data.Sqlite, DiskInfoToolkit, BlackSharp.Core, RAMSPDToolkit-NDD, Mono.Posix.NETStandard**: MIT License.
- **SQLitePCLRaw (`2.1.13`), HidSharp (`2.6.4`), xUnit (`2.9.3`, tests only)**: Apache License 2.0.
- **SQLite Native Library**: Public Domain.
- **Vortice.Direct3D11 / DXGI / D3DCompiler (`3.8.3`), `microsoft/X-Mem` (`5c2d5c6`), `ssvb/tinymembench` (`a2cf6d7`), CrystalDiskInfo (`9.9.5`), CrystalDiskMark (`9.0.3`)**: MIT License.
- **open-mpi/hwloc (`560beb3`)**: BSD-3-Clause; **wilicc/gpu-burn (`0d19c94`)**: BSD-2-Clause; **GpuZelenograd/memtest_vulkan (`fd9ff59`)**: zlib License.

See [**THIRD_PARTY_NOTICES.md**](THIRD_PARTY_NOTICES.md), [**THIRD_PARTY_LICENSES.txt**](THIRD_PARTY_LICENSES.txt), [**docs/UPSTREAM_INTEGRATION_v1.2.0.md**](docs/UPSTREAM_INTEGRATION_v1.2.0.md), and [**SBOM_v1.2.0.json**](SBOM_v1.2.0.json) for complete notices, commit hashes, audited license exclusions, and redistribution obligations.
