# SystemPulse Pro v1.2.1 — Installer, Portable Mode & Distribution Audit

## 1. Distribution Package Inventory & Commit Provenance
- **Preserved Historical Artifacts (`dist/`):** Verified all prior `v1.0.0`, `v1.1.0`, `v1.1.1`, `v1.1.2`, `v1.1.3`, `v1.2.0`, and `v1.2.1` Setup EXEs, Portable ZIPs, and `SHA256SUMS-*.txt` remain intact.
- **Package vs. Source Commit Alignment:** Current `dist/SystemPulsePro-Setup-1.2.1-win-x64.exe` (`127.23 MB`) and `dist/SystemPulsePro-1.2.1-win-x64-portable.zip` (`65.24 MB`) were built from commit `a0b11e6` (`0` `.pdb` files, zero local path/hardware leaks). They do **not** contain the 7 uncommitted post-`a0b11e6` working-tree files (3 XAML clipping fixes, WAL checkpoint, passive soak runner).
- **Self-Contained Runtime:** Both `SystemPulsePro.exe` and `SystemPulsePro.Worker.exe` share bundled `.NET 10` runtime DLLs and execute cleanly with `DOTNET_ROOT` unset.

---

## 2. Critical & Medium Installer Defects

| ID | Severity | Location | Verified Defect |
|---|---|---|---|
| **`AUD-004`** | **High** | `InstallerEngine.cs:219-245, 325, 403-405, 437-469` | **Destructive Wipe on Custom Install & Uninstall:** Installing into an existing non-empty folder (e.g., `D:\Tools`) moves the entire folder to backup and deletes it on commit. `UninstallAsync` deletes every file recursively across NTFS directory junctions without an install file manifest or sensitive-root blocklist. |
| **`AUD-021`** | **Medium** | `SetupWindow.xaml:42`, `SetupWindow.xaml.cs:88-140` | **Auto-Launch at 100% Before `Finish` & Elevation Inheritance:** `ExecuteActionAsync()` launches `SystemPulsePro.exe` immediately upon reaching 100% *before* switching to a `Finish` button (no completion page; install controls stay editable). If Setup was run as Administrator, `SystemPulsePro.exe` inherits the Admin token instead of launching in Standard Mode. |
| **`AUD-022`** | **Medium** | `InstallerEngine.cs:459-466` | **Unqualified `cmd.exe` & `%ENVVAR%` Interpolation:** Self-uninstall calls `FileName = "cmd.exe"` (searches install dir before System32) with interpolated `rmdir /s /q "{fullInstallDir}"`. |
| **`AUD-005`** | **High** | `InstallerEngine.cs:35-36` | **Per-User Writable Install Dir + UAC Boundary:** Default `%LOCALAPPDATA%\Programs\SystemPulsePro` is writable by medium-IL user processes; combined with missing `DefaultDllImportSearchPaths(System32)` and unverified binaries, enables Medium→High elevation hijacking when the user approves UAC. |
| **`AUD-033`** | **Medium** | `InstallerEngine.cs:376-392` | **Incomplete Post-Install File Verification:** `VerifyRequiredFiles` verifies `SystemPulsePro.exe`, `smartctl.exe`, `LICENSE`, `THIRD_PARTY_LICENSES.txt`, **but omits `SystemPulsePro.Worker.exe`, `THIRD_PARTY_NOTICES.md`, `tools\smartmontools\COPYING.txt`, and `SOURCE_OFFER.txt`.** |
| **`AUD-020`** | **High** | `SetupWindow.xaml` / `.cs` | **100% Hardcoded English Installer & Fixed Height:** Zero Bengali localization; `Height="455" ResizeMode="NoResize"` with no `ScrollViewer` risks clipping at 150–200% DPI. |
| **`AUD-035`** | **Low** | `setup.manifest:3`, `app.manifest:3`, `SplashWindow.xaml:35`, `dist/SHA256SUMS.txt` | **Version Drift:** Manifests still report `1.1.2.0`; `SplashWindow.xaml:35` hardcodes `v1.1.2`; `dist/SHA256SUMS.txt` still lists `v1.1.3`; `SystemPulsePro.Setup.csproj` is excluded from `SystemPulsePro.sln`. |

---

## 3. Unsigned Executable & Windows SmartScreen / Defender Risk Assessment
- **Actual Signing Status:** **`Pending Developer Certificate (NotSigned)`** across `SystemPulsePro.exe`, `SystemPulsePro.Worker.exe`, `SystemPulsePro.Setup.exe`, all first-party DLLs, and `smartctl.exe` (verified via `Get-AuthenticodeSignature`).
- **SmartScreen & Smart App Control Implications:**
  - Every downloaded executable carries Windows Mark of the Web (MOTW) and will trigger **"Windows protected your PC"** SmartScreen warnings until signed with a trusted public code-signing certificate (e.g., Microsoft Artifact Signing / OV / EV) AND reputation is established.
  - On Windows 11 systems with **Smart App Control (SAC)** enabled in Enforcement mode, unsigned executables without cloud reputation are blocked cleanly by OS policy.
  - Even with valid Authenticode signing, reputation-based SmartScreen warnings may initially appear until Microsoft reputation accrues.
  - `README.md` and `RELEASE_NOTES_v1.2.1.md` honestly disclose the current unsigned status and do not attempt to remove MOTW or disable Defender/SmartScreen.

---

## 4. Portable Mode Verification
- **Detection:** `AppPathProvider` checks for `portable.mode` in `AppContext.BaseDirectory` and isolates `settings.json` and `systempulse.db` under `.\data\`.
- **Installer Isolation:** `InstallerEngine.cs:210-212` explicitly strips `portable.mode` when deploying installed copies; verified `SystemPulsePro-1.2.1-win-x64-portable.zip` includes `portable.mode`, `SystemPulsePro.exe`, `SystemPulsePro.Worker.exe`, `smartctl.exe`, `LICENSE`, `THIRD_PARTY_LICENSES.txt`, and `0` `.pdb` files.
- **Uninstaller Shortcut & Registry Hygiene:** Start Menu and Desktop `.lnk` shortcuts and `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\SystemPulsePro` keys (with properly quoted command lines) are created and removed cleanly; note that `HKCU` registration alone is used even if an admin selects `Program Files`.
