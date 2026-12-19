# SystemPulse Pro v1.2.1 — Hardware & Operating System Compatibility Matrix

**Transparency Standard:** This matrix strictly distinguishes between configurations **Physically Validated** on live hardware, configurations **Verified via Automated/Simulated Tests**, and configurations **Dynamically Supported via Documented APIs (Not Yet Physically Tested)**. SystemPulse Pro never hardcodes machine-specific specifications and never claims physical validation on hardware that was not physically tested.

---

## 1. Operating Systems & Architectures

| Platform | Support Level | Validation Status | Notes |
|---|---|---|---|
| **Windows 11 x64 (22H2 / 23H2 / 24H2 / Build 26300)** | Full (Standard + Optional Advanced Mode) | **Physically Validated** | Verified with HVCI Memory Integrity enabled, Standard Mode, PawnIO `2.2.0` probe, WPF DPI 100%–200% |
| **Windows 10 x64 (19041+)** | Full (Standard + Optional Advanced Mode) | **Dynamically Supported (Untested Physically)** | Uses standard Win32, DXGI/D3D11, WMI, CfgMgr32, and .NET 10 LTS APIs |
| **Windows 11 ARM64** | Standard Mode (x64 emulation / non-PawnIO) | **Limited / Untested Physically** | x64 build; PawnIO x64 kernel driver is restricted to x64 architecture (guarded dynamically) |
| **32-bit Windows (x86)** | Unsupported | Excluded | Distributables target 64-bit `win-x64` |

---

## 2. Processors (CPU)

| Architecture / Vendor | Standard Mode (No Admin) | Advanced Mode (Admin + PawnIO) | Validation Status |
|---|---|---|---|
| **AMD Ryzen Desktop (Zen 3 — Ryzen 5 5600, 6C/12T)** | Total load, WMI specs, `hwloc` cache/ISA/SMT topology, CPU Benchmark | Tctl/Tdie & CCD temps, RAPL/SMU package & per-core power, SVI2 voltage, PPT/TDC/EDC, effective clocks | **Physically Validated** (Standard Mode live in v1.2.1; Elevated + PawnIO live verified in v1.1.1/v1.1.2) |
| **AMD Ryzen Zen 2 / Zen 4 / Zen 5 & Threadripper** | Total load, topology, benchmarks | LHM `0.9.6` + PawnIO SMU/MSR support | **Dynamically Supported (Untested Physically)** |
| **Intel Core Desktop / Mobile (Non-Hybrid)** | Total load, topology, benchmarks | LHM `0.9.6` + PawnIO DTS/RAPL support | **Simulated + Dynamically Supported (Untested Physically)** |
| **Intel Hybrid Architectures (P-Core / E-Core — 12th–15th Gen / Core Ultra)** | Total load, `GetLogicalProcessorInformationEx` `EfficiencyClass` P/E detection | LHM `0.9.6` + PawnIO per-core DTS/RAPL | **Dynamically Supported (Untested Physically)** |
| **Multi-Socket & Multi-NUMA Workstations (>64 Logical CPUs)** | `GetLogicalProcessorInformationEx` processor groups & NUMA node discovery | Board/MSR dependent | **Dynamically Supported (Untested Physically)** |

---

## 3. Graphics Adapters (GPU)

