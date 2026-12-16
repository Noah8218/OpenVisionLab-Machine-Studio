using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

internal sealed partial class IndustrialSamplePickerWindow : Window
{
    private bool _scrollPending;

    internal IndustrialSamplePickerWindow(IndustrialSamplePickerViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        BindingOperations.SetBinding(SampleSurfaceModel, ModelVisual3D.ContentProperty,
            new Binding(nameof(IndustrialSamplePickerViewModel.Surface)) { Source = model });
    }

    internal void FocusInitialChoice()
    {
        if (IndustryComboBox.IsEnabled) IndustryComboBox.Focus();
        else if (RetryButton.IsVisible && RetryButton.IsEnabled) RetryButton.Focus();
        else ChooseSampleFolderButton.Focus();
    }

    private void OnSampleSelectionChanged(object sender, SelectionChangedEventArgs e) => BringSelectedSampleIntoView();

    private void OnSampleListSizeChanged(object sender, SizeChangedEventArgs e) => BringSelectedSampleIntoView();

    private void BringSelectedSampleIntoView()
    {
        if (_scrollPending || SampleListBox.SelectedItem is null) return;
        _scrollPending = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            _scrollPending = false;
            if (IsVisible && SampleListBox.SelectedItem is { } selection) SampleListBox.ScrollIntoView(selection);
        }, DispatcherPriority.ContextIdle);
    }
}
