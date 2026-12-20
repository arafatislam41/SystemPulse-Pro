using System.Windows;
using SystemPulsePro.Core.Security;

namespace SystemPulsePro.App.Views;

public partial class SanitizedErrorDialogWindow : Window
{
    private readonly string _sanitizedDetails;

    public SanitizedErrorDialogWindow(string headline, Exception exception)
    {
        InitializeComponent();
        var (summary, details) = SensitiveTextSanitizer.FormatException(exception);
        HeadlineText.Text = headline;
        SummaryText.Text = $"{summary}\nDiagnostic details were saved to the local log with personal paths redacted.";
        _sanitizedDetails = details;
        SanitizedDetailsBox.Text = details;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_sanitizedDetails); } catch { }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
