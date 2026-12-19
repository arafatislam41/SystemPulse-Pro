# REMAINING_WORK — After Phase 3 (Ready for Phase 4)

## 1. Outstanding Critical Findings
- **0 OPEN Critical findings** (`AUD-001`, `AUD-002` verified via simulated hardware tests; safe physical validation on healthy hardware only in Phase 4).

## 2. Outstanding High Findings (`OPEN`)
- **`AUD-020`** — WCAG AA contrast failures (`2.14:1` / `2.56:1`) & 506 unlocalized XAML strings (Phase 4 UI/Localization).

## 3. Findings Marked `FIXED_UNVERIFIED` (Require Hardware, Elevation, or Interactive Runtime)
- **`AUD-003`** — Live elevated `%ProgramData%` ACL pre-creation test (requires Administrator + PawnIO flow; no driver install performed).
- **`AUD-004` & `AUD-022`** — Live interactive custom-folder install/upgrade/uninstall verification.
- **`AUD-012`** — Live SMT/hybrid physical CPU per-core load verification.
- **`AUD-018`** — Live CPU stress duty-cycle load % verification (requires physical stress run).
- **`AUD-019`** — Live D3D11 `Combined` GPU stress run (requires physical GPU stress run).
- **`AUD-025`** — Multi-monitor & 100–200% DPI window placement interactive check.

## 4. Pending Validation & Release Items
- **Uninterrupted 30-minute passive monitoring soak** on the `v1.2.2` build (`SystemPulsePro.exe --passive-soak-minutes 30`, healthy `C:` NVMe only; prior baseline reached 26/30 min).
- **Consolidating uncommitted `dev/v1.2.2` feature files** so `HEAD` builds standalone in a clean worktree (currently `a97e3fb` + Phase 3 commits depend on uncommitted `UpdateModels.cs`, `WindowPlacementService.cs`, `SystemPulsePro.Updater`, etc.).
- **Medium/Low findings** (`AUD-021`, `AUD-026`–`AUD-040`), SBOM v1.2.2 regeneration, and third-party license texts.
- **External Certificate:** Authenticode code signing remains **`Pending Developer Certificate`**.
