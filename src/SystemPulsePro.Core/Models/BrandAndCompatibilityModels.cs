namespace SystemPulsePro.Core.Models;

/// <summary>
/// Official application identity and developer attribution constants.
/// Third-party open-source dependencies remain owned by their respective authors under their original licenses.
/// </summary>
public static class AppIdentity
{
    public const string ProductName = "SystemPulse Pro";
    public const string DeveloperName = "Md. Arafat Islam";
    public const string DeveloperEmail = "iamarafatislam41@gmail.com";
    public const string DeveloperCountry = "Bangladesh";
    public const string DeveloperUniversity = "United International University (UIU)";
    public const string DeveloperUniversityShort = "UIU";
    public const string DeveloperAcademicDepartment = "Computer Science and Engineering (CSE)";
    public const string DeveloperAcademicStatus = "Student";
    public const string DeveloperDescription =
        "Developed by Md. Arafat Islam, a Computer Science and Engineering student at United International University, Bangladesh.";
    public const string InstitutionalAffiliationNotice =
        "Independent student project by Md. Arafat Islam. United International University (UIU) is listed solely as the developer's academic affiliation and does not own, sponsor, or officially endorse this software.";
    public const string Version = "1.4.1-beta";
    public const string ProductCategory = "Hardware Monitoring, Diagnostics & Performance Analysis";
    public const string Copyright = "© 2026 Md. Arafat Islam";
    public const string Publisher = "Md. Arafat Islam";
    public const string DeveloperAttributionLine = "Developed by Md. Arafat Islam (CSE, United International University · Bangladesh)";
    public const string SplashBrandingLine = "Developed by Md. Arafat Islam · CSE, UIU · Bangladesh";

    /// <summary>
    /// Builds a privacy-safe mailto URI containing ONLY the official developer email and a generic subject line.
    /// Never transmits hardware telemetry, hostnames, serial numbers, or personal data.
    /// </summary>
    public static string BuildContactDeveloperMailtoUri() =>
        $"mailto:{DeveloperEmail}?subject={Uri.EscapeDataString($"{ProductName} v{Version}")}";
}

public sealed record DeveloperProfile(
    string DeveloperName = AppIdentity.DeveloperName,
    string Country = AppIdentity.DeveloperCountry,
    string Email = AppIdentity.DeveloperEmail,
    string University = AppIdentity.DeveloperUniversity,
    string AcademicDepartment = AppIdentity.DeveloperAcademicDepartment,
    string AcademicStatus = AppIdentity.DeveloperAcademicStatus,
    string Description = AppIdentity.DeveloperDescription,
    string AffiliationNotice = AppIdentity.InstitutionalAffiliationNotice,
    string Website = "",
    string GitHub = "",
    string SocialLinks = "")
{
    public bool HasAnyContactInfo =>
        !string.IsNullOrWhiteSpace(Email) ||
        !string.IsNullOrWhiteSpace(Website) ||
        !string.IsNullOrWhiteSpace(GitHub) ||
        !string.IsNullOrWhiteSpace(SocialLinks);
}

public enum SystemFormFactor
{
    Unknown,
    Desktop,
    Laptop,
    Workstation,
    MiniPc,
    AllInOne,
    Server,
    Tablet
}

public enum PowerBackupSourceKind
{
    None,
    InternalBattery,
    ExternalUps,
    DualBatteryAndUps
}

public enum CompatibilitySupportLevel
{
    FullySupported,
    StandardModeSupported,
    RequiresAdvancedMode,
    ExperimentalPartial,
    NotPresentOrUnsupported
}

public sealed record SubsystemCompatibilityItem(
    string Subsystem,
    string DetectedHardware,
    CompatibilitySupportLevel SupportLevel,
    string Details,
    string Recommendation)
{
    public string SupportLevelLabel => SupportLevel switch
    {
        CompatibilitySupportLevel.FullySupported => "Fully Supported",
        CompatibilitySupportLevel.StandardModeSupported => "Standard Mode Ready",
        CompatibilitySupportLevel.RequiresAdvancedMode => "Advanced Mode (Optional)",
        CompatibilitySupportLevel.ExperimentalPartial => "Partial / Experimental",
        _ => "Not Present / Unsupported"
    };
}

public sealed record OsCompatibilityMatrixRow(
    string OperatingSystem,
    string Architecture,
    string SupportStatus,
    string TelemetryScope,
    string Notes);

public sealed record SystemCompatibilityReport(
    DateTime GeneratedUtc,
    string AppVersion,
    string OperatingSystem,
    string ProcessArchitecture,
    string OsArchitecture,
    SystemFormFactor FormFactor,
    string FormFactorLabel,
    FirmwareBootMode FirmwareBootMode,
    HardwareAccessMode ActiveAccessMode,
    bool IsAdministrator,
    bool IsPawnIoRunning,
    bool IsSmartCtlAvailable,
    bool IsNvmlAvailable,
    bool? IsHvciEnabled,
    bool? IsSecureBootEnabled,
    string OverallVerdict,
    IReadOnlyList<SubsystemCompatibilityItem> Subsystems,
    IReadOnlyList<OsCompatibilityMatrixRow> OsCompatibilityMatrix);
