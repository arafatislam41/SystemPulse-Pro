# SystemPulse Pro v1.2.1 — Defensive Security, Privilege & Privacy Audit

## 1. Verified Security Controls (Confirmed Sound)
- **Standard-User Startup (`asInvoker`) & Single Centralized Elevation Workflow:** `app.manifest:8` uses `asInvoker`; zero automatic UAC; verified zero duplicate activation buttons across Header, Dashboard, Settings, and Sensor Diagnostics (`AdvancedHardwareAccessPanel.xaml:152,390` are the sole triggers).
- **SQL Injection & Deserialization:** 100% parameterized `$param` queries in `SqliteHistoryRepository.cs`; `System.Text.Json` only; `XDocument.Parse` uses `XmlResolver = null` by default.
- **HTML XSS Defense:** Every interpolated string in `ReportExporters.cs` (`BuildHtml` & `ExportDiagnosticRunHtmlAsync`) passes through `WebUtility.HtmlEncode`.
- **Zip-Slip Defense:** `InstallerEngine.ExtractArchiveSafely` (`:329-374`) enforces `Path.IsPathRooted` + canonical `Path.GetFullPath` with trailing directory separator.
- **Offline & Zero Telemetry Guarantee:** Only 3 opt-in user-initiated outbound/URI operations exist across the entire codebase:
  1. `HttpClient.GetAsync` (`SystemPrivilegeService.cs:439,787-850`) -> pinned `PawnIO_setup.exe` v2.2.0 on GitHub Releases (only after explicit user driver approval; 25 MiB cap; hardcoded SHA-256).
  2. `Process.Start(UseShellExecute=true)` -> `https://github.com/smartmontools/smartmontools/releases` (only after clicking Official Site + `MessageBox.YesNo`).
  3. `Process.Start(UseShellExecute=true)` -> `mailto:iamarafatislam41@gmail.com?subject=SystemPulse%20Pro%20v1.2.1` (only on Contact Developer click; `IsSafeMailtoUri` blocks `attach`/`body=`).
- **Secrets & Git Hygiene:** Zero hardcoded credentials, tokens, API keys, or personal `C:\Users\...` paths in any tracked source/config file. `.github/workflows/ci-windows.yml:10-11` enforces `permissions: contents: read`.

---

## 2. Confirmed Security & Privacy Findings (CWE-Mapped)

### [AUD-003 | HIGH | CWE-367, CWE-59, CWE-732] TOCTOU & `%ProgramData%` Ancestor Junction/Rename Hijack in Elevated PawnIO Staging
- **Location:** `src/SystemPulsePro.Infrastructure/System/SystemPrivilegeService.cs:498-514, 681-683, 889-935, 970-1000`
- **Reachable Evidence:**
  - Host `icacls C:\ProgramData` verified `BUILTIN\Users:(CI)(WD,AD,WEA,WA)` + `CREATOR OWNER:(OI)(CI)(IO)(F)`. Any standard user can pre-create and own `C:\ProgramData\SystemPulsePro` and plant a junction at `VerifiedDriverStaging`.
  - `IsSafeLocalInstallerPath` checks `FileAttributes.ReparsePoint` only on the leaf file and immediate `stage_<guid>` parent — never on ancestor directories (`VerifiedDriverStaging`, `SystemPulsePro`).
  - `VerifyPawnIoPackage` opens, hashes, and **closes** `File.OpenRead`, and `WinVerifyTrust` reopens by path. Zero handles remain locked between verification (`:900`) and `Process.Start` (`:933`), allowing atomic directory rename/swap to run an arbitrary executable as Administrator (and elevated deletion in `finally` at `:960`).
  - Non-elevated Branch B and dead `TryLaunchApprovedInstaller` also verify an unlocked `%TEMP%` file before waiting across the UAC prompt.
