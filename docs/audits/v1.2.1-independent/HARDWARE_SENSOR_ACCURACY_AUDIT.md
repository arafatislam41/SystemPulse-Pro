# SystemPulse Pro v1.2.1 — Hardware Sensor, Thermal, Bottleneck, Topology & Power Accuracy Audit

## 1. End-to-End Sensor Provenance Table

| Metric | Source API (`File:Line`) | Original Unit | Stored / Display Unit | Sampling Cadence | Privilege / Driver | Classification | Verified Integrity Notes |
|---|---|---|---|---|---|---|---|
| CPU Total Utilization | LHM `CPU Total` (`LHMService:1104`); Win32 `GetSystemTimes` fallback (`Win32NativeApi:310-342`) | `%` / 100ns `FILETIME` | `%` (1dp, `[0,100]`) | 0.5 Hz default (1–10 s) | Standard User | Measured | Fallback math `(total-idle)/total` verified exact; returns `null` on baseline tick. |
| CPU Per-Core Load | LHM `SensorType.Load` (`LHMService:1112-1113`) | `%` | `%` (1dp) | 0.5 Hz | Standard User | Measured | **BUG (`AUD-012`):** `TryParseCoreNumber` maps `Core #1 Thread #1` & `Thread #2` to key `1` (overwrite). |
| CPU Package / CCD / Per-Core Temp | LHM MSR / AMD SMU (`LHMService:1115-1145`) | `°C` | `°C` / `°F` (`c*9/5+32`) | 0.5 Hz | Admin + PawnIO | Measured | Package falls back to max CCD/Core; `NaN`/`Infinity` rejected via `TryValid`. |
| CPU Distance to TjMax & Thermal Throttle | LHM `Distance to TjMax` (`LHMService:1117-1128`) + `>=95 °C` (`:1270`) | `°C` | `°C` / `bool?` | 0.5 Hz | Admin + PawnIO | **Misclassified** | **BUG (`AUD-011`):** `v <= 0.5` inside `else if` is dead code; `>=95 °C` heuristic mislabeled `ConfirmedHardware`. |
| CPU Clocks (Reported / Effective / Bus) | LHM `SensorType.Clock` (`LHMService:1147-1155`) | `MHz` | `MHz` | 0.5 Hz | Admin + PawnIO | Measured (Avg/Max derived) | Clean `null` when unavailable in Standard Mode. |
| CPU Core / SoC Voltage / VID | LHM `SensorType.Voltage` (`LHMService:1219-1247`) | `V` | `V` (3dp) | 0.5 Hz | Admin + PawnIO | Measured | AMD SVI2 `1.550 V` ghost-VID filter verified exact (`:1287-1303`). Per-core `Actual V` never populated (`AUD-038`). |
| CPU Package / Core / SoC Power & PPT/TDC/EDC | LHM RAPL / SMU (`LHMService:1156-1218`) | `W`, `A`, `%` | `W` (2dp), `A` (1dp), `%` | 0.5 Hz | Admin + PawnIO | Measured | Intel RAPL `"CPU Memory"` under CPU missed for `dramPowerW` (`AUD-027`). |
| GPU Core/Mem Load, Temp, HotSpot, Clocks, Power, Fan | LHM NVAPI/ADL/D3D (`LHMService:1359-1469`) + native `nvml.dll` (`NvmlNativeApi:33-159`) | `%`, `°C`, `MHz`, `W`, `mW`, `RPM` | Same (`mW/1000` -> `W`) | 0.5 Hz | Standard User | Measured | NVML resume re-init is no-op (`AUD-032`); multi-GPU NVML index mixes iGPU+dGPU (`AUD-038`); GPU fan lacks upper cap. |
| GPU VRAM Dedicated vs Shared | LHM `SmallData` (`LHMService:1424-1429`); WMI `AdapterRAM` fallback | MiB / `uint32` Bytes | MiB / GiB (`/1024`) | 0.5 Hz | Standard User | Measured | **BUG (`AUD-028`):** `"Memory Used"` matches `"D3D Shared Memory Used"`. WMI `AdapterRAM` caps at 4095 MB (`AUD-038`). |
| RAM Physical / Commit / Pagefile | Win32 `GlobalMemoryStatusEx` (`LHMService:475-496`), WMI DIMMs | Bytes | GiB (`bytes/1024^3`) | 0.5 Hz | Standard User | Measured | `PageFileUsedGb` never populated (`AUD-031`); exports label GiB as `"GB"` (`AUD-026`). |
| Motherboard Temps, Fans, Voltages, Power | LHM `Motherboard` / `SuperIO` (`LHMService:906-1074`) | `°C`, `RPM`, `V`, `W` | Same | 0.5 Hz | Admin + PawnIO | Measured | Filters open-circuit `<=1 °C`/`>=125 °C`, `>20000 RPM`, `<=0.01 V`. Sums all board `Power` sensors risking CPU double-count (`AUD-027`). |
| Battery & UPS | Win32 `GetSystemPowerStatus`, WMI `Win32_Battery` / `root\WMI` / `UPS`, LHM (`LHMService:1533-1634`) | `%`, `mWh`, `mV`, `mW` | `%`, `mWh`, `V`, `W` | 0.5 Hz / 5 s WMI | Standard User | Measured / Derived | `Health% = Full/Design*100`; `ManufactureDate` embedded WMI object parse fails silently (`AUD-027`). |

---

## 2. Thermal Throttling & Bottleneck Analysis Audit

