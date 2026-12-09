# SystemPulse Pro v1.2.1 — Release Notes (Local Development Build)

**Version:** `1.2.1` (`dev/v1.2.1` — Local Review Build; public `v1.1.2-beta` on `main` preserved unchanged)  
**Date:** 2026-12-09  
**Developer:** Md. Arafat Islam — Computer Science and Engineering (CSE) Student, United International University (UIU), Bangladesh (`iamarafatislam41@gmail.com`)  
**License:** MIT License (original source code; see [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt) & [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party components)

> **Release Readiness Disclosure:** This build is a local maturity and refinement milestone validated on a single physical Windows 11 Pro x64 test workstation (`AMD Ryzen 5 5600`, `NVIDIA GeForce GTX 960`, `32 GiB DDR4`, `NVMe SSD + SATA HDD`) plus `109` automated tests (`102` CI-safe + `7` physical-hardware integration tests). Automated tests alone do not constitute universal production-readiness across untested Intel/AMD/NVIDIA/laptop/RAID hardware configurations.

---

## Highlights of v1.2.1 (Quality, Accuracy, Stability & Native Windows UI Refinement)

### 1. Native Windows Visual Design & Typography Standardization
- **Centralized Design System** (`ThemeTokens.Dark.xaml`, `ThemeTokens.Light.xaml`, `Controls.xaml`): Refined Dark and Light surfaces to a restrained native Windows 11 desktop palette with `1px` hairline borders, `6px`/`4px` corners, and consistent high-contrast states across every control (including fixing Dark-Mode `Expander` header contrast on all Diagnostic Suite views).
- **Typography & Tabular Numerals**: Standardized `Segoe UI Variable Text` / `Segoe UI Variable Display` with `Segoe UI` and Bengali `Nirmala UI` fallbacks, applied `Typography.NumeralAlignment="Tabular"` (`TabularValueText`, `KpiValueText`, `MonoDataText`) so live hardware readouts never jitter horizontally, and reserved monospace selectively for raw SMART/hex/technical fields.
- **Concise Technical Writing (EN & BN)**: Tightened verbose headings and status copy across both English and Bengali with 100% key parity (e.g., `SSD & NVMe`, `HDD & SMART`, `Partition Layout`, `Advanced Hardware Access`, `SMART: Passed`, separate `TEMPERATURE` vs `LIVE I/O`).

### 2. Reorganized 9-Root Collapsible Tree Navigation (All 27 Modules Preserved)
Mapped all `27` existing modules with zero removals and zero duplicates into the clean Section 4 hierarchy:
- **Overview** (`dashboard`)
- **Hardware**: `CPU`, `GPU`, `Memory`, `Motherboard & Cooling`, `Battery & UPS`, `Hardware Topology`
- **Storage**: `SSD & NVMe`, `HDD & SMART`, `Disk Benchmark`
- **Performance**: `CPU Benchmark`, `GPU Benchmark`, `Memory Benchmark`, `Bottleneck Analyzer`
- **Diagnostics**: `CPU Stress Test`, `GPU Stress Test`, `RAM Tester`, `VRAM Tester`, `Thermal Throttling`, `Sensor Diagnostics`
- **System and Power**: `Hardware Information`, `Power Consumption`
- **History, Alerts and Reports**: `Performance History`, `Alerts`, `Export Reports`
- **Settings** · **About**

### 3. Functional Native WPF Graphical Visualizations
- **Hidden-Page & Minimized-Window Render Throttling**: Upgraded `LiveChartControl`, `SparklineControl`, and new `CompactBarChartControl` to skip rendering when collapsed, inside unselected tabs, or when the main window is minimized, while properly breaking line segments across `null`/missing telemetry gaps (never fabricating missing data).
- **Dashboard**: Added adjustable live sample window (`30 / 60 / 90 samples`) alongside CPU/GPU/RAM utilization, thermal, and power sparklines/charts.
- **Hardware Views**: Added per-core CPU utilization & effective/reported clock bar charts, dual GPU Load + VRAM % and GPU Core Temperature live charts, Physical/Virtual Memory distribution bars, and Motherboard Thermal + Fan RPM live charts.
- **Storage & Benchmark Views**: Separated SSD `RATED ENDURANCE` (with progress bar & explicit non-prediction caveat tooltip), `TEMPERATURE` (with thermal bar), and `LIVE I/O` (Read/Write); added HDD temperature bar with zero fabricated HDD health %; added Disk Benchmark Throughput & Latency horizontal comparison bars.
- **Power & Diagnostic Suite**: Separated live Measured Component / Estimated System / CPU / GPU / Battery real power series + recorded Daily Energy bars; added live Workload Utilization & Thermal Telemetry charts with **Throttling & Error Event Markers**, live `mm:ss` elapsed timer, and error counter across all 7 benchmark & stability modules.

### 4. Storage, Benchmark & Diagnostic Safety Hardening
- **Storage Accuracy**: `CrystalDiskInfoSmartEvaluator` and `DriveDisplayRow` strictly refuse to propagate or fabricate any health percentage for mechanical HDDs (`MediaKind == Hdd`). SSD endurance % is clearly separated from SMART overall status and diagnostic warnings.
- **Benchmark Accuracy**: Added barrier-synchronized warmup passes for CPU Compression (Brotli) and Cryptography (SHA-256 / AES-GCM) stages; refactored `MemoryBenchmarkEngine` sequential Read/Write/Copy to use persistent barrier-synchronized worker threads with 2 warmup passes and median-of-5 timed windows to eliminate ThreadPool scheduling variance; added **P50 (Median)** and **P95** frame-time percentiles plus explicit **Dedicated Video Memory** vs **Shared System Memory** metrics in the Direct3D 11 GPU benchmark engine.
- **Safety & Lifecycle Hardening**:
  - `App.OnExit` now triggers `ISafetySupervisor.RequestEmergencyStop("Application exiting.")` before tearing down services so active worker processes exit cleanly.
  - `TelemetryCoordinator.HandlePowerModeChange(isSuspended: true)` immediately aborts active intensive workloads before Windows Sleep/Suspend.
  - Updated RAM Integrity Tester disclosures (`RamTesterViewModel`, `RamTesterEngine`) to state honestly that user-mode testing reserves OS headroom to *reduce* paging risk, cannot verify kernel/OS-reserved memory, and **cannot guarantee zero paging or zero hardware risk**.
  - Deteriorating drives (including the developer's Seagate HDD with SMART `0x05` / `0xBB` anomalies) remain strictly hard-blocked from all disk benchmarks.

### 5. Real Measured Resource Consumption Optimizations
- Throttled slow-changing LHM `Network` & `Memory` updates (5 s), cached `ReadOperationalNetworkAdapters()` (15 s), cached `ComputerAgeAndUsageInfo` between SMART refreshes (60 s), cached immutable `LHMVersion`/`IsElevated` flags, throttled SCM PawnIO probing (30 s) and WMI battery polling (5 s), and skipped hidden `AccessPanel` diffing when closed.
- Measured BEFORE (`v1.2.0`) vs AFTER (`v1.2.1`) under identical `--self-check --soak-polls 20`: startup `3156 ms -> 2971 ms` (`-5.9%`), initial warm poll `190.0 ms -> 86.7 ms` (`-54.4%`), steady-state soak poll `71.5 ms -> 67.1 ms` (`-6.2%`), total CPU time `17.16 s -> 15.88 s` (`-7.5%`), peak private memory `187.0 MB -> 181.9 MB`, soak private memory delta `-3.4 MB` (`0` memory leak, `0` lingering `smartctl` processes). See [PERFORMANCE_AUDIT_v1.2.1.md](PERFORMANCE_AUDIT_v1.2.1.md).

---

## Verification & Local Artifacts
- **Builds**: Clean `Debug` and `Release` builds (`0` warnings, `0` errors).
- **Automated Tests**: **`109 / 109` passed** (`102` CI-safe + `7` PhysicalHardware, including 2-run CPU/Memory repeatability & GPU percentile checks).
- **Security**: `0` vulnerable NuGet packages across all 6 projects (`Core`, `Infrastructure`, `App`, `Worker`, `Tests`, `Setup`); `0` `.pdb` files or personal path leaks in packages.
- **Local Packages** (all previous `v1.0.0`–`v1.2.0` artifacts preserved in `dist/`):
  - `dist/SystemPulsePro-Setup-1.2.1-win-x64.exe`
  - `dist/SystemPulsePro-1.2.1-win-x64-portable.zip`
  - `dist/SHA256SUMS-1.2.1.txt`

---

## Known Limitations
1. **Standard Mode Sensor Visibility**: Without Administrator privileges and signed PawnIO `2.2.0`, CPU temperatures (`Tctl/Tdie` / DTS), RAPL/SMU package power, per-core effective clocks, and motherboard SuperIO fans/voltages remain restricted (`N/A` displayed honestly).
2. **Untested Hardware Platforms**: Physical live validation was performed on one desktop AMD Ryzen + NVIDIA GTX + NVMe/SATA workstation. Intel hybrid P/E-core CPUs, AMD Radeon / Intel Arc GPUs, dual-socket NUMA workstations, laptop ACPI batteries, and USB/hardware RAID bridges are dynamically supported via documented Windows/DXGI/NVML/SMART APIs and covered by simulated tests, but not physically verified on hardware.
3. **Code Signing Status**: Local binaries and Setup EXE are currently unsigned (Windows SmartScreen may warn on first run); SHA-256 checksums are published in `SHA256SUMS-1.2.1.txt`.
4. **User-Mode RAM / VRAM Testing**: Cannot inspect OS/kernel-reserved pages or desktop-reserved VRAM and cannot guarantee zero paging or zero hardware risk.
