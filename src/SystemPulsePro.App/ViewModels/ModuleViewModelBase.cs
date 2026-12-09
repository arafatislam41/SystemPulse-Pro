using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemPulsePro.App.Services;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.ViewModels;

public abstract partial class ModuleViewModelBase : ObservableObject
{
    private UiStateService? _uiState;
    private bool _restoringUiState;

    public abstract string ModuleKey { get; }
    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    protected TemperatureUnit TempUnit { get; private set; } = TemperatureUnit.Celsius;
    protected StorageUnitStandard StorageUnits { get; private set; } = StorageUnitStandard.BinaryIec;
    protected bool MaskSerials { get; private set; } = true;

    [ObservableProperty] private int _selectedTabIndex;

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (_restoringUiState)
            return;
        _uiState?.SetSelectedTab(ModuleKey, value);
    }

    protected void AttachUiState(UiStateService? uiState, int defaultTab = 0)
    {
        _uiState = uiState;
        if (uiState is null)
            return;

        _restoringUiState = true;
        try
        {
            SelectedTabIndex = uiState.GetSelectedTab(ModuleKey, defaultTab);
            StorageUnits = uiState.StorageUnitStandard;
            MaskSerials = uiState.MaskSerialNumbersInUi;
        }
        finally
        {
            _restoringUiState = false;
        }
    }

    protected bool GetSavedSectionExpanded(string sectionKey, bool defaultExpanded = false) =>
        _uiState?.GetSectionExpanded(sectionKey, defaultExpanded) ?? defaultExpanded;

    protected void SaveSectionExpanded(string sectionKey, bool isExpanded)
    {
        if (!_restoringUiState)
            _uiState?.SetSectionExpanded(sectionKey, isExpanded);
    }

    public void ApplySnapshot(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings)
    {
        TempUnit = settings.TemperatureUnit;
        StorageUnits = settings.StorageUnitStandard;
        MaskSerials = settings.MaskSerialNumbersInUi;
        OnSnapshotUpdated(snapshot, buffer, settings);
    }

    protected virtual void OnSnapshotUpdated(HardwareSnapshot snapshot, LiveTelemetryRingBuffer buffer, AppSettings settings) { }

    public virtual Task OnActivatedAsync() => Task.CompletedTask;

    protected string FormatTemp(double? celsius) => MetricFormatter.FormatTemperature(celsius, TempUnit);
    protected static string FormatVal(double? value, string unit = "", string fmt = "F1") => MetricFormatter.FormatNullable(value, unit, fmt);
    protected string FormatStorageBytes(long? bytes) => MetricFormatter.FormatStorageBytes(bytes, StorageUnits);
    protected string FormatCapacityDual(long? bytes) => MetricFormatter.FormatCapacityDual(bytes, StorageUnits);
    protected string FormatDataVolume(long? bytes) => MetricFormatter.FormatDataVolume(bytes, StorageUnits);
    protected string FormatSerial(string? serial) => MetricFormatter.MaskSerialNumber(serial, MaskSerials);
    protected static string FormatBytes(long? bytes) => MetricFormatter.FormatBinaryBytes(bytes);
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
