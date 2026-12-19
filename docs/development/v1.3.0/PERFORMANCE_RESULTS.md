# SystemPulse Pro v1.3.0 — Performance Results

## Live Passive Monitoring Validation (v1.3.0 Release Build)
- **Date:** 2026-12-19 UTC (2026-12-20 local)
- **Run Mode:** Live passive monitoring (`--passive-soak-minutes 2`, `PollingIntervalMs=2000`, `LogicalCPUs=12`, Standard Mode)
- **Exit Code:** `0` (clean shutdown, zero orphaned processes)
- **Important Honesty Disclosure:** This v1.3.0 validation is a 2-minute live run verifying zero regression over the v1.2.2 30-minute uninterrupted passive soak baseline. A full 30-minute or 60-minute v1.3.0 soak has not yet been executed.

| Metric | v1.2.2 (30-min Baseline) | v1.3.0 (2-min Live Check) | Status |
|---|---|---|---|
| Startup / Init Time | 2,410 ms | 2,333 ms | Improved |
| Active Avg CPU (%) | 0.50% | 0.36% (Peak 0.59%) | Improved |
| Private Memory (MB) | 142.7 MB | 124.8 -> 125.8 MB (Delta +1.0 MB, Peak 134.5 MB) | Improved |
| Working Set (MB) | 222.7 MB | 183.8 -> 206.3 MB (Peak 208.3 MB) | Improved |
| Managed Heap (MB) | ~10 MB | 8.2 -> 8.2 MB (Delta 0.0 MB) | Stable |
| Handle Count | 998 | 891 -> 862 | Improved |
| Thread Count | 26 | 38 -> 27 | Comparable |
| Avg Poll Latency (ms) | ~85 ms | 77.5 ms (59 organic polls) | Improved |
| UI Ping Latency (ms) | < 1 ms | 0.10 ms avg / 0.15 ms max | Responsive |
| Hidden/Minimized Chart Frames Delta | 0 (after fix) | 0 | Verified |
| Lingering `smartctl` Processes | 0 | 0 | Clean |
| Unhandled Exceptions | 0 | 0 | Clean |
