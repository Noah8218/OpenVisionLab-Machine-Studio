using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Help;

internal sealed class GuideViewModel : ViewModelBase
{
    private static readonly string[][] Topics =
    [
        ["Start", "Teach", "TeachTimeout", "Edit", "Results"],
        ["Parcel", "Board", "Chip", "Battery", "Bearing"],
        ["Recipe", "Signal", "Verdict", "Alarm"]
    ];
    private int _selectedIndex;

    internal GuideViewModel(int index, Action<string> save)
    {
        SelectTabCommand = new RelayCommand(parameter =>
        {
            if (parameter is int tab && tab >= 0 && tab < Topics.Length)
                SetProperty(ref _selectedIndex, tab, nameof(SelectedIndex));
        });
        DownloadCommand = new RelayCommand(_ => save(string.Join("\n\n", Enumerable.Range(0, Topics.Length)
            .Select(i => $"# {Tabs[i]}\n\n{Page(i)}"))));
        SelectTabCommand.Execute(index);
    }

    internal const int GlossaryTabIndex = 2;
    internal int SelectedIndex => _selectedIndex;
    internal IReadOnlyList<string> Tabs { get; } = [T("Basics"), T("Exercises"), T("Glossary")];
    internal string Markdown => Page(SelectedIndex);
    public ICommand SelectTabCommand { get; }
    public ICommand DownloadCommand { get; }

    private static string Page(int index) => string.Join("\n\n", Topics[index].Select(name => $"## {T(name)}\n\n{T(name + ".Text")}"));
    private static string T(string key) => OpenVisionLanguageService.T("Learning.Guide." + key);
}
