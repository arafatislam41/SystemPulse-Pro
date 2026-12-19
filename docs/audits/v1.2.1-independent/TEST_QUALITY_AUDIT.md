# SystemPulse Pro v1.2.1 — Automated Test Quality Audit

## 1. Independent Execution Results (`task-2157`)
- **Total Discovered Tests:** **109 `[Fact]`** across 17 test files (`0` `[Theory]` parameterized suites) — matching the documented `102` CI-safe + `7` `[Trait("Category", "PhysicalHardware")]` split.
- **CI-Safe Suite (`Category!=PhysicalHardware`):** **`102 / 102 PASSED`** (`17.46 s`).
- **PhysicalHardware Suite (`Category=PhysicalHardware`, safe hardware only):** **`6 / 7 PASSED, 1 FAILED`** (`24.46 s`):
  - **FAILED:** `SystemPulsePro.Tests.V121QualityAndAccuracyTests.PhysicalHardware_BenchmarkRepeatability_CpuMemoryAndGpuFramePercentiles` (`V121QualityAndAccuracyTests.cs:324`)
  - **Failure Output:** `Memory benchmark variance too high: Run1=32.43, Run2=19.05 (41.3%)`
  - **Root Cause:** Real product defect (`AUD-016`) — `64 MiB` working set on a 32 MiB L3 Ryzen 5 5600 combined with `Parallel.For + Barrier` at `BelowNormal` priority suffers severe L3-eviction / scheduler swings under light background activity.
- **Code Coverage Limitation:** `coverlet.collector` / `dotnet-coverage` is not installed in the offline NuGet cache (`SystemPulsePro.Tests.csproj` has no coverage collector), so line/branch percentage could not be automatically measured; coverage gaps below were audited directly by inspecting all 17 test files against all 116 source files.

---

## 2. Audit of Tests Modified in `v1.2.1` (`git diff dev/v1.2.0..HEAD -- tests/`)
Inspected every hunk across the 5 changed test files (`+409 / -22` lines):
1. `FirstRunAccessAndProfileTests.cs` (`-2 / +2`): Updated version `"1.2.0"` -> `"1.2.1"` and title `"Unlock Advanced Hardware Monitoring"` -> `"Advanced Hardware Access"`. **Legitimate spec update; no assertions weakened.**
2. `UniversalCompatibilityAndBrandingTests.cs` (`-1 / +1`): Updated version `"1.2.0"` -> `"1.2.1"`. **Legitimate.**
3. `V113AuditAndUiTests.cs` (`-7 / +7`): Updated expected root tree count (`8` -> `9`) and node labels for v1.2.1 Section 4 tree reorganization (`Performance`, `Diagnostics`, `System and Power`). **Legitimate.**
4. `V120AdvancedSuiteTests.cs` (`-14 / +15`): Updated expected tree parent keys for the 10 Suite modules moved into `Performance` / `Diagnostics` / `Hardware`. **Legitimate.**
5. `V121QualityAndAccuracyTests.cs` (`+382` new): Added 8 new tests (7 CI-safe + 1 PhysicalHardware). **However**, two of those new tests have weak/superficial assertions (see §3).

---

## 3. Weak, False-Confidence & Over-Mocked Tests (`AUD-034`)

| Test Location | Defect Type | Verified Evidence | Real Bug Missed |
|---|---|---|---|
| `UniversalCompatibilityAndBrandingTests.cs:241-242` | **Weak assertion** | Asserts `DoesNotContain("AliceDeveloper")` & `Contains(@"C:\Users\[REDACTED]")` only | Missed `ReportPrivacyRedactor.cs:17` producing `C:\Users\[REDACTED]liceDeveloper\...` (`AUD-007`) |
| `V120AdvancedSuiteTests.cs:326-378` | **False-confidence UI test** | Test named `...RenderCleanlyInEnAndBn` **never switches to Bengali**, never calls `Measure`/`Arrange`/`UpdateLayout`, and discards newly constructed views | Missed 129 hardcoded English strings in Suite views & unstyled dark `TreeViewItem` (`AUD-020`, `AUD-032`) |
| `V121QualityAndAccuracyTests.cs:133-201` | **Reflection-only check** | Calls private `OnRender` via reflection and asserts `RenderedFrameCount >= 1`; never verifies minimized skip, `null` gap breaks, or marker labels | Missed unrendered `ChartEventMarker.Label` & legend swatch overflow (`AUD-039`) |
| `V113AuditAndUiTests.cs:373-402` | **Brittle check** | Scans for duplicate activation buttons purely by `AutomationProperties.Name` | Would miss unlabeled buttons |
| `FirstRunAccessAndProfileTests.cs:24-89,274-386` & `V113AuditAndUiTests.cs:577-620` | **Over-mocked security** | Stubs all PawnIO download, SHA-256, `WinVerifyTrust`, staging ACL, and UAC methods | Missed `%ProgramData%` ancestor junction hijack, verify→execute TOCTOU, and unpinned signer (`AUD-003`, `AUD-023`) |
| `RealHardwareAuditTests.cs:21-115` | **Superficial assertions** | Prints 75 lines of console output with only 4 trivial assertions (`TotalPhysicalGb > 0`, `LogicalProcessors > 0`, etc.) | Does not validate sensor accuracy or invariants |
| `FirstRunAccessAndProfileTests.cs:282-283` | **Dead test code** | Records progress `stages` list and never asserts on it | Unverified progress ordering |
| `InfrastructureIntegrationTests.cs:24,192` & `FirstRunAccessAndProfileTests.cs:659` | **Resource leak in tests** | Creates `SqliteHistoryRepository` without `using`, locking DB file on Windows so `Dispose()` fails to delete temp dir | Temp directory leakage |
| `UniversalCompatibilityAndBrandingTests.cs:310` | **Global state pollution** | Calls static `LocalizationCatalog.RegisterLocale("de-test", ...)` with no cleanup | Cross-test static mutation |
| `CrystalDiskUpstreamIntegrationTests.cs:435` | **Hardware assumption** | `Assert.NotNull(nvme)` fails on any physical test host lacking an NVMe SSD | Non-portable physical test |

---

## 4. Critical Untested Coverage Gaps
- **Safety:** UI Read-Only file desync / `subst` / junction / `TargetPhysicalDrive=null` HDD benchmark bypasses (`AUD-001`); paused/stale thermal telemetry & multi-GPU mismatch (`AUD-002`); hung worker + `stderr` > 64 KiB pipe deadlock (`AUD-008`, `AUD-009`); Disk Benchmark mutual exclusion (`AUD-010`).
- **Security:** `DefaultDllImportSearchPaths(System32)` attribute verification (`AUD-005`); `C:\Tools\DiskSpd` & untrusted `settings.json` path rejection (`AUD-006`); CSV/TSV formula injection (`AUD-024`); custom install/uninstall non-empty dir preservation & NTFS junction safety (`AUD-004`, `AUD-022`); installer completion-page Finish launch state machine (`AUD-021`).
- **Engines & Services:** `CpuStressEngine` `NaN`/1-ULP fault injection & duty-cycle load; `GpuStressEngine` `Combined` & Slice-0 `NaN`; `VramTesterEngine` error abort; `MemoryBenchmarkEngine` L1>L2>DRAM monotonicity & 2× RAM cap; `WheaEventMonitorService` non-US locales (`fi-FI`, `th-TH`); `JsonSettingsService` corrupt JSON / concurrency; `RingSeries<T>` multi-threaded stress; WCAG contrast ratio enforcement.
