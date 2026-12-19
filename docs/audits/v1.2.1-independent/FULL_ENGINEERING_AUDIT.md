# SystemPulse Pro v1.2.1 — Full Engineering & Architecture Audit

## 1. Repository & Solution Architecture Map

### 1.1 Project Topology (219 Tracked Files: 116 `.cs` / 34,229 LOC, 37 `.xaml` / 5,532 LOC, 21 `.md`)
`SystemPulsePro.sln` includes 5 projects; `installer/SystemPulsePro.Setup/SystemPulsePro.Setup.csproj` is standalone and excluded from the solution (`AUD-035`).

```text
SystemPulsePro.App (net10.0-windows, WPF WinExe, asInvoker, PerMonitorV2)
 ├── References: Core, Infrastructure  [NO ProjectReference to Worker]
 ├── DI Container: Microsoft.Extensions.DependencyInjection (ALL Singletons)
 │    ├── App Services: ThemeService, LocalizationService, UiStateService, TelemetryCoordinator
 │    └── 27 Module ViewModels + AdvancedHardwareAccessViewModel + MainWindowViewModel + MainWindow
 └── Spawns out-of-process:
      ├── SystemPulsePro.Worker.exe (net10.0-windows, Vortice D3D11/DXGI/D3DCompiler, Core)
      │    └── Managed via SafetySupervisorService + Win32JobObject (stdin/stdout JSON lines)
      ├── tools/smartmontools/smartctl.exe (GPLv2 7.5 r5714, JSON stdout)
      └── Optional external diskspd.exe (or built-in C# FILE_FLAG_NO_BUFFERING async engine)

SystemPulsePro.Infrastructure (net10.0-windows, AllowUnsafeBlocks)
 ├── Hardware: LibreHardwareMonitorService (LHM 0.9.6 + NvmlNativeApi + Win32NativeApi + WmiHardwareInventoryService)
 ├── Storage: SmartCtlDiagnosticsService, CrystalDiskStorageProbeService, DiskPartitionService, DiskSpdBenchmarkService
 ├── Suite: SafetySupervisorService, Win32JobObject, WheaEventMonitorService, ThermalThrottlingDetectorService,
 │          BottleneckAnalyzerService (PDH), WindowsHardwareTopologyService
 ├── Persistence & Export: JsonSettingsService, SqliteHistoryRepository (WAL), ReportExportService
 └── Security/System: SystemPrivilegeService (PawnIO download/WinVerifyTrust/UAC), ComputerAgeAndUsageService

SystemPulsePro.Core (net10.0, zero external NuGet dependencies)
 └── Models, Analytics (CrystalDiskInfoSmartEvaluator, DriveBenchmarkSafetyPolicy, HealthScoreCalculator,
     PowerEnergyIntegrator, ComputerAgeEstimator, HardwareAccessCapabilityEvaluator), Parsers,
     Export (ReportExporters, ReportPrivacyRedactor), LocalizationCatalog (402 EN / 402 BN)

installer/SystemPulsePro.Setup (net10.0-windows, WPF WinExe, asInvoker, standalone outside .sln)
 └── SetupWindow + InstallerEngine (embedded ZIP payload -> transactional deploy / repair / uninstall)
```

### 1.2 Startup, Elevation, Polling & Shutdown Lifecycle
1. **Startup (`src/SystemPulsePro.App/App.xaml.cs:23-231`)**:
   - Handles `--wait-for-pid <pid>` (up to 6 s wait) and `Mutex("Local\\SystemPulsePro_SingleInstance_v1")`.
   - Builds DI container where every service, all 27 module ViewModels, and `MainWindow` are singletons.
   - **Defect (`AUD-019`)**: Resolves `MainWindowViewModel` (constructing all 27 ViewModels) at `App.xaml.cs:176` *before* `mainVm.InitializeAsync()` -> `JsonSettingsService.LoadAsync()` runs at `App.xaml.cs:194`. Every ViewModel reads default `new AppSettings()` in its constructor, discarding persisted `SelectedModuleTabs` and `ExpandedSections`.
   - **Defect (`AUD-025`)**: `SplashWindow` sets `Topmost="True"` and is not closed in `catch`/`finally` if startup throws before showing a modal `MessageBox`; `Controls.xaml:303-318` strips `IsIndeterminate` visuals from `ProgressBar`, making the splash progress bar static.
   - **Defect (`AUD-036`)**: Automation flags (`--self-check`, `--capture-screenshots`, `--passive-soak-minutes`, `--simulate-pawnio-missing`) remain active in Release builds and bypass the single-instance mutex.
