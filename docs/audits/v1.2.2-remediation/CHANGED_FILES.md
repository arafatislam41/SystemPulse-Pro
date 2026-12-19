# CHANGED_FILES — Phase 1 & 2 Remediation

## Phase 1 & 2 Source / Test Files Modified or Added
1. `src/SystemPulsePro.Core/Analytics/DriveBenchmarkSafetyPolicy.cs` — Fail-closed `Evaluate`, `EvaluateByPhysicalDiskNumbers`, Unknown-HDD mechanical block (`AUD-001`).
2. `src/SystemPulsePro.Core/Diagnostics/SuiteModels.cs` — Added `DiagnosticToolKind.DiskBenchmark`, `IsTelemetryStaleOrPaused`, `TelemetryStaleSeconds` (`AUD-002`, `AUD-010`).
3. `src/SystemPulsePro.Core/Diagnostics/SafetySupervisorEvaluator.cs` — Added `DiskBenchmark` mutual exclusion, stale/paused pre-check block & >8s live abort, `VramTester` missing-temp conservative cap (`AUD-002`, `AUD-010`).
4. `src/SystemPulsePro.Core/Services/SuiteInterfaces.cs` — Added `RequestEmergencyStop(reason, immediateKill)` and `TryAcquireExclusiveWorkload` (`AUD-008`, `AUD-010`).
5. `src/SystemPulsePro.Core/Export/ReportExporters.cs` — Added missing redaction of `CompletionReason`, `ParametersSummary`, and `Metrics` in HTML/CSV/JSON diagnostic exports (`AUD-007`).
6. `src/SystemPulsePro.Infrastructure/Diagnostics/DiskSpdBenchmarkService.cs` — Win32 `GetFinalPathNameByHandleW` + `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` physical disk resolution, `ISmartDiagnosticsService` + `ISafetySupervisor` integration, `Win32JobObject` for `diskspd.exe`, `IsSafeTrustedToolExecutable` hardening, `Random.Shared` / `Interlocked` / Q64 / reservoir latency fixes (`AUD-001`, `AUD-006`, `AUD-010`, `AUD-018`).
7. `src/SystemPulsePro.Infrastructure/Diagnostics/SmartCtlDiagnosticsService.cs` — Pinned bundled `smartctl.exe` SHA-256 and `IsSafeTrustedToolExecutable` validation (`AUD-006`).
8. `src/SystemPulsePro.Infrastructure/InfrastructureServiceRegistration.cs` — Injected `ISmartDiagnosticsService` and `ISafetySupervisor` into `DiskSpdBenchmarkService` (`AUD-001`, `AUD-010`).
9. `src/SystemPulsePro.Infrastructure/Suite/SafetySupervisorService.cs` — `TryAcquireExclusiveWorkload`, `_activeJob` immediate kill, async `WaitForExitAsync`, bounded 16 KiB `stderr` ring buffer, 6s staleness check & `MatchGpuAdapterStrict`, `#if DEBUG` worker fallback (`AUD-002`, `AUD-006`, `AUD-008`, `AUD-009`, `AUD-010`).
10. `src/SystemPulsePro.Infrastructure/Suite/Win32JobObject.cs` — Checked `SetInformationJobObject` return value (`AUD-008`).
11. `src/SystemPulsePro.Infrastructure/System/SystemPrivilegeService.cs` — Full ancestor reparse walk, `%ProgramData%` ancestor Admin/SYSTEM ownership check, open `FileShare.Read` handle across SHA-256 -> `WinVerifyTrust(hFile)` -> `Process.Start`, retired unpinned helper, required 64-hex SHA-256, revocation checks, post-redirect HTTPS (`AUD-003`, `AUD-023`).
12. `src/SystemPulsePro.Infrastructure/Updates/GitHubReleaseUpdateService.cs` — Fixed missing `[JsonPropertyName("tag_name"/"html_url"/"browser_download_url")]` on `GitHubReleaseDto`/`GitHubAssetDto` (Phase 1 real bug fix).
13. `src/SystemPulsePro.Worker/Program.cs` — Progress-verified liveness heartbeat & stdin EOF / exited-parent cancellation (`AUD-008`).
14. `src/SystemPulsePro.Worker/Engines/CpuStressEngine.cs` — 25ms duty-cycle work slices & explicit `NaN`/`Infinity` checks (`AUD-018`).
15. `src/SystemPulsePro.Worker/Engines/GpuStressEngine.cs` — `Combined`/`Direct3DRender` D3D11 render pass + `isnan(referenceVal)`/`isinf(referenceVal)` (`AUD-019`).
16. `src/SystemPulsePro.App/App.xaml.cs` — Synchronous `immediateKill: true` on `OnExit` (`AUD-008`).
17. `src/SystemPulsePro.App/Services/TelemetryCoordinator.cs` — Synchronous `immediateKill: true` on `PowerModes.Suspend` (`AUD-008`).
18. `src/SystemPulsePro.App/Services/UiStateService.cs` — Formula prefix neutralization in `SanitizeTsv` (`AUD-024`).
19. `tests/SystemPulsePro.Tests/V122UpdateWindowAndInstallerTests.cs` — Fixed `CS0535`, `CS7036`, `CS0117` (Phase 1).
20. `tests/SystemPulsePro.Tests/CrystalDiskUpstreamIntegrationTests.cs` — Seeded simulated healthy drive for fail-closed `AUD-001` policy.
21. `tests/SystemPulsePro.Tests/V122SafetyAndSecurityRemediationTests.cs` — **New** CI-safe Phase 2 safety & security regression test suite (11 tests).

## Phase 1 & 2 Remediation Docs Added (`docs/audits/v1.2.2-remediation/`)
- `REMEDIATION_PROGRESS.md`, `MASTER_FINDINGS_TRACKER.csv`, `BUILD_AND_TEST_RESULTS.md`, `HARDWARE_SAFETY_VALIDATION.md`, `SECURITY_REMEDIATION.md`, `CHANGED_FILES.md`, `REMAINING_WORK.md`