| GPU Vendor / Class | Telemetry & Benchmark Support | Validation Status |
|---|---|---|
| **NVIDIA Discrete (Maxwell / GeForce GTX 960 4 GiB)** | LHM + native `nvml.dll` (core/hotspot temps, VRAM, board power, power cap, PCIe Gen/Width, throttle state); Direct3D 11 shader/texture benchmark (P50/P95/P99); DirectCompute 5.0; VRAM test (`64 MiB` pass) | **Physically Validated** |
| **NVIDIA Pascal / Turing / Ampere / Ada / Blackwell** | LHM + `nvml.dll` + Direct3D 11 / DirectCompute 5.0 | **Dynamically Supported (Untested Physically)** |
| **AMD Radeon Discrete & Integrated (APU)** | LHM ADL/ADLX + Direct3D 11 / DirectCompute 5.0 (`Vortice.Windows`) | **Dynamically Supported (Untested Physically)** |
| **Intel UHD / Iris Xe / Arc Discrete & Integrated** | LHM + DXGI + Direct3D 11 / DirectCompute 5.0 (Dedicated vs Shared VRAM distinguished) | **Dynamically Supported (Untested Physically)** |
| **Microsoft Basic Display / Headless VM** | Software adapters explicitly filtered out from GPU stress/benchmarks (`SafetySupervisorEvaluator`) | **Unit / Safety Tested** |

---

## 4. Storage Controllers & Drives

| Storage Interface / Media | Capabilities | Validation Status |
|---|---|---|
| **NVMe PCIe SSD (Samsung MZVL2512HCJQ-00BL2)** | Native NVMe SMART Log (`LID=0x02`) + `smartctl 7.5`, PCIe `4.0 x4 \| 4.0 x4` link via `CfgMgr32`/`SetupAPI`, rated endurance vs SMART separation, GPT partition map, safe Disk Benchmark | **Physically Validated** |
| **SATA Mechanical HDD (Seagate ST1000DM010-2EP102)** | `smartctl 7.5` ATA SMART decoding (`0x05`, `0xBB`, `0xC5`, `0xC6`, POH, load/unload), `Caution` evaluation, **zero fabricated HDD %**, GPT map, **hard-blocked from benchmarks** (never stressed/scanned) | **Physically Validated (Read-Only Only)** |
| **SATA SSDs (Samsung, Intel, Crucial/Micron, WD, Kingston, SK hynix, Kioxia, Phison, SiliconMotion, SandForce)** | CrystalDiskInfo v9.9.5-aligned vendor schema classification, wear/host-write normalization | **Unit / Fixture Tested (Untested Physically)** |
| **USB-Attached Storage (SAT/UAS/NVMe Bridges)** | `smartctl` auto-type + WMI/GPT/MBR partition map; bridges blocking SMART degrade cleanly to `N/A` | **Dynamically Supported (Untested Physically)** |
| **Hardware / Software RAID Arrays** | Windows logical/physical volume enumeration; underlying member SMART depends on RAID controller pass-through | **Limited / Controller-Dependent (Untested Physically)** |

---

## 5. Motherboards, Memory, Power & Batteries

| Subsystem | Support & Honest Fallback Behavior | Validation Status |
|---|---|---|
| **Motherboard SuperIO (ASUS PRIME B550M-K ARGB / Nuvoton / ITE / Winbond)** | Read-only temps, fan RPM/PWM, ATX +12V/+5V/+3.3V rails via Admin + PawnIO (`N/A` with clear guidance in Standard Mode) | **Physically Validated** (Standard Mode v1.2.1; Elevated SuperIO verified v1.1.1) |
| **System Memory (DDR3 / DDR4 / DDR5 / LPDDR)** | Live usage via `GlobalMemoryStatusEx` (IEC GiB), SMBIOS DIMM inventory & ECC status, Memory Benchmark & User-Mode RAM Tester | **Physically Validated (DDR4 32 GiB)**; DDR3/DDR5/ECC via simulated fixtures |
| **Desktop AC Systems (No Battery)** | Honest `"No Internal Battery or UPS Detected"` status; WMI battery queries skipped | **Physically Validated** |
| **Laptops (ACPI Smart Battery) & External USB/HID UPS** | Capacity degradation, wear %, charge/discharge W, cycle count, runtime; UPS classification | **Simulated Tests Only (Untested Physically)** |
| **Wall / PSU Power Telemetry** | Strict 3-tier provenance (`Measured Component`, `Estimated System`, `Measured Wall/PSU`); refuses system estimate when CPU package power is unavailable (`INCOMPLETE`) | **Physically Validated + Unit Tested** |
