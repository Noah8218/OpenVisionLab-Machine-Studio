using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Sequence;

public partial class SequenceStepDetailDialog : Window
{
    public SequenceStepDetailDialog() => InitializeComponent();

    private void CloseDialog(object sender, RoutedEventArgs args) => Close();
}
