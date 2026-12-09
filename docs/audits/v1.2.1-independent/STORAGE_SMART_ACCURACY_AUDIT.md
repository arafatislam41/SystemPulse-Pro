# SystemPulse Pro v1.2.1 — Storage, SMART, Partition Layout & Computer Age Accuracy Audit

> **Hardware Safety Verification:** Host storage was dynamically inventoried read-only: `Disk 0 = \\.\PHYSICALDRIVE0 ST1000DM010-2EP102 (Seagate HDD, 931.5 GiB)` and `Disk 1 = \\.\PHYSICALDRIVE1 SAMSUNG MZVL2512HCJQ-00BL2 (NVMe SSD, 476.9 GiB)`. Zero benchmarks, surface scans, extended SMART self-tests, or intensive I/O were performed on the Seagate HDD.

---

## 1. SMART & Storage Interpretation Audit

### Verified Accurate Mechanics
- **NVMe Data Units Formula (`NvmeSmartLogParser.cs:170-171`, `SmartCtlJsonParser.cs:234-237`):** Uses exact NVMe specification factor `512,000` bytes (`1,000 × 512 B`) per Data Unit, and Kelvin-to-Celsius `K - 273` (`NvmeSmartLogParser.cs:144-147`).
- **Native NVMe IOCTL Layout (`CrystalDiskStorageProbeService.cs:272-332`):** `STORAGE_PROPERTY_QUERY` (8 B) + `STORAGE_PROTOCOL_SPECIFIC_DATA` (40 B) + `STORAGE_PROTOCOL_DATA_DESCRIPTOR` matches `winioctl.h`.
- **WPF UI HDD Non-Fabrication (`StorageViewModels.cs:56-57`):** `DriveDisplayRow.FromDrive` intentionally hides endurance % for mechanical HDDs in the UI, and distinguishes SMART overall status from SSD endurance remaining.
- **CrystalDiskInfo-Derived Vendor Tables (`CrystalDiskInfoSmartEvaluator.cs`):** Clean-room C# adaptation covering Samsung, Intel, Micron/Crucial, SanDisk/WD, Kingston, Plextor, Phison, SandForce, JMicron, Indilinx, SmartModular, and NVMe spare/percentage-used thresholds.

### Confirmed Defects
1. **[HIGH — `AUD-013`] Inverted NVMe PCIe Current vs Max Link Speed/Width PIDs (`CrystalDiskStorageProbeService.cs:59-63, 370-374`):**
   - WDK `pciprop.h` (verified live via `Get-PnpDeviceProperty`): PID `9 = CurrentLinkSpeed`, `10 = CurrentLinkWidth`, `11 = MaxLinkSpeed`, `12 = MaxLinkWidth`.
   - `CrystalDiskStorageProbeService.cs` assigns `9/10` to `Max` and `11/12` to `Current`, reporting `Current | Max` backwards on every NVMe SSD running below maximum link capability (and contradicting `WindowsHardwareTopologyService.cs:963-966`).
2. **[HIGH — `AUD-014`] Fabricated `100%` Endurance / `0%` Wear Leaked for Mechanical HDDs (`SmartCtlDiagnosticsService.cs:409-410,549-550,641-642`, `CrystalDiskInfoSmartEvaluator.cs:504-505`, `ReportExporters.cs:204-205,380`):**
   - `MSFT_StorageReliabilityCounter.Wear` commonly returns `0` (not `null`) on mechanical SATA HDDs, which `SmartCtlDiagnosticsService` converts to `HealthRemainingPercent = 100.0` / `WearLevelUsedPercent = 0`.
   - `CrystalDiskInfoSmartEvaluator.EnrichDrive` uses `eval.CalibratedLifePercent ?? drive.HealthRemainingPercent` (`:504`), preserving the fabricated `100%` on `StorageDriveInfo`, which then leaks into CSV/HTML exports and `AlertEvaluator`.
3. **[MEDIUM — `AUD-026`] IEC Binary (`1024^n`) Labeled as SI Decimal (`GB`/`TB`):**
   - `MetricFormatter.FormatBytes` (`SensorReading.cs:277-292`) and `ComputerAgeEstimator.FormatDataVolumeGbTb` (`ComputerAgeEstimator.cs:232-240`) divide by `1024^3`/`1024^4` while emitting `"GB"`/`"TB"`, causing ~7–10% unit discrepancies in SMART attributes, WMI inventory, and CSV/HTML reports.
4. **[MEDIUM — `AUD-026`] ATA Raw-Mask Discrepancies, Unchecked NVMe Multiply & Stale Vendor SSD Summary:**
   - `SmartCtlJsonParser` masks IDs `5`/`197`/`198` with `0xFFFFFFFFL` (no `0xFFFFFFFF` sentinel guard) and leaves ID `187` (`0xBB`) unmasked, conflicting with `CrystalDiskInfoSmartEvaluator`'s `low16` (`& 0xFFFFu`).
   - `EvaluateDriveHealth` and `BuildSmartWarnings` (`SmartCtlJsonParser.cs:460-465`) run *before* `CrystalDiskInfoSmartEvaluator.EnrichDrive` (`:515`). On WD Blue/Green/Red SATA SSDs (`drivedb.h:5016,5023,5025`), IDs `173`/`233` are read as `0%` wear, leaving `HealthSummary = "SMART: Passed"` and `SmartWarnings = []` even after `EnrichDrive` updates wear from `0xE6`.
   - `SmartCtlJsonParser.cs:234-237` computes `dataUnits * 512_000L` without checked `SafeMultiply`, and `:211-214` infers `LBA48` from unrelated `ata_security`.
   - `SmartCtlJsonParser.cs:781` flags `value <= thresh` on Temperature (`0xC2`) and SandForce `0x01`, contradicting `CrystalDiskInfoSmartEvaluator.cs:403-408`.
