# SystemPulse Pro v1.1.2 — Public Beta

**Release Tag**: `v1.1.2-beta`  
**Release Status**: **Public Beta (Pre-release)**  
**Platform**: Windows 10 / 11 (64-bit `win-x64`)  
**Developer**: Md. Arafat Islam ([iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)) — CSE Student, United International University (UIU), Bangladesh *(independent student project; not owned, sponsored, or endorsed by UIU)*  
**Copyright**: © 2026 Md. Arafat Islam

---

## Public Beta Disclosure

This is the **initial public beta release** of SystemPulse Pro. It is published for open-source evaluation, community hardware compatibility testing, and feedback. While core features are tested via **68 automated tests** and live Windows 11 x64 runs, this release has **not** been physically validated across every PC vendor, motherboard, CPU generation, laptop EC, or storage controller.

---

## Highlights in `v1.1.2-beta`

- **Standard Mode by Default + Non-Blocking Right-Side Access Panel**: Launches safely without automatic UAC prompts, dynamically detects which sensors are active vs. restricted on your machine, presents a clear **Privacy & Data Safety Notice**, and lets you choose **Enable Advanced Mode**, **Continue in Standard Mode**, **Learn More**, or **Don't Show Again** (reopenable anytime from **Settings** or **Sensor Diagnostics**).
- **Seamless Integrated PawnIO Setup Workflow**: If the optional signed **PawnIO 2.2.0** driver is missing when you select **Enable Advanced Mode**, SystemPulse Pro checks platform compatibility dynamically, asks for explicit in-app approval, downloads & verifies the official package (`SHA-256` + native Windows `WinVerifyTrust` Authenticode) with live progress inside the app, stages it inside an Administrator+SYSTEM-only ACL directory (protecting against TOCTOU temp-file substitution), installs silently (`-install -silent`) via standard Windows UAC, verifies `\\.\PawnIO` accessibility, re-initializes hardware sensors, and activates **Advanced Mode Active**—or continues gracefully in Standard Mode if declined or unavailable.
- **Persistent 6-State Header Permission Status Pill**: Real-time status badge (`Standard Mode`, `Advanced Mode Active`, `Administrator Access Required`, `Optional Driver Missing`, `Partial Hardware Access`, `Driver Blocked or Unavailable`) with localized tooltips; suppresses promotional prompts once Advanced Mode is active.
- **Official Developer Profile Card & Full EN/BN Localization**: Dedicated Developer Profile card on **About & Licensing** with **Copy Email**, privacy-safe **Contact Developer** (`mailto:` with zero telemetry/report attachment), and 100% English/Bengali (`en`/`bn`) parity across all **17 modules** and **167 XAML bindings**.
- **SMART Unhealthy-Drive Benchmark Protection & Default Export Redaction**: Intensive storage benchmarks are blocked by default on unhealthy drives, and exported reports redact serial numbers, hostnames, MAC addresses, and local user paths by default.

---

## Tested vs. Untested Hardware Configurations

We strictly separate physically tested hardware from simulated fixtures—we do **not** claim universal physical hardware validation:

- **Physically Verified (Author's Desktop Host)**:
  - **OS**: Windows 11 Pro x64 (`Build 26300`, HVCI Memory Integrity enabled)
  - **CPU**: AMD Ryzen 5 5600 (Standard Mode utilization; Elevated Admin + PawnIO 2.2.0 for Tctl/Tdie, CCD1, package & per-core power, reported/effective clocks, SVI2 voltages)
  - **Motherboard**: ASUS PRIME B550M-K ARGB (`Nuvoton NCT6798D` SuperIO read-only probes/fans/voltages in Elevated + PawnIO mode)
  - **GPU**: NVIDIA GeForce GTX 960 (`LHM 0.9.6 + nvml.dll` in both Standard and Elevated modes)
  - **Memory & Storage**: 32 GB DDR4-3200, NVMe SSD (GPT) and SATA HDD (SMART degradation detection & default benchmark safeguard verified)
- **Simulated Fixtures Only / Untested Physical Hardware**:
  - Windows 10 x64, Windows 11 ARM64 (experimental/partial), Intel desktop/laptop CPUs, AMD Radeon & Intel Arc GPUs, multi-GPU systems, SATA SSDs, SAS/SCSI controllers, external USB SAT enclosures, Legacy BIOS / MBR disks, laptop ACPI batteries, and external HID/USB UPS units.

### Known Unsupported Sensors & Limitations
- Sensors absent in hardware or unmapped by `LibreHardwareMonitorLib 0.9.6` (e.g., VRAM junction temperature on older GPUs without memory diodes, consumer DDR4 DIMM thermal diodes, AMD Ryzen 5 5600 PPT/TDC/EDC, digital ATX PSU wall wattage, or board-specific SuperIO `+12V`/`+5V` scaling) honestly display `N/A`.
- Optional **Administrator privileges** and the optional **PawnIO** driver are only needed for low-level CPU MSR/SMU, motherboard SuperIO, and raw SMART pass-through sensors; Windows Secure Boot, HVCI Memory Integrity, Driver Signature Enforcement, UAC, and Defender are **never** disabled or bypassed.
- **Microsoft DiskSpd** is optional and not bundled; the built-in safe Async Direct I/O engine runs when absent.

---

## Code-Signing & Integrity Verification Notice

> **Unsigned Public Beta Binaries**: Neither `SystemPulsePro-Setup-1.1.2-win-x64.exe` nor `SystemPulsePro.exe` is EV Authenticode code-signed yet. Windows Defender SmartScreen may display an unrecognized publisher warning on first launch.

Always verify downloaded release assets against `SHA256SUMS-1.1.2.txt`:

```powershell
Get-FileHash -Algorithm SHA256 .\SystemPulsePro-Setup-1.1.2-win-x64.exe, .\SystemPulsePro-1.1.2-win-x64-portable.zip
```

| Release Asset | Size | SHA-256 |
|---|---|---|
| `SystemPulsePro-Setup-1.1.2-win-x64.exe` | `132,576,119` bytes (`126.4 MB`) | `2d13bf5c32315daf023724a0f6398c5ad21d6bf107bd82d245ac874f7de81d4c` |
| `SystemPulsePro-1.1.2-win-x64-portable.zip` | `67,580,457` bytes (`64.5 MB`) | `e32489d6191e2bc787bbfee49258e8bbf571546c29a3c34cdbd77ccf45bb24ff` |
| `SHA256SUMS-1.1.2.txt` | — | Checksum manifest for all assets |
| `LICENSE`, `THIRD_PARTY_LICENSES.txt`, `RELEASE_NOTES_v1.1.2.md` | — | License & release documentation |

---

## Licensing & Third-Party Notices

- **SystemPulse Pro Source Code**: MIT License (© 2026 Md. Arafat Islam) — see `LICENSE`.
- **Bundled Smartmontools (`smartctl.exe` v7.5)**: **GPLv2** (NOT MIT). Included unmodified as a standalone external CLI with verbatim `COPYING.txt`, `AUTHORS.txt`, and `SOURCE_OFFER.txt`. Corresponding source archive: [smartmontools-7.5.tar.gz](https://github.com/smartmontools/smartmontools/releases/download/RELEASE_7_5/smartmontools-7.5.tar.gz).
- **LibreHardwareMonitorLib (`0.9.6`)**: **MPL-2.0**.
- **Optional External PawnIO (`2.2.0`)**: Not bundled; precompiled signed binary is Freeware (NOT MIT) and driver source is GPLv2.
- Full dependency list and notices: see `THIRD_PARTY_LICENSES.txt`.
