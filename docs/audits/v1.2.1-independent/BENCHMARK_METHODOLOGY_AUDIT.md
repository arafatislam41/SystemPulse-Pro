# SystemPulse Pro v1.2.1 — Benchmark Methodology & Mathematical Accuracy Audit

## 1. Controlled Empirical Repeatability Testing (Healthy Hardware Only)

**Host:** AMD Ryzen 5 5600 (6C/12T, 32 MiB L3), 32 GiB DDR4, NVIDIA GeForce GTX 960 (4 GiB VRAM), Windows 11 Pro x64 Build 26300. **Zero workloads executed on Seagate HDD (`ST1000DM010`).**

| Benchmark Engine & Configuration | Run Condition | Samples (N) | Measured Values | Min | Median | Max | Mean | SD | CV % | Key Empirical Observations |
|---|---|---:|---|---:|---:|---:|---:|---:|---:|---|
| **CPU (`SP-CPU v1`)** 12T, 1s/stage, all 5 stages | Idle (`task-2181`) | 3 | `36442.1`, `36878.5`, `36927.7` | `36,442.1` | `36,878.5` | `36,927.7` | `36,749.4` | `218.2` | **0.59%** | Tight repeatability at idle (~30.1 s/run). |
| **Memory (64 MiB, 4T)** Read + Cache Sweep + Latency | Idle (`task-2181`) | 5 | `57.00`, `59.14`, `59.27`, `59.39`, `59.97` GB/s | `57.00` | `59.27` | `59.97` | `58.95` | `1.02` | **1.73%** | **Exceeds DDR4-3200 peak (51.2 GB/s) -> L3 cache contaminated!** L1 (32 KiB) crushed to `106.73–108.45 GB/s` (vs >600 GB/s Zen 3 physical L1); Latency `85.61–90.45 ns`. |
| **Memory (256 MiB vs 64 MiB, 4T)** Pure DRAM check | Idle (`task-2189`) | 1 each | `64 MiB = 58.25 GB/s` vs **`256 MiB = 41.09 GB/s`** (Write `17.39`, Copy `23.12`, 1T `30.21`) | — | — | — | — | — | — | **Direct proof of 41.8% L3 cache inflation at 64 MiB** on 32 MiB L3 Zen 3; 256 MiB reflects true dual-channel DDR4-3200 bandwidth (`~41.1 GB/s`). |
| **Memory (64 MiB, 4T)** PhysicalHardware Test | Light Host Load (`task-2157`) | 2 | `32.43`, `19.05` GB/s | `19.05` | — | `32.43` | `25.74` | — | **41.3% delta (FAIL)** | **Failed `V121QualityAndAccuracyTests`!** Confirms L3 eviction + `BelowNormal` + `Parallel.For` ThreadPool scheduling sensitivity. |
| **GPU (`Direct3D 11`)** 1280×720, 2s/stage, GTX 960 | Idle (`task-2181`) | 3 | `1108.7`, `1108.8`, `1132.0` FPS | `1108.7` | `1108.8` | `1132.0` | `1116.5` | `10.96` | **0.98%** | **`P50 = 0.30–0.32 ms`, `P99 = 16.01–16.02 ms`, `1% Low = 62.4–62.5 FPS`** — exact 15.625 ms Windows `Thread.Sleep(1)` quantization artifact! VRAM `52.2–52.7 GB/s` (vs 112 GB/s spec). |
| **Worker Lifecycle (`DiscoverGpus`)** | Idle (`task-2181`) | 3 | `399`, `401`, `378` ms | `378 ms` | `399 ms` | `401 ms` | `392.7 ms` | — | — | Consistent isolated process startup/teardown. |

---

## 2. Engine-by-Engine Mathematical & Methodological Audit

