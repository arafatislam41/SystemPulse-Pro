# SystemPulse Pro

Offline Windows desktop utility for hardware telemetry, SMART storage diagnostics, crash correlation, and non-destructive system benchmarking. Built with C#, .NET 10, and WPF.

## Screenshots

All screenshots are privacy-audited and contain no hostnames, drive serial numbers, or local user paths.

| Dark Mode | Light Mode |
|---|---|
| ![Dashboard Dark](docs/images/dashboard-dark.png) | ![Dashboard Light](docs/images/dashboard-light.png) |

| Bengali (`বাংলা`) Localization | Hardware Access Panel |
|---|---|
| ![Dashboard Bengali](docs/images/dashboard-bengali.png) | ![Hardware Access Panel](docs/images/access-panel-dark.png) |

| SSD & NVMe Diagnostics | Disk Benchmark Read-Only Consent |
|---|---|
| ![SSD and NVMe](docs/images/ssd-nvme-dark.png) | ![Disk Benchmark Consent](docs/images/benchmark-readonly-consent-dark.png) |

## Download

Published releases, portable ZIP packages, SHA-256 checksums, and SBOM files are distributed via [GitHub Releases](https://github.com/arafatislam41/SystemPulse-Pro/releases).

- Latest public pre-release: [`v1.2.2-beta`](https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v1.2.2-beta)
- Current development branch: `dev/v1.3.0` (`1.3.0-beta`)

> **Beta & Signing Notice:** Binaries are currently unsigned (`Pending Developer Certificate`). Windows SmartScreen may display an unknown-publisher warning, and the built-in updater blocks automatic installation of unsigned packages.

## Features

- **Hardware Monitoring:** Real-time CPU, GPU (LibreHardwareMonitor + NVML), Memory, Motherboard SuperIO thermals/fans/voltages, Battery/UPS, and Hardware Topology (`hwloc`-derived CPU/cache/NUMA/PCIe/USB tree).
- **Storage Diagnostics & History:** Native NVMe IOCTL and SMART (`smartctl`) health inspection, GPT/MBR partition layout, persistent SQLite per-drive SMART health history (`Storage > Health History`), and delta-based failure early warnings. Unavailable metrics always report `N/A`; HDD lifespan percentages are never fabricated.
- **Benchmarks & Stability Tools:** Isolated worker-process CPU, GPU (Direct3D 11 / DirectCompute 5.0), Memory, and Disk benchmarks; controlled CPU/GPU stress tests and RAM/VRAM testers protected by a unified thermal and unhealthy-drive safety supervisor.
- **PC Black Box & Crash Analyzer:** Rolling in-memory hardware telemetry buffer with safe checkpointing and read-only Windows System Event Log correlation (`Kernel-Power`, `BugCheck`, `WHEA-Logger`, `disk`/`stornvme`, Display TDR).
- **Used PC & Laptop Inspection:** Read-only hardware verification mode, optional user-confirmed interactive peripheral checks (Display Pixel Test, focused-window Keyboard Test without global hooks, Mouse, Audio), and privacy-redacted native A4 PDF, HTML, and JSON reports.
- **System Tray Live Monitor:** Close-to-tray background monitoring, live telemetry tooltip, single-click hardware overview flyout, optional sensor icon modes, and opt-in Standard Mode Windows startup.
- **Themes & Localization:** Native Dark and Light themes with runtime English and Bengali (`বাংলা`) switching.

## System Requirements

- **OS:** Windows 10 (64-bit, 1903+) or Windows 11 (64-bit)
- **Architecture:** x64
- **Runtime:** Self-contained in installer/portable packages; `.NET 10 SDK` required to build from source
- **Privileges:** Standard user account by default (Administrator optional for low-level sensors)

## Installation

1. Download either the Windows installer (`SystemPulsePro-Setup-*-win-x64.exe`) or the portable archive (`SystemPulsePro-*-win-x64-portable.zip`) from [GitHub Releases](https://github.com/arafatislam41/SystemPulse-Pro/releases).
2. Verify the download against `SHA256SUMS-*.txt` using PowerShell:
   ```powershell
   Get-FileHash .\SystemPulsePro-Setup-1.2.2-beta-win-x64.exe -Algorithm SHA256
   ```
3. Run the installer (per-user by default) or extract the portable ZIP to a writable folder.

## Hardware Monitoring Permissions

SystemPulse Pro launches in **Standard Mode** without triggering automatic UAC prompts.

| Capability | Standard Mode (Default) | Advanced Mode (Admin + Signed PawnIO) |
|---|---|---|
| CPU load, RAM usage, SMBIOS inventory | Available | Available |
| GPU temperature, load, clocks, power, PCIe | Available | Available |
| SSD/HDD SMART health, POH, partition layout | Available *(controller-dependent)* | Raw SMART IOCTL pass-through |
| Local history, alerts, Black Box, exports | Available | Available |
| CPU package/CCD temperatures & SMU/RAPL power | Restricted (`N/A`) | Available *(hardware-dependent)* |
| Motherboard SuperIO temperatures, rails, fan RPM | Restricted (`N/A`) | Available *(board-dependent)* |

Optional PawnIO kernel driver setup requires explicit user approval and standard Windows UAC elevation. SystemPulse Pro never bypasses UAC, Secure Boot, Memory Integrity (HVCI), or Driver Signature Enforcement.

## Privacy

- **Offline by design:** No hardware telemetry, crash data, or personal identifiers are uploaded.
- **Network use:** Network connections occur only when the user checks for updates (GitHub Releases HTTPS) or explicitly approves official PawnIO driver download.
- **Report redaction:** Serial numbers, computer names, and local user paths are redacted by default in exported reports.
- **Local storage:** Settings and SQLite monitoring history remain exclusively on the local machine.

## Known Limitations

- Binaries are unsigned (`Pending Developer Certificate`); automatic update installation is blocked for unsigned builds.
- Physical hardware validation does not cover every CPU generation, motherboard SuperIO controller, or laptop OEM EC sensor.
- Bengali localization covers the application shell, navigation, and primary views; some inner technical diagnostic tables remain in English.
- Intensive storage benchmarks are intentionally blocked on drives reporting SMART caution/critical media errors.

## Building from Source

Requires Windows x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/arafatislam41/SystemPulse-Pro.git
cd SystemPulse-Pro
dotnet build SystemPulsePro.sln -c Release
dotnet test tests/SystemPulsePro.Tests/SystemPulsePro.Tests.csproj -c Release --filter "Category!=PhysicalHardware"
```

To build the Setup project:

```powershell
dotnet build installer/SystemPulsePro.Setup/SystemPulsePro.Setup.csproj -c Release
```

## Contributing

Bug reports, hardware compatibility notes, and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md), and [SECURITY.md](SECURITY.md).

## Third-Party Licenses

SystemPulse Pro incorporates third-party open-source components under their respective licenses, including LibreHardwareMonitorLib (MPL-2.0), Smartmontools `smartctl` (GPL-2.0), Microsoft.Data.Sqlite (MIT), and CommunityToolkit.Mvvm (MIT). See [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for complete license texts and source distribution notices.

## Developer

- **Name:** Md. Arafat Islam
- **Email:** [iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)
- **Country:** Bangladesh
- **Academic Affiliation:** Department of Computer Science and Engineering, United International University (UIU), Bangladesh

*United International University is listed solely as the developer's academic affiliation and does not sponsor or endorse this software.*

## License

First-party source code is licensed under the [MIT License](LICENSE). Third-party components retain their original licenses as documented in [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt).
