using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Converters;

public sealed class HealthStateToBrushConverter : IValueConverter
{
    public bool UseSoftBackground { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            HealthState.Healthy => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            HealthState.Warning => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            HealthState.Critical => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            AlertSeverity.Info => UseSoftBackground ? "AccentSoftBrush" : "AccentPrimaryBrush",
            AlertSeverity.Warning => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            AlertSeverity.Critical => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            DataProvenance.Measured => UseSoftBackground ? "StatusMeasuredSoftBrush" : "StatusMeasuredBrush",
            DataProvenance.Estimated => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            AgeConfidenceLevel.High => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            AgeConfidenceLevel.Medium => UseSoftBackground ? "StatusMeasuredSoftBrush" : "StatusMeasuredBrush",
            AgeConfidenceLevel.Low => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            AgeConfidenceLevel.Unavailable => UseSoftBackground ? "StatusUnknownSoftBrush" : "StatusUnknownBrush",
            SensorAvailabilityReason.Available => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            SensorAvailabilityReason.UnsupportedHardware => UseSoftBackground ? "StatusUnknownSoftBrush" : "StatusUnknownBrush",
            SensorAvailabilityReason.MissingDependency => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            SensorAvailabilityReason.InsufficientPermissions => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            SensorAvailabilityReason.DriverBlocked => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            SensorAvailabilityReason.SensorReadFailure => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            SensorAvailabilityReason.TemporarilyUnavailable => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            SensorAvailabilityReason.StaleReading => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            HardwareAccessMode.Advanced => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            HardwareAccessMode.Standard => UseSoftBackground ? "AccentSoftBrush" : "AccentPrimaryBrush",
            PawnIoDriverState.RunningAccessible => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            PawnIoDriverState.BlockedOrIncompatible => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            PawnIoDriverState.NotInstalled => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            PawnIoDriverState.InstalledStopped => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            PawnIoDriverState.RunningInsufficientPermissions => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            CompatibilitySupportLevel.FullySupported => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            CompatibilitySupportLevel.StandardModeSupported => UseSoftBackground ? "StatusMeasuredSoftBrush" : "StatusMeasuredBrush",
            CompatibilitySupportLevel.RequiresAdvancedMode => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            CompatibilitySupportLevel.ExperimentalPartial => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            CompatibilitySupportLevel.NotPresentOrUnsupported => UseSoftBackground ? "StatusUnknownSoftBrush" : "StatusUnknownBrush",
            PermissionStatusKind.StandardMode => UseSoftBackground ? "AccentSoftBrush" : "AccentPrimaryBrush",
            PermissionStatusKind.AdvancedModeActive => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            PermissionStatusKind.AdministratorAccessRequired => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            PermissionStatusKind.OptionalDriverMissing => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            PermissionStatusKind.PartialHardwareAccess => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            PermissionStatusKind.DriverBlockedOrUnavailable => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            CapabilityAccessState.Available => UseSoftBackground ? "StatusHealthySoftBrush" : "StatusHealthyBrush",
            CapabilityAccessState.PartialAvailable => UseSoftBackground ? "StatusMeasuredSoftBrush" : "StatusMeasuredBrush",
            CapabilityAccessState.RequiresAdmin => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            CapabilityAccessState.RequiresDriver => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            CapabilityAccessState.RequiresAdminAndDriver => UseSoftBackground ? "StatusWarningSoftBrush" : "StatusWarningBrush",
            CapabilityAccessState.DriverBlocked => UseSoftBackground ? "StatusCriticalSoftBrush" : "StatusCriticalBrush",
            CapabilityAccessState.HardwareDependent => UseSoftBackground ? "StatusUnknownSoftBrush" : "StatusUnknownBrush",
            _ => UseSoftBackground ? "StatusUnknownSoftBrush" : "StatusUnknownBrush"
        };

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool b = value switch
        {
            bool bv => bv,
            int iv => iv > 0,
            string sv => !string.IsNullOrWhiteSpace(sv),
            _ => value is not null
        };
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

public sealed class NullableMetricConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string suffix = parameter as string ?? string.Empty;
        return value switch
        {
            double d when !double.IsNaN(d) && !double.IsInfinity(d) => string.IsNullOrEmpty(suffix) ? $"{d:F1}" : $"{d:F1} {suffix}",
            int i => string.IsNullOrEmpty(suffix) ? $"{i:N0}" : $"{i:N0} {suffix}",
            long l => string.IsNullOrEmpty(suffix) ? $"{l:N0}" : $"{l:N0} {suffix}",
            _ => "N/A"
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