2. **Live Telemetry Loop (`src/SystemPulsePro.App/Services/TelemetryCoordinator.cs:270-379`)**:
   - Polls at `PollingIntervalMs` (clamped 1–10 s, default 2 s) via `LibreHardwareMonitorService.PollAsync`.
   - Feeds `LiveTelemetryRingBuffer` (90 samples), `ThermalThrottlingDetectorService`, `BottleneckAnalyzerService`, `AlertEvaluator`, and batched SQLite writes (`TelemetryHistory`, `DailyEnergy`, periodic `PRAGMA wal_checkpoint(PASSIVE)` in working tree).
   - **Defect (`AUD-017`)**: `LiveTelemetryRingBuffer` / `RingSeries<T>` (`TelemetryCoordinator.cs:11-58,97-137`) has **zero synchronization** between background `Push()` and UI-thread `Snapshot()` (`Array.Copy` out-of-range / torn length race).
   - **Defect (`AUD-017`)**: `UiStateService.ScheduleSave` (`UiStateService.cs:137-158`) runs `JsonSettingsService.SaveAsync` on a ThreadPool thread (without a concurrency lock in `JsonSettingsService.cs:66-83`), which synchronously fires `SettingsChanged` / `DisplayPreferencesChanged` off the UI thread, causing cross-thread `ObservableCollection` mutations in `SsdNvmeViewModel`, `HddSmartViewModel`, and `HardwareInfoViewModel`.
3. **Shutdown (`App.xaml.cs:899-925`, `TelemetryCoordinator.cs:456-498`, `SqliteHistoryRepository.cs:697-715`)**:
   - **Defect (`AUD-017`)**: `TelemetryCoordinator.Dispose()` runs on the WPF UI thread and blocks on `FlushPendingEnergyDeltasAsync(...).GetAwaiter().GetResult()` without `.ConfigureAwait(false)` — classic UI-thread sync-over-async deadlock if `_writeLock` or SQLite yields. `SqliteHistoryRepository.Dispose()` checkpoints/closes `_sharedConnection` without acquiring `_writeLock`.
   - **Defect (`AUD-008`)**: `ISafetySupervisor.RequestEmergencyStop` only cancels a CTS asynchronously and does not synchronously kill the active `Win32JobObject` on `App.OnExit` or `PowerModes.Suspend`.

---

## 2. Concurrency, Thread-Safety & Resource Disposal Matrix

| Component | Location | Issue Type | Verified Root Cause | Impact |
|---|---|---|---|---|
| `RingSeries<T>` / `LiveTelemetryRingBuffer` | `TelemetryCoordinator.cs:11-58` | Data race | Unlocked concurrent `Add()` (bg) vs `Snapshot()` (UI) | `ArgumentException` crash or torn chart series |
| `UiStateService` + `JsonSettingsService` | `UiStateService.cs:137-158`, `JsonSettingsService.cs:66-83` | Cross-thread UI & file race | Background `SaveAsync` raises `SettingsChanged` off UI thread; unlocked `.tmp` write; premature `_saveCts.Dispose()` | `NotSupportedException`, `ObjectDisposedException`, `IOException` |
| `TelemetryCoordinator.Dispose()` | `TelemetryCoordinator.cs:494` | UI deadlock | Sync-over-async `.GetAwaiter().GetResult()` on UI thread without `ConfigureAwait(false)` | App hang on close or UAC elevation relaunch |
| `SqliteHistoryRepository` | `SqliteHistoryRepository.cs:256-399,697-715` | Lock/disposal race | `Dispose()` bypasses `_writeLock`; read connections omit `PRAGMA busy_timeout = 5000` | `SQLITE_BUSY` / disposed handle errors |
| `SafetySupervisorService` | `SafetySupervisorService.cs:16,233-399,531` | Pipe deadlock + UI freeze + races | Undrained `StandardError` (4 KiB); sync `proc.WaitForExit(1000)` on UI thread; unlocked watchdog locals & post-lock `_emergencyAbortReason`; missing `IDisposable` | Hung worker, 1 s UI freeze, misattributed run state |
| `WindowsHardwareTopologyService` | `WindowsHardwareTopologyService.cs:79,517,540,636,749,762` | COM handle leak | 6 `ManagementObjectSearcher.Get()` loops never dispose collection or items | Native WMI/COM wrapper leaks per scan |
| `NvmlNativeApi` | `NvmlNativeApi.cs:77-96` | Handle leak + race | Failed `nvmlInit_v2` leaks `_libHandle`; unlocked init; sleep/resume re-init is a no-op (`_initialized` stays `true`) | Native handle leak & stale GPU telemetry after sleep/TDR |
| `BottleneckAnalyzerService` | `BottleneckAnalyzerService.cs:353-360` | Native handle race | `Dispose()` calls `PdhCloseQuery` without `_lock` | Race with `IngestSnapshot` |
| `ComputerAgeAndUsageService` | `ComputerAgeAndUsageService.cs:28-73` | Unlocked shared state | `RefreshStaticData()` mutates fields read concurrently by `BuildCurrentInfo()` | Torn age/boot estimates |
| `DiskSpdBenchmarkService` | `DiskSpdBenchmarkService.cs:366-443` | Data race | Shared `System.Random` + non-atomic `localSeqBlock` across concurrent async slots | Corrupted PRNG & overlapping sequential LBAs |
| `CpuBenchmarkEngine` / `MemoryBenchmarkEngine` | `CpuBenchmarkEngine.cs:209,372,435`, `MemoryBenchmarkEngine.cs:239` | ThreadPool starvation | `Barrier(threads)` inside `Parallel.For` while `stdin` reader holds a ThreadPool thread | Stall/deadlock on full-thread runs; spurious `AggregateException` on cancel |
| `MainWindowViewModel` / `App` | `MainWindowViewModel.cs:473`, `App.xaml.cs:77-109,918` | `async void` / race | `OnAlertsTriggered` is `async void`; unsynchronized `List<string> errors`; `ReleaseMutex()` called even when not owned | Unobserved error paths |

