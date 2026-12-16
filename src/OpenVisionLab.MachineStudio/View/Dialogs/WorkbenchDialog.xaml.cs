using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

internal partial class WorkbenchDialog : Window
{
    internal WorkbenchDialog(Window owner, string title)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        Width = Math.Min(1152, owner.ActualWidth - 24);
        Height = Math.Min(778, owner.ActualHeight - 24);
        MinWidth = Math.Min(Width, 1000);
        MinHeight = Math.Min(Height, 680);
    }
}
