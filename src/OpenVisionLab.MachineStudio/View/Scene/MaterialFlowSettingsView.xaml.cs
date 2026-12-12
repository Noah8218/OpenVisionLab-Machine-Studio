using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

public partial class MaterialFlowSettingsView : UserControl
{
    private IInputElement? _previousFocus;

    public MaterialFlowSettingsView()
    {
        InitializeComponent();
        IsVisibleChanged += OnVisibilityChanged;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MaterialFlowSettingsViewModel old) old.ReceivingTargetsRequested -= ShowReceivingTargets;
            if (e.NewValue is MaterialFlowSettingsViewModel settings) settings.ReceivingTargetsRequested += ShowReceivingTargets;
        };
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _previousFocus = Keyboard.FocusedElement;
            SettingsTabs.SelectedIndex = 0;
            ConnectionScroll.ScrollToTop();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (IsVisible) ConnectionsTab.Focus();
            }));
        }
        else
        {
            if (_previousFocus is UIElement { IsVisible: true, IsEnabled: true } previous) previous.Focus();
            _previousFocus = null;
        }
    }

    private void ShowReceivingTargets(MaterialPositionSettingsViewModel position)
    {
        PositionSlotsTab.IsSelected = true;
        (PositionSlotsEditor.Content as IMaterialSlotEditorView)?.OpenReceivingTargets(position);
    }
}