- **Remediation:** Verify Administrator/SYSTEM ownership and zero reparse points on every ancestor directory; open staged file with `FileShare.Read`, compute SHA-256 on that open handle, pass `hFile` to `WinVerifyTrust`, and keep the handle open across `Process.Start`; remove unlocked `%TEMP%` branch.

### [AUD-004 | HIGH | CWE-459, CWE-706] Destructive Wipe of Unrelated User Files on Custom Install & Uninstall + Junction Traversal
- **Location:** `installer/SystemPulsePro.Setup/InstallerEngine.cs:219-245, 325, 403-405, 437-469`
- **Reachable Evidence:** Selecting a shared existing folder (`D:\Tools`, `Documents`, etc.) moves the entire folder to backup and deletes it recursively on commit (`:234,325`). `UninstallAsync` deletes all files recursively across NTFS junctions without an install manifest or sensitive-root blocklist (`:440-469`).
- **Remediation:** Require an empty dir or existing SystemPulse Pro install marker (else append `\SystemPulsePro`), block OS/profile roots, write a JSON file manifest, and uninstall strictly manifest-owned files skipping `FileAttributes.ReparsePoint`.

### [AUD-005 | HIGH | CWE-427] Missing `[DefaultDllImportSearchPaths(System32)]` Across All Projects + User-Writable Install Dir
- **Location:** `NvmlNativeApi.cs:33-82`, `SystemPrivilegeService.cs:1060-1100`, `Win32NativeApi.cs:58-95`, `WheaEventMonitorService.cs:65-74`, `CrystalDiskStorageProbeService.cs:553-570`, `WindowsHardwareTopologyService.cs:968-978`, `BottleneckAnalyzerService.cs:332-345`, `InstallerEngine.cs:35-36`
- **Reachable Evidence:** Verified against host `HKLM:\...\KnownDLLs`: `nvml.dll`, `wintrust.dll`, `crypt32.dll`, `powrprof.dll`, `wevtapi.dll`, `cfgmgr32.dll`, and `pdh.dll` are **NOT** KnownDLLs. `nvml.dll` loads unconditionally on every startup. Because the app installs into user-writable `%LOCALAPPDATA%\Programs\SystemPulsePro` and supports UAC elevation, planting a rogue `nvml.dll` or `wintrust.dll` yields High-IL Admin execution (and bypasses `WinVerifyTrust`).
- **Remediation:** Add `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` to all 4 assemblies and load `nvml.dll` via `DllImportSearchPath.System32` + Admin-ACL `%ProgramFiles%\NVIDIA Corporation\NVSMI` fallback only.

### [AUD-006 | HIGH | CWE-426, CWE-427, CWE-494] Unverified Execution of Configured/Discovered Binaries Under Elevation
- **Location:** `DiskSpdBenchmarkService.cs:23-47,278-292`, `SmartCtlDiagnosticsService.cs:45-69,770-783`, `SafetySupervisorService.cs:503-547`
- **Reachable Evidence:**
  - Host `icacls C:\` confirmed `Authenticated Users:(AD)` allows any standard user to create `C:\Tools\DiskSpd\amd64\diskspd.exe`, which `DiskSpdBenchmarkService.cs:38` executes under Admin privileges in Advanced Mode.
  - `settings.json` paths (`SmartCtlExecutablePath`, `DiskSpdExecutablePath`) accept arbitrary EXEs, `.bat`/`.cmd`, UNC shares, and symlinks (`smartctl` runs automatically on every elevated startup).
  - Bundled `smartctl.exe` (`B5DB94E5...`) and `SystemPulsePro.Worker.exe` have zero hash checks, and 4 `..\..\..\..\SystemPulsePro.Worker\...` dev traversal paths compile into Release builds.
- **Remediation:** Pin bundled `smartctl.exe` SHA-256; remove `C:\Tools\DiskSpd` and untrusted `%PATH%` when elevated; enforce local/non-reparse/exact-filename/Admin-ACL/Authenticode checks on custom tool paths; `#if DEBUG`-gate dev worker fallbacks and verify `Worker.exe` path/integrity.

