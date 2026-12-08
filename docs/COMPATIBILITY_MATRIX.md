# SystemPulse Pro `v1.1.2` — Universal Hardware & OS Compatibility Matrix

**Product**: SystemPulse Pro `v1.1.2`  
**Category**: Hardware Monitoring, Diagnostics & Performance Analysis  
**Developer**: Md. Arafat Islam (`iamarafatislam41@gmail.com`) · Student, Computer Science and Engineering (CSE), United International University (UIU), Bangladesh · © 2026 Md. Arafat Islam  
*(Independent student project — UIU is listed solely as academic affiliation and does not own, sponsor, or officially endorse this software.)*

---

## Verification Evidence Legend

To prevent overclaiming compatibility, every row below explicitly separates:
- **Physically Verified**: Observed live on real physical hardware during audit.
- **Simulated Fixture Only**: Verified via automated xUnit domain/parser/classifier tests using representative fixtures; not yet tested on physical hardware of that exact type.
- **Unsupported / Untested**: Explicitly unsupported by hardware/OS or not yet physically tested on that hardware class.

---

## 1. Operating System & Architecture Compatibility Matrix

| Operating System | Architecture | Advertised Support | Verification Level | Telemetry Scope & Honest Notes |
|---|---|---|---|---|
| **Windows 11** (`21H2` – `25H2+`) | **x64 (AMD64)** | **Officially Supported (Primary)** | **Physically Verified (Standard Mode AND Elevated Admin + Signed PawnIO 2.2.0 Mode)** | Live-verified on physical Windows 11 Pro x64 (`Build 26300`) with **HVCI Memory Integrity enabled (`VBS=2`)**: full Standard Mode + Elevated Advanced Mode (`349` sensors, CPU `Tctl/Tdie`, `CCD1`, RAPL/SMU power, reported/effective clocks, SVI2 voltages, read-only `Nuvoton NCT6798D` SuperIO temps/fans/voltages, GPU NVML, bundled `smartctl 7.5`, GPT partitions, SMART-guarded benchmarks, EN/BN UI, and Setup/Portable packages). |
| **Windows 10** (`1809` – `22H2`) | **x64 (AMD64)** | **Officially Supported (API-Compatible)** | **Simulated Fixture Only (Not Physically Tested)** | Uses identical `.NET 10` (`win-x64`), Win32/WMI, `smartctl 7.5` x64, and optional PawnIO 2.2.0 APIs. Physical Windows 10 machine validation has not been executed in this audit. |
| **Windows 11** | **ARM64** | **Experimental / Partial** | **Simulated Fixture Only (Not Physically Tested)** | Standard Mode WMI/RAM/Storage/Battery via Prism emulation or future native ARM64 build; **x86 CPU MSR/SMU & SuperIO kernel sensors do not apply to ARM64 SoCs**. Not advertised as full Advanced Mode. |
| **Windows 10 / 11** | **x86 (32-bit)** | **Unsupported** | **Explicitly Unsupported (Unit-Tested Classifier)** | Not distributed. Official releases target `win-x64` exclusively. |
| **Linux & macOS** | **x64 / ARM64** | **Not Yet Released (Core HAL Ready)** | **Architecture Verified (`net10.0` Build)** | `SystemPulsePro.Core` targets pure platform-agnostic `net10.0` (zero WPF/Windows dependencies), ready for future Linux (`sysfs`/`hwmon`/`smartctl`) and macOS (`IOKit`/`SMC`) backends. Not advertised as available in `v1.1.2`. |

---

## 2. Hardware Subsystem Verification Matrix

All hardware is detected dynamically at runtime with **zero hardcoded models, sensor IDs, drive letters, serial numbers, usernames, or developer-machine paths**. Unsupported or restricted sensors always display `N/A` with an 8-state diagnostic cause.

