using System.Text;
using System.Windows;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.App.Services;

/// <summary>
/// Centralized persistence for progressive-disclosure UI preferences:
/// selected internal module tabs, expanded/collapsed disclosure sections,
/// privacy-aware serial number masking, and clean clipboard export helpers.
/// </summary>
public sealed class UiStateService
{
    private readonly ISettingsService _settingsService;
    private readonly object _saveLock = new();
    private CancellationTokenSource? _saveCts;

    public event EventHandler? DisplayPreferencesChanged;

    public UiStateService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        _settingsService.SettingsChanged += (_, _) => DisplayPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool MaskSerialNumbersInUi => _settingsService.Current.MaskSerialNumbersInUi;
    public StorageUnitStandard StorageUnitStandard => _settingsService.Current.StorageUnitStandard;

    public int GetSelectedTab(string moduleKey, int defaultIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(moduleKey))
            return defaultIndex;

        var map = _settingsService.Current.SelectedModuleTabs;
        return map is not null && map.TryGetValue(moduleKey, out int saved) && saved >= 0
            ? saved
            : defaultIndex;
    }

    public void SetSelectedTab(string moduleKey, int index)
    {
        if (string.IsNullOrWhiteSpace(moduleKey) || index < 0)
            return;

        var s = _settingsService.Current;
        s.SelectedModuleTabs ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (s.SelectedModuleTabs.TryGetValue(moduleKey, out int prev) && prev == index)
            return;

        s.SelectedModuleTabs[moduleKey] = index;
        ScheduleSave(s);
    }

    public bool GetSectionExpanded(string sectionKey, bool defaultExpanded = false)
    {
        if (string.IsNullOrWhiteSpace(sectionKey))
            return defaultExpanded;

        var map = _settingsService.Current.ExpandedSections;
        return map is not null && map.TryGetValue(sectionKey, out bool saved)
            ? saved
            : defaultExpanded;
    }

    public void SetSectionExpanded(string sectionKey, bool isExpanded)
    {
        if (string.IsNullOrWhiteSpace(sectionKey))
            return;

        var s = _settingsService.Current;
        s.ExpandedSections ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (s.ExpandedSections.TryGetValue(sectionKey, out bool prev) && prev == isExpanded)
            return;

        s.ExpandedSections[sectionKey] = isExpanded;
        ScheduleSave(s);
    }

    public async Task SetMaskSerialNumbersAsync(bool mask)
    {
        var s = _settingsService.Current;
        if (s.MaskSerialNumbersInUi == mask)
            return;

        s.MaskSerialNumbersInUi = mask;
        await _settingsService.SaveAsync(s);
        DisplayPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task ToggleMaskSerialNumbersAsync() => SetMaskSerialNumbersAsync(!MaskSerialNumbersInUi);

    public static bool TryCopyText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildKeyValueTsv(IEnumerable<KeyValueRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Property\tValue\tDetail");
        foreach (var r in rows)
        {
            sb.Append(SanitizeTsv(r.Property)).Append('\t')
              .Append(SanitizeTsv(r.Value)).Append('\t')
              .AppendLine(SanitizeTsv(r.Detail));
        }
        return sb.ToString();
    }

    public static string BuildTsv<T>(IEnumerable<T> items, params (string Header, Func<T, string?> Selector)[] columns)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join('\t', columns.Select(c => SanitizeTsv(c.Header))));
        foreach (var item in items)
        {
            sb.AppendLine(string.Join('\t', columns.Select(c => SanitizeTsv(c.Selector(item)))));
        }
        return sb.ToString();
    }

    public static string SanitizeTsv(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return string.Empty;
        string clean = s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length > 0)
        {
            char first = clean[0];
            bool isFormula = first is '=' or '@' ||
                ((first is '+' or '-') && !double.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _));
            if (isFormula)
                clean = "'" + clean;
        }
        return clean;
    }

    private void ScheduleSave(AppSettings settings)
    {
        CancellationTokenSource cts;
        lock (_saveLock)
        {
            _saveCts?.Cancel();
            _saveCts?.Dispose();
            cts = new CancellationTokenSource();
            _saveCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, cts.Token);
                await _settingsService.SaveAsync(settings, cts.Token);
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }
}
