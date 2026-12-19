# SystemPulse Pro v1.2.1 — Stress Testing & Unified Diagnostic Safety Audit

## 1. Unified Safety Supervisor Architecture Assessment

| Safety Requirement | Current Implementation | Audit Verdict | Finding ID |
|---|---|---|---|
| Explicit user initiation (zero automatic stress) | Confirmed: all 7 suite tools & disk benchmark require explicit Start click | **VERIFIED** | — |
| Unhealthy-drive / deteriorating Seagate HDD protection | `DriveBenchmarkSafetyPolicy` string-prefix matching; **5 verified bypass paths** (UI RO file desync, `subst` alias, NTFS junction/`\\?\`, direct API `TargetPhysicalDrive=null`, standby `Unknown` fail-open) | **FAIL (Critical)** | `AUD-001` |
| Stale / paused thermal sensor safeguards | Neither `EvaluatePreCheck` nor `EvaluateLiveSafety` checks `IsSnapshotStale`, `TimestampUtc` age, or `TelemetryCoordinator.IsPaused`; multi-GPU mismatch falls back to `Gpus[0]`; GPU Stress / VRAM Tester lack hard missing-temp block | **FAIL (Critical)** | `AUD-002` |
| Worker hang watchdog (`20 s`) | `Program.cs:122` sends `"Heartbeat"` on an independent 2s timer even if compute thread deadlocks — watchdog never trips until duration ceiling (`<=615 s`) | **FAIL (High)** | `AUD-008` |
| Emergency Stop responsiveness & UI thread safety | `SafetySupervisorService.cs:381` blocks WPF UI thread synchronously via `proc.WaitForExit(1000)` before calling `job.TerminateAll(1)` | **FAIL (High)** | `AUD-008` |
| App Exit & Sleep/Suspend emergency abort | `App.OnExit` & `TelemetryCoordinator.HandlePowerModeChange` call `RequestEmergencyStop`, which cancels a CTS asynchronously instead of synchronously terminating `Win32JobObject`; Disk Benchmark not wired at all | **PARTIAL / FAIL (High)** | `AUD-008`, `AUD-010` |
| `Win32JobObject` containment & orphan prevention | Sets valid `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` (`0x2000`), **but** ignores `SetInformationJobObject` & `TryAssignProcess` return values, has `Process.Start`->assign race, worker ignores `stdin` EOF (`Program.cs:85-89`) and swallows exited `ParentProcessId` `ArgumentException` (`:114-117`) | **PARTIAL (High)** | `AUD-008` |
| Worker `stderr` pipe handling | `RedirectStandardError = true` (`SafetySupervisorService.cs:531`) is **never read**, causing 4 KiB OS pipe deadlock | **FAIL (High)** | `AUD-009` |
| Concurrent intensive test prevention | `SemaphoreSlim(1,1)` covers the 7 worker suite tools, **but excludes Disk Benchmark** | **PARTIAL (High)** | `AUD-010` |
| RAM & VRAM allocation caps | `SafetySupervisorEvaluator` enforces OS headroom, **but** `MemoryBenchmarkEngine` allocates `2 * WorkingSetMb + 136 MiB` (2.2× cap overrun); `VramTesterEngine` lacks `IDXGIAdapter3` budget query | **PARTIAL (High)** | `AUD-016`, `AUD-029` |
| WHEA hardware error detection | `WheaEventMonitorService.cs:18` formats UTC timestamp using ambient `CurrentCulture` (invalid XPath on `fi-FI`, `it-IT`, `th-TH`, `ar-SA`) | **FAIL (Med)** | `AUD-030` |
| Per-tool safety policy isolation | `CpuStressViewModel` mutates singleton `_policy` on every 2s tick; disabling `AbortOnCalculationError` in CPU Stress silently disables it for RAM/VRAM/GPU tests | **FAIL (Med)** | `AUD-030` |
| Zero hardware/BIOS/voltage/fan-curve modification | Verified: zero voltage, overclocking, BIOS, fan-curve, or security-policy mutations anywhere in codebase | **VERIFIED** | — |
| Honest user-mode RAM testing disclosure | Verified in `RamTesterEngine.cs:135` & `RamTesterViewModel.cs:380` (minor leftover `"prevent disk paging"` wording in `SafetySupervisorEvaluator.cs:164` and `UPSTREAM_INTEGRATION_v1.2.0.md`) | **VERIFIED (minor copy sync)** | `AUD-034` |

---

## 2. Diagnostic Engine Verification

### 2.1 CPU Stress Test (`src/SystemPulsePro.Worker/Engines/CpuStressEngine.cs`)
- **Duty-Cycle Collapse (`AUD-018`):** Each block completes in `~0.07–0.20 ms`, followed by `Thread.Sleep(>=1 ms)` (15.6 ms at default Windows timer tick). At **75%–95% intensity** (Quick and Standard defaults!), actual CPU load collapses to **~0.6%–15%**.
- **`NaN` Hardware Fault Blind Spot (`AUD-018`):** `Math.Abs(actual - expected) > eps` (`L68-79`) evaluates to `false` when a hardware FP fault produces `NaN`; `1e-4f` tolerance misses low-mantissa bit flips.
- **ISA & >64-CPU Gaps (`AUD-018`, `AUD-029`):** `ResolveSupportedWorkload` (`L199`) checks `!Avx2.IsSupported` without `!Fma.IsSupported` (required at `L247`); `SetThreadAffinityMask` (`L49-52`) cannot target logical CPUs >= 64.

### 2.2 GPU Stress Test (`src/SystemPulsePro.Worker/Engines/GpuStressEngine.cs`)
- **Ignored `Combined` Workload (`AUD-019`):** `GpuStressView` lets users choose `DirectCompute` or `Combined`, and `GpuStressRequest.Workload` is sent to the worker, but `GpuStressEngine.Run` never branches on `request.Workload` (always compute-only 1024×1024 SGEMM using 24 MiB VRAM) while exporting `Workload=Combined`.
- **`CompareHlsl` Golden `NaN` Blind Spot (`AUD-019`):** Checks `isnan(candidate) || isinf(candidate)` (`L76-83`) but never checks `isnan(referenceVal) || isinf(referenceVal)`.
- **Incomplete TDR Detection (`AUD-015`):** Only catches `GpuDeviceLostException`; `SharpGenException` `0x887A0005`/`0x887A0007` thrown by `Map`/`CreateBuffer` leaves `DeviceLost = false`.

### 2.3 RAM Tester (`src/SystemPulsePro.Worker/Engines/RamTesterEngine.cs`)
- **Strengths:** Safe 64-byte aligned unmanaged buffer with `NativeMemory.AlignedFree` in `finally`; honest user-mode disclosure distinguishing it from bootable MemTest86+.
- **Gaps (`AUD-029`, `AUD-031`):**
  - `WalkingOnes`/`WalkingZeros` (`L179-182`) test only **4 of 64 bit positions per pass** (leaving 56–60 bits untested on default 1–2 passes).
  - `Alternating` (`L197-210`) tests only one polarity (`0xAAAA`/`0x5555`) without the complementary inverted pass.
  - Zero ECC status detection or reporting (despite `Win32_PhysicalMemoryArray.MemoryErrorCorrection` already parsed in Topology).
  - Does not break immediately when `patErrors > 0` (`L45-82`); `RamTesterViewModel` does not clamp initial `AllocationMb = 1024` to `SafeMaxRamMb` on load.

### 2.4 VRAM Tester (`src/SystemPulsePro.Worker/Engines/VramTesterEngine.cs`)
- **Strengths:** HLSL port of `memtest_vulkan` reversed-write + bijective rotated-window `(11*k + c) mod 8192` read verification with 7-uint atomic error offset/bitmask readback; caps allocation to `min(70%, dedicated - 512 MiB)`.
- **Gaps (`AUD-029`):**
  - Does not query `IDXGIAdapter3::QueryVideoMemoryInfo` (`Budget`/`CurrentUsage`), permitting silent WDDM spillover into shared system RAM.
  - Error in Chunk 0 does not abort or report until all remaining chunks complete (`L263-274`).
  - `bwGbSec` (`L138,302`) includes D3D11 device creation, HLSL compilation, and allocation time.
  - On `<= 512 MiB` iGPUs, `VramTesterViewModel.cs:511` shows `SafeMaxVramMb = 64 MiB` even though pre-check blocks with `0 MiB`.

---

## 3. Mandatory Remediation Priority (Safety First)
1. **P0:** Fix `AUD-001` (fail-closed volume-to-physical-disk safety guard), `AUD-002` (stale/paused thermal telemetry & strict GPU matching), `AUD-008` (progress-verified heartbeat + synchronous JobObject emergency kill + stdin EOF exit), `AUD-009` (`stderr` drain), `AUD-010` (Disk Benchmark under `ISafetySupervisor` + `Win32JobObject`).
2. **P1:** Fix `AUD-016` (2× RAM cap check), `AUD-018` (CPU stress duty-cycle & `NaN`), `AUD-019` (GPU `Combined` workload & `isnan(referenceVal)`), `AUD-030` (WHEA invariant XPath & isolated per-run policy), `AUD-029` (64-bit RAM walking + ECC + `IDXGIAdapter3` VRAM budget + immediate error stop).
