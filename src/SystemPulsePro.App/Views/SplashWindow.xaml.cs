using System.Windows;

namespace SystemPulsePro.App.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
    }

    public void UpdateStatus(string status)
    {
        if (Dispatcher.CheckAccess())
            StatusText.Text = status;
        else
            Dispatcher.Invoke(() => StatusText.Text = status);
    }
}