### Thermal Throttling Detector (`ThermalThrottlingDetectorService.cs`)
- **Verified Strength:** Properly avoids classifying normal idle downclocking (`< 15%` load) as thermal throttling for inferred clock-drop rules.
- **Confirmed Defects:**
  1. **False `ConfirmedHardware` PROCHOT (`AUD-011`):** Trusts `CpuMetrics.IsThermalThrottling`, which `LibreHardwareMonitorService.cs:1270` synthesizes from `pkgTemp >= 95.0 °C` because the `Distance to TjMax <= 0.5` branch at `:1127` is unreachable.
  2. **Hardcoded 85 °C GPU Threshold Without Clock Drop (`AUD-028`):** Line `134` hardcodes `85.0 °C` and falls back to `HotSpotTemperatureC` (`:130`, where 90–105 °C is normal on RDNA2/3), raising `SuspectedTelemetry` with zero clock drop (`:170`).
  3. **Broken Event Coalescing (`AUD-028`):** `RecordOrUpdateEvent` (`:282-287`) only checks `_events[^1]` within `< 5.0 s`. Simultaneous CPU+GPU throttling alternates `_events[^1]` every poll (spamming 2 events/tick), and `PollingIntervalMs >= 5000` breaks coalescing completely.
  4. **iGPU-First Hybrid Laptop Miss (`AUD-028`):** Uses `snapshot.Gpus.FirstOrDefault()` (`:129`), ignoring dGPU throttling when an iGPU is index 0.

### Intelligent Bottleneck Analyzer (`BottleneckAnalyzerService.cs`)
- **Verified Strength:** Never outputs fabricated `"X% bottleneck"` compatibility scores; uses rolling-window telemetry with categorical `BottleneckClassification` and `InsufficientEvidence` under `< 3` samples or idle.
- **Confirmed Defects (`AUD-028`):**
  1. **PDH Baseline Zero Injection (`:295`):** `ReadStoragePdhSafe()` returns `(0, 0, 0)` on the initial PDH baseline tick instead of `(null, null, null)`, biasing storage latency/queue averages downward.
  2. **Overconfident `Balanced` Verdict on Missing Sensors (`:174-197`):** If GPU load is `null` (WMI-only GPU) while CPU >= 25% (or RAM >= 80% with both CPU and GPU `null`), emits `Balanced` with `Confidence = High` after 8 samples.
  3. **Unit Mismatch (`:307` vs `:147`):** Divides bytes/sec by `1024^2` (MiB/s) while labeling `"MB/s"`.

---

## 3. Power Monitoring & Energy Math Audit

- **Verified Strengths:** Trapezoidal integration `0.5 * (prevW + currW) * (dt / 3600.0)` (`PowerEnergyIntegrator.cs:67-94`) skips negative jumps and gaps `> 30 s`, resets cleanly on sleep/resume (`HandleSleepOrResume()`), never substitutes `0` for `null`, and clearly distinguishes Measured Component vs Estimated System vs Wall/PSU power (requiring measured CPU package power before emitting system estimates).
- **Confirmed Defects (`AUD-027`):**
  1. **Projection Duration Drift (`PowerEnergyIntegrator.cs:74,151-153`):** `_accumulatedDuration` increments on every valid tick regardless of which power tier (`Wall`, `Estimated`, `Measured`) had data. Unplugging a laptop after 2 hours on AC switches `activeWh` to 10 seconds of battery `WallWh` divided by 2+ hours, severely understating hourly/daily/monthly electricity costs.
  2. **Daily `AverageWatts` Biased by 5-Second Peaks (`TelemetryCoordinator.cs:378,461,469`, `SqliteHistoryRepository.cs:566,609`):** Passes `_pendingPeakWatts` as `currentWatts` into `RecordEnergyDeltaAsync`, turning daily `AverageWatts` into the average of 5-second peaks.
  3. **AC/Battery Rollup Drop (`SystemTelemetryModels.cs:86`):** `PrimaryWh => WallWh > 0 ? WallWh : ...` drops 200 Wh of AC `EstimatedWh` down to `0.5 Wh` after a 2-minute unplug.
  4. **Motherboard / PSU / DRAM Rail Edge Cases (`LibreHardwareMonitorService.cs:883,1038,1694`):** Sums all motherboard `Power` sensors without excluding CPU/Total power; PSU `"Total"` can overwrite AC `"Input"`; Intel RAPL `"CPU Memory"` under `HardwareType.Cpu` is ignored for `dramPowerW`.

---

## 4. Hardware Topology Explorer Audit (`WindowsHardwareTopologyService.cs`)

- **Verified Strengths:** Exact x64 Win32 `GetLogicalProcessorInformationEx` struct offsets verified against `winnt.h` (`:182-269`); dynamic PnP PCIe Current/Max link speed/width PIDs (`9/10` Current, `11/12` Max — correctly mapped here!).
- **Confirmed Defects (`AUD-028`, `AUD-032`):**
  1. **SMBIOS Memory Type 29 Mislabeled (`:557`):** Maps `29 => "LPDDR4"` (omitting `30`), whereas DMTF DSP0134 Table 76 specifies `29 = LPDDR3` and `30 = LPDDR4`.
  2. **>64-Thread Processor Group Truncation (`:212-249,325`):** Reads only `GroupMask[0]` for Package, Cache, and NUMA relations, dropping cores outside Group 0 on >64-thread workstations/servers.
  3. **Hybrid Cache Summary Contradiction (`:299-309`):** Formats `"{totalBytes} ({grp.Count()}× {grp.First().SizeBytes})"` — on hybrid P+E L2 caches (e.g., 8×2 MiB + 4×4 MiB = 32 MiB), displays `"32.0 MiB (12× 2.0 MiB)"`.
  4. **Multi-Socket Duplication & WMI COM Leaks (`:79,386-465,517,540,636,749,762,839`):** Duplicates global caches/NUMA under each socket, counts synthetic `"Other Enumerated USB Devices"` as a host controller, and leaks every `ManagementObjectCollection`/`ManagementObject` across all 6 WMI queries.
