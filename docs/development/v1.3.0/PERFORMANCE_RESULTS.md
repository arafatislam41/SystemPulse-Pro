# SystemPulse Pro v1.3.0 — Performance Results

## Developer-Reported Manual Stability Validation
- **Source:** Developer-reported manual validation (2026-12-20)
- **Duration:** Full uninterrupted **60-minute** manual stability test completed successfully on live hardware.
- **Note:** Preserved separately from the 49-minute automated CSV (`scratch/v130_passive_soak_60m.csv`); no automated samples were fabricated for minutes 50–60.

## Live 4-Phase Passive Monitoring Soak (v1.3.0 Release Build @ `1f6d44d`)
- **Date:** 2026-12-20 UTC (`04:41:29Z`)
- **Schedule:** 60-minute 4-phase run (`15m Foreground / 15m Minimized / 15m TrayHidden / 15m RestoredNav`), `PollingIntervalMs=2000` (5000ms auto-throttle when TrayHidden), `LogicalCPUs=12`, Standard Mode
- **Actual Recorded Duration:** **49 consecutive minutes** (Minutes 1–15 Foreground complete, Minutes 16–30 Minimized complete, Minutes 31–45 TrayHidden complete, Minutes 46–49 RestoredNav recorded; host server restart terminated the background task during Minute 50 — zero application crashes or unhandled exceptions).
- **Raw CSV Evidence:** `scratch/v130_passive_soak_60m.csv`

| Phase / Metric | v1.2.2 (30-min Baseline) | v1.3.0 (49-min Live 4-Phase Soak) | Status |
|---|---|---|---|
| Startup / Init Time | 2,410 ms | 2,393 ms | Improved |
| Foreground Avg CPU (Min 01–15) | 0.50% | **0.13%** (Peak 0.62% at Min 1) | Improved |
| Minimized Avg CPU (Min 16–30) | ~0.10% | **0.05%** | Improved |
| TrayHidden Avg CPU (Min 31–45) | N/A (new) | **0.02%** (0.01%–0.04%; 5s auto-polling) | Verified |
| RestoredNav CPU (Min 46–49) | ~0.50% | **0.09%–0.27%** | Improved |
| Private Memory (MB) | 142.7 MB | 125.2 -> **115.4 MB** (Peak 129.5 MB) | Improved (-9.8 MB net) |
| Working Set (MB) | 222.7 MB | 184.4 -> **168.6 MB** (Peak 222.5 MB) | Improved (-15.8 MB net) |
| Managed Heap (MB) | ~10 MB | 8.2 -> **11.0 MB** (bounded GC sawtooth 9–25 MB) | Stable |
| Handle Count | 998 | 892 -> **823** (dropped cleanly in TrayHidden) | Improved |
| Thread Count | 26 | 37 -> **26** | Stable |
| Avg Poll Latency (ms) | ~85 ms | **73.9 ms** (1,160 organic polls) | Improved |
| UI Ping Latency (ms) | < 1 ms | **0.03–0.91 ms** (typical 0.04–0.06 ms) | Responsive |
| Minimized & TrayHidden Chart Frames Delta | 0 | **0** (`384 -> 384` across all 30 hidden minutes) | Verified |
| SQLite DB + WAL Growth (49 min) | Controlled | 1,064.4 -> 1,904.8 KB (+840.4 KB, 1,160 polls) | Bounded |
| Black Box Ring Buffer | N/A (new) | Capped cleanly at **300 frames** (10 min window) | Bounded |
| Lingering `smartctl` / Unhandled Errors | 0 / 0 | **0 / 0** | Clean |
