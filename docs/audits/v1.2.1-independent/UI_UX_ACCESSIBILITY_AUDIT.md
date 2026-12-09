# SystemPulse Pro v1.2.1 — Independent UI/UX, Accessibility & EN/BN Localization Audit

## 1. Visual Design, Typography & Window Management Audit
- **Verified Strengths:** Clean collapsible 9-root / 27-module tree navigation; native Win32 window chrome (`PerMonitorV2` in `app.manifest:21`); `UiFont` (`Segoe UI Variable Text, Segoe UI Variable Display, Segoe UI, Nirmala UI`) includes Bengali fallback; restrained dashboard density with progressive disclosure via tabs and expanders.
- **Confirmed Typography & Layout Defects (`AUD-020`, `AUD-025`, `AUD-032`, `AUD-039`):**
  1. **Overstated Tabular-Numeral Adoption:** Across 31 Views (695 `<TextBlock>` elements), `TabularValueText` is used `11×` and `KpiValueText` `9×`, while `MonoDataText` / `MonoFont` is still used `126×` (including primary Dashboard KPIs), contradicting claims of selective monospace usage. `DiskPartitionMapControl.cs:110,154,240` and `RadialGaugeControl.cs:46-47` hardcode `new FontFamily("Segoe UI")` without `Nirmala UI` Bengali fallback.
  2. **Window Overflow & Missing Persistence (`AUD-025`):** `MainWindow.xaml:8-10` hardcodes `Width="1360" Height="840"` with no `WorkArea` clamping (overflowing `1366×768` and `1920×1080 @ 150% DPI = 1280×720`) and zero saved window `Left`/`Top`/`Width`/`Height`/`WindowState` across restarts or monitor disconnects.
  3. **Theme-Switch & Dark TreeView Bugs (`AUD-032`):** `HealthStateToBrushConverter` (`ValueConverters.cs:65`) returns static brushes that stay stale after Dark↔Light toggle; `Controls.xaml` has no Dark `TreeViewItem` style, rendering `HardwareTopologyView` inactive selection as light gray `#F0F0F0` behind white text `#F1F5F9`.
  4. **Chart & Splash Polish (`AUD-025`, `AUD-039`):** `LiveChartControl.cs` never draws `ChartEventMarker.Label`, draws legend swatch before width-overflow check (`:253` vs `:268`), drops date on multi-day hover tooltip, and lacks left-edge clamp; `SplashWindow`'s indeterminate `ProgressBar` renders visually static due to simplified `Controls.xaml:303-318` template; `Alerts`/`Power`/`About` color validation/export errors green (`StatusHealthyBrush`); `MainWindow` hides `ResetStatsButton` below `1060` DIP without overflow menu; `SetupWindow.xaml` uses fixed `Height="455" ResizeMode="NoResize"` with no `ScrollViewer`.

---

## 2. WCAG 2.1 Color Contrast Audit (Exact Calculated Relative Luminance)

| Theme | Control / Token | Foreground | Background | Ratio | WCAG 2.1 AA (4.5:1 / 3.0:1 large) |
|---|---|---|---|---:|---|
| **Dark** | `PrimaryButton` (`Controls.xaml:85`) | `#FFFFFF` | `#38BDF8` (`AccentPrimary`) | **2.14:1** | **FAIL ALL** |
| **Dark** | `PrimaryButton` Hover (`Controls.xaml:100`) | `#FFFFFF` | `#0EA5E9` (`AccentHover`) | **2.77:1** | **FAIL ALL** |
| **Dark** | `TextMutedBrush` (`Dark.xaml:17`) | `#64748B` | `#181F2B` / `#1E2635` | **3.48:1 / 3.19:1** | **FAIL AA normal** |
| **Dark** | `DangerButton` (`Controls.xaml:154-155`) | `#EF4444` | `#36242F` (blended) | **3.85:1** | **FAIL AA normal** |
| **Dark** | `StatusCritical` (`Dark.xaml:29`) | `#EF4444` | `#181F2B` / `#1E2635` | **4.40:1 / 4.03:1** | **FAIL AA normal** |
| **Dark** | `TextPrimary` / `TextSecondary` | `#F1F5F9` / `#94A3B8` | `#181F2B` | **15.10:1 / 6.45:1** | PASS |
| **Light** | `TextMutedBrush` (`Light.xaml:17`, 38 XAML refs) | `#94A3B8` | `#FFFFFF` / `#F7F9FC` / `#F3F5F8` | **2.56:1 / 2.43:1 / 2.35:1** | **FAIL ALL** |
| **Light** | `StatusWarning` (`Light.xaml:27`) | `#D97706` | `#FFFFFF` / `#F3F5F8` | **3.19:1 / 2.92:1** | **FAIL AA** |
| **Light** | `StatusHealthy` (`Light.xaml:25`) | `#16A34A` | `#FFFFFF` / `#F3F5F8` | **3.30:1 / 3.02:1** | **FAIL AA normal** |
| **Light** | `StatusMeasured` (`Light.xaml:31`) | `#0D9488` | `#FFFFFF` / `#F3F5F8` | **3.74:1 / 3.43:1** | **FAIL AA normal** |
| **Light** | `PrimaryButton` / `AccentPrimary` (`Light.xaml:20`) | `#FFFFFF` / `#0284C7` | `#0284C7` / `#FFFFFF` | **4.10:1** | **FAIL AA normal** |
| **Light** | `DangerButton` (`Controls.xaml:154-155`) | `#DC2626` | `#FBE9E9` (blended) | **4.12:1** | **FAIL AA normal** |
| **Light** | `TextPrimary` / `TextSecondary` | `#0F172A` / `#475569` | `#FFFFFF` | **17.85:1 / 7.58:1** | PASS |
| **Setup** | Footer / `ActionBtn` (`SetupWindow.xaml:44,67,78`) | `#64748B` / `#FFFFFF` | `#141C2B` / `#0284C7` | **3.67:1 / 4.10:1** | **FAIL AA normal** |

