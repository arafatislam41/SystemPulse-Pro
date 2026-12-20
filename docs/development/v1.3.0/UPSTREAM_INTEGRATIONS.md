# SystemPulse Pro v1.3.0 — Upstream Integrations & Third-Party Dependencies

## New External Dependencies Introduced in v1.3.0
- **None (0 new NuGet packages, 0 new third-party binaries).**
- All five v1.3.0 features are implemented purely with:
  - First-party MIT-licensed C# / .NET 10 / WPF code
  - Existing `Microsoft.Data.Sqlite` (already audited in v1.2.2-beta)
  - Native Windows OS APIs (`shell32.dll`, `user32.dll`, `wevtapi.dll`)
  - First-party MIT-licensed native PDF 1.4 writer (`InspectionPdfReportWriter.cs`)

## Preserved Existing Integrations
- LibreHardwareMonitorLib (MPL-2.0)
- Smartmontools `smartctl` (GPL-2.0, source obligations preserved in `THIRD_PARTY_LICENSES.txt`)
- CrystalDiskInfo-derived SMART evaluation & CrystalDiskMark-compatible benchmark methodology
- Optional PawnIO driver setup workflow (explicit user approval required; never installed silently)
