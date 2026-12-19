# SystemPulse Pro v1.2.1 — Dependency, Supply-Chain & SBOM Audit

## 1. NuGet Vulnerability, Deprecation & Pinning Scan (All 6 Projects)
Executed independently via `dotnet list package --vulnerable --include-transitive`, `--deprecated`, and `--outdated` across `SystemPulsePro.sln` (5 projects) AND standalone `installer/SystemPulsePro.Setup/SystemPulsePro.Setup.csproj`:
- **Known Transitive CVEs:** **`0`** across all 6 projects (note: zero reported NuGet CVEs does NOT imply absence of application/interop security vulnerabilities — see `SECURITY_AUDIT.md`).
- **Deprecated Packages (`AUD-035`):** `xunit 2.9.3` in `SystemPulsePro.Tests` is flagged `Legacy` (replacement: `xunit.v3`).
- **Non-Deterministic Floating Versions (`AUD-035`):** 4 top-level Microsoft packages specify wildcard **`10.0.*`** instead of exact versions (and no `packages.lock.json` is committed):
  - `Microsoft.Data.Sqlite` (`10.0.*` -> resolved `10.0.16`, latest `11.0.1`)
  - `Microsoft.Extensions.DependencyInjection` (`10.0.*` -> resolved `10.0.16`, latest `11.0.1`)
  - `Microsoft.Extensions.DependencyInjection.Abstractions` (`10.0.*` -> resolved `10.0.16`, latest `11.0.1`)
  - `System.Management` (`10.0.*` -> resolved `10.0.16`, latest `11.0.1`)
- **Pre-Release Transitive Dependency:** `Vortice.Direct3D11 3.8.3` pulls in `SharpGen.Runtime 2.4.2-beta` and `SharpGen.Runtime.COM 2.4.2-beta`.
- **Solution Exclusion (`AUD-035`):** `installer/SystemPulsePro.Setup/SystemPulsePro.Setup.csproj` is not included in `SystemPulsePro.sln`, so `dotnet list SystemPulsePro.sln package --vulnerable` in CI skips it.

---

## 2. Cryptographic Hash & Authenticode Signature Verification

| Artifact / Binary | Size | Verified SHA-256 | Authenticode Status | Notes |
|---|---:|---|---|---|
| `dist/SystemPulsePro-Setup-1.2.1-win-x64.exe` | `127.23 MB` | `9242087e9d485ce8a012f08a0eed7353a95444b60f0d82eab89a14b429ce184a` | **`NotSigned`** | Matches `dist/SHA256SUMS-1.2.1.txt` |
| `dist/SystemPulsePro-1.2.1-win-x64-portable.zip` | `65.24 MB` | `4c05deaa002bf29e93f790bde39e0c1ced37686029806b54186db205e1f80a31` | N/A (ZIP) | Matches `dist/SHA256SUMS-1.2.1.txt` |
| `tools/smartmontools/smartctl.exe` (`7.5.0.5714`) | `1,165,312 B` | `b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d` | **`NotSigned`** | Tracked in Git; identical hash in `dist/self-contained/` |
| `dist/self-contained/.../SystemPulsePro.exe` (`1.2.1.0`) | — | `d23343453e273c4ae5c085676902c6ad1140071323edf84512bf86358fc452d9` | **`NotSigned`** | Built from commit `a0b11e6` |
| `dist/self-contained/.../SystemPulsePro.Worker.exe` (`1.2.1.0`) | — | `d8523e424d7544a0f6db3123e97aa29204a24234f9299f6567ee9ecf4d48b761` | **`NotSigned`** | Built from commit `a0b11e6` |
| `dist/self-contained/.../LibreHardwareMonitorLib.dll` (`0.9.6.0`) | — | `984b539048880d37257a5edeab36378152c54943069f400d68a34565292d35da` | **`NotSigned`** | Unmodified NuGet assembly |

- **Stale Checksum File (`AUD-035`):** `dist/SHA256SUMS.txt` is stale (still lists `v1.1.3` filenames and hashes); `dist/SHA256SUMS-1.2.1.txt` is accurate for `a0b11e6`.

---

## 3. SBOM Completeness Audit (`SBOM_v1.2.1.json` — `AUD-033`)
Cross-checked `SBOM_v1.2.1.json` directly against `dist/self-contained/SystemPulsePro-1.2.1-win-x64/SystemPulsePro.deps.json` and `SystemPulsePro.Worker.deps.json`:
1. **13+ Shipped Transitive Components Omitted:** `SharpGen.Runtime 2.4.2-beta`, `SharpGen.Runtime.COM 2.4.2-beta`, `Vortice.DirectX 3.8.3`, `Vortice.Mathematics 2.1.0`, `SQLitePCLRaw.core/bundle_e_sqlite3/provider.e_sqlite3 2.1.14`, `e_sqlite3.dll`, `HidSharp 2.6.4`, `DiskInfoToolkit 1.1.2`, `BlackSharp.Core 1.0.7`, `RAMSPDToolkit-NDD 1.4.2`, `Mono.Posix.NETStandard 1.0.0`, `System.IO.Ports 10.0.3`, `msquic.dll`.
2. **Placeholder Versions:** Lists `"10.0.x"` instead of actual resolved `10.0.16`.
3. **Missing Integrity & Dependency Graph:** Zero cryptographic `hashes` entries and no CycloneDX `dependencies` graph.
4. **Misclassified Types:** Conceptual methodology inspirations (`hwloc`, `X-Mem`, `tinymembench`) are typed as `"type": "library"` alongside actually linked NuGet packages.

---

## 4. CI Workflow Security Audit (`.github/workflows/ci-windows.yml`)
- **Strengths:** Explicit least-privilege `permissions: contents: read` (`L10-11`); filters out `Category=PhysicalHardware` (`CI-safe` only); executes `dotnet list ... --vulnerable --include-transitive` (`L70-80`).
- **Gaps (`AUD-035`):** `actions/checkout@v4` (`L20`) and `actions/setup-dotnet@v4` (`L23`) use mutable major tags rather than pinned 40-character commit SHAs; Setup project is not built or scanned by CI.
