# REMAINING_WORK — After Phase 6

## 1. Release Conditions (For Unconditional GA)
1. **Authenticode Code Signing (`AUD-035` — BLOCKED Externally):** Provision a trusted Authenticode certificate (e.g., Microsoft Artifact Signing or OV/EV cert) and configure GitHub Actions secrets for `.github/workflows/release-sign.yml`. Until then, binaries remain honestly disclosed as `Pending Developer Certificate`.
2. **Remaining Secondary Bengali XAML Strings (`AUD-020` — `FIXED_UNVERIFIED`):** Migrate the remaining `491` static English XAML attributes across secondary technical sub-views (`32.2%` XAML coverage; `100%` catalog EN/BN parity) into `LocalizationCatalog.cs`.

## 2. Outstanding Critical & High Findings
- **0 OPEN Critical findings**
- **0 OPEN High findings**

## 3. Findings Marked `FIXED_UNVERIFIED` (5 — Require Live Hardware/Elevation/Visual Pass)
- `AUD-003` (live elevated `%ProgramData%` ACL pre-creation + PawnIO flow), `AUD-012` (live SMT/hybrid per-core verification), `AUD-018` (live CPU stress duty-cycle %), `AUD-019` (live D3D11 Combined GPU stress), `AUD-020` (`491` secondary static English XAML attributes).

## 4. Remaining `IN_PROGRESS` (8) & `OPEN` (6) Follow-Up Items
- **`IN_PROGRESS` (8):** `AUD-021` (elevated Setup de-elevation), `AUD-027` (power tier duration/daily mean math), `AUD-028` (>64T multi-group & simultaneous throttling coalescing), `AUD-030` (per-run `SafetyPolicyConfig` & elevated PawnIO cancel CTS), `AUD-031` (remaining minor suite export details), `AUD-032` (Topology WMI COM disposal & live theme brush converter), `AUD-036` (`ArgumentList` CLI refactor & Release test-flag gating), `AUD-037` (Topology `Marshal.Read*` record-size bounds).
- **`OPEN` (6 Medium/Low):** `AUD-026`, `AUD-029`, `AUD-034`, `AUD-038`, `AUD-039`, `AUD-040`.
- **`BLOCKED` (1):** `AUD-035` (`Pending Developer Certificate`).
