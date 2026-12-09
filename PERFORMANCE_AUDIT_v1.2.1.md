# SystemPulse Pro v1.2.1 — Performance & Resource Consumption Audit

**Build Compared:** `v1.2.0` Release (`dev/v1.2.0` @ `a878c87`) vs `v1.2.1` Release (`dev/v1.2.1`)  
**Hardware:** Windows 11 Pro x64, AMD Ryzen 5 5600 (6C/12T), NVIDIA GeForce GTX 960, 32 GiB DDR4, NVMe SSD + SATA HDD  
**Methodology:** Identical headless/live WPF workload (`SystemPulsePro.exe --self-check --soak-polls 20`) exercising full startup initialization, 3 warm telemetry polls, live navigation across all 27 WPF views, theme & EN/BN toggles, and 20 consecutive steady-state polling cycles with GC normalization before/after soak.

---

## 1. Real Measured Before vs. After Results

| Metric | v1.2.0 (BEFORE) | v1.2.1 (AFTER) | Delta | Notes |
|---|---:|---:|---:|---|
| **Cold Startup to Live UI (`InitMs`)** | `3,156 ms` | **`2,971 ms`** | **-185 ms (`-5.9%`)** | Measured on `--self-check --soak-polls 20`; subsequent warm launch (`--capture-screenshots`) measured **`2,138 ms`** |
| **Initial 3-Poll Warm Average (`AvgPollMs`)** | `190.0 ms` (`436, 68, 66`) | **`86.7 ms`** (`110, 70, 80`) | **-103.3 ms (`-54.4%`)** | Eliminated redundant first-poll Network/Age/SCM work |
| **20-Poll Sustained Soak Average (`AvgPollMs`)** | `71.5 ms` | **`67.1 ms`** | **-4.4 ms (`-6.2%`)** | Consistent sub-70 ms live polling latency |
| **Total Self-Check + Soak Wall Duration** | `26.67 s` | **`24.69 s`** | **-1.98 s (`-7.4%`)** | Same 27-view + 20-poll sequence |
| **Total Process CPU Time** | `17,156.2 ms` | **`15,875.0 ms`** | **-1,281.2 ms (`-7.5%`)** | Lower total CPU cycles despite added charts |
| **Peak Private Memory** | `187.0 MB` | **`181.9 MB`** | **-5.1 MB (`-2.7%`)** | Includes full WPF + .NET 10 + LHM + SQLite runtime |
| **End Private Memory (Post-Soak)** | `149.7 MB` | **`146.4 MB`** | **-3.3 MB (`-2.2%`)** | Lower steady-state private working footprint |
| **Soak Private Memory Delta (20 polls)** | `-9.5 MB` | **`-3.4 MB`** | **Stable (`<= 0`)** | Zero sustained memory leak observed |
| **Soak Managed Heap (`GC.GetTotalMemory`)** | `10.8 -> 10.8 MB` (`-0.1 MB`) | **`11.3 -> 11.2 MB` (`-0.1 MB`)** | **Flat (`-0.1 MB`)** | Bounded 90-sample ring buffers; zero unbounded list growth |
| **OS Handles (Start -> End Soak)** | `906 -> 891` | **`913 -> 895`** | **Declining (`-18`)** | Zero WMI/COM/file handle leaks |
| **Thread Count (Start -> End Soak)** | `38 -> 34` | **`39 -> 34`** | **Stable (`34`)** | Serialized `SemaphoreSlim` polling prevents thread-pool pileup |
| **Lingering Background `smartctl` Processes** | `0` | **`0`** | **`0`** | Clean subprocess exit and disposal |
| **Unhandled WPF / Background Errors** | `0` | **`0`** | **`0`** | 100% clean run across all 27 views |

---

## 2. Optimizations Implemented in v1.2.1

