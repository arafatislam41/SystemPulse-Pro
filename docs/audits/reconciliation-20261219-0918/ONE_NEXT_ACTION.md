# ONE_NEXT_ACTION — Consolidated Execution Prompt for `dev/v1.2.2`

> Use **only** the prompt below as the next execution turn. Do not split into conflicting prompts or re-run the completed v1.2.1 audit.

---

```text
Resume SystemPulse Pro on local branch `dev/v1.2.2` (currently dirty on top of `971f9c5`) using `docs/audits/reconciliation-20261219-0918/MASTER_PROJECT_STATUS.md` and `docs/audits/v1.2.1-independent/FINDINGS_REGISTER.csv` as the single source of truth.

Strict safety rules:
- Never touch, benchmark, scan, hash, or stress the deteriorating Seagate HDD (`ST1000DM010-2EP102`).
- Never bypass UAC, SmartScreen, Defender, HVCI, Secure Boot, or Authenticode verification.
- Never push, tag, merge, or publish any GitHub release until explicit developer approval.
- Preserve all existing release artifacts in `dist/` and all previous audit reports under `docs/audits/`.
- Keep code-signing status honestly labeled `Pending Developer Certificate` unless a real trusted certificate is provided.

Execute this single sequential plan:

1. **Unblock Tests (`CS0535`):** Implement `ISettingsService.SettingsFilePath` on `InMemorySettingsService` in `tests/SystemPulsePro.Tests/V122UpdateWindowAndInstallerTests.cs` (and verify no other compile errors).
2. **Finish Remaining P0 Audit Blockers (`docs/audits/v1.2.1-independent/FINDINGS_REGISTER.csv`):**
   - `AUD-001` & `AUD-010`: Enforce fail-closed volume-to-`PhysicalDriveN` safety resolution in `DiskSpdBenchmarkService`, sync `ExistingReadOnlyFilePath` with `SelectedDriveRoot`, and route Disk Benchmark through `ISafetySupervisor` with JobObject cleanup.
   - `AUD-002`, `AUD-008`, `AUD-009`, `AUD-018`, `AUD-019`: Complete live thermal cutoff gating on stale/paused/missing telemetry across CPU/GPU/VRAM stress, multi-GPU matching, progress-verified worker heartbeat + immediate JobObject termination, async `stderr` drain verification, CPU stress duty-cycle & `NaN` fixes, and GPU `Combined` workload fix.
   - `AUD-003` & `AUD-023`: Harden `%ProgramData%\SystemPulsePro` ancestor ownership/reparse checks and hold `FileShare.Read` open across SHA-256 -> `WinVerifyTrust(hFile)` -> `Process.Start`, with signer/revocation pinning.
   - `AUD-006`: Pin bundled `smartctl.exe` SHA-256 and block untrusted `C:\Tools\DiskSpd` / `%PATH%` execution under elevation.
   - `AUD-016` (PhysicalHardware test failure): Fix Memory Benchmark working set (avoid L3-inflated 64 MiB default on 32 MiB L3 CPUs), remove per-pass `Barrier(ct)` L1 throttling, enforce strict RAM cap, and achieve `<10%` repeatability variance.
   - Verify existing uncommitted `dev/v1.2.2` fixes for `AUD-004`, `AUD-005`, `AUD-007`, `AUD-013`, `AUD-014`, `AUD-022`, `AUD-024`, and `AUD-025`.
3. **Verify All Builds & Automated Tests:**
   - Run clean Debug and Release builds across all 7 projects (`Core`, `Infrastructure`, `App`, `Worker`, `Updater`, `Setup`, `Tests`) with `0` warnings and `0` errors.
   - Run ALL CI-safe automated tests (including the new `V122UpdateWindowAndInstallerTests`) and ALL safe PhysicalHardware tests (strictly skipping the deteriorating Seagate HDD).
4. **Runtime Verification & Complete Passive Soak:**
   - Verify `v1.2.2` Software Update UI (offline/rate-limit/signature rejection/portable rollback via isolated test fixtures), native window management (`Normal`, `Maximized`, `Minimized`, `Restored`, bounds persistence), and installer completion (`100%` never auto-launches; Finish + checked Launch checkbox launches as standard user; silent/repair/cancel/uninstall never launch).
   - Run an uninterrupted **30-minute passive monitoring soak** on healthy `C:` NVMe and verify flat memory/handles/threads, `0` minimized chart frames, WAL checkpoint health, and `0` errors.
5. **Packaging, SBOM & Documentation:**
   - Regenerate `SBOM_v1.2.2.json` (including `SystemPulsePro.Updater`) and update `THIRD_PARTY_LICENSES.txt`, `RELEASE_NOTES_v1.2.2.md`, `CHANGELOG.md`, and `README.md` with honest results and limitations.
   - Build `dist/SystemPulsePro-Setup-1.2.2-win-x64.exe`, `dist/SystemPulsePro-1.2.2-win-x64-portable.zip`, and `dist/SHA256SUMS-1.2.2.txt` (and update or deprecate stale generic `dist/SHA256SUMS.txt`).
   - Run privacy scan on docs/reports and commit completed work locally on `dev/v1.2.2` without pushing or publishing.
```
