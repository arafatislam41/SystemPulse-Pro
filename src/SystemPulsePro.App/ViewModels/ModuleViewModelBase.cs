using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public abstract partial class ModuleViewModelBase : ObservableObject
{
    public abstract string ModuleKey { get; }
    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    protected TemperatureUnit TempUnit { get; private set; } = TemperatureUnit.Celsius;

    public void ApplySnapshot(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        TempUnit = settings.TemperatureUnit;
        OnSnapshotUpdated(snapshot, buffer, settings);
    }

    protected virtual void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings) { }

    public virtual Task OnActivatedAsync() => Task.CompletedTask;

    protected string FormatTemp(double? celsius) => MetricFormatter.FormatTemperature(celsius, TempUnit);
    protected static string FormatVal(double? value, string unit = "", string fmt = "F1") => MetricFormatter.FormatNullable(value, unit, fmt);
    protected static string FormatBytes(long? bytes) => MetricFormatter.FormatBytes(bytes);
    protected static string FormatInt(long? value, string unit = "") => MetricFormatter.FormatInt(value, unit);

    /// <summary>
    /// Differential in-place ObservableCollection synchronization to prevent WPF DataGrid visual-tree destruction on every tick.
    /// </summary>
    protected static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        int common = Math.Min(target.Count, source.Count);
        for (int i = 0; i < common; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(target[i], source[i]))
                target[i] = source[i];
        }

        for (int i = common; i < source.Count; i++)
            target.Add(source[i]);

        while (target.Count > source.Count)
            target.RemoveAt(target.Count - 1);
    }
}
