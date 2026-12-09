using System.Windows;
using SystemPulsePro.Core.Localization;

namespace SystemPulsePro.App.Services;

/// <summary>
/// Runtime WPF localization service powered by SystemPulsePro.Core.Localization.LocalizationCatalog.
/// Populates DynamicResource keys ("Loc.<Key>") for instant zero-restart switching between English (en) and Bengali (bn).
/// </summary>
public sealed class LocalizationService
{
    private const string SentinelKey = "__SystemPulsePro_LocalizationDictionary__";

    public string CurrentLanguageCode { get; private set; } = LocalizationCatalog.EnglishCode;

    public event EventHandler<string>? LanguageChanged;

    public string Get(string key) => LocalizationCatalog.Get(key, CurrentLanguageCode);

    public void ApplyLanguage(string? languageCode)
    {
        var normalized = LocalizationCatalog.NormalizeCode(languageCode);
        CurrentLanguageCode = normalized;

        var app = Application.Current;
        if (app is not null && !app.Dispatcher.HasShutdownStarted && !app.Dispatcher.HasShutdownFinished && app.Dispatcher.Thread.IsAlive)
        {
            void ApplyOnUiThread()
            {
                var dict = new ResourceDictionary { [SentinelKey] = normalized };
                foreach (var kv in LocalizationCatalog.GetStrings(normalized))
                    dict[$"Loc.{kv.Key}"] = kv.Value;

                var merged = app.Resources.MergedDictionaries;
                var existing = merged.FirstOrDefault(d => d.Contains(SentinelKey));
                if (existing is not null)
                {
                    int idx = merged.IndexOf(existing);
                    merged[idx] = dict;
                }
                else
                {
                    merged.Add(dict);
                }
            }

            if (app.Dispatcher.CheckAccess())
                ApplyOnUiThread();
            else
                app.Dispatcher.Invoke(ApplyOnUiThread);
        }

        LanguageChanged?.Invoke(this, normalized);
    }
}