---

## 3. Technical Debt & Maintainability Assessment (Prioritized by Impact)

1. **High Impact — Startup/State Ordering & Cross-Thread Event Marshaling:** Fix `LoadAsync()` before ViewModel construction and centralize UI-thread marshaling + serialized settings persistence.
2. **High Impact — Worker Process Containment & Supervision:** Consolidate ALL intensive workloads (including Disk Benchmark) behind `ISafetySupervisor`, drain `stderr`, make Job Object termination synchronous on emergency/exit/sleep, and replace `Parallel.For + Barrier` with dedicated threads.
3. **Medium Impact — Build & Packaging Coupling:** Include `SystemPulsePro.Setup.csproj` in `SystemPulsePro.sln`, add an explicit MSBuild dependency/copy for `SystemPulsePro.Worker.exe` (gating `..\..\..\..\` paths to `#if DEBUG`), pin exact NuGet package versions, and sync `app.manifest`/`setup.manifest`/`SplashWindow.xaml`.
4. **Low Impact — God Classes (`AUD-040`):**
   - `LibreHardwareMonitorService.cs` (2,035 lines)
   - `SystemToolViewModels.cs` (1,244 lines — 6 ViewModels in one file)
   - `SystemPrivilegeService.cs` (1,206 lines)
   - `WindowsHardwareTopologyService.cs` (999 lines)
   - `App.xaml.cs` (926 lines — embeds ~650 lines of self-check/soak/screenshot harnesses)
   *(Do not rewrite gratuitously; refactor incrementally when modifying affected subsystems.)*
5. **Low Impact — Dead Code (`AUD-039`):** Remove or wire unused `RadialGaugeControl.cs` (132 lines, 0 references), unused `IHistoryRepository.AcknowledgeAlertAsync(long)`, unused `SensorDiagnosticsViewModel.SensorReadFailureCount`, and dead `SystemPrivilegeService.TryLaunchApprovedInstaller`.

---

## 4. Cross-References
Detailed domain audits are documented in:
- `MODULE_FUNCTIONAL_VALIDATION.md` (all 27 modules)
- `HARDWARE_SENSOR_ACCURACY_AUDIT.md`, `STORAGE_SMART_ACCURACY_AUDIT.md`
- `BENCHMARK_METHODOLOGY_AUDIT.md`, `DIAGNOSTIC_SAFETY_AUDIT.md`
- `SECURITY_AUDIT.md`, `PERFORMANCE_AND_MEMORY_AUDIT.md`
- `UI_UX_ACCESSIBILITY_AUDIT.md`, `TEST_QUALITY_AUDIT.md`
- `OPEN_SOURCE_LICENSE_AUDIT.md`, `UPSTREAM_PROVENANCE_MATRIX.md`, `DEPENDENCY_AND_SBOM_AUDIT.md`, `INSTALLER_AND_DISTRIBUTION_AUDIT.md`
- `FINDINGS_REGISTER.csv`, `PRODUCTION_READINESS_SCORECARD.md`, `PRIORITIZED_REMEDIATION_PLAN.md`
