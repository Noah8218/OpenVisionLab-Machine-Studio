using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class RenameRecipeDialogViewModel : ViewModelBase
{
    private string _name;
    private bool _showNameRequired;

    internal RenameRecipeDialogViewModel(string currentName)
    {
        _name = currentName;
        RenameCommand = new RelayCommand(_ => Rename(), useCommandManagerRequery: false);
    }

    internal event Action? CloseRequested;

    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public bool ShowNameRequired { get => _showNameRequired; private set => SetProperty(ref _showNameRequired, value); }
    internal string? Result { get; private set; }
    public ICommand RenameCommand { get; }

    private void Rename()
    {
        string name = Name.Trim();
        if (name.Length == 0)
        {
            ShowNameRequired = true;
            return;
        }

        Result = name;
        CloseRequested?.Invoke();
    }
}