---

## 3. Keyboard Navigation & Screen-Reader Accessibility Audit (`AUD-020`)
- **Working:** Sidebar Up/Down/Left/Right arrow key navigation (`MainWindow.xaml.cs:81-121`); `IsKeyboardFocused` triggers on `PrimaryButton`, `SubtleButton`, `TextBox`, `TabItem`, and `Expander`.
- **Critical Accessibility Gaps:**
  - Only **15 `AutomationProperties.Name`** declarations exist across all 37 XAML files (12 hardcoded English); **0 `AutomationProperties.HelpText`**, **0 `TabIndex`**, **0 `FocusVisualStyle`**.
  - **`ComboBox` (`Controls.xaml:216-281`) and `DataGridCell` (`:513-532`) have zero keyboard focus visual indicators.**
  - **All 5 custom visual controls** (`LiveChartControl`, `SparklineControl`, `CompactBarChartControl`, `DiskPartitionMapControl`, `RadialGaugeControl`) inherit `FrameworkElement` with **zero `AutomationPeer` implementations** — completely invisible to Narrator/NVDA.
  - Sidebar categories (`MainWindow.xaml:119-175`) use plain `Button`s without `ExpandCollapsePattern`; `RightAccessPanel` lacks `Escape` dismissal.

---

## 4. English & Bengali Localization Audit (`AUD-020`)

### Key Parity & Unicode
- Translations live in `src/SystemPulsePro.Core/Localization/LocalizationCatalog.cs` (projected into `Loc.*` DynamicResources by `LocalizationService.cs:30-45`).
- Verified **402 EN / 402 BN keys**, 0 missing, 0 duplicates, valid UTF-8, proper Bengali `র‍্যা` ZWJ sequences.
- **Culture Gap:** `LocalizationService.cs:20-54` never updates `CurrentCulture`/`CurrentUICulture`/`LanguageProperty`; charts hardcode `CultureInfo.InvariantCulture`.

### Hardcoded English Surface (506 XAML Literals + C# Strings)
- **Installer (`SetupWindow.xaml`, `SetupWindow.xaml.cs`, `InstallerEngine.cs`):** **100% hardcoded English** (0 Bengali support).
- **10 v1.2.0 Suite Views (`Views/Suite/*.xaml`):** **129 hardcoded English XAML strings** (`DiagnosticToolShellControl`: 27, `ThermalThrottlingView`: 23, `BottleneckAnalyzerView`: 16, `HardwareTopologyView`: 13, etc.).
- **Original 17 Views (`Views/*.xaml`):** **361 hardcoded English XAML strings** (`HddSmartView`: 43, `SsdNvmeView`: 40, `ThermalFanView`: 40, `BenchmarkView`: 37, `HardwareInfoView`: 26, `CpuView`: 25, `PowerView`: 25, `SensorDiagnosticsView`: 24, `SettingsView`: 20, `AboutView`: 17, etc.).
- **Controls & ViewModels:** `LiveChartControl`, `CompactBarChartControl`, `DiskPartitionMapControl`, `DataGridEnhancements` context menus (`"Copy Cell Value"`, etc.), `DashboardViewModel` badges, and `App.xaml.cs` dialogs are hardcoded English.

### Bengali Translation Quality Issues (`LocalizationCatalog.cs`)
- **Mistranslations:** `L854,877` `"উচ্চতর সিস্টেম সুবিধায়"` ("privileges" mistranslated as "conveniences" — should be `অধিকার/অনুমতিতে`); `L741-743` `"ঐতিহাসিক"` ("historic/momentous" instead of `পূর্ববর্তী/ইতিহাসভিত্তিক`); `L735` `"৮-স্তর"` ("8-tier" instead of `৮-অবস্থা`); `L610,852` `"অসুস্থ ড্রাইভ"` ("sick drive" instead of `ত্রুটিপূর্ণ ড্রাইভ`); `L565` `"স্মার্ট"` for SMART acronym (inconsistent with `"SMART"` at `L606,675`); `L873,875` `"নীরবে ইনস্টল"` overly literal.
- **Omitted Content vs English:** `L864` (`AccessPanel.LearnMoreText`) omits the final sentence from English `L392`; `L990` omits `"Sattolo pointer-chasing"`; `L998` omits all 4 VRAM pattern names.
- **Grammar / Consistency:** Redundant `"শুধুমাত্র"` (`L692,713,847,910`); `"রেইল"` vs `"রেল"`; `"নিয়মাবলি"` vs `"নিয়মাবলী"`; mixed Bengali (`১০০%`, `৮-স্তর`) and ASCII numerals.
