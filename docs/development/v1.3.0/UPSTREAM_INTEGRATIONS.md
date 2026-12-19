# SystemPulse Pro v1.3.0 — Upstream & Dependency Integrations

- All five v1.3.0 features use native .NET 10, WPF, SQLite (`Microsoft.Data.Sqlite` 10.0.16, MIT), and documented Win32 APIs (`shell32.dll`, `user32.dll`, `wevtapi.dll`, `winmm.dll`) with **zero** new external NuGet packages or incompatible licenses.
- Native A4 PDF Inspection Report uses a first-party MIT-licensed PDF 1.4 writer (`InspectionPdfReportWriter.cs`).
- Existing upstream components preserved unchanged: `LibreHardwareMonitorLib` (MPL-2.0), `smartmontools` 7.5 (GPLv2 standalone CLI), `Vortice.Windows`/`SharpGen.Runtime` (MIT), `SQLitePCLRaw`/`HidSharp` (Apache-2.0), optional external `PawnIO` (not bundled).
