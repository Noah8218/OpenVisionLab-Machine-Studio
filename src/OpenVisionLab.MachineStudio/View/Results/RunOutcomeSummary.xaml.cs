using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.View.Results;

public partial class RunOutcomeSummary : UserControl
{
    public static readonly DependencyProperty OpenOutcomeCommandProperty =
        DependencyProperty.Register(nameof(OpenOutcomeCommand), typeof(ICommand), typeof(RunOutcomeSummary));

    public ICommand? OpenOutcomeCommand
    {
        get => (ICommand?)GetValue(OpenOutcomeCommandProperty);
        set => SetValue(OpenOutcomeCommandProperty, value);
    }

    public RunOutcomeSummary() => InitializeComponent();
}