5. **[MEDIUM — `AUD-026`] Fragile Physical-to-Volume Matching Across Twin Drives & USB Bridges (`SmartCtlDiagnosticsService.cs:249-290,371-379,711-749`):**
   - `MergeSmartWithWindowsDrives` matches by exact `SerialNumber` (ignoring hex/byte-swapped WMI serial differences), substring `Model`, or loop index `i` — never parsing `/dev/pdN` to match `w.DiskIndex == N`. Standby skips shift `i`, risking swapped drive letters on identical models or USB bridges.
6. **[MEDIUM — `AUD-026`] Unintended Mechanical HDD Wake-Ups Despite `AvoidWakingIdleHdds = true`:**
   - `ProbeWindowsStorageDrives()` (`SmartCtlDiagnosticsService.cs:169,538-540`) unconditionally queries `MSFT_StorageReliabilityCounter` on every disk (issuing ATA SMART IOCTLs via Storport and spinning up parked HDDs every 5 min), and `LibreHardwareMonitorService` sets `IsStorageEnabled = true` during `_computer.Open()` on startup and every sleep/resume (`:117,178`).
7. **[LOW — `AUD-038`] Minor SMART Defects:** `SmartCtlDiagnosticsService.RunDiagnosticSelfTestAsync` (`:132`) prints unmasked serial numbers; synthetic NVMe attribute IDs diverge between `SmartCtlJsonParser` (`0x0C..0x12`) and `NvmeSmartLogParser` (`0x0B..0x11`).

---

## 2. Partition Layout Audit (`DiskPartitionService.cs`, `DiskPartitionLayoutBuilder.cs`)

- **Verified Read-Only Guarantee:** Strictly uses read-only WMI `SELECT` queries (`MSFT_Disk`, `MSFT_Partition`, `MSFT_Volume`, `Win32_DiskPartition`, `Win32_DiskDrive`) and `GetFirmwareType`. Zero write, format, or disk-initialization calls exist.
- **Verified Partition Detection:** Accurately classifies GPT EFI (`c12a7328-...`), MSR (`e3c9e316-...`), Windows Recovery (`de94bba4-...`), Basic Data (`ebd0a0a2-...`), Linux FS/Home/LVM/Swap, MBR `0xEF`/`0x27`/`0x83`/`0x82`/`0x07`/`0x0B`/`0x0C`, RAW/Unknown disks, logical & physical sector sizes, offsets, and unallocated gaps.
- **Confirmed Edge-Case Defects (`AUD-038`):**
  1. Dynamic Disks (LDM Metadata `{5808c8aa-...}`, LDM Data `{af9b60a0-...}`, MBR `0x42`) and Windows Storage Spaces (`{e75caf8f-...}`) are unclassified (`PartitionRole.Other`).
  2. `DiskPartitionLayoutBuilder.cs:46` sums all partition sizes without excluding overlapping MBR Extended containers (`0x05`/`0x0F`), double-counting allocated space if WMI returns both container and logical partitions.
  3. Line `132` treats any user volume label containing `"Recovery"` as `PartitionRole.Recovery` ahead of `BasicData`.
  4. `TryProbeViaCimv2Fallback` (`DiskPartitionService.cs:219-221`) classifies any `"GPT: Unknown"` partition `< 2 GiB` as Windows Recovery, misclassifying 16 MiB MSR and small Linux boot partitions.

---

## 3. Computer Age Estimator Audit (`ComputerAgeEstimator.cs`, `ComputerAgeAndUsageService.cs`)

- **Verified Purchase-Date Honesty:** Never presents estimated age as an exact purchase date; marks BIOS+OS-only estimates `Low` confidence (`≥ ... (indirect)`) and explicitly detects BIOS updates newer than Windows install (`biosReleaseDateUtc > windowsInstallDateUtc + 14 days`).
- **Confirmed Defects (`AUD-027`):**
  1. **Unscoped Event Log XPath (`ComputerAgeAndUsageService.cs:12-13,172-184`):** Queries Event IDs `12, 13, 41, 1074, 6005, 6006, 6008` in `System` log with **no `Provider[@Name=...]` filter**, miscounting non-boot events (e.g., `nvlddmkm` Event 13, `HAL`, `Time-Service`, `volsnap`) as boots/shutdowns. Also `maxEvents: 600` in reverse order truncates `EarliestEventLogDateUtc` to the 600th newest event.
  2. **External/USB Drive Anchoring (`ComputerAgeEstimator.cs:87-104,153,162-167`):** Computes `maxDrivePowerOnHours` across *all* drives (including removable/USB HDDs) while labeling it `"Primary Storage Cumulative Power-On Time"`, allowing an old external backup HDD plus battery date to assign `High` confidence and anchor a brand-new laptop's age on the USB drive.
  3. **Date Formatting & WMI Embedded Object Bugs:** `FormatEstimatedAge` (`:211-218`) formats `360..364` days as `"12 mo X d"`; `BatteryStaticData.ManufactureDate` (`ComputerAgeAndUsageService.cs:227-232`) fails silently when WMI returns an embedded `BATTERY_MANUFACTURE_DATE` `ManagementBaseObject`.
