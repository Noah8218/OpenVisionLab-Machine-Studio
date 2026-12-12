using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

public partial class RunExecutionConditionRecordsView : UserControl
{
    public static readonly DependencyProperty ShowRunPickerProperty = DependencyProperty.Register(
        nameof(ShowRunPicker), typeof(bool), typeof(RunExecutionConditionRecordsView), new PropertyMetadata(false));

    public RunExecutionConditionRecordsView() => InitializeComponent();

    public bool ShowRunPicker
    {
        get => (bool)GetValue(ShowRunPickerProperty);
        set => SetValue(ShowRunPickerProperty, value);
    }
}
