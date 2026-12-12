using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Project;

public partial class EquipmentComponentLibraryDialogView : UserControl
{
    private IInputElement? _previousFocus;

    public EquipmentComponentLibraryDialogView()
    {
        InitializeComponent();
        IsVisibleChanged += OnVisibilityChanged;
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var opening = IsVisible;
        if (opening) _previousFocus = Keyboard.FocusedElement;
        var restoreTarget = _previousFocus ?? Window.GetWindow(this);
        if (!opening) _previousFocus = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible != opening) return;
            if (opening) UpdateLayout();
            // 열 때 포커스는 첫 활성 카드, 닫을 때는 열기 전 포커스로 돌려준다.
            UIElement? target = opening ? FindFirstEnabledCard(this) : restoreTarget as UIElement;
            if (target is { IsVisible: true, IsEnabled: true }) target.Focus();
        }));
    }

    private static Button? FindFirstEnabledCard(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button { Tag: "LibraryCard", IsEnabled: true } card) return card;
            if (FindFirstEnabledCard(child) is { } found) return found;
        }

        return null;
    }
}
