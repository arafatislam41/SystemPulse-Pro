# REMAINING_WORK — Outstanding Critical, High & Medium Findings (Phase 3+)

## 1. Outstanding Critical Findings
- **0 OPEN Critical findings** (`AUD-001` and `AUD-002` are `VERIFIED` via simulated hardware regression tests; safe physical validation on healthy hardware remains scheduled for Phase 3).

## 2. Outstanding High Findings (`OPEN` — Scheduled for Phase 3)
| Finding ID | Summary |
|---|---|
| **`AUD-011`** | Unreachable `Distance to TjMax <= 0.5` + 95 °C heuristic mislabeled `ConfirmedHardware` PROCHOT |
| **`AUD-012`** | SMT Thread #2 overwrites Thread #1 in per-core CPU load reporting |
| **`AUD-015`** | GPU benchmark `WaitForGpuIdle` + `Thread.Sleep(1)` `16.01 ms` P99 frame-time quantization spike |
| **`AUD-016`** | Memory benchmark `Barrier(ct)` L1 throttle, `41.3%` PhysicalHardware variance failure, `2.2×` RAM cap overrun |
| **`AUD-017`** | `RingSeries<T>` unlocked race, cross-thread `ObservableCollection` mutations, shutdown sync-over-async, SQLite read `busy_timeout`, `JsonSettingsService.SaveAsync` lock |
| **`AUD-020`** | WCAG AA contrast failures (`2.14:1` / `2.56:1`) & 506 unlocalized XAML strings |

## 3. High Findings Marked `FIXED_UNVERIFIED` (Pending Phase 3 Live / Subprocess / Physical Validation)
- **`AUD-003`** (live elevated `%ProgramData%` ACL test), **`AUD-004`** (live installer custom-folder test), **`AUD-008`** (live hung-worker kill timing test), **`AUD-009`** (>64 KiB stderr subprocess test), **`AUD-013`** (physical NVMe PCIe PIDs), **`AUD-014`** (HDD endurance null across exports/alerts), **`AUD-018`** (physical CPU load % measurement), **`AUD-019`** (live D3D11 Combined stress run).

## 4. Other Deferred Work (Phase 3 & Packaging)
- Medium/Low audit findings (`AUD-021`, `AUD-026`–`AUD-040`), including SBOM completeness (`AUD-033`) and third-party license texts.
- Uninterrupted 30-minute passive monitoring soak test on healthy `C:` NVMe SSD.
- Multi-monitor / high-DPI window placement and installer Finish + Launch checkbox interactive validation.
- Building `v1.2.2` Installer, Portable ZIP, and `SHA256SUMS-1.2.2.txt` (do NOT begin packaging until Phase 3 validation completes).
- Code signing remains honestly `Pending Developer Certificate`.
