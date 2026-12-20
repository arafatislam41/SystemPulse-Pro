namespace SystemPulsePro.Core.Models;

public enum InspectionMode
{
    QuickReadOnly,
    DetailedReadOnlyAndInteractive
}

public enum InspectionComponentStatus
{
    Pass,
    Attention,
    Warning,
    Critical,
    NotTested,
    NotAvailable,
    NotApplicable
}

public sealed record InspectionPrivacyOptions
{
    public bool HideSerialNumbers { get; init; } = true;
    public bool HideComputerName { get; init; } = true;
    public bool HideUsernamesAndPaths { get; init; } = true;
    public bool HideNetworkAddresses { get; init; } = true;
}

public sealed record InspectionComponentResult(
    string Category,
    string ComponentName,
    InspectionComponentStatus Status,
    string Summary,
    IReadOnlyList<KeyValueRow> Details,
    string Recommendation,
    bool RequiresManualConfirmation = false);

public sealed record ManualHardwareCheckState
{
    public InspectionComponentStatus DisplayPixels { get; init; } = InspectionComponentStatus.NotTested;
    public string DisplayNotes { get; init; } = "Not tested yet (user confirmation required).";
    public InspectionComponentStatus Keyboard { get; init; } = InspectionComponentStatus.NotTested;
    public string KeyboardNotes { get; init; } = "Not tested yet (focused window test only, no global hook).";
    public InspectionComponentStatus Mouse { get; init; } = InspectionComponentStatus.NotTested;
    public string MouseNotes { get; init; } = "Not tested yet.";
    public InspectionComponentStatus AudioOutput { get; init; } = InspectionComponentStatus.NotTested;
    public string AudioNotes { get; init; } = "Not tested yet.";
    public InspectionComponentStatus Microphone { get; init; } = InspectionComponentStatus.NotTested;
    public string MicrophoneNotes { get; init; } = "Not tested yet (explicit user consent required).";
    public InspectionComponentStatus Webcam { get; init; } = InspectionComponentStatus.NotTested;
    public string WebcamNotes { get; init; } = "Not tested yet (explicit user consent required).";
    public InspectionComponentStatus UsbPorts { get; init; } = InspectionComponentStatus.NotTested;
    public string UsbNotes { get; init; } = "Not tested yet (connect a USB device per port to verify).";
}

public sealed record SystemPlatformSecurityInfo
{
    public string WindowsActivationStatus { get; init; } = "Unavailable";
    public string TpmStatus { get; init; } = "Unavailable";
    public string SecureBootStatus { get; init; } = "Unavailable";
}

public sealed record PcInspectionReport
{
    public string InspectionId { get; init; } = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
    public InspectionMode Mode { get; init; } = InspectionMode.QuickReadOnly;
    public string AppVersion { get; init; } = AppIdentity.Version;
    public InspectionComponentStatus OverallStatus { get; init; } = InspectionComponentStatus.Attention;
    public string OverallSummary { get; init; } = string.Empty;
    public string SystemIdentitySummary { get; init; } = string.Empty;
    public IReadOnlyList<InspectionComponentResult> Components { get; init; } = [];
    public IReadOnlyList<HardwareEarlyWarning> ActiveWarnings { get; init; } = [];
    public int ChecksCompleted { get; init; }
    public int ChecksUnavailable { get; init; }
    public int ChecksRequiringManualConfirmation { get; init; }
    public IReadOnlyList<string> CriticalProblems { get; init; } = [];
    public IReadOnlyList<string> RecommendedNextActions { get; init; } = [];
    public IReadOnlyList<string> Caveats { get; init; } = [];
    public InspectionPrivacyOptions PrivacyApplied { get; init; } = new();
}
