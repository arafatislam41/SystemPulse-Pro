# SystemPulse Pro v1.2.0 — Third-Party Notices & Upstream License Audit

**SystemPulse Pro** original source code is licensed under the **MIT License** (`© 2026 Md. Arafat Islam`).
Third-party libraries, bundled command-line tools, and upstream algorithmic adaptations remain owned by their respective authors under their original licenses. SystemPulse Pro does **not** claim that third-party components are MIT licensed.

### Snappy Driver Installer (SDI) — Compatible Index Format & Optional External Tool
- **Project:** Snappy Driver Installer (`https://sdi-tool.org/`, SVN: `http://svn.code.sf.net/p/snappy-driver-installer/code/trunk/`)
- **License:** GNU General Public License v3.0 (GPL-3.0)
- **Integration Boundary:** SystemPulse Pro's Driver Manager (`SdiDriverIndexProvider`, `SdiTextIndexParser`) is a clean-room MIT-licensed implementation that reads compatible SDI text/JSON index data and invokes user-supplied external SDI Lite binaries strictly out-of-process via documented CLI switches. Zero GPL v3 source code is copied into SystemPulse Pro's MIT codebase. Driverpacks (`DP_*.7z`) are not bundled with SystemPulse Pro and retain their respective vendor/upstream redistribution terms.

---

## 1. Bundled & Linked Dependencies

| Component | Version / Commit | License | Author / Project | Role & Distribution Model |
|---|---|---|---|---|
| **.NET 10 LTS & WPF** | `10.0 LTS` | MIT | Microsoft / .NET Foundation | Runtime & Windows desktop UI framework |
| **LibreHardwareMonitorLib** | `0.9.6` | MPL-2.0 | LibreHardwareMonitor Contributors | Hardware sensor telemetry (NuGet package, unmodified) |
| **Vortice.Direct3D11 / DXGI / D3DCompiler** | `3.8.3` | MIT | Amer Koleci (Vortice.Windows) | Managed bindings to system `d3d11.dll`, `dxgi.dll`, `d3dcompiler_47.dll` inside `SystemPulsePro.Worker` |
| **Microsoft.Data.Sqlite / SQLite** | `10.0.*` / Public Domain | MIT / Public Domain | Microsoft & SQLite Authors | Local WAL telemetry, energy & diagnostic run history |
| **CommunityToolkit.Mvvm** | `8.4.2` | MIT | .NET Foundation | Source-generated MVVM commands & observables |
| **SharpCompress** | `0.50.12` | MIT | Adam Hathcock & Contributors | Pure-C# LZMA1 decompression (`SdiBinaryIndexReader`) and selective `.7z` driverpack extraction (`SdiDriverIndexProvider`) |
| **MonoTorrent** (`Mono.Nat`, `ReusableTasks`) | `3.0.2` (`3.0.0`, `4.0.0`) | MIT | Alan McGovern & MonoTorrent Contributors | Isolated, lazy-loaded BitTorrent client (`MonoTorrentSdiDownloadService`) for selective opt-in SDI index and driverpack acquisition |
| **7-Zip Reduced Console (`7zr.exe`)** | `26.04` (`2026-10-05`) | **Public Domain** | Igor Pavlov (`7-zip.org`) | Bundled unmodified out-of-process CLI under `tools/7zip/` (`.7z` format only, no unRAR code), SHA-256 pinned for high-performance solid DriverPack extraction |
| **Smartmontools (`smartctl.exe`)** | `7.5 (r5714)` | **GNU GPLv2** | Smartmontools Project | Bundled unmodified out-of-process CLI under `tools/smartmontools/` with `COPYING.txt` and `SOURCE_OFFER.txt` |

## 2. Permissive Upstream Source Adaptations (v1.1.3 & v1.2.0)

| Upstream Project | Repository | Pinned Commit / Version | License | Adapted Logic & Attribution |
|---|---|---|---|---|
| **open-mpi/hwloc** | `https://github.com/open-mpi/hwloc` | `560beb35f5a5bda36d6e2de383ce8d750fc3f071` | **BSD-3-Clause** | Windows `GetLogicalProcessorInformationEx(RelationAll)` record-walking strategy (`hwloc/topology-windows.c`) adapted in `WindowsHardwareTopologyService.cs` |
| **microsoft/X-Mem** | `https://github.com/microsoft/X-Mem` | `5c2d5c6bf2c899c838bf6af07fadaeb5c0a261e9` | **MIT** | Pointer-chasing random-access latency, cache-vs-RAM working sets & NUMA affinity (`LatencyBenchmark.cpp`) adapted in `MemoryBenchmarkEngine.cs` |
| **ssvb/tinymembench** | `https://github.com/ssvb/tinymembench` | `a2cf6d7e382e3aea1eb39173174d9fa28cad15f3` | **MIT** | Working-set sweep & random pointer-chase methodology (`main.c`) adapted in `MemoryBenchmarkEngine.cs` |
| **wilicc/gpu-burn** | `https://github.com/wilicc/gpu-burn` | `0d19c94dcb2e9b6858b7586a4c327674cd67113b` | **BSD-2-Clause** | Tiled FP32 SGEMM + atomic epsilon error-comparison stability kernel (`compare.cu`, `gpu_burn-drv.cpp`) ported to vendor-neutral DirectCompute 5.0 HLSL in `GpuStressEngine.cs` |
| **GpuZelenograd/memtest_vulkan** | `https://github.com/GpuZelenograd/memtest_vulkan` | `fd9ff59cde85cf11e25263e3f32d7adae0ba5e3b` | **zlib License** | Reversed-write/rotated-read GPU memory testing & atomic bit/offset diagnostics (`src/main.rs` WGSL compute shader) ported to DirectCompute 5.0 HLSL in `VramTesterEngine.cs` |
| **ip7z/7zip (Public Domain subset)** | `https://github.com/ip7z/7zip` | `d3296e39e1f1f92c7b41c0c3848e65640428d42d` | **Public Domain** (`C/LzmaEnc.c`, `C/Sha256.c` study only) | Throughput benchmarking reference study; **no** GNU LGPL or unRAR-restricted files imported |
| **CrystalDiskInfo** | `https://github.com/hiyohiyo/CrystalDiskInfo` | `v9.9.5` | **MIT** | NVMe IOCTL probe, PCIe link-speed decoding & `CheckDiskStatus` health rules adapted in `CrystalDiskInfoSmartEvaluator.cs` & `CrystalDiskStorageProbeService.cs` |
| **CrystalDiskMark** | `https://github.com/hiyohiyo/CrystalDiskMark` | `v9.0.3` | **MIT** | DiskSpd test profiles, CLI flags & peak-throughput/min-latency aggregation adapted in `CrystalDiskMarkMethodology.cs` |

