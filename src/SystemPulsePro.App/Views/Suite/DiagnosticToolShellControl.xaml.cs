using System.Windows;
using System.Windows.Controls;

namespace SystemPulsePro.App.Views.Suite;

public partial class DiagnosticToolShellControl : UserControl
{
    public static readonly DependencyProperty EssentialParametersProperty =
        DependencyProperty.Register(nameof(EssentialParameters), typeof(object), typeof(DiagnosticToolShellControl), new PropertyMetadata(null));

    public static readonly DependencyProperty AdvancedParametersProperty =
        DependencyProperty.Register(nameof(AdvancedParameters), typeof(object), typeof(DiagnosticToolShellControl), new PropertyMetadata(null));

    public object? EssentialParameters
    {
        get => GetValue(EssentialParametersProperty);
        set => SetValue(EssentialParametersProperty, value);
    }

    public object? AdvancedParameters
    {
        get => GetValue(AdvancedParametersProperty);
        set => SetValue(AdvancedParametersProperty, value);
    }

    public DiagnosticToolShellControl()
    {
        InitializeComponent();
    }
}
