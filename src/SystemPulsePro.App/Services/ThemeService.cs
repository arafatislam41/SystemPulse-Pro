using System.Windows;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Services;

public sealed class ThemeService
{
    private const string DarkThemeUri = "pack://application:,,,/SystemPulsePro;component/Themes/ThemeTokens.Dark.xaml";
    private const string LightThemeUri = "pack://application:,,,/SystemPulsePro;component/Themes/ThemeTokens.Light.xaml";

    public AppThemeMode CurrentTheme { get; private set; } = AppThemeMode.Dark;

    public void ApplyTheme(AppThemeMode mode)
    {
        CurrentTheme = mode;
        var app = Application.Current;
        if (app is null) return;

        void ApplyOnUiThread()
        {
            var targetSource = new Uri(mode == AppThemeMode.Dark ? DarkThemeUri : LightThemeUri, UriKind.Absolute);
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

        if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished || !app.Dispatcher.Thread.IsAlive)
            return;

        if (app.Dispatcher.CheckAccess())
            ApplyOnUiThread();
        else
            app.Dispatcher.Invoke(ApplyOnUiThread);
    }
}