### [AUD-007 | HIGH | CWE-359, CWE-200] Broken `ReportPrivacyRedactor` Regex Leaks `username[1..]` + Unredacted Export Fields
- **Location:** `src/SystemPulsePro.Core/Export/ReportPrivacyRedactor.cs:17,48-55`, `ReportExporters.cs:109,139-141,437-459,517-643`, `SmartCtlDiagnosticsService.cs:132`
- **Reachable Evidence:** Lazy `+?` regex `([A-Za-z]):\\Users\\[^\\/\s""']+?` matches only 1 character (`C:\Users\AliceDeveloper\...` -> `C:\Users\[REDACTED]liceDeveloper\...`), defeating the fallback `Environment.UserName` replacement and leaking `username[1..]` across every "redacted" HTML, CSV, TXT, and JSON export. Benchmarks, alerts, and diagnostic suite `ParametersSummary`/`CompletionReason`/`Metrics` are also unredacted.
- **Remediation:** Switch regex to greedy `@"([A-Za-z]):\\Users\\[^\\/""'\r\n<>|]+"`; redact benchmarks, alerts, and all suite fields; honor `MaskSerialNumbersInUi` in `smartctl` self-test preview.

### [AUD-021 | MEDIUM | CWE-250] Elevated Process Inheritance on Installer Launch & External `UseShellExecute`
- **Location:** `SetupWindow.xaml.cs:129-140`, `SystemToolViewModels.cs:992`, `SystemPrivilegeService.cs:578,598`
- **Remediation:** Trigger app launch strictly on explicit `Finish` click with checked `Launch SystemPulse Pro` box, and de-elevate launched processes when running elevated (Explorer shell COM `IShellDispatch2` / medium-IL token).

### [AUD-022 | MEDIUM | CWE-78, CWE-426] Unqualified `cmd.exe` & `%ENVVAR%` Path Interpolation in Self-Uninstall
- **Location:** `installer/SystemPulsePro.Setup/InstallerEngine.cs:459-466`
- **Remediation:** Remove `cmd.exe` shell interpolation; use `%TEMP%` self-cleanup helper with `ArgumentList` or `MoveFileExW`.

### [AUD-023 | MEDIUM | CWE-295, CWE-347] Unpinned Authenticode Signer & Disabled Revocation (`WtdRevokeNone`)
- **Location:** `SystemPrivilegeService.cs:643-713, 787-790, 1102-1205`
- **Remediation:** Require SHA-256, validate leaf signer subject/thumbprint from `hWVTStateData`, enable cache-safe revocation (`WTD_REVOKE_WHOLECHAIN` + `WTD_CACHE_ONLY_URL_RETRIEVAL`), verify post-redirect HTTPS, remove dead `TryLaunchApprovedInstaller`.

### [AUD-024 | MEDIUM | CWE-1236] CSV & Clipboard TSV Formula Injection
- **Location:** `ReportExporters.cs:509-515, 604`, `UiStateService.cs:108-135`
- **Remediation:** Prefix leading `=`, `+`, `-`, `@`, `\t`, `\r` in non-numeric cells with `'`.

### [AUD-035 / AUD-036 / AUD-037 | LOW] Defense-in-Depth Hardening
- Pin GitHub Actions to 40-char commit SHAs (`ci-windows.yml:20,23`); use `ArgumentList` for `smartctl` and relaunch args; validate `Uri.Host` strictly in `TryOpenOfficialUrl`; gate `--self-check`/`--capture-screenshots`/`--passive-soak-minutes` flags in Release; verify process name on `--wait-for-pid`; add unsigned offset bounds check in `CrystalDiskStorageProbeService.cs:311-315` and record bounds checks in `WindowsHardwareTopologyService.cs:185-248`; cap & redact `error.log` (`App.xaml.cs:865-873`).
