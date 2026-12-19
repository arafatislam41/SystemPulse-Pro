using System.Windows;
using System.Windows.Controls;
using SystemPulsePro.App.ViewModels.Suite;
using SystemPulsePro.Core.Diagnostics;

namespace SystemPulsePro.App.Views.Suite;

public partial class HardwareTopologyView : UserControl
{
    public HardwareTopologyView()
    {
        InitializeComponent();
    }

    private void TopologyTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is HardwareTopologyViewModel vm && e.NewValue is HardwareTopologyNode node)
        {
            vm.SelectedNode = node;
        }
    }
}