## 3. Audited & Explicitly Excluded Upstream Projects (License / Trademark Protection)

The following projects were inspected at pinned commits and **excluded from source importation** into MIT-licensed modules to guarantee strict open-source license and trademark compliance:

1. **`gwoltman/prime95`** (`17537963b3cbdc5722ee6ae775c929a6238474df`): Proprietary **GIMPS EULA** (Mersenne Research, Inc., all rights reserved). Excluded.
2. **`stress-ng/stress-ng`** (`c069afde1e660d91cc26a18e11dfc7914e0ac079`): **GNU GPLv2**. Not ported into MIT modules; replaced with clean-room MIT deterministic CPU stress engine.
3. **`jnavila/memtester`** (`c6f60dd79152d4db7823a5c05dd253a1ed467a94`): **GNU GPLv2**. Not ported into MIT modules; replaced with clean-room MIT user-mode RAM integrity engine.
4. **`memtest86plus/memtest86plus`** (`e50c0cf351699f6625351c4734d7b0bcc82d9bfd`): **GNU GPLv2** (bare-metal bootloader). Not ported into MIT modules.
5. **`krrishnarraj/clpeak`** (`3891be65fc904c75ec00c0a6d37e954da1603e90`): **GNU GPLv3**. Not ported into MIT modules; replaced with original MIT Direct3D 11 & DirectCompute 5.0 HLSL GPU benchmark shaders.
6. **`eembc/coremark`** (`1f483d5b8316753a742cbf5590caf5bd0a4e4777`): Source is Apache-2.0, **however** `LICENSE.md` CoreMark® Acceptable Use Agreement Article 1.2 prohibits using the `CoreMark` trademark on any modified, derivative, or ported work. SystemPulse Pro uses strictly original MIT integer workloads and **never** displays the `CoreMark` trademark or claims score equivalence.
7. **Optional External Tools (Not Bundled)**:
   - **PawnIO** (`v2.2.0`, `pawnio.eu`, Freeware signed binary / GPLv2 source): Never bundled; downloaded and installed only with explicit user approval and SHA-256 + Authenticode verification.
   - **Microsoft DiskSpd** (MIT source / Microsoft EULA binary): Prebuilt binary is not redistributed.

### Snappy Driver Installer (SDI) — Compatible Index Format & Optional External Tool
- **Project:** Snappy Driver Installer (`https://sdi-tool.org/`, SVN: `http://svn.code.sf.net/p/snappy-driver-installer/code/trunk/`)
- **License:** GNU General Public License v3.0 (GPL-3.0)
- **Integration Boundary:** SystemPulse Pro's Driver Manager (`SdiDriverIndexProvider`, `SdiTextIndexParser`) is a clean-room MIT-licensed implementation that reads compatible SDI text/JSON index data and invokes user-supplied external SDI Lite binaries strictly out-of-process via documented CLI switches. Zero GPL v3 source code is copied into SystemPulse Pro's MIT codebase. Driverpacks (`DP_*.7z`) are not bundled with SystemPulse Pro and retain their respective vendor/upstream redistribution terms.

---

## 4. Required Preserved Copyright & License Notices

### open-mpi/hwloc (BSD-3-Clause)
```text
Copyright © 2004-2006 The Trustees of Indiana University and Indiana University Research and Technology Corporation.
Copyright © 2009-2016 Inria. All rights reserved.
Copyright © 2009-2015 Université Bordeaux, Cisco Systems, Inc.
Copyright © 2015-2016 Intel, Inc. All rights reserved.
SPDX-License-Identifier: BSD-3-Clause
```

### microsoft/X-Mem (MIT License)
```text
Copyright (c) 2014 Microsoft (Author: Mark Gottscho)
Licensed under the MIT License.
```

### ssvb/tinymembench (MIT License)
```text
Copyright © 2011-2016 Siarhei Siamashka <siarhei.siamashka@gmail.com>
Licensed under the MIT License.
```

### wilicc/gpu-burn (BSD 2-Clause License)
```text
Copyright (c) 2016-2020, Ville Timonen. All rights reserved.
Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the BSD 2-Clause conditions are met.
```

### GpuZelenograd/memtest_vulkan (zlib License)
```text
Copyright (c) 2022 galkinvv by GpuZelenograd
Licensed under the zlib License. Altered/ported HLSL DirectCompute implementation
inside SystemPulse Pro is plainly marked as a port and is not the original Rust/Vulkan binary.
```
