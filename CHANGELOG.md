# Changelog

All notable changes to **SystemPulse Pro** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [1.4.1-beta] — 2026-12-21 (Public Beta — Stability & Update Reliability)

### Fixed & Improved
- **Updater Detection & Experience**: Defaulted newly installed Beta builds to the Beta update channel while preserving explicit Stable preferences; separated update discovery from unsigned-binary automatic installation eligibility; populated actual GitHub Release asset sizes (`PackageSizeBytes`); added **Include Beta Updates** toggle, **Download Manually (GitHub)** action, **Remind Me Later** (24h snooze), **Skip This Version**, and optional Stable-channel Beta availability notice.
- **Installer Process Isolation (`InstallerEngine`)**: Scoped `StopRunningAppInstances(targetInstallDirectory)` strictly to executables running inside the target installation directory so Setup never terminates unrelated Portable Edition instances or parallel worker processes (`exit code -1` fix).
- **Benchmark Worker & Supervisor Hardening**: Replaced ThreadPool `Parallel.For` + `Barrier` in `CpuBenchmarkEngine` with dedicated OS threads (`RunOnDedicatedThreads`), added continuous `WorkerIpc.TouchLiveness()` updates, guarded `WorkerIpc.Emit` against closed-pipe shutdown races, and awaited deterministic `WaitForExitAsync` + `stderr` drain with full exit diagnostics in `SafetySupervisorService`.
- **CI Modernization**: Updated GitHub Actions workflows to Node 24-native verified commit pins (`actions/checkout@v7.0.1`, `actions/setup-dotnet@v6.1.0`).

---

## [1.4.0-beta] — 2026-12-21 (Public Beta — Integrated Driver Manager)

### Added
- **Integrated Driver Manager**: Built-in 68-file offline Snappy Driver Installer (`SDI_x64_R2611`) database under canonical `Data/SdiIndexes/` with SHA-256 `index_manifest.json` for zero-network first-launch scanning, selective on-demand `DP_*.7z` downloads via isolated MonoTorrent with interior + boundary SHA-1 piece verification, SHA-256-pinned Public Domain `7zr.exe` native extraction, Windows `WinVerifyTrust` + `CryptCAT` per-file signature verification, pre-install OEM backups, post-reboot `RestartPending → Installed` history reconciliation, 24-hour throttled index update checks, Google Drive fast index mirror support, and Cache Management.

---

## [1.3.0-beta] — 2026-12-20 (Public Beta)

### Added
- **System Tray Live Monitor**: Close-to-tray (default ON), normal taskbar minimize (default OFF), double-click restore, single-instance activation restore, native Win32 `Shell_NotifyIconW` icon with Explorer restart recovery (`TaskbarCreated`), optional live sensor icon modes (`AppLogo`, `CpuTemperature`, `GpuTemperature`, `CpuUtilization`, `RamUtilization` with `N/A` fallback), live tooltip (`<= 127` chars), Quick Hardware Overview flyout (`TrayOverviewFlyoutWindow`), EN/BN right-click context menu with Emergency Stop during active workloads, automatic 5s background refresh while hidden in tray, and opt-in Standard Mode HKCU Windows startup.
- **Storage Health History (`Storage > Health History`)**: Stable physical-drive identity independent of drive letters, SQLite schema v2 migration (`storage_health_history`, `blackbox_checkpoints`, `crash_incidents`), change-based SMART recording reusing cached telemetry, historical drive temperature chart, time-range filtering (`24h / 7d / 30d / 90d / 1y`), and expandable Previous vs. Current SMART comparison table.
- **Hardware Failure Early Warning**: Explainable delta-based rule engine differentiating new media degradation from unchanged historical errors, cable CRC errors, thermal throttling, WHEA/ECC errors, and laptop battery degradation, with deduplication, cooldown, Acknowledge, Snooze 4h, Clear Resolved, and compact Dashboard summary strip.
- **PC Black Box & Crash Analyzer (`Diagnostics > Crash Analyzer`)**: Bounded rolling RAM flight recorder (`5 / 10 / 15 / 30 min`, default `10 min`) with safe checkpointing (RAM-only fallback on unhealthy drives), interrupted-session checkpoint recovery, read-only native `wevtapi.dll` Windows Event Log & Minidump correlator, pre-incident thermal chart, and sanitized incident JSON export.
- **Used PC & Laptop Inspection (`Diagnostics > PC Inspection`)**: Read-only Quick & Detailed modes, Windows Activation / TPM / UEFI Secure Boot probe, interactive Display Pixel Test, focused-window Keyboard Test (zero global hooks), interactive Mouse click/scroll test, synthesized Left/Right stereo speaker test, native Win32 live Microphone RMS level meter, native Win32 local Webcam preview, live `WM_DEVICECHANGE` USB arrival/removal test, and offline Unicode A4 PDF (English & Bengali complex-script shaping via `Nirmala UI`), HTML, JSON, and CSV privacy-redacted reports.
- **Sanitized Error Dialog**: Collapsible sanitized technical details dialog (`SanitizedErrorDialogWindow` + `SensitiveTextSanitizer`) scrubbing local user paths, usernames, hostnames, tokens, and serial numbers.

