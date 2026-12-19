# SystemPulse Pro v1.2.0 — Advanced Performance & Stability Suite (Local Development Build)

**Developer:** Md. Arafat Islam (CSE Student, United International University, Bangladesh)  
**License:** MIT License for original SystemPulse Pro source code; third-party components and permissive upstream adaptations retain their original licenses (see `THIRD_PARTY_NOTICES.md` and `THIRD_PARTY_LICENSES.txt`).

---

## Highlights

SystemPulse Pro **v1.2.0** expands the application from **17 to 27 native modules** by introducing the **Advanced Performance & Stability Suite** inside a single collapsible **`Performance & Diagnostics`** sidebar group while preserving all existing telemetry, CrystalDiskInfo-derived SMART diagnostics, CrystalDiskMark-compatible benchmarking, centralized Advanced Hardware Access (PawnIO), Dark/Light themes, English/Bengali localization, and progressive-disclosure UX.

### 10 New Native Modules
- **Benchmarks**: CPU Benchmark (`SP-CPU v1` deterministic suite), GPU Benchmark (Direct3D 11 graphics + DirectCompute 5.0 FP32 + VRAM bandwidth), Memory Benchmark (`microsoft/X-Mem` + `ssvb/tinymembench` MIT adaptations).
- **Stability Testing**: CPU Stress Test (golden-checksum + WHEA Event Log correlation), GPU Stress Test (`wilicc/gpu-burn` BSD-2-Clause SGEMM + compare ported to vendor-neutral HLSL), RAM Integrity Tester (Walking Bits, Alternating, Address, Seeded PRNG, Moving Inversions with strict OS headroom cap), VRAM Integrity Tester (`GpuZelenograd/memtest_vulkan` zlib reversed-write/rotated-read ported to DirectCompute 5.0 HLSL).
- **Advanced Analysis**: Thermal Throttling Detector (confirmed hardware vs suspected telemetry + idle downclocking protection), Intelligent Bottleneck Analyzer (evidence-based live telemetry classification — zero fabricated percentages), Hardware Topology Explorer (`open-mpi/hwloc` BSD-3-Clause Win32 topology + CfgMgr32 PCIe negotiated/max link widths + USB tree).

### Unified Safety Supervisor & Isolated Worker Architecture
- Every intensive benchmark and stability test runs inside an isolated **`SystemPulsePro.Worker.exe`** process wrapped in a Windows **Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`)** so the WPF interface stays 100% responsive and cancellation, emergency thermal stops, WHEA alerts, or TDR resets deterministically reclaim all CPU, RAM, and GPU VRAM resources.
- **Standard Mode Safety Guard**: Uncontrolled high-intensity CPU stress testing is refused when CPU thermal telemetry is unavailable unless the user elevates to Advanced Mode or explicitly opts into the bounded conservative fallback (`<= 30 s`, `<= 50%` intensity).
- **Unhealthy Drive Protection Preserved**: RAM and Memory benchmarks strictly reserve `>= 25%` / `>= 2 GiB` physical RAM so Windows never swaps onto deteriorating storage drives.

### Verification Summary
- **Builds**: Debug & Release (`5` projects) — `0` Warnings, `0` Errors, `0` NuGet CVEs.
- **Automated Tests**: **`101 / 101` Passed** (`95` CI-safe + `6` PhysicalHardware tests).
- **Installer Lifecycle**: Silent Clean Install → Repair → Uninstall verified cleanly (`0 / 0 / 0`).
- **Known Limitations**: Unsigned local installer; physical GPU/CPU tests verified on AMD Ryzen 5 5600 + NVIDIA GeForce GTX 960 (AMD/Intel GPUs and hybrid P/E CPUs use standard vendor-neutral APIs/HLSL and await community validation); user-mode RAM/VRAM testers cannot cover 100% of kernel/DWM-reserved physical memory.
