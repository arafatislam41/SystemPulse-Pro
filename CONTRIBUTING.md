# Contributing to SystemPulse Pro

Thank you for your interest in contributing to **SystemPulse Pro**! Community feedback, hardware compatibility reports, bug fixes, localization improvements, and pull requests are warmly welcomed.

---

## Core Engineering Principles

Before opening a pull request, please make sure your changes respect the project's foundational rules:

1. **Real Hardware Data Only**: Never fabricate, randomize, or mock missing hardware sensor readings in production code. Unsupported or inaccessible sensors must report `N/A` alongside a clear diagnostic reason.
2. **Read-Only Hardware Monitoring**: Never write BIOS/UEFI registers, fan curves, voltages, or disk partition tables. Storage benchmarking must remain strictly opt-in, isolated to temporary scratch files, and blocked by default on unhealthy/deteriorating drives.
3. **Windows Security Intact**: Never bypass or weaken UAC, Driver Signature Enforcement, Secure Boot, HVCI Memory Integrity, or Windows Defender. Never introduce legacy vulnerable drivers such as WinRing0 (`CVE-2020-14979`).
4. **100% Offline & Privacy-First**: Never add analytics, crash-report auto-uploads, or hidden network calls. The only optional network action allowed is explicit, user-approved download and cryptographic verification of the official signed PawnIO package.
5. **Universal & Portable Code**: Never hardcode personal machine specs, usernames, drive letters, or local build paths.
6. **Honest Compatibility Claims**: Always distinguish verified physical hardware behavior from simulated unit-test fixtures.

---

## Local Development Setup

### Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 10 LTS SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`winget install --id Microsoft.DotNet.SDK.10 --source winget`)
- Git

### Build & Run Tests
```powershell
# Restore packages
dotnet restore SystemPulsePro.sln

# Build Debug and Release (must compile with 0 warnings, 0 errors)
dotnet build SystemPulsePro.sln -c Debug --no-restore
dotnet build SystemPulsePro.sln -c Release --no-restore

# Run CI-safe unit, regression & simulated-hardware tests (no physical sensors or Admin required)
dotnet test SystemPulsePro.sln -c Release --no-build --filter "Category!=PhysicalHardware"

# Run full local test suite including physical-host read-only integration checks
dotnet test SystemPulsePro.sln -c Debug --no-build

# Launch the desktop application in Standard Mode
dotnet run --project src/SystemPulsePro.App/SystemPulsePro.App.csproj
```

---

## Writing Tests & Separating Physical vs. Simulated Checks

- Unit tests, parser tests, safety policy checks, and multi-hardware compatibility simulations belong in `tests/SystemPulsePro.Tests/` without requiring physical sensors, Admin elevation, or kernel drivers.
- Any test that probes live host hardware (`LibreHardwareMonitor`, live WMI/Event Log, or live SCM driver state) **must** be annotated with `[Trait("Category", "PhysicalHardware")]` so GitHub Actions CI (`--filter "Category!=PhysicalHardware"`) remains reliable on hosted runners.

---

## Localization Contributions

UI strings live in `src/SystemPulsePro.Core/Localization/LocalizationCatalog.cs` and are bound dynamically in XAML via `{DynamicResource Loc.<Key>}`.
- Adding or modifying UI text requires updating **both** English (`en`) and Bengali (`bn`) dictionaries so key parity stays at 100%.
- Additional community languages can be registered cleanly via `LocalizationCatalog.RegisterLocale(...)` with automatic fallback to English.

---

## Submitting a Pull Request

1. Fork the repository and create a descriptive feature or fix branch (`git checkout -b fix/sensor-label`).
2. Keep commits focused, clear, and free of private machine logs, serial numbers, or build artifacts.
3. Verify Debug and Release builds (`0 Warnings, 0 Errors`), CI-safe tests, and XAML localization key parity.
4. Complete the Pull Request template checklist honestly and clearly describe what was tested on simulated fixtures vs. physical hardware.

---

## Licensing Note

Original contributions to SystemPulse Pro source code (`src/`, `installer/`, `tests/`) are accepted under the repository's **MIT License** ([LICENSE](LICENSE)). Do not submit third-party code or binaries with incompatible licenses without clear upstream attribution and discussion in an issue first.