### Changed & Refined
- Rewrote `README.md` in concise open-source utility documentation style; removed promotional wording (`Bottleneck Analyzer` title, `AccessPanel.Intro`); refined `SplashWindow` to native Windows 11 geometry; added `40+` new EN/BN localization keys.
- Enabled single-file compression on `SystemPulsePro-Setup` (`EnableCompressionInSingleFile=true`) to reduce installer overhead while preserving all runtime components.

### Verified
- **195 / 195 CI-safe automated tests passing** (`0` warnings, `0` errors across all 7 projects Debug & Release in a fresh isolated worktree; `0` vulnerable NuGet packages).
- **Stability Validation**: 49-minute automated 4-phase passive soak (`0.13%` Foreground / `0.05%` Minimized / `0.02%` TrayHidden avg CPU, `125.2 -> 115.4 MB` private memory, `0` hidden chart frames, `0` errors; host restarted at min 49) plus **developer-reported successful 60-minute manual stability test**.

---

## [1.2.2-beta] — 2026-12-20 (Public Beta Release Candidate)

### Added
- **Secure In-App Application Updater (`SystemPulsePro.Updater`)**: GitHub Releases API integration (`Stable` and `Beta` channels), SemVer comparison, HTTPS enforcement, SHA-256 verification, cryptographically signed manifest checks, Authenticode trust verification (unsigned production packages remain blocked from automatic installation), atomic portable swap + rollback, and offline/timeout/rate-limit handling.
- **Native Window Management & Async Shutdown Lifecycle**: Added `WindowPlacementService`, `WindowBoundsValidator` (7 simulated viewports × 5 DPI scales, off-screen & disconnected-monitor recovery), and `WindowShutdownCoordinator` (thread-safe, idempotent async shutdown state machine eliminating WPF UI-thread `Closing` deadlocks).
- **Code Signing Readiness & Supply-Chain Compliance**: Added `.github/workflows/release-sign.yml` and `scripts/sign-release.ps1` (SHA-256 Authenticode + RFC 3161 timestamping; currently `Pending Developer Certificate`), pinned `actions/setup-dotnet` to 40-char SHA across both workflows, and generated machine-readable CycloneDX 1.5 SBOM (`docs/compliance/SBOM_v1.2.2.cdx.json`, 27 shipped components).

