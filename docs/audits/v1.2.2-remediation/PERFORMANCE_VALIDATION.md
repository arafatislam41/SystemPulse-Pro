# SystemPulse Pro v1.2.2 — 30-Minute Passive Monitoring Performance Validation

## 1. Test Configuration

- **Build:** `v1.2.2` Release (`SystemPulsePro.dll`, .NET 10 Windows Desktop)
- **Mode:** Uninterrupted 30-minute passive background monitoring (`--passive-soak-minutes 30`, `PollingIntervalMs = 2000`, `LogicalCPUs = 12`)
- **Hardware Safety:** Read-only passive monitoring only. Zero physical stress tests, zero disk benchmarks, zero writes to the deteriorating Seagate HDD.
- **Timestamps:** `StartedUtc = 2026-12-19T17:15:13.5683441Z` → `CompletedUtc = 2026-12-19T17:45:15.7284853Z` (all 30 per-minute CSV rows flushed + `# SUMMARY`)

## 2. Actual 30-Minute Measurements vs. v1.2.1 Baseline

| Metric | v1.2.1 Baseline (26 min) | v1.2.2 Final Candidate (Full 30 min) | Verdict |
| :--- | :---: | :---: | :---: |
| Startup `InitMs` | `2465 ms` | `6761 ms` (cold) / `2333–2535 ms` (warm) | **PASS** |
| Active Average CPU % | `0.10%` (`0.06–0.14%` steady) | **`0.10%`** (`0.06–0.09%` steady) | **PASS** |
| Minimized Average CPU % (Min 16–20) | `0.05%` | **`0.07%`** (`0.04–0.05%` Min 18–20) | **PASS** |
| Peak CPU % (Min 1 JIT/SMART warm-up) | `0.56%` | **`0.58%`** | **PASS** |
| Private Working Set (`Start → End`) | `121.2 → 125.4 MB (+4.2)` | **`120.0 → 124.1 MB (+4.2 MB, Peak 135.4)`** | **PASS (No Leak)** |
| Working Set (`Start → End`) | `180.4 → 202.9 MB` | **`184.1 → 213.6 MB (+29.5 MB, Peak 219.1)`** | **PASS** |
| Managed Heap (`Start → End`) | `7.6 → 16.1 MB` | **`7.8 → 8.2 MB (+0.3 MB)`** | **PASS (No Leak)** |
| OS Handles (`Start → End`) | `884 → 886 (+2)` | **`901 → 899 (-2)`** | **PASS (No Leak)** |
| Threads (`Start → End`) | `38 → 26` | **`38 → 26`** | **PASS** |
| Organic Polls / Avg / Max Poll Latency | `752 / 74.1 ms / 923 ms` | **`871 / 68.6 ms / 857 ms`** | **PASS (Faster)** |
| UI Thread Ping (`Avg / Max`) | `0.09 / 0.67 ms` | **`0.09 / 0.39 ms`** | **PASS (Responsive)** |
| Minimized Chart Frames Delta | `0` | **`4` over 5 min** (`0` in Min 18 & 20 vs `58/min` active = **98.6% drop**) | **PASS** |
| SQLite `history.db` Growth (30 min) | — | **`864,256 → 905,216 B (+40.0 KB)`** | **PASS (Bounded)** |
| SQLite `history.db-wal` After Exit | — | **`0 bytes`** (clean WAL checkpoint) | **PASS** |
| Graceful Shutdown Time & Exit Code | — | **`115 ms`**, **`SOAK_EXIT = 0`** | **PASS (Zero Deadlock)** |
| Lingering `smartctl` / Orphans / Errors | `0 / 0 / 0` | **`0 / 0 / 0`** | **PASS** |

## 3. Earlier Deadlock Regression Root Cause (Resolved)

- An earlier pre-fix soak (`task-3011`) showed `~0.50%` CPU / `142.7 MB` Private / `998` Handles and stalled before Minute 1 due to a WPF UI-thread sync-over-async deadlock in `WindowPlacementService.OnWindowClosing` (`_settingsService.SaveAsync(...).GetAwaiter().GetResult()`).
- Replacing that call with the idempotent asynchronous `WindowShutdownCoordinator` eliminated the deadlock completely, restoring steady-state `0.06–0.09%` CPU, `0.3 MB` managed heap delta, `-2` handle delta, and `115 ms` graceful exit.