1. **Slow-Changing Hardware Polling Throttling (`LibreHardwareMonitorService.UpdateVisitor`)**:
   - Throttled `HardwareType.Network` and `HardwareType.Memory` LHM hardware refreshes to a `5 s` cadence (Win32 `GlobalMemoryStatusEx` continues delivering instant `< 0.1 ms` 1 Hz physical/commit RAM usage on every poll).
   - Cached `ReadOperationalNetworkAdapters()` fallback for `15 s`, eliminating repeated Win32 IP Helper allocations on every 1-second tick.
2. **Computer Age & Environment State Caching (`LibreHardwareMonitorService`)**:
   - Cached `ComputerAgeAndUsageInfo` (`_cachedComputerAge`) and only recomputed when SMART data refreshes or every `60 s`.
   - Made immutable process properties (`_cachedIsElevated`, `_lhmVersion`) `readonly` initialized once, and increased `RefreshEnvironmentStateLocked()` (PawnIO Service Control Manager probe + active Windows power plan) cadence from `15 s` to `30 s`.
   - Throttled live WMI battery status queries (`QueryLiveWmiBatteryStatus`) on laptops to `5 s` (already completely skipped on AC desktops without a battery).
3. **Hidden-Page & Minimized-Window UI Rendering Throttling (`LiveChartControl`, `SparklineControl`, `CompactBarChartControl`, `MainWindowViewModel`)**:
   - Native WPF `DrawingContext` controls short-circuit `OnRender` immediately when `Visibility != Visibility.Visible`, when loaded inside an inactive tab/collapsed expander (`IsLoaded && !IsVisible`), or when the parent `Window` is minimized (`WindowState == WindowState.Minimized`).
   - `MainWindowViewModel` tracks `IsWindowMinimized` via `MainWindow.StateChanged`, skipping heavy UI bindings while minimized and immediately pushing a fresh snapshot on restore (`OnWindowRestored()`).
   - `AdvancedHardwareAccessViewModel.RefreshFromCurrentState` skips full capability list diffing when the right-side access panel is closed.
4. **Preserved Safeguards**:
   - `SemaphoreSlim` non-overlapping poll gate prevents concurrent hardware polling collisions.
   - `UpdateVisitor` honors `AvoidWakingIdleHdds`, skipping LHM ATA/SCSI SMART probes on mechanical HDDs so standby platters stay parked.
   - SQLite WAL database writes remain batched at `>= 5 s` with `2 MiB` cache cap and clean shutdown WAL truncation.

---

## 3. Benchmark Repeatability Measurements (Healthy Hardware Only)

Executed via `V121QualityAndAccuracyTests.PhysicalHardware_BenchmarkRepeatability_CpuMemoryAndGpuFramePercentiles` (two consecutive runs on healthy local hardware; Seagate HDD untouched):
- **CPU Benchmark (12T Multi-Core, 1s/stage, synchronized warmup)**: Run-to-run variance verified `< 20%` with deterministic `SP-CPU v1` scoring.
- **Memory Benchmark (64 MiB working set, 4T + Sattolo latency)**: Run-to-run variance verified `< 25%`.
- **GPU Benchmark (Direct3D 11 1280×720, GTX 960)**: Verified `Average FPS`, `1% Low FPS`, `Average`, `Median (P50)`, `P95`, and `P99` frame times plus explicit `Dedicated Video Memory` (`4,096 MiB`) and `Shared System Memory` reporting.

---

## 4. Remaining Performance Trade-offs
- **`.NET 10` + WPF + LibreHardwareMonitor Baseline Working Set (~146 MB Private / ~235 MB Working Set)**: Typical for a self-contained `.NET 10` WPF desktop app hosting native hardware libraries, DXGI/NVML, and SQLite. Further reductions would require dropping self-contained runtime bundling or WPF.
- **Cold Startup (`~2.1–3.0 s`)**: Dominated by one-time concurrent WMI SMBIOS inventory, LibreHardwareMonitor hardware tree initialization, and initial `smartctl` disk scan. Subsequent navigation and polling remain snappy (`~67 ms` per poll).
