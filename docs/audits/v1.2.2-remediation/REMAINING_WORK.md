# REMAINING_WORK — After Phase 5

## 1. Release Blockers Before Packaging / Public Release
1. **Uninterrupted 30-Minute Passive Monitoring Soak (`v1.2.2` Final Candidate):** Complete a full 30-minute desktop run (`--passive-soak-minutes 30`) with all 30 per-minute CSV rows flushed, `# SUMMARY` written, `HiddenMinimizedChartFramesDelta = 0`, SQLite DB/WAL delta measured, and graceful exit `0`. (2-minute verified soak and Minute 1–2 steady-state parity passed, but both 30-minute runs closed externally at ~2m.)
2. **Authenticode Code Signing (`AUD-035`):** Status is honestly **`Pending Developer Certificate`**. Obtain a trusted code-signing certificate (e.g., Microsoft Artifact Signing or EV/OV cert) and configure GitHub Actions secrets for `.github/workflows/release-sign.yml` before claiming signed binaries.
3. **Remaining Static English XAML Labels (`AUD-020`):** `498` static English `Text`/`Content`/`Header`/`ToolTip` attributes remain across 31 `.xaml` views (top: `HddSmartView.xaml` 43, `ThermalFanView.xaml` 40, `SsdNvmeView.xaml` 40, `BenchmarkView.xaml` 37, `HardwareInfoView.xaml` 26, `PowerView.xaml` 25, `CpuView.xaml` 25).
4. **SBOM & Third-Party Notices (`AUD-033`):** Regenerate `SBOM_v1.2.2.json` and update `THIRD_PARTY_LICENSES.txt` / `THIRD_PARTY_NOTICES.md` for all transitive NuGet/native binaries (`SharpGen.Runtime`, `Vortice.*`, `SQLitePCLRaw`, `e_sqlite3.dll`, etc.) and ensure `InstallerEngine.VerifyRequiredFiles` covers `Worker.exe`, `COPYING.txt`, and `SOURCE_OFFER.txt`.

## 2. Outstanding Critical & High Findings
- **0 OPEN Critical findings**
- **0 OPEN High findings** (every Critical and High finding is `VERIFIED` or `FIXED_UNVERIFIED`).

## 3. Findings Marked `FIXED_UNVERIFIED` (5)
- **`AUD-003`** — Live elevated `%ProgramData%` ACL pre-creation test (requires Admin + PawnIO flow; no driver installed).
- **`AUD-012`** — Live SMT/hybrid physical CPU per-core load verification.
- **`AUD-018`** — Live CPU stress duty-cycle load % verification (no physical stress tests run).
- **`AUD-019`** — Live D3D11 `Combined` GPU stress verification (no physical GPU stress run).
- **`AUD-020`** — `498` remaining static English XAML attributes across 31 views.

## 4. Remaining `IN_PROGRESS` (4) & `OPEN` (12) Findings
- **`IN_PROGRESS` (4):** `AUD-021` (explicit de-elevation when Setup runs elevated), `AUD-031` (RAM PageFile, Topology JSON `RootNodes`, ThermalThrottling HTML timeline), `AUD-032` (WMI COM disposal, NVML resume, `HealthStateToBrushConverter` live theme switch), `AUD-035` (`Pending Developer Certificate`).
- **`OPEN` (12):** `AUD-026`–`AUD-030`, `AUD-033`, `AUD-034`, `AUD-036`–`AUD-040`.
- **Physical Multi-Monitor / Live DPI Display Check:** Simulated across 7 viewports × 5 DPI scales (`VERIFIED`); physical multi-monitor hardware check remains pending.
