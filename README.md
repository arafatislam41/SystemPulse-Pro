# SystemPulse Pro

Offline Windows desktop utility for hardware telemetry, SMART storage diagnostics, crash correlation, used-PC inspection, and non-destructive system benchmarking. Built with C#, .NET 10, and WPF.

## Screenshots

All screenshots are privacy-audited and contain no private hostnames, drive serial numbers, or local user paths.

| Dashboard (Dark) | Dashboard (Light) |
|---|---|
| ![Dashboard Dark](docs/images/dashboard-dark.png) | ![Dashboard Light](docs/images/dashboard-light.png) |

| Storage Health History | PC Black Box & Crash Analyzer |
|---|---|
| ![Storage Health History](docs/images/storage-history-v130.png) | ![PC Black Box and Crash Analyzer](docs/images/crash-analyzer-v130.png) |

| Used PC & Laptop Inspection | Bengali (`বাংলা`) Interface |
|---|---|
| ![Used PC Inspection](docs/images/pc-inspection-v130.png) | ![Used PC Inspection Bengali](docs/images/pc-inspection-bn-v130.png) |

## Download

Latest public pre-release: **[`v1.4.1-beta`](https://github.com/arafatislam41/SystemPulse-Pro/releases/tag/v1.4.1-beta)** ([All Releases](https://github.com/arafatislam41/SystemPulse-Pro/releases))

- **Windows Installer (x64, ~149.7 MiB):** [SystemPulsePro-Setup-1.4.1-beta-win-x64.exe](https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SystemPulsePro-Setup-1.4.1-beta-win-x64.exe)
- **Portable Edition (x64, ~87.6 MiB):** [SystemPulsePro-1.4.1-beta-win-x64-portable.zip](https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SystemPulsePro-1.4.1-beta-win-x64-portable.zip)
- **SHA-256 Checksums:** [SHA256SUMS-1.4.1-beta.txt](https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SHA256SUMS-1.4.1-beta.txt)

> **Beta & Signing Notice:** Binaries are currently unsigned (`Pending Developer Certificate`). Windows SmartScreen may display an unknown-publisher warning, and the built-in updater blocks automatic installation of unsigned packages while providing a direct manual download link to the official GitHub Release page.

## Features

- **Integrated Driver Manager (Offline SDI R2611 Database):** Built-in 68-file offline Snappy Driver Installer (`SDI_x64_R2611`) binary index under `Data/SdiIndexes/` with SHA-256 `index_manifest.json` for instant zero-network driver detection, selective on-demand `DP_*.7z` downloads via isolated MonoTorrent (with explicit P2P consent and BitTorrent SHA-1 interior + boundary piece verification), SHA-256-pinned Public Domain `7zr.exe` native extraction, Windows `WinVerifyTrust` + `CryptCAT` per-file cryptographic signature verification, pre-install OEM driver backups, post-reboot `RestartPending → Installed` history reconciliation, and Cache Management.
- **Native System Tray Live Monitor:** Close-to-tray background monitoring (default ON), normal taskbar minimize, double-click & single-instance restore, live telemetry tooltip, single-click Quick Hardware Overview flyout, optional sensor icon modes (`AppLogo`, CPU/GPU temp, CPU/RAM load with `N/A` fallback), automatic 5s tray refresh (`0.02%` avg CPU while hidden), and opt-in Standard Mode Windows startup.
- **Storage Health History:** Stable physical-drive identity independent of drive letters, SQLite schema v2 persistence, live historical drive temperature chart, time-range filtering (`24h / 7d / 30d / 90d / 1y`), and Previous vs. Current SMART comparison. Unavailable metrics always display `N/A`; HDD lifespan percentages are never fabricated.
- **Hardware Failure Early Warning:** Explainable delta-based rule engine separating active media degradation from unchanged historical sector errors, cable CRC errors, thermal throttling, WHEA/ECC errors, and laptop battery wear, with deduplication, cooldown, Acknowledge, Snooze, and Clear Resolved controls.
- **PC Black Box & Crash Analyzer:** Bounded rolling RAM flight recorder (`5 / 10 / 15 / 30 min`, default `10 min`) with safe checkpointing (RAM-only fallback on unhealthy drives), read-only native `wevtapi.dll` Windows Event Log & Minidump correlation (`Kernel-Power`, `BugCheck`, `WHEA-Logger`, `disk`/`stornvme`, Display TDR), pre-incident thermal chart, and sanitized incident JSON export.
- **Used PC & Laptop Inspection:** Safe read-only Quick & Detailed modes, Windows Activation / TPM / UEFI Secure Boot check, interactive Display Pixel Test, focused-window Keyboard Test (zero global hooks), Mouse test, Left/Right stereo speaker test, live Win32 Microphone level meter, local Win32 Webcam preview, live USB arrival/removal test, and privacy-redacted Unicode A4 PDF (English & Bengali), HTML, JSON, and CSV reports.
- **Hardware Monitoring & Benchmarks (30 Modules):** Real-time CPU, GPU (LibreHardwareMonitor + NVML), Memory, Motherboard SuperIO, Battery/UPS, Hardware Topology (`hwloc`-derived), isolated worker-process CPU/GPU/Memory/Disk benchmarks, and controlled stress/memory testers with thermal and unhealthy-drive safety enforcement.
- **Themes & Localization:** Native Dark and Light themes with runtime English and Bengali (`বাংলা`) switching.

## System Requirements

- **OS:** Windows 10 (64-bit, 1903+) or Windows 11 (64-bit)
- **Architecture:** x64
- **Runtime:** Self-contained in Installer and Portable packages; `.NET 10 SDK` required to build from source
- **Privileges:** Standard user account by default (Administrator optional for low-level sensors)

## Installation

1. Download the [Windows Installer](https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SystemPulsePro-Setup-1.4.1-beta-win-x64.exe) or [Portable ZIP](https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SystemPulsePro-1.4.1-beta-win-x64-portable.zip).
2. Verify the download against [SHA256SUMS-1.4.1-beta.txt](https://github.com/arafatislam41/SystemPulse-Pro/releases/download/v1.4.1-beta/SHA256SUMS-1.4.1-beta.txt):
   ```powershell
   Get-FileHash .\SystemPulsePro-Setup-1.4.1-beta-win-x64.exe -Algorithm SHA256
   ```
3. Run the installer (per-user by default; upgrades from `v1.2.2-beta` / `v1.3.0-beta` / `v1.4.0-beta` preserve settings, driver backups, and SQLite history) or extract the portable ZIP to a writable folder.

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
- **Report redaction:** Serial numbers, computer names, and local user paths are redacted by default in exported reports and sanitized error dialogs.
- **Local storage:** Settings and SQLite monitoring history remain exclusively on the local machine.

## Known Limitations

- Binaries are unsigned (`Pending Developer Certificate`); automatic update installation is blocked for unsigned builds.
- Physical hardware validation does not cover every CPU generation, motherboard SuperIO controller, laptop OEM EC, or Media Foundation-only webcam.
- Unicode Bengali PDF shaping uses pre-installed Windows Edge (`Nirmala UI`); if Edge is unavailable, PDF export falls back to the pure MIT ASCII PDF 1.4 writer (HTML/JSON/CSV remain full UTF-8 Bengali).
- Intensive storage benchmarks are intentionally blocked on drives reporting SMART caution/critical media errors.

## Building from Source

Requires Windows x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/arafatislam41/SystemPulse-Pro.git
cd SystemPulse-Pro
dotnet build SystemPulsePro.sln -c Release
dotnet test tests/SystemPulsePro.Tests/SystemPulsePro.Tests.csproj -c Release --filter "Category!=PhysicalHardware"
dotnet build installer/SystemPulsePro.Setup/SystemPulsePro.Setup.csproj -c Release
```

## Contributing

Bug reports, hardware compatibility notes, and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md), and [SECURITY.md](SECURITY.md).

## Third-Party Licenses

SystemPulse Pro incorporates third-party open-source components under their respective licenses, including LibreHardwareMonitorLib (MPL-2.0), Smartmontools `smartctl` (GPL-2.0), 7-Zip Reduced Console `7zr.exe` (Public Domain), MonoTorrent (MIT), SharpCompress (MIT), Snappy Driver Installer index data (`sdi-tool.org`), Microsoft.Data.Sqlite (MIT), and CommunityToolkit.Mvvm (MIT). See [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for full notices and source obligations.

## Developer

- **Name:** Md. Arafat Islam
- **Email:** [iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)
- **Country:** Bangladesh
- **Academic Affiliation:** Student, Department of Computer Science and Engineering, United International University (UIU), Bangladesh
- **Copyright:** © 2026 Md. Arafat Islam

*United International University is listed solely as the developer's academic affiliation and does not sponsor or endorse this software.*

## License

First-party source code is licensed under the [MIT License](LICENSE). Third-party components retain their original licenses as documented in [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt).