### 2.1 CPU Benchmark (`src/SystemPulsePro.Worker/Engines/CpuBenchmarkEngine.cs`)
- **Non-Equivalence Integrity (PASS):** Explicitly disclaims equivalence to Geekbench, Cinebench, or CoreMark® (`L175,186`).
- **Confirmed Defects (`AUD-016`, `AUD-029`):**
  1. **Single-Call Tier-0 JIT Warmup Bias (`L212`):** Executes only 1 warmup call (below .NET's 30-call Tier-1 promotion threshold). Single-core runs cold first and multi-core runs hot second, depressing 1T scores and inflating MT scaling efficiency.
  2. **Portable SIMD Dead-Code Elimination (`L345-350`):** `pv0 = pv0 * pmul + padd` is never observed after the loop, enabling JIT DCE on ARM64/non-SSE2 CPUs.
  3. **Mathematical & Metadata Discrepancies:** `RunFp64Batch` (`L290`) counts `iters * 8.0` while executing only `7` FLOPs (`if (a > 1e6)` unreachable); `simdIsa` (`L30`) reports `"AVX (256-bit)"` on AVX-only CPUs while falling back to SSE2 128-bit (`L323`); Compression & Crypto divide by `1024^2` (MiB/s) while labeling `"MB/s"` (`L419,468`); docstrings/status claim `"Brotli + Deflate"` and `"16×16 integer matrix ... list CRC"` (`L15,19,83,231`) that are absent from code (Brotli + xorshift/switch only).
  4. **Composite Score Drift (`L190-201`):** Averages whichever sub-tests are enabled while labeling partial runs identically as `"pts (SP-CPU v1)"` and comparing them against full runs; Decompression and AES-GCM have `0%` weight.
  5. **Hybrid / >64-CPU & Priority Bias (`SafetySupervisorService.cs:539`):** Uses `Environment.ProcessorCount` only (no P/E-core or >64-CPU processor-group handling) and runs benchmarks at `ProcessPriorityClass.BelowNormal`, steering Windows 11 Thread Director toward E-cores.
  6. **`Barrier(threads)` inside `Parallel.For` (`L209,372,435`):** Risks ThreadPool starvation stalls when `threads == Environment.ProcessorCount` because `Program.cs:78` holds 1 ThreadPool thread on `Console.In.ReadLineAsync()`.

### 2.2 GPU Benchmark (`src/SystemPulsePro.Worker/Engines/GpuDirect3D11Engine.cs`)
- **Confirmed High Defect (`AUD-015`):**
  1. **Zero `D3D11_QUERY_TIMESTAMP` Usage — Per-Frame `WaitForGpuIdle` + `Thread.Sleep(1)`:** `RunDirect3DRenderStage` (`L484-489`) calls `WaitForGpuIdle` every frame, creating/disposing a `QueryType.Event`, flushing the GPU pipeline to idle, and sleeping `Thread.Sleep(1)` after 100 spins (`L328`). Empirically verified on GTX 960: `P50 = 0.30 ms` while `P99 = 16.01 ms` (`1% Low = 62.5 FPS`) — directly measuring Windows' 15.6 ms OS timer tick instead of GPU render time! Compute and VRAM stages suffer the same stall and report single-batch `MAX` (`L545,598`) rather than median.
  2. **Compute GFLOPS Undercount (-15.8%):** `ComputeFp32Hlsl` (`L104-114`) executes `76` FLOPs/iter (8 `float4` MADs = 64 + 3 `float4` multiplies = 12), but `L531` counts `64.0`.
  3. **Frame-Time Stats:** `0.1% Low FPS` is omitted; `1% Low FPS` is computed as `1000.0 / p99Ms` rather than mean of slowest 1% frames; `(int)Math.Floor(N * p)` (`L497-499`) biases high.
  4. **Adapter & Device-Loss Edge Cases:** `IsIntegrated` (`L193-194`) uses `< 512 MiB` heuristic (misclassifying AMD APUs with >=512 MiB UMA); `DiscoverAdapters` accepts `Level_10_1` (`L204`) that fails in `CreateDeviceForAdapter` (`L262`); `SharpGenException` `DXGI_ERROR_DEVICE_REMOVED`/`RESET` from `Map`/`CreateBuffer` is not caught as `DeviceLost`.

### 2.3 Memory Benchmark (`src/SystemPulsePro.Worker/Engines/MemoryBenchmarkEngine.cs`)
- **Audit of v1.2.1 `MeasureSynchronizedBandwidth` (`L213-296`):**
  1. **L1/L2 Cache Distortion (`AUD-016`):** Executes **two** `Barrier.SignalAndWait(ct)` calls + `sw.ElapsedMilliseconds` per pass and stops at `localPass >= 512` (`L269`). For `32 KiB (L1)`, 512 passes = `16 MiB` (~0.16 ms of memory reads) dominated by ~0.4 ms of barrier overhead — empirically confirmed at `106.7–108.5 GB/s` (vs >600 GB/s physical Zen 3 L1). Also starts `sw.Restart()` (`L256`) *before* the start barrier (`L258`).
  2. **Cache-vs-DRAM & Repeatability (`AUD-016`):** `64 MiB` split across 4 threads on a 32 MiB L3 CPU reads at `59.3 GB/s` idle (cache-hybrid, exceeding DDR4-3200 peak) and dropped to `19.05–32.43 GB/s` (`41.3%` failure) under light host load. Temporal `Avx.Store` incurs x86 RFO cache-line read-before-write traffic on Write/Copy.
  3. **2.2× RAM Safety Cap Overrun (`AUD-016`):** Allocates `src` + `dst` (`2 * WorkingSetMb`) AND keeps both alive while `MeasurePointerChasingLatencyNs` allocates `128 MiB + 8 MiB`, while `EnforceSafeCommandBounds` (`SafetySupervisorService.cs:498`) caps only `WorkingSetMb <= SafeRamAllocationLimitMb`.
  4. **Misleading Labels & Broken NUMA Pin (`AUD-029`):** Line `88` labels final sweep `"{workingSetMb} MiB (Main RAM)"` while clamping to `128 MiB`; `L25` reports `"SSE2 (128-bit)"` when `!Avx2.IsSupported` despite having zero SSE2 code (only 64-bit scalar); `TryPinProcessToNumaNode` (`L455-465`) pins only the main thread via `GetCurrentThread()` and discards `GROUP_AFFINITY.Group`.
  5. **Verified Strength:** `MeasurePointerChasingLatencyNs` (`L385-453`) implements a genuine 64-byte-stride Sattolo single Hamiltonian cycle with 8× unrolled dependent loads and DCE protection (`85.6–90.5 ns` on DDR4, realistic including 4 KiB TLB walks).

### 2.4 Disk Benchmark (`DiskSpdBenchmarkService.cs`, `CrystalDiskMarkMethodology.cs`, `DiskSpdXmlParser.cs`)
- **Verified Strengths:** DiskSpd is properly not bundled (optional external binary); `CrystalDiskMarkMethodology` maps `-S` (disable OS cache, matching CDM), block size, QD, threads, and `-Rxml` accurately; `DiskSpdXmlParser` cleanly skips DiskSpd 2.3 `<Profile><TimeSpans>` and parses `<Results><TimeSpan>` throughput/IOPS/latency; Read-Only mode blocks silent scratch creation without explicit consent.
- **Confirmed Defects:**
  - **CRITICAL (`AUD-001`):** 5 bypass paths around the deteriorating HDD benchmark guard.
  - **HIGH (`AUD-010`):** Completely outside `ISafetySupervisor` (no mutual exclusion, no Job Object for `diskspd.exe`, no abort on app exit/sleep, unchecked `diskspd` exit code & stderr).
  - **HIGH (`AUD-018`):** Built-in `RunNativeUnbufferedPhaseAsync` (`L366-443`) races unsynchronized `System.Random` and `localSeqBlock` across concurrent async slots, silently clamps `Q64` to `Q32` (`L327`), and caps latency sampling to the first 1,500 IOs (`L432`).
  - **MEDIUM (`AUD-031`):** `finally` block (`L254-264`) unconditionally posts `100% Complete` after cancel/error, and `BenchmarkView.xaml:223,242-245` hardcodes `"MB/s"` even when binary `MiB/s` is selected.