### Fixed & Hardened
- **Hardware Safety (`AUD-001`, `002`, `008`, `009`, `010`)**: Fail-closed physical-disk benchmark blocking via `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS`; 6s/8s stale-telemetry abort; strict multi-GPU adapter matching; `Win32JobObject` hard termination; bounded 16 KiB async `stderr` drain; mutual exclusion between Disk Benchmark and intensive tools.
- **Sensor & Benchmark Accuracy (`AUD-011`–`016`, `027`, `028`, `030`)**: Separated confirmed hardware PROCHOT from thermal heuristics; verified canonical WDK PCIe PIDs (`9,10,11,12`); enforced zero fabricated HDD health percentages; ring-buffered D3D11 GPU timestamp queries + 0.1% Low / P99.9; dedicated OS-thread memory benchmark with median/CV% & total-buffer cap; excluded D3D Shared Memory from dedicated VRAM; fixed SMBIOS Type `29` (`LPDDR3`) / `30` (`LPDDR4`); scoped Event Log XPath by official Providers & excluded USB/Removable drives from PC age; fixed WHEA XPath `InvariantCulture` formatting across non-US locales.
- **Installer & Security (`AUD-004`–`007`, `021`–`024`, `033`, `036`, `037`)**: Manifest-bounded install/uninstall, protected Windows root & non-empty third-party directory guards, removed unqualified `cmd.exe` cleanup, Finish-only launch gating (`SetupCompletionController`), `DefaultDllImportSearchPaths(System32)`, SHA-256 pinned `smartctl.exe`, greedy privacy redaction + 256 KiB rotating `error.log`, CSV/TSV formula neutralization, exact `Uri.Host` URL allowlist, and 64-bit NVMe IOCTL payload bounds.
- **WCAG AA Contrast & Accessibility (`AUD-020`, `031`, `032`)**: Dark/Light theme contrast tokens `>= 4.5:1`, visible keyboard focus indicators, `DataGridEnhancements` `<Run>` ContentElement fix, locked PDH `Dispose()`.

### Verified
- **166 / 166 CI-safe automated tests passing** (`0` warnings, `0` errors across all 7 projects Debug & Release).
- **Uninterrupted 30-Minute Passive Monitoring Soak**: `0.10%` active avg CPU (`0.07%` minimized), `+4.2 MB` private memory (`+0.3 MB` managed heap), `-2` OS handles (`901 -> 899`), `68.6 ms` avg poll latency, `0.09 ms` avg UI ping, `+40 KB` SQLite DB (`WAL = 0 B`), `115 ms` graceful shutdown (`EXIT = 0`), `0` orphans, `0` errors.

---

## [1.2.1] — 2026-12-09 (Development Branch — Quality, Accuracy, Stability & Native Windows UI Refinement)

### Refined & Standardized
- **Native Windows 11 Visual Design System**: Refined `ThemeTokens.Dark.xaml`, `ThemeTokens.Light.xaml`, and `Controls.xaml` with restrained neutral surfaces, `1px` hairline borders, `6px`/`4px` corners, `Segoe UI Variable` + `Nirmala UI` Bengali font stack, **tabular numerals** (`Typography.NumeralAlignment="Tabular"`) on all live metrics, and fixed Dark-Mode `Expander` header foreground contrast globally.
- **Concise Technical Writing (EN & BN)**: Tightened labels and status messages across both languages with 100% key parity (`SSD & NVMe`, `HDD & SMART`, `Partition Layout`, `Advanced Hardware Access`, `SMART: Passed`, separate `TEMPERATURE` and `LIVE I/O`).
- **9-Root Collapsible Tree Navigation (All 27 Modules Preserved)**: Reorganized into `Overview`, `Hardware` (6), `Storage` (3), `Performance` (4), `Diagnostics` (6), `System and Power` (2), `History, Alerts and Reports` (3), `Settings`, and `About`.

### Added
- **Lightweight Native WPF Visualizations**: Upgraded `LiveChartControl` and `SparklineControl` with hidden-tab/minimized-window render throttling, clean `null`-gap breaks, adjustable live window (`30/60/90` samples), and `ChartEventMarker` throttling/error overlays; created `CompactBarChartControl` for CPU per-core load & effective/reported clocks, Memory physical/virtual distribution, Disk Benchmark throughput & latency comparisons, and recorded Daily Energy bars; added live GPU Load+VRAM/Temp charts, Motherboard Thermal & Fan RPM charts, and unified live Workload & Thermal charts with elapsed timer & error counters across all 7 diagnostic tools.
- **Audit & Compliance Documentation**: Added `RELEASE_NOTES_v1.2.1.md`, `FUNCTIONAL_VALIDATION_v1.2.1.md`, `PERFORMANCE_AUDIT_v1.2.1.md`, `HARDWARE_COMPATIBILITY_MATRIX.md`, and `SBOM_v1.2.1.json`.

