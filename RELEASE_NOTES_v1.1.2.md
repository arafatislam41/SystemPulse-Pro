# SystemPulse Pro `v1.1.2` — Release Notes

**Release Date**: 2026-12-08  
**Product**: SystemPulse Pro (`v1.1.2`)  
**Category**: Hardware Monitoring, Diagnostics & Performance Analysis  
**Developer**: Md. Arafat Islam  
**Developer Email**: [iamarafatislam41@gmail.com](mailto:iamarafatislam41@gmail.com)  
**Academic Profile**: Student, Computer Science and Engineering (CSE), United International University (UIU), Bangladesh  
**Copyright**: © 2026 Md. Arafat Islam  
**Affiliation Notice**: Independent student project by Md. Arafat Islam. United International University (UIU) is listed solely as the developer's academic affiliation and does not own, sponsor, or officially endorse this software.  
**Release Type**: Feature & UX Release (published alongside preserved `v1.1.1`, `v1.1.0`, and `v1.0.0` artifacts in `dist/`)

---

## What's New in `v1.1.2`

### 1. First-Run Experience & Non-Blocking Right-Side Advanced Hardware Access Panel
- **Safe Standard Mode Startup by Default**: Launches with normal user privileges (`asInvoker`) and never triggers a Windows UAC prompt automatically before displaying the application.
- **Dynamic Right-Side Panel (`Unlock Advanced Hardware Monitoring`)**: Appears automatically after the main Dashboard and initial hardware telemetry finish loading (on Standard Mode runs where **Don't Show Again** has not been selected), without blocking navigation, scrolling, or any application functionality.
- **Responsive Layout Across Screens & High DPI**: Docks side-by-side on wide displays (`>= 1520` DIPs) and adapts seamlessly to a non-blocking right-edge drawer on standard and compact displays (`1040×680`, high-DPI scaling) with independent vertical scrolling and full Dark/Light theme & English/Bengali (`en`/`bn`) localization.
- **Dynamic Machine-Specific Capability Detection (`HardwareAccessCapabilityEvaluator`)**:
  - Evaluates actual live privilege level, signed PawnIO driver state, and sensor availability in real time across two clear groups:
    - **With Administrator Access**: Advanced CPU temperature monitoring, CPU package and per-core power measurements, supported CPU voltages and clock sensors, motherboard temperature and voltage sensors, CPU and chassis fan speed monitoring, supported low-level hardware diagnostics, and additional hardware sensors where available.
    - **Without Administrator Access**: Basic CPU, GPU and RAM monitoring, supported SSD/HDD health and SMART information, disk power-on hours and power cycle counts where accessible, storage information and GPT/MBR partition maps, computer age estimation, and basic system reports, history and alerts.
  - Never falsely marks already-active sensors as unavailable and never promises that Administrator access guarantees every sensor on every motherboard/CPU.
- **Privacy & Data Safety Notice**: Prominent safety notice explaining read-only monitoring by design, zero modification to disks/files/partitions/BIOS/hardware configs, zero telemetry upload, separate explicitly initiated benchmarks, unhealthy-drive benchmark blocking, separate informed approval for optional driver installation, and a transparent note that elevated software and kernel drivers cannot be guaranteed to carry zero risk.
- **Functional Panel Actions & Safe Elevation Lifecycle**:
  - **Enable Advanced Mode**: Requests Windows UAC (`runas`) only after explicit click. On approval, saves settings and active page, preserves Portable Mode and monitoring history, and safely relaunches elevated (`--wait-for-pid` + `--page`). On UAC denial/cancellation, stays smoothly in Standard Mode without repeated prompts. When **PawnIO** is missing, automatically opens an integrated in-app driver setup card (checking platform architecture dynamically, informing the user clearly, and requiring explicit approval via **Approve & Install Driver**), obtains and cryptographically verifies the official signed package (exact SHA-256 + native Windows `WinVerifyTrust` Authenticode check) with live progress inside SystemPulse Pro, performs silent background installation (`-install -silent`, zero extra wizard windows) via a single standard Windows UAC handoff (`--install-pawnio`), verifies live `\\.\PawnIO` driver accessibility, re-initializes hardware handles (`ReinitializeHardwareAsync`), and activates **Advanced Mode Active** — gracefully continuing in Standard Mode on cancellation, UAC denial, unsupported architecture, or verification failure. Never bypasses UAC, Driver Signature Enforcement, Secure Boot, HVCI Memory Integrity, or Windows Defender.
  - **Continue in Standard Mode**: Dismisses the panel for the current session only.
  - **Learn More**: Expands inline technical details with one-click access to **Sensor Diagnostics**.
  - **Don't Show Again**: Persists `SuppressAdvancedAccessPrompt = true` in `settings.json` across restarts.
  - **Reopen Anytime**: Added reopen controls in both **Settings** (including startup visibility toggle) and **Sensor Diagnostics** (`Hardware Access Guide`).

### 2. Persistent Compact Header Permission Status Indicators
- Added a compact, color-coded status indicator pill to the application top header with rich dynamic tooltips explaining each state (fully localized in English & Bengali):
  - **`Standard Mode`**
  - **`Advanced Mode Active`**
  - **`Administrator Access Required`**
  - **`Optional Driver Missing`**
  - **`Partial Hardware Access`**
  - **`Driver Blocked or Unavailable`**
- Promotional upgrade prompts and startup access panels are automatically suppressed when **Advanced Mode Active** is already running and functioning.

### 3. Official Developer Profile & Centralized Branding
- Updated `AppIdentity`, `DeveloperProfile`, `SplashWindow`, `AboutView`, `ReportExportService` (HTML5, CSV, Diagnostic, and Compatibility report footers), `InstallerEngine` / `SetupWindow` publisher metadata, assembly metadata, and documentation with exact verified developer details:
  - **Developer**: Md. Arafat Islam (`Student`, `Computer Science and Engineering (CSE)`, `United International University (UIU)`, `Bangladesh`)
  - **Email**: `iamarafatislam41@gmail.com`
  - **Copyright**: `© 2026 Md. Arafat Islam`
- Added a dedicated **Developer Profile Card** on **About & Licensing** with clean typographic monogram emblem (zero fabricated photos, websites, GitHub profiles, social links, or company registration), **Copy Email**, **Contact Developer** (privacy-safe `mailto:` link that never attaches or transmits hardware reports or personal data), and a clear distinction between academic affiliation at UIU and institutional ownership/sponsorship/endorsement.

### 4. Complete Localization & Regression Verification
- Expanded `LocalizationCatalog` with 100% English (`en`) and Bengali (`bn` / বাংলা) key parity across all **167** XAML `Loc.*` bindings (`0` missing or unpaired keys), covering the permission panel, integrated driver approval & progress workflow, all 6 permission statuses and tooltips, safety notices, action buttons, and the Developer Profile card.
- Preserved all **57** existing automated tests and added **11** new v1.1.2 regression tests (`FirstRunAccessAndProfileTests`) covering administrator approval, UAC cancellation, driver availability & all 6 statuses, integrated single-UAC & elevated silent PawnIO setup workflows, unsupported-architecture/bad-signature/blocked-driver fallbacks, session dismissal, Don't Show Again persistence, elevated relaunch arguments, Authenticode/SHA-256 verification, and developer metadata/mailto safety — **68 / 68 passing** (`0 Warnings, 0 Errors` in Debug & Release).

---

## Verification Summary (`v1.1.2`)

- **Automated Test Suite**: `68 / 68` passed (`0` failed, `0` skipped) on `.NET 10.0.15` (SDK `10.0.404`), cleanly split into `64 / 64` CI-safe unit/simulated tests (`--filter "Category!=PhysicalHardware"`) and `4 / 4` local physical-hardware integration checks.
- **Debug & Release Builds**: `0 Warning(s), 0 Error(s)` across all solution projects and Setup installer.
- **Live Clean First-Launch Standard Mode**: Verified `Elevated=False`, `AccessMode=Standard`, `HeaderPermissionStatus=StandardMode`, `AccessPanelOpenAtStartup=True`, `17/17` modules functional, `UnhandledErrors=0`, SMART unhealthy-drive benchmark safeguard blocking active by default, and visually verified Dark, Light, Bengali, compact `1040×680`, Developer Profile (Dark/Light/Bengali), and Splash screenshots (privacy-audited curated gallery in `docs/images/`).
- **PawnIO Unavailable Behavior**: Verified graceful Standard Mode operation with dynamic `PawnIO Driver: Not Installed`, `Admin + Driver` capability badges, and in-app approval workflow (`UnhandledErrors=0`).
- **Native Authenticode + SHA-256 + TOCTOU Hardening**: Verified `WinVerifyTrust` + SHA-256 returns `IsValid=True` on official signed `PawnIO_setup.exe` (`v2.2.0`), rejects unsigned/tampered files and unsafe UNC/relative/device/symlink paths, and stages elevated execution inside an atomically created Administrator+SYSTEM-only ACL directory.
- **Installer & Package Hygiene**: Verified silent Clean Install → Repair → Uninstall in an isolated directory (`0` errors, `LICENSE`, `THIRD_PARTY_LICENSES.txt`, `smartctl.exe`, `COPYING.txt`, and `SOURCE_OFFER.txt` present, `portable.mode` absent), `0` `.pdb` files, `0` developer machine path leaks, `0` vulnerable NuGet packages, and all `v1.1.1`, `v1.1.0`, and `v1.0.0` local packages preserved intact.

---

## Verified `v1.1.2` Release Packages & SHA-256 Checksums

All checksums below match [`dist/SHA256SUMS-1.1.2.txt`](dist/SHA256SUMS-1.1.2.txt). Prior `v1.1.1`, `v1.1.0`, and `v1.0.0` release artifacts remain preserved untouched.

| Artifact | Size | SHA-256 |
|---|---|---|
| `dist/SystemPulsePro-Setup-1.1.2-win-x64.exe` | `132,576,119` bytes (`126.4 MB`) | `2d13bf5c32315daf023724a0f6398c5ad21d6bf107bd82d245ac874f7de81d4c` |
| `dist/SystemPulsePro-1.1.2-win-x64-portable.zip` | `67,580,457` bytes (`64.5 MB`) | `e32489d6191e2bc787bbfee49258e8bbf571546c29a3c34cdbd77ccf45bb24ff` |
| `dist/self-contained/SystemPulsePro-1.1.2-win-x64/SystemPulsePro.exe` | `196,608` bytes | `3f6f2eadf434ed7825d376c5cad097513cb49103f383317f90aa2d6e0a3d21de` |
| `dist/self-contained/SystemPulsePro-1.1.2-win-x64/tools/smartmontools/smartctl.exe` | `1,165,312` bytes | `b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d` |
| `dist/portable/SystemPulsePro-1.1.2-win-x64-portable/SystemPulsePro.exe` | `196,608` bytes | `3f6f2eadf434ed7825d376c5cad097513cb49103f383317f90aa2d6e0a3d21de` |

Verify on Windows PowerShell:
```powershell
Get-FileHash -Algorithm SHA256 .\SystemPulsePro-Setup-1.1.2-win-x64.exe, .\SystemPulsePro-1.1.2-win-x64-portable.zip
```
