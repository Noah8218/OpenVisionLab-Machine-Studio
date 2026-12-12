using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class RenameRecipeDialog : Window
{
    private readonly RenameRecipeDialogViewModel _model;

    public string? Result => _model.Result;

    public RenameRecipeDialog(string currentName, double scale)
    {
        _model = new RenameRecipeDialogViewModel(currentName);
        DataContext = _model;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        NameTextBox.SelectAll();
        _model.CloseRequested += OnCloseRequested;
        Closed += (_, _) => _model.CloseRequested -= OnCloseRequested;
    }

    private void OnCloseRequested() => DialogResult = true;
}