| Subsystem | Physically Verified (Live Host — Standard & Elevated PawnIO 2.2.0) | Simulated Automated Fixtures Only | Unsupported on Host / Untested Physical Hardware |
|---|---|---|---|
| **Processors (CPU)** | **AMD Ryzen 5 5600** (Standard Mode utilization + **Elevated PawnIO**: `Tctl/Tdie`, `CCD1`, Package Power `31.6 → 41.9 W`, Reported/Effective Clocks `321 → 2664 MHz`, SVI2 Core/SoC Voltage, VID, Per-Core SMU Power) | Intel Core Ultra 7 155H, Intel Core i7-4790K, AMD Ryzen 9 7950X, Qualcomm Snapdragon X | **Host Unsupported**: AMD SMU `PPT/TDC/EDC` & `SoC Power` (not exposed by LHM 0.9.6 on Ryzen 5 5600 → `N/A`). **Untested Physical**: Intel desktop/laptop CPUs, AMD Zen 4/5 & Threadripper |
| **Graphics (GPU)** | **NVIDIA GeForce GTX 960** (`LHM 0.9.6 + nvml.dll`: live load, core/hotspot temp, board power, `130 W` cap, `PCIe Gen 3 x16`, throttle status, `0 RPM` fan) | Dual-GPU (AMD Radeon RX 7900 XTX + NVIDIA RTX A4000), Intel Arc iGPU, NVIDIA GTX 970 | **Host Unsupported**: GTX 960 VRAM temperature (no Maxwell GDDR5 diode → `N/A`). **Untested Physical**: AMD Radeon, Intel Arc / UHD iGPUs, physical multi-GPU workstations |
| **Motherboard & Cooling** | **ASUS PRIME B550M-K ARGB** (**Elevated PawnIO**: read-only `Nuvoton NCT6798D` SuperIO — `6` board temp probes `25–36 °C`, `7` fan channels with `Fan #1 1709→1742 RPM` & `Fan #2 973→1004 RPM`, `15` voltage channels including `+3.3V`, `AVCC`, `+3V Standby`, `CMOS Battery`) | MSI MAG X670E (Workstation + Nuvoton SuperIO), Gigabyte Z97X-UD3H (Legacy Desktop), Lenovo OEM Laptop | **Host Generic-Mapping Limits**: ASUS `PRIME B550M-K ARGB` uses generic `NCT6798D` registers in LHM 0.9.6 — labeled `VRM`/`Chipset` temps, named `CPU Fan`, and scaled `+12V`/`+5V` rails report `N/A`, and raw `Vcore` (`0.648 V`) is labeled unscaled ADC. **Untested Physical**: MSI/Gigabyte/ASRock/OEM EC boards |
| **System Memory (RAM)** | **32 GB DDR4-3200** (2×16 GB DIMMs, Win32 `GlobalMemoryStatusEx`, WMI SMBIOS + elevated PawnIO SMBus SPD timings read cleanly) | DDR5-5600 SO-DIMM, DDR5-6000 DIMM, DDR3-1600 | **Host Unsupported**: DDR4 DIMM thermal diodes & DRAM RAPL power (`N/A`). **Untested Physical**: DDR3/DDR5/LPDDR systems with SPD thermal sensors |
| **Storage & Partitioning** | **Samsung PM9A1 NVMe SSD** (Healthy, GPT, 7 partitions) & **Seagate ST1000DM010 SATA HDD** (Critical SMART degradation accurately detected, `7,200 RPM` unlocked elevated, **benchmark-blocked by default**, GPT, 7 partitions) via bundled `smartctl 7.5` | SATA SSD (`870 EVO` thermal threshold check, Crucial `MX500` MBR), Enterprise SAS/SCSI (`ST4000NM0025`), External USB SAT SSD, RAW disk | **Untested Physical**: SATA SSD, SAS/SCSI arrays, MBR disks, external USB SAT/non-SAT enclosures |
| **Firmware & Boot** | **UEFI** (`GetFirmwareType` + `Win32_BIOS`) | Legacy BIOS | **Untested Physical**: Legacy BIOS PC |
| **Power, Battery & UPS** | **Desktop AC Only** (`Measured: 48.9 → 72.1 W`, `Estimated System: 82.9 → 106.1 W`, BDT `৳` Wh/kWh integration, graceful `AC Power (Desktop)` & `Wall Power: N/A`) | Internal ACPI Laptop Battery (`L22M4PF0`), External HID UPS (`APC Back-UPS 1100`) | **Host Unsupported**: Wall/PSU digital telemetry & internal battery (`N/A`). **Untested Physical**: Laptop ACPI battery, HID/USB UPS, digital SMBus/USB PSU |

---

## 3. Per-User Compatibility Report

Every user can export an automatic, privacy-redacted compatibility report tailored to their exact machine from **About & Licensing → Export Compatibility Report...** or **Export Report → Export Compatibility Report...**. Serial numbers, computer hostnames, MAC addresses, and local `C:\Users\<username>` paths are redacted by default before sharing.