### Fixed & Optimized
- **Storage Accuracy**: `CrystalDiskInfoSmartEvaluator` and `DriveDisplayRow` strictly refuse to fabricate or carry over health percentages for mechanical HDDs; SSD rated endurance % now includes a clear tooltip distinguishing NAND wear telemetry from complete physical failure prediction.
- **Benchmark Accuracy**: Added barrier-synchronized warmups to CPU Brotli compression & SHA-256/AES-GCM crypto stages; refactored `MemoryBenchmarkEngine` sequential Read/Write/Copy to persistent barrier-synchronized worker threads with 2 warmup passes and median-of-5 timed windows to eliminate ThreadPool variance; added **P50 (Median)** & **P95** frame-time percentiles plus explicit **Dedicated** vs **Shared** GPU memory reporting in `GpuDirect3D11Engine`.
- **Diagnostic Safety & Lifecycle**: `App.OnExit` and `TelemetryCoordinator.HandlePowerModeChange(isSuspended: true)` now immediately trigger `ISafetySupervisor.RequestEmergencyStop` to terminate active worker processes cleanly on exit or sleep/suspend; updated user-mode RAM testing disclosures so they never guarantee zero paging or zero hardware risk.
- **Measured Performance Gains**: Throttled slow-changing LHM `Network`/`Memory` updates (5 s), cached network fallback (15 s), cached `ComputerAgeAndUsageInfo` (60 s), throttled SCM PawnIO checks (30 s) & WMI battery queries (5 s), and skipped minimized/hidden UI updates (`InitMs`: `3156 -> 2971 ms`, warm `AvgPollMs`: `190.0 -> 86.7 ms`, soak `AvgPollMs`: `71.5 -> 67.1 ms`, total CPU `-7.5%`, private memory delta `-3.4 MB`).

### Testing
- Preserved all `101` existing tests and added `8` new `v1.2.1` regression & repeatability tests (`V121QualityAndAccuracyTests`) for **`109 / 109` passing tests** (`102` CI-safe + `7` PhysicalHardware), `0` warnings, `0` errors, `0` vulnerable NuGet packages.

---

## [1.2.0] — 2026-12-09 (Development Branch — Advanced Performance & Stability Suite)

