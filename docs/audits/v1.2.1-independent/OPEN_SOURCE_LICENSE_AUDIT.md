# SystemPulse Pro v1.2.1 — Open-Source Licensing & Redistribution Audit

## 1. Original Project License & Developer Branding (VERIFIED)
- **Original Source Code (`LICENSE`):** MIT License, `© 2026 Md. Arafat Islam`. Properly scopes MIT to SystemPulse Pro's own source code and explicitly excludes third-party components and bundled binaries.
- **Official Developer Profile:** Consistently verified across `AppIdentity.cs`, `AboutView`, `README.md`, `InstallerEngine.cs`:
  - `Md. Arafat Islam` (`iamarafatislam41@gmail.com`), Computer Science and Engineering (CSE) Student, United International University (UIU), Bangladesh.
  - Clearly distinguishes academic affiliation from institutional ownership, sponsorship, or endorsement.
- **Proprietary Cleanliness (VERIFIED):** Zero proprietary source code, logos, icons, or copyrighted assets copied from HWiNFO, AIDA64, CPU-Z, OCCT, Cinebench, Geekbench, or 3DMark.

---

## 2. Component-by-Component License Compliance Review

| Component | Shipped / Used Version | License | Redistribution Model | Compliance Status & Findings |
|---|---|---|---|---|
| **LibreHardwareMonitorLib** | `0.9.6` | **MPL-2.0** | Unmodified NuGet assembly | **COMPLIANT.** Properly disclosed as MPL-2.0 with source URL; unmodified binary consumption does not trigger file-level copyleft disclosure on SystemPulse Pro's MIT files. |
| **Smartmontools (`smartctl.exe`)** | `7.5 r5714` | **GPL-2.0-or-later** | Bundled unmodified out-of-process CLI binary (`tools/smartmontools/smartctl.exe`) | **MOSTLY COMPLIANT (Minor Packaging Gap — `AUD-033`).** Out-of-process CLI invocation via JSON stdout avoids GPL linking contamination. Ships `COPYING.txt`, `AUTHORS.txt`, and `SOURCE_OFFER.txt` (valid 3-year written source offer per GPLv2 §3(b)). **Gap:** `InstallerEngine.VerifyRequiredFiles` (`:376-392`) checks `smartctl.exe` without verifying `COPYING.txt` and `SOURCE_OFFER.txt` exist in the deployed payload. |
| **Vortice.Direct3D11 / DXGI / D3DCompiler** | `3.8.3` | **MIT** | Direct NuGet packages in `Worker` | **COMPLIANT** (listed in `THIRD_PARTY_LICENSES.txt`). |
| **SharpGen.Runtime & SharpGen.Runtime.COM** | **`2.4.2-beta`** | **MIT** | Transitive NuGet assemblies shipped in `dist/` (`Worker.deps.json`) | **NON-COMPLIANT (`AUD-033`).** Completely **omitted** from `THIRD_PARTY_LICENSES.txt`, `THIRD_PARTY_NOTICES.md`, `SBOM_v1.2.1.json`, and `AboutViewModel.cs`. MIT requires including copyright & permission notice in binary distributions. |
| **Vortice.DirectX & Vortice.Mathematics** | `3.8.3` / `2.1.0` | **MIT** | Transitive NuGet assemblies shipped in `dist/` | **NON-COMPLIANT (`AUD-033`).** Omitted from `THIRD_PARTY_LICENSES.txt`, `THIRD_PARTY_NOTICES.md`, `SBOM_v1.2.1.json`, and `AboutViewModel.cs`. |
| **SQLitePCLRaw.\* & `e_sqlite3.dll`** | **`2.1.14`** | **Apache-2.0** / Public Domain | Transitive NuGet + native DLL shipped in `dist/` | **PARTIAL (`AUD-033`).** Mentioned in `THIRD_PARTY_LICENSES.txt` without full Apache-2.0 license text; omitted from `SBOM_v1.2.1.json`, `THIRD_PARTY_NOTICES.md`, and `AboutViewModel.cs`; `README.md:238` cites wrong version `2.1.13`. |
| **HidSharp (`2.6.4`), DiskInfoToolkit (`1.1.2`), BlackSharp.Core (`1.0.7`), RAMSPDToolkit-NDD (`1.4.2`), Mono.Posix.NETStandard (`1.0.0`), System.IO.Ports (`10.0.3`), `msquic.dll`** | Exact versions from `SystemPulsePro.deps.json` | **Apache-2.0 / MIT** | Transitive NuGet & native helpers shipped in `dist/` | **PARTIAL (`AUD-033`).** Present in `THIRD_PARTY_LICENSES.txt` (except `msquic.dll`), omitted from `SBOM_v1.2.1.json`, `THIRD_PARTY_NOTICES.md`, and `AboutViewModel.cs`; full Apache-2.0 notice text omitted. |
| **CommunityToolkit.Mvvm (`8.4.2`), Microsoft.Data.Sqlite (`10.0.16`), DI (`10.0.16`), System.Management (`10.0.16`)** | Exact resolved in `deps.json` | **MIT** | Direct NuGet | **COMPLIANT** (SBOM uses placeholder `"10.0.x"` instead of `10.0.16`). |
| **CrystalDiskInfo (`9.9.5`) & CrystalDiskMark (`9.0.3`)** | `cabe686` / `0ceaa7a` | **MIT** | Clean-room C# algorithm adaptation | **PARTIAL (`AUD-033`).** Credited in `THIRD_PARTY_LICENSES.txt`, but full MIT permission notice for hiyohiyo / Minkyu Kim is omitted, and both are missing from `THIRD_PARTY_NOTICES.md` §4. |
| **wilicc/gpu-burn (`0d19c94`)** | Commit `0d19c94` | **BSD-2-Clause** | HLSL port (`CompareHlsl` in `GpuStressEngine.cs`) | **PARTIAL (`AUD-033`).** Attributed in code and `THIRD_PARTY_NOTICES.md:71-76`, **but** mandatory BSD-2-Clause redistribution conditions & warranty disclaimer are omitted, and `THIRD_PARTY_NOTICES.md` is NOT copied by `App.csproj` into release bundles! |
| **GpuZelenograd/memtest_vulkan (`fd9ff59`)** | Commit `fd9ff59` | **zlib** | HLSL port (`VramTesterEngine.cs`) | **PARTIAL (`AUD-033`).** Properly marked as modified HLSL port, but zlib license text is omitted from `THIRD_PARTY_NOTICES.md` (and `THIRD_PARTY_NOTICES.md` is not bundled). |
| **open-mpi/hwloc (`560beb3`)** | Commit `560beb3` | **BSD-3-Clause** | Independent Win32 API implementation inspired by hwloc | **OVER-CLASSIFIED (`AUD-033`).** No hwloc source is compiled; if treated as derivative in `SBOM_v1.2.1.json`, `THIRD_PARTY_NOTICES.md:50-57` omits mandatory BSD-3-Clause conditions & disclaimer. |
| **PawnIO (`2.2.0`) & Microsoft DiskSpd** | External (not bundled) | Freeware signed binary / GPLv2 source; MS EULA | Opt-in user-approved download / user-supplied path | **COMPLIANT.** Verified neither binary is redistributed inside the repo or release archives. |
| **Excluded GPL / Non-Redistributable Projects (Prime95/GIMPS, CoreMark, stress-ng, MemTest86+, memtester)** | None shipped | GPLv2 / GIMPS / EEMBC | Explicitly excluded | **COMPLIANT.** Verified zero source or binary code from any excluded project exists in the repository. |

---

## 3. Required Compliance Fixes Before Public Stable Release (`AUD-033`)
1. Copy `THIRD_PARTY_NOTICES.md` (updated to current version) into build/publish output via `SystemPulsePro.App.csproj` alongside `LICENSE` and `THIRD_PARTY_LICENSES.txt`.
2. Add missing copyright/license entries for `SharpGen.Runtime`, `SharpGen.Runtime.COM`, `Vortice.DirectX`, `Vortice.Mathematics`, `msquic.dll`, `CrystalDiskInfo`, `CrystalDiskMark`, and full BSD-2-Clause / BSD-3-Clause / MIT / Apache-2.0 / zlib license texts.
3. Update `InstallerEngine.VerifyRequiredFiles` to verify `SystemPulsePro.Worker.exe`, `tools\smartmontools\COPYING.txt`, `AUTHORS.txt`, `SOURCE_OFFER.txt`, and `THIRD_PARTY_NOTICES.md`.
4. Add NVIDIA NVML (`nvml.dll` dynamic OS/driver runtime API load) disclosure in `THIRD_PARTY_NOTICES.md`.
