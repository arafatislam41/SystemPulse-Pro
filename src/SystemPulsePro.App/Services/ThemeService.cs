using System.Windows;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Services;

public sealed class ThemeService
{
    private const string DarkThemeUri = "Themes/ThemeTokens.Dark.xaml";
    private const string LightThemeUri = "Themes/ThemeTokens.Light.xaml";

    public AppThemeMode CurrentTheme { get; private set; } = AppThemeMode.Dark;

    public void ApplyTheme(AppThemeMode mode)
    {
        CurrentTheme = mode;
        var app = Application.Current;
        if (app is null) return;

        var targetSource = new Uri(mode == AppThemeMode.Dark ? DarkThemeUri : LightThemeUri, UriKind.Relative);
        var dictionaries = app.Resources.MergedDictionaries;

        var existing = dictionaries.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.Contains("ThemeTokens.", StringComparison.OrdinalIgnoreCase)));

        var replacement = new ResourceDictionary { Source = targetSource };
        if (existing is not null)
        {
            int idx = dictionaries.IndexOf(existing);
            dictionaries[idx] = replacement;
        }
        else
        {
            dictionaries.Insert(0, replacement);
        }
    }
}