### Added
- **10 Native Advanced Performance, Stability & Analysis Modules** (expanding SystemPulse Pro from `17` to **`27` modules**, organized inside one clean collapsible **`Performance & Diagnostics`** navigation group while preserving all 17 existing modules):
  1. **CPU Benchmark**: Deterministic Single-Core & Multi-Core Integer, FP64, SIMD (`AVX2+FMA3`/`SSE2` auto-detected), lossless Brotli compression/decompression, SHA-256 & AES-256-GCM cryptography, scaling efficiency, and documented `SP-CPU v1` composite scoring (zero fabricated third-party score claims).
  2. **Memory Benchmark** (`microsoft/X-Mem` + `ssvb/tinymembench` MIT adaptations): 64-byte aligned AVX2/SSE2 Sequential Read/Write/Copy (`GB/s`), Sattolo single-cycle pointer-chasing Random Latency (`ns`), `32 KiB`–`256 MiB` Cache-to-RAM working-set sweep, multi-thread scaling, and optional NUMA node pinning.
  3. **GPU Benchmark** (Original MIT Direct3D 11 + DirectCompute 5.0 HLSL via `Vortice.Windows` v3.8.3): Hardware-accelerated offscreen 3D shader & procedural texture rendering (`Avg FPS`, `1% Low FPS`, `Avg/P99 Frame Time`), DirectCompute FP32 FMA (`GFLOP/s`), and device-local VRAM bandwidth (`GB/s`) across NVIDIA, AMD, and Intel GPUs.
  4. **CPU Stress Test**: Quick/Standard/Custom profiles, Int/FP64/SSE2/AVX2+FMA3/Mixed workloads, configurable threads & duty-cycle intensity, deterministic golden-checksum error detection, native `wevtapi.dll` WHEA Event Log correlation, and strict Standard-Mode missing-thermal-sensor safety gating.
  5. **GPU Stress Test** (`wilicc/gpu-burn` BSD-2-Clause adaptation ported to vendor-neutral HLSL): Tiled 1024×1024 FP32 SGEMM + atomic epsilon error-comparison stability testing with DXGI `DEVICE_REMOVED`/TDR detection and live thermal cutoffs.
  6. **RAM Integrity Tester**: Multi-threaded unmanaged memory pattern verifier (Walking 1s, Walking 0s, Alternating, Address-Dependent, Deterministic Seeded PRNG, Moving Inversions) with strict `>= 25%` / `>= 2 GiB` OS free-memory headroom reservation (preventing OS paging onto unhealthy disks) and guaranteed `NativeMemory.AlignedFree` cleanup.
  7. **VRAM Integrity Tester** (`GpuZelenograd/memtest_vulkan` zlib adaptation ported to HLSL): Reversed-write/rotated-read GPU compute memory verification plus Walking 1s/0s, Alternating & Seeded PRNG patterns, atomic byte-offset & XOR bitmask reporting, and strict desktop VRAM reservation (`<= 70%` and `>= 512 MiB` free).
  8. **Thermal Throttling Detector**: Separates Confirmed Hardware indicators (`PROCHOT`, `PPT`/`TDC`/`EDC`, NVML thermal/power caps) from Suspected Telemetry inferences, enforces strict idle downclocking protection (`< 40%` CPU / `< 35%` GPU), and records a session throttling event timeline.
  9. **Intelligent Bottleneck Analyzer**: Rolling multi-window telemetry evaluator combining per-core CPU load, GPU load, VRAM pressure, RAM pressure, read-only Windows `pdh.dll` PhysicalDisk queue depth/latency/throughput, and throttling flags to produce evidence-based classifications (`Insufficient Evidence`, `Balanced`, `CPU-Limited`, `GPU-Limited`, `RAM Capacity`, `VRAM Capacity`, `Storage I/O`, `Thermal`, `Power`, `Mixed`) with **zero fabricated bottleneck percentages**.
  10. **Advanced Hardware Topology Explorer** (`open-mpi/hwloc` BSD-3-Clause `topology-windows.c` adaptation): Interactive hierarchical TreeView + property inspector displaying CPU packages/sockets, physical/logical cores, P/E `EfficiencyClass`, SMT, L1/L2/L3 caches, NUMA nodes, Processor Groups, runtime ISA extensions, SMBIOS memory DIMMs/ECC, CfgMgr32 PCIe Root Complex/Bridge/Endpoint negotiated vs max link speeds, and USB controller trees.
