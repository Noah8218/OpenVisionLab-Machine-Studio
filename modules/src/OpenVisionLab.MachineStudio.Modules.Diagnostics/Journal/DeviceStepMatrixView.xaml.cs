using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

/// <summary>"장치 × 스텝" 표 화면. DataContext는 DeviceStepMatrixViewModel이다(탭에 끼우는 일은 2차).</summary>
public partial class DeviceStepMatrixView : UserControl
{
    public DeviceStepMatrixView()
    {
        InitializeComponent();
    }

    private void RevealHighlightedRow(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DeviceStepMatrixDeviceRowItem { IsHighlighted: true } } row) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (row.IsLoaded && row.IsVisible) row.BringIntoView();
        });
    }
}
