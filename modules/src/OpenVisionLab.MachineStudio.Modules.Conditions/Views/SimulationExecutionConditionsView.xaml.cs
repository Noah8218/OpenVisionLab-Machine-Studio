using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Simulation;

public partial class SimulationExecutionConditionsView : UserControl
{
    public SimulationExecutionConditionsView() => InitializeComponent();

    private void OnNamedExecutionTestsExpanded(object sender, RoutedEventArgs e)
    {
        var section = NamedExecutionTestsEditor;
        if (!ReferenceEquals(e.OriginalSource, section)) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!section.IsExpanded || !section.IsVisible || ConditionsScroll.ViewportHeight <= 0) return;
            section.BringIntoView(new Rect(0, 0, section.ActualWidth, Math.Min(section.ActualHeight, ConditionsScroll.ViewportHeight)));
        });
    }
}