- **Unified Safety Supervisor & Isolated Worker Architecture (`SystemPulsePro.Worker.exe`)**: All intensive workloads execute out-of-process inside a Windows **Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`)** with parent watchdog heartbeat, strict mutual exclusion, live thermal/WHEA/TDR/error emergency abort, immediate Stop button, and zero UI blocking.
- **Unified SQLite Diagnostic History & Privacy-Redacted Exports**: Added `diagnostic_runs` persistence table, previous-run comparison deltas, and privacy-redacted **HTML, CSV, and JSON** exports across all new tools.
- **Compliance & Transparency Deliverables**: Added `THIRD_PARTY_NOTICES.md`, `docs/UPSTREAM_INTEGRATION_v1.2.0.md`, and `SBOM_v1.2.0.json` documenting every audited, integrated, and license-excluded upstream repository (`prime95`, `stress-ng`, `memtester`, `memtest86plus`, `clpeak`, and `CoreMark®` trademark boundaries).

### Testing
- Preserved all `91` existing regression tests and added `10` new `v1.2.0` automated tests (`V120AdvancedSuiteTests`) for **`101 / 101` passing tests** (`95` CI-safe + `6` PhysicalHardware), `0` warnings, `0` errors, `0` vulnerable NuGet packages.

---

## [1.1.3] — 2026-12-09 (Development Branch — Stability, Upstream Storage Integration & Progressive Disclosure UX)

### Added
- **CrystalDiskInfo `v9.9.5` Upstream-Equivalent Diagnostics (Clean-Room C#, MIT Reference)**: Added native Windows read-only `IOCTL_STORAGE_QUERY_PROPERTY` NVMe SMART Log (`LID=0x02`) & Identify Controller (`CNS=0x01`) probing (`NvmeSmartLogParser`, `CrystalDiskStorageProbeService`), native `CfgMgr32` + `SetupAPI DEVPKEY_PciDevice_*` PCIe transfer mode detection (`PCIe 4.0 x4 | PCIe 4.0 x4`), and `CrystalDiskInfoSmartEvaluator` (`CheckDiskStatus` `Good`/`Caution`/`Bad`/`Unknown`, vendor SSD schemas, sentinel filtering, and legacy ATA POH unit normalization).
- **CrystalDiskMark `v9.0.3` Methodology & Microsoft DiskSpd `v2.3` Compatibility**: Added official `CrystalDiskMarkDefault`, `CrystalDiskMarkNvme`, and `CrystalDiskMarkRealWorld` presets, individual single-workload mode (`SEQ1M`, `SEQ128K`, `RND4K`, `CustomSingle` with configurable Block Size, Queue Depth `Q`, and Threads `T`), DiskSpd `v2.3` `<Results><TimeSpan>` XML parsing, NTFS compression disablement (`FSCTL_SET_COMPRESSION`), decimal `MB/s` vs binary `MiB/s` toggle, peak-score/min-latency multi-pass aggregation, and an upgraded built-in unbuffered async overlapped I/O engine (`FILE_FLAG_NO_BUFFERING`).
- **Strict Read-Only Benchmark Disclosure & Zero-Write Consent Gate**: Read-Only Mode never silently creates or writes a scratch file; users either browse an existing readable file (`>= 32 MiB`) for strictly 0-byte-write testing or explicitly grant one-time temporary scratch consent. Unhealthy drives remain hard-blocked even in Read-Only Mode.
- **Unified 3-Level Information Architecture & Progressive Disclosure Across All 17 Modules**: Organized every module into **Level 1 (Summary & always-visible critical warnings)**, **Level 2 (Details via persisted internal tabs & compact Key-Value tables)**, and **Level 3 (Searchable, sortable, right-click copyable technical tables & collapsed-by-default advanced expanders)** with `UiStateService` tab/expander persistence, universal `DataGridEnhancements` context menus (`Copy Cell`, `Copy Row`, `Copy Full Table (TSV)`) and scroll-wheel forwarding, exact IEC (`KiB`/`MiB`/`GiB`/`TiB`) vs SI (`KB`/`MB`/`GB`/`TB`) unit handling, and privacy-masked UI serial numbers with one-click Reveal/Copy.

### Changed & Redesigned
- **Single Centralized Advanced Hardware Access Workflow**: Removed all redundant and conflicting Advanced Mode activation paths (broken left-sidebar duplicate button, `MainWindowViewModel.RequestElevationCommand`, all 5 competing activation/installer buttons in **Sensor Diagnostics**, and the misleading `PreferredAccessMode` dropdown in **Settings**). **Hardware Access Panel** (`AdvancedHardwareAccessPanel`) is now the single primary activation point using `AdvancedHardwareAccessViewModel` as the single source of truth, always reopenable via the header pill (with clickable chevron cue), Settings, or Sensor Diagnostics without duplicate buttons.
- **Collapsible Tree Navigation (`MainWindow`)**: Replaced the flat 17-item sidebar with a clean two-level collapsible tree (`Overview`, `Hardware`, `Storage`, `System`, `Analytics`, `Settings`, `About`) preserving all 17 modules with persistent expanded categories, automatic parent expansion, keyboard navigation, and EN/BN + Dark/Light support.
- **Restrained Visual Craft**: Removed decorative page-transition slide/fade animations and oversized gaming-style radial gauges in favor of crisp, restrained summary bars, compact Key-Value tables, and clean `TabControl`/`Expander`/`ScrollBar` templates.

### Fixed
- **Sustained Memory Growth & COM/Thread-Safety Hardening**: Fixed native WMI `ManagementObjectCollection` disposal leaks across 4 infrastructure services, cached `DiskPartitionService` (`5m`) and `smartctl --scan` (`10m`), cached frozen chart `Pen`/`Brush` allocations, capped SQLite page cache (`2 MiB`) + shutdown WAL truncate checkpoint, and serialized `AdvancedHardwareAccessViewModel.RefreshFromCurrentState` onto the WPF Dispatcher to eliminate cross-thread `ObservableCollection` races (verified `-0.3 MB` private memory delta over 25-poll live soak, `0` lingering `smartctl` processes).
- **Benchmark `ThoroughReadOnly` & DiskSpd v2.3 Fixes**: Enforced read-only execution on `ThoroughReadOnly`, fixed `DiskSpdXmlParser` to skip `<Profile><TimeSpans><TimeSpan>` emitted by DiskSpd v2.3, and removed per-I/O `WriteThrough` FUA from unbuffered async writes to align with CrystalDiskMark `-S`.
- **Health Score, Fahrenheit Charts, Tariff Sync, Alert Isolation & Privacy Fixes**: Tightened `HealthScoreCalculator` against unsupported-evidence scores; bound dynamic °C/°F Y-axes and multi-day date labels; isolated unsaved `AlertRule` edits with validation; redacted `Environment.MachineName` in diagnostic export filenames; honored `AvoidWakingIdleHdds` inside `LibreHardwareMonitorService.UpdateVisitor`.

### Testing & Documentation
- Expanded automated coverage from `68` to **`91` tests** (`86` CI-safe + `5` physical-hardware integration checks across `V113AuditAndUiTests`, `CrystalDiskUpstreamIntegrationTests`, and `InformationArchitectureAndUxTests`, `0` warnings, `0` errors).
- Updated `THIRD_PARTY_LICENSES.txt` & **About** notices with CrystalDiskInfo `v9.9.5` (MIT), CrystalDiskMark `v9.0.3` (MIT), exact NuGet package versions (`0` CVEs), and Microsoft DiskSpd binary non-redistribution disclosure.
- Created [**Upstream Comparison & Validation Report**](docs/UPSTREAM_COMPARISON_v1.1.3.md) alongside [**Functional Audit Matrix**](docs/FUNCTIONAL_AUDIT_MATRIX_v1.1.3.md), refreshed privacy-audited screenshots in `docs/images/`, and built verified local `v1.1.3` Installer & Portable packages with `SHA256SUMS-1.1.3.txt`.

---

## [1.1.2-beta] — 2026-12-08 (Initial Public Beta)

### Added
- **First-Run Non-Blocking Right-Side Advanced Hardware Access Panel**: Appears automatically after the main Dashboard loads in Standard Mode without blocking navigation or triggering UAC automatically; dynamically evaluates 7 Administrator-Access capabilities and 6 Standard-Access capabilities for the current PC.
- **Privacy & Data Safety Notice**: Clear read-only safety disclosures plus transparent caveat that elevated software and kernel drivers cannot be guaranteed to carry zero risk.
- **Seamless Integrated PawnIO Driver Setup Workflow**: When PawnIO is missing and the user selects **Enable Advanced Mode**, dynamically checks OS architecture compatibility, presents an in-app explicit approval card (no raw popup boxes), downloads & verifies official signed PawnIO (`SHA-256` + native Windows `WinVerifyTrust` Authenticode) with live in-app progress, performs silent background installation (`-install -silent`) via a single standard Windows UAC handoff (`--install-pawnio`), verifies `\\.\PawnIO` accessibility, re-initializes `LibreHardwareMonitor` handles (`ReinitializeHardwareAsync`), and activates **Advanced Mode Active**.
- **Persistent Compact Header Permission Status Indicators**: 6 real-time header status states (`Standard Mode`, `Advanced Mode Active`, `Administrator Access Required`, `Optional Driver Missing`, `Partial Hardware Access`, `Driver Blocked or Unavailable`) with localized tooltips; suppresses promotional upgrade prompts when Advanced Mode is active and functioning.
- **Reopen & Persistence Controls**: `SuppressAdvancedAccessPrompt` persistence for **Don't Show Again**, session-only dismissal for **Continue in Standard Mode**, and reopen buttons in **Settings** and **Sensor Diagnostics**.
- **Official Developer Profile Card & Branding**: Dedicated Developer Profile card on **About & Licensing** with typographic monogram emblem, **Copy Email**, privacy-safe **Contact Developer** (`mailto:` without transmitting hardware or personal data), clear UIU academic affiliation distinction, compact Splash branding, report branding footers, and Installer publisher metadata.
- **Open-Source GitHub Infrastructure**: Added `CONTRIBUTING.md`, `SECURITY.md`, `CODE_OF_CONDUCT.md`, `CHANGELOG.md`, GitHub Issue & PR templates, Windows CI workflow (`.github/workflows/ci-windows.yml`) separating `Category=PhysicalHardware` tests from CI-safe unit/simulated tests, SVG brand logo, and curated privacy-audited screenshots.
- **Expanded Regression Suite**: Added 11 new regression tests (`FirstRunAccessAndProfileTests`) bringing total automated coverage to **68 tests** (`64` CI-safe unit/simulated tests + `4` physical-hardware integration checks).

### Security
- **TOCTOU & Temp-File Substitution Hardening**: Elevated PawnIO execution rejects UNC paths, relative paths, device namespaces, and symlinks/reparse points (`IsSafeLocalInstallerPath`), copies the verified binary into an atomically created **Administrator+SYSTEM-only ACL** staging folder under `%ProgramData%\SystemPulsePro\VerifiedDriverStaging\`, re-verifies pinned `SHA-256` + `WinVerifyTrust` Authenticode on the protected copy before execution, and cleans up deterministically.
- **Complete License & Privacy Hygiene**: Updated `THIRD_PARTY_LICENSES.txt` and `tools/smartmontools/SOURCE_OFFER.txt` for all transitive dependencies and GPLv2 Section 3 compliance; verified `0` vulnerable NuGet packages, `0` `.pdb` files, and `0` personal path leaks in release packages.

---

## [1.1.1] — 2026-12-08 (Pre-Public Readiness Release)

### Fixed & Hardened
- Fixed false `Peak: 86.0 °C` thermal alerts caused by static NVMe firmware threshold sensors (`Warning Temperature` / `Critical Temperature`) via `IsNonLiveTemperatureSensor`.
- Aggregated AMD Ryzen per-core SMU power sub-rails into `CpuMetrics.CorePowerWatts` without double counting.
- Refined motherboard SuperIO rail classification (`+3.3V` priority, `Standby Rail`, honest generic ADC labeling).
- Added **SMART Unhealthy-Drive Benchmark Protection** (`DriveBenchmarkSafetyPolicy`) enabled by default across UI and benchmark engine.
- Hardened `InstallerEngine` with canonical Zip-Slip defense, staged license/binary verification, and atomic upgrade auto-rollback.
- Expanded full English (`en`) and Bengali (`bn`) localization across all 17 views and fixed stale header indicator text.
- Eliminated `.pdb` files and local build paths via deterministic builds and `<PathMap>`.

---

## [1.1.0] — 2026-12-08 (Internal Release)

### Added
- Advanced Hardware Mode with 5-state PawnIO lifecycle probing, HVCI & Secure Boot posture checks, and elevated restart handoff (`--wait-for-pid`, `--page`).
- Native `nvml.dll` GPU telemetry enrichment (power limits, PCIe gen/width, throttling reasons).
- Timestamp-aware trapezoidal Wh/kWh energy integration (skipping sleep/hibernate gaps), daily SQLite energy history, and BDT (`৳`) / multi-currency electricity costing.
- Decoupled `SystemPulsePro.Core` to platform-agnostic `net10.0`, added universal chassis/UPS/SAS/USB SAT compatibility, Privacy Redaction by default, English/Bengali localization, and Module 17 (`About & Licensing`).

---

## [1.0.0] — 2026-12-08 (Initial Internal Milestone)

### Added
- Initial 16-module WPF MVVM hardware monitoring desktop application (`Dashboard`, `CPU`, `GPU`, `RAM`, `SSD/NVMe`, `HDD/SMART`, `Benchmark`, `Power`, `Temps & Fans`, `Battery`, `Hardware Info`, `Sensor Diagnostics`, `History Graphs`, `Alerts`, `Export`, `Settings`).
- Bundled unmodified Smartmontools 7.5 (`smartctl.exe`), read-only GPT/MBR partition map control, evidence-based Computer Age estimation, SQLite WAL telemetry history, and per-user Windows Installer & Portable ZIP packaging.
