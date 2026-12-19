# SystemPulse Pro v1.2.1 — Functional Validation Report

**Build Version:** `1.2.1` (Local Branch `dev/v1.2.1`)  
**Validation Date:** 2026-12-09  
**Test Environment:** Windows 11 Pro x64 (Build 26300), Standard Mode (`IsAdmin=False`) + PawnIO `2.2.0` installed (running, requires Admin), `AMD Ryzen 5 5600` (6C/12T), `ASUS PRIME B550M-K ARGB`, `NVIDIA GeForce GTX 960` (4 GiB Dedicated VRAM), `32 GiB DDR4`, `Samsung NVMe SSD` (healthy) + `Seagate ST1000DM010 HDD` (deteriorating — strictly read-only, NEVER benchmarked or scanned).

---

## 1. Executive Summary

| Verification Category | Result | Scope & Method |
|---|---|---|
| Clean Debug & Release Solution Build | **PASS** (`0` warnings, `0` errors) | All 6 projects (`Core`, `Infrastructure`, `Worker`, `App`, `Tests`, `Setup`) |
| CI-Safe Automated Regression Suite | **PASS (`102 / 102`)** | Deterministic unit, parser, safety, localization, theme & WPF STA interaction tests |
| Physical Hardware Integration Suite | **PASS (`7 / 7`)** | Live `smartctl`, `hwloc` Win32 topology, Direct3D 11 GPU benchmark (P50/P95/P99 + Dedicated/Shared VRAM), VRAM 64 MiB pass, 2-run CPU & Memory benchmark repeatability |
| All 27 Modules Live WPF Rendering | **PASS (`27 / 27` Dark + `27 / 27` Light)** | Automated live navigation + `73` rendered screenshots inspected (`0` unhandled exceptions) |
| English & Bengali Runtime Parity | **PASS (100% key parity)** | Verified EN/BN catalog parity + live Bengali UI screenshots |
| High-DPI & Small-Screen Layouts | **PASS** | Captured `1366×768`, `1280×720` (`150%` equiv.), `960×540` (`200%` equiv.), and `1040×680` compact panel |
| Centralized Advanced Mode Activation | **PASS** | Exactly 1 `Enable Advanced Mode` CTA; Settings & Diagnostics show read-only status only; dismiss & reopen verified; simulated PawnIO-missing approval card verified |
| Deteriorating HDD Safety Guard | **PASS** | `ST1000DM010` (`D:\`) hard-blocked (`IsTargetDriveBlocked=True`, `CanStartBenchmark=False`); zero intensive disk I/O executed |
| Read-Only Disk Benchmark Consent Gate | **PASS** | `CanStart=False` until explicit consent checked or existing file (`>= 32 MiB`) selected |
| NuGet Vulnerability Audit | **PASS (`0` CVEs)** | `dotnet list package --vulnerable --include-transitive` across all 6 projects |

---

## 2. Module-by-Module Functional Validation Matrix (All 27 Modules)

| # | Tree Group | Module (`Key`) | Runtime Status | Visual & Interaction Checks (v1.2.1) | Verification Type |
|---|---|---|---|---|---|
| 1 | Overview | Dashboard (`dashboard`) | PASS | Live Utilization (`30/60/90` sample selector), Live Thermals, 4 KPI sparklines, Storage summary, Warnings, single Access Mode header pill | Live WPF + Dark/Light/BN + DPI |
| 2 | Hardware | CPU (`cpu`) | PASS | Level 1 summary, Live load graph, Silicon details table, Per-Core utilization & effective/reported clock bar charts, filterable/copyable raw sensors | Live WPF + Dark/Light + Unit |
| 3 | Hardware | GPU (`gpu`) | PASS | NVML + LHM live temp/hotspot/VRAM/power/PCIe, side-by-side GPU Load+VRAM % and Core Temp live graphs, details table | Live WPF + Dark/Light |
| 4 | Hardware | Memory (`ram`) | PASS | Exact IEC GiB readouts, Physical/Virtual Memory Distribution bar chart, live RAM trend graph, SMBIOS DIMM table | Live WPF + Dark/Light |
| 5 | Hardware | Motherboard & Cooling (`thermal`) | PASS | Live Peak/CPU/GPU thermal trend chart, Fan RPM trend chart, non-clipped `Sensor` column, filter & copy TSV, SuperIO guidance | Live WPF + Dark/Light |
| 6 | Hardware | Battery & UPS (`battery`) | PASS | Honest desktop AC detection (`No Internal Battery or UPS Detected`); laptop/UPS logic validated via simulated tests | Live WPF + Simulated Tests |
| 7 | Hardware | Hardware Topology (`topology`) | PASS | `hwloc` Win32 CPU 6C/12T, L1/L2/L3 caches, 1 NUMA node, ISA list, 2 DIMMs, 42 PCIe devices, 10 USB endpoints, JSON export | Live Hardware + Dark/Light |
| 8 | Storage | SSD & NVMe (`ssd`) | PASS | Separated `RATED ENDURANCE` (with bar & caveat tooltip), `TEMPERATURE` (with bar), `LIVE I/O` (R/W), `SMART: Passed`, masked serial, Partition Layout & SMART tabs | Live Hardware + Dark/Light |
| 9 | Storage | HDD & SMART (`hdd`) | PASS | `Caution` status, always-visible `SMART WARNINGS`, temperature bar, **zero fabricated HDD %**, Partition Layout & searchable SMART table | Live Hardware + Dark/Light + Unit |
| 10 | Storage | Disk Benchmark (`benchmark`) | PASS | Throughput & Latency comparison bars, collapsed advanced parameters, hard-block on `D:\`, strict Read-Only consent gate (`CanStart=False`) | Live UI Guard + Unit (no HDD I/O) |
| 11 | Performance | CPU Benchmark (`cpu-bench`) | PASS | Warmup-synchronized Brotli/Crypto/Int/FP64/SIMD, Live Workload & Thermal graphs, Elapsed/Error counters, 2-run physical repeatability pass | Live Hardware + Dark/Light |
| 12 | Performance | GPU Benchmark (`gpu-bench`) | PASS | Direct3D 11 + DirectCompute 5.0, Avg/P50/P95/P99 frame times, Dedicated & Shared VRAM metrics, live graphs | Live Hardware + Dark/Light |
| 13 | Performance | Memory Benchmark (`mem-bench`) | PASS | `X-Mem` + `tinymembench` read/write/copy GB/s & Sattolo latency ns, 2-run physical repeatability pass, live graphs | Live Hardware + Dark/Light |
| 14 | Performance | Bottleneck Analyzer (`bottleneck`) | PASS | Evidence-based live telemetry classifier (`Insufficient Evidence` / specific limiter), zero fabricated bottleneck percentages | Live WPF + Unit |
| 15 | Diagnostics | CPU Stress Test (`cpu-stress`) | PASS | Standard-Mode missing-thermal safety block unless conservative fallback opted in; golden checksum + WHEA correlation; live graphs | Live UI + Isolated Worker Test |
| 16 | Diagnostics | GPU Stress Test (`gpu-stress`) | PASS | `gpu-burn` HLSL SGEMM + atomic epsilon check + DXGI TDR guard + thermal ceiling; live graphs | Live UI + Safety Unit Tests |
| 17 | Diagnostics | RAM Tester (`ram-test`) | PASS | Honest user-mode disclosure (no zero-paging/zero-risk guarantee), injected error detection & cancellation verified via worker | Live UI + Isolated Worker Test |
| 18 | Diagnostics | VRAM Tester (`vram-test`) | PASS | `memtest_vulkan` HLSL compute pass (64 MiB verified `0` errors on GTX 960), desktop VRAM headroom reservation | Live Hardware + Dark/Light |
| 19 | Diagnostics | Thermal Throttling (`throttling`) | PASS | Distinguishes hardware-confirmed vs telemetry-suspected throttling; ignores normal idle downclocking | Live WPF + Unit |
| 20 | Diagnostics | Sensor Diagnostics (`diagnostics`) | PASS | 8-state availability matrix, PawnIO `2.2.0` probe, HVCI/Secure Boot readout, interactive `smartctl` test, zero duplicate activation buttons | Live WPF + Dark/Light |
| 21 | System & Power | Hardware Information (`hwinfo`) | PASS | WMI/SMBIOS inventory, searchable categories, evidence-based Computer Age estimation with explicit non-purchase-date caveat | Live WPF + Dark/Light |
| 22 | System & Power | Power Consumption (`power`) | PASS | Multi-series real power graph (`Measured`, `Estimated`, `CPU`, `GPU`, `Battery`), strict provenance badges, Daily Energy bars & BDT/USD tariff | Live WPF + Dark/Light |
| 23 | History, Alerts & Reports | Performance History (`history`) | PASS | SQLite WAL 15m–7d time-range explorer, dynamic °C/°F axes & multi-day date ticks | Live WPF + Unit |
| 24 | History, Alerts & Reports | Alerts (`alerts`) | PASS | Rule validation, cooldown enforcement, isolated editing, persisted alert log | Live WPF + Unit |
| 25 | History, Alerts & Reports | Export Reports (`export`) | PASS | Privacy-redacted HTML5, CSV, JSON & compatibility exports (redaction ON by default) | Live WPF + Unit |
| 26 | Settings | Settings (`settings`) | PASS | Dark/Light theme, EN/BN runtime switching, polling cadence, HDD standby protection, read-only Access Status + Reopen Panel button | Live WPF + Dark/Light/BN |
| 27 | About | About (`about`) | PASS | Official Developer Profile (`Md. Arafat Islam`, CSE Student, UIU, Bangladesh), Copy Email, `mailto:`, live compatibility report, third-party notices | Live WPF + Dark/Light |

---

## 3. Defects Discovered & Fixed During v1.2.1 Validation

1. **Dark-Mode `Expander` String Header Contrast Defect (Fixed)**: Visual inspection of `cpu-bench.png` and `ram-test.png` revealed that `Expander` controls using plain string `Header` bindings inherited black `ToggleButton` foreground in Dark Mode. Fixed globally in `src/SystemPulsePro.App/Themes/Controls.xaml` (`ToggleButton.Foreground` + `TextElement.Foreground` bound to `TextPrimaryBrush`) and verified via re-captured Dark & Light screenshots.
2. **`LiveChartControl` / `SparklineControl` Offscreen `IsVisible` Guard (Fixed)**: Initial `if (!IsVisible) return;` skipped rendering when offscreen/disconnected in STA tests (`IsLoaded == false`). Refined to `if (Visibility != Visibility.Visible || (IsLoaded && !IsVisible)) return;` so collapsed/hidden tabs and minimized windows skip rendering while offscreen rendering succeeds.
3. **HDD Health Percentage Pass-Through Guard (Fixed)**: `CrystalDiskInfoSmartEvaluator.ExtractVendorCalibratedLifePercent` previously passed through `existingHealthRemaining` for `HddGeneral`. Hardened to strictly return `null` on HDDs in both evaluator and `DriveDisplayRow.FromDrive`.
4. **CPU Compression Stage Timing Window & Warmup (Fixed)**: `CpuBenchmarkEngine.RunCompressionStage` previously started `Stopwatch` before generating its reference compressed buffer and lacked synchronized Brotli/Crypto warmups. Moved timer behind barrier-synchronized warmup passes in both `RunCompressionStage` and `RunCryptoStage`.
5. **App Exit & Sleep/Suspend Active Stress Safety (Fixed)**: Added `ISafetySupervisor.RequestEmergencyStop` inside `App.OnExit` and `TelemetryCoordinator.HandlePowerModeChange(isSuspended: true)` so active isolated worker processes terminate cleanly on app close or Windows sleep.
6. **Honest User-Mode RAM Disclosure (Fixed)**: Removed over-broad `"to prevent disk paging"` wording in `RamTesterViewModel` and `RamTesterEngine`, replacing it with explicit disclosure that OS headroom reduces paging risk and that user-mode testing cannot guarantee zero paging or zero hardware risk.
7. **`ThermalFanView` Sensor Column Clipping (Fixed)**: Widened the `Sensor` column (`1.45*`) with ellipsis trimming and tooltip so `"Drive Temperature (SMART)"` renders cleanly without clipping.
8. **`MemoryBenchmarkEngine` Run-to-Run Bandwidth Variance (Fixed)**: Back-to-back repeatability testing detected high variance (`19.03` vs `33.53 GB/s`) caused by per-pass `Parallel.For` ThreadPool scheduling jitter inside short timed loops and taking the single-pass `MAX`. Refactored sequential Read/Write/Copy to use persistent barrier-synchronized worker threads with 2 warmup passes and median-of-5 timed windows (`MeasureSynchronizedBandwidth`), verified across consecutive back-to-back physical hardware runs.

---

## 4. Remaining Honest Limitations & Untested Matrix Items
- **Interactive UAC Elevation & Live PawnIO Installation**: The automated test shell executes non-elevated (`IsAdmin=False`) and cannot click interactive Windows UAC secure-desktop prompts. UAC handoff arguments, `--install-pawnio` ACL-hardened staging, TOCTOU defenses, and PawnIO-missing UI approval flows are verified via automated tests and `--simulate-pawnio-missing`; full elevated live runs require manual UAC approval by the developer on a desktop session.
- **Multi-Vendor / Laptop / RAID Hardware**: See [HARDWARE_COMPATIBILITY_MATRIX.md](HARDWARE_COMPATIBILITY_MATRIX.md) for the exact breakdown of physically tested vs dynamically supported/untested platforms.
