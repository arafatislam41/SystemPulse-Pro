# SystemPulse Pro v1.2.1 — Performance, Memory & Resource Consumption Audit

## 1. Empirical Measurements (Host: Ryzen 5 5600, 32 GiB DDR4, GTX 960, Win11 x64 Build 26300)

### 1.1 Extended Live Passive Monitoring Soak Test (`passive_soak_30min_v121.txt`)
*Honest Scope Note:* A 30-minute passive monitoring run (`PollingIntervalMs = 2000`, Standard Mode, working-tree build with periodic SQLite `PRAGMA wal_checkpoint(PASSIVE)`) ran continuously for **26 full minutes (`752` organic telemetry polls)** before the environment server restart terminated the background process at ~26.5 minutes. Minutes 1–15 ran Active (Dashboard visible), Minutes 16–20 ran Minimized (testing hidden-page chart throttling), and Minutes 21–26 ran Restored Active. A full 60-minute soak was not completed due to session time constraints and is documented as an open verification item.

| Metric | Baseline (Min 0) | Active Warmup (Min 1) | Active Steady (Min 2–15) | Minimized / Hidden (Min 16–20) | Restored Active (Min 21–26) | Verdict |
|---|---:|---:|---:|---:|---:|---|
| **CPU Utilization (% of 12T)** | — | `0.56%` | **`0.06% – 0.14%`** | **`0.04% – 0.05%`** | **`0.07% – 0.11%`** | **Excellent** |
| **Private Working Set (MB)** | `121.2` | `130.4` | `119.2 – 124.7` | `124.0 – 124.4` | `124.4 – 125.9` | **Flat / Stable** (`+4.2 MB` net over 26m; zero runaway trend) |
| **Working Set (MB)** | `180.4` | `203.9` | `198.3 – 206.0` | `205.4 – 205.9` | `201.9 – 203.4` | **Stable** |
| **Managed Heap (MB)** | `7.6` | `18.0` | `8.3 – 24.9` (sawtooth GC) | `11.2 – 24.2` | `5.6 – 20.5` | **Healthy Gen0/Gen2 GC cycling** |
| **OS Handles** | `884` | `872` | `872 – 886` | `882 – 896` | `875 – 886` | **Zero Handle Leak** (`+2` net over 26m) |
| **OS Threads** | `38` | `27` | `25 – 28` | `24 – 26` | `25 – 26` | **Zero Thread Leak** |
| **Organic Poll Latency (Avg / Max)** | Init `2465 ms` | `90.0 / 821 ms` | `69.0 – 82.4 / 923 ms` | `74.9 – 78.0 / 923 ms` | `73.4 – 75.5 / 923 ms` | **Stable** (`74.1 ms` cumulative avg across 752 polls) |
| **UI Dispatcher Ping (ms)** | — | `0.22 ms` | `0.03 – 0.67 ms` | **`0.04 ms`** | `0.04 – 0.10 ms` | **Highly Responsive** |
| **`LiveChartControl` Rendered Frames** | `0` | `64` | `+56–58 / min` (`870` cum.) | **`0` rendered (locked at `870`)** | `+58–60 / min` (`1220` cum.) | **Hidden-Page Throttle Verified** |
| **`smartctl` Executions** | `0` | `0` | `1` (Min 5; 300 s cadence) | `0` | `0` | **Bounded SMART Cadence** |
| **Unhandled Errors** | `0` | `0` | **`0`** | **`0`** | **`0`** | **Clean** |

### 1.2 Startup, Worker & Earlier 20-Poll Measurements
- **App Initialization (`InitMs`):** `2,465 ms` (soak run; `2,399 ms` on earlier 12-min run; `2,971 ms` in commit `a0b11e6` 20-poll run). Note: `a0b11e6` `PERFORMANCE_AUDIT_v1.2.1.md` claimed `"0 Memory Leak"` from a 20-poll (`~5.3 s`) burst (`AUD-034`) — the 26-minute soak above provides substantially stronger evidence for passive monitoring, though it does not yet cover 60+ minutes or repeated multi-module navigation cycles.
- **Worker Process Startup/Shutdown Latency (`DiscoverGpus` ×3, `task-2181`):** `399 ms`, `401 ms`, `378 ms` (Median `399 ms`).
- **GPU Rendering Utilization:** Not separately instrumented via GPU PerfMon counters during this audit (limitation documented transparently); confirmed zero WPF chart frames rendered while minimized (`870 -> 870` across 5 full minutes).

---

## 2. Resource & Performance Bottleneck Audit (Source Code)

1. **Unintended Mechanical HDD Spin-Ups (`AUD-026`):** `SmartCtlDiagnosticsService.ProbeWindowsStorageDrives()` (`:538-540`) runs `MSFT_StorageReliabilityCounter` WMI queries on every disk (including parked HDDs) every `SmartRefreshIntervalSeconds` (5 min), and `LibreHardwareMonitorService` enables `IsStorageEnabled = true` on startup and sleep/resume — defeating `AvoidWakingIdleHdds = true`.
2. **WMI COM Handle Leaks on Repeated Topology Scans (`AUD-032`):** All 6 WMI loops in `WindowsHardwareTopologyService.cs` (`:79,517,540,636,749,762`) omit `using` on `ManagementObjectCollection` and `ManagementObject`.
3. **NVML Native Library Leak (`AUD-032`):** `NvmlNativeApi.cs:82-96` never frees `_libHandle` when `nvmlInit_v2()` fails.
4. **WPF Visual Allocation Hotspots (`AUD-039`):**
   - `MainWindow.xaml.cs:52` allocates a new `DropShadowEffect` on every `SizeChanged` event when `ActualWidth < 1480`.
   - `DiskPartitionMapControl.cs:106-286` allocates unfrozen `SolidColorBrush`, `Pen`, `Typeface`, and `DrawingBrush` instances on every `OnRender` frame and lacks hidden/minimized skip logic.
5. **SQLite WAL Growth (`a0b11e6` vs Working Tree):** Commit `a0b11e6` had no periodic `PRAGMA wal_checkpoint(PASSIVE)` during passive monitoring (observed `824 KB` un-checkpointed `history.db-wal` after 12 min); the uncommitted working-tree edit in `SqliteHistoryRepository.cs` adds a passive checkpoint every 60 inserts (~5 min), which should be verified and committed in `v1.2.2`.
6. **Unbounded `error.log` (`AUD-037`):** `App.xaml.cs:865-873` appends error stack traces indefinitely without rotation or size limits.
7. **Startup Cost of Eagerly Constructing All 27 Singleton ViewModels (`AUD-019`):** `MainWindowViewModel` injects all 27 ViewModels upfront on startup before settings load; lazy activation or loading settings first avoids redundant startup initialization work.
