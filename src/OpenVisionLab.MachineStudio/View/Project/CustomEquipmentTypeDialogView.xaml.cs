using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Project;

public partial class CustomEquipmentTypeDialogView : UserControl
{
    private IInputElement? _returnFocus;

    public CustomEquipmentTypeDialogView()
    {
        InitializeComponent();
        IsVisibleChanged += OnVisibilityChanged;
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _returnFocus = Keyboard.FocusedElement;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (IsVisible) TypeNameBox.Focus();
            }));
        }
        else
        {
            if (_returnFocus is UIElement { IsVisible: true, IsEnabled: true } target) target.Focus();
            _returnFocus = null;
        }
    }
}
