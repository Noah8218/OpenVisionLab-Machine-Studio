using System.Collections.ObjectModel;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record CommandPaletteEntry(string Label, string Shortcut, bool IsEnabled, ICommand Command, object? Parameter, string Group = "")
{
    public string Hint => string.Join(" · ", new[] { Group, Shortcut }.Where(s => s.Length > 0));
}

/// <summary>메뉴를 열 때 받은 항목과 현재 사용 가능한 명령을 합쳐 검색한다.</summary>
public sealed class CommandPaletteViewModel : ViewModelBase
{
    private readonly List<CommandPaletteEntry> _all = [];
    private string _searchText = string.Empty;
    private CommandPaletteEntry? _selected;
    private ICommand? _closeCommand;

    public CommandPaletteViewModel()
    {
        ExecuteEntryCommand = new RelayCommand(ExecuteEntry, CanExecuteEntry, useCommandManagerRequery: false);
    }

    public ObservableCollection<CommandPaletteEntry> Entries { get; } = [];

    public CommandPaletteEntry? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty)) ApplyFilter();
        }
    }

    public ICommand ExecuteEntryCommand { get; }

    internal void Open(MainViewModel main, IEnumerable<CommandPaletteEntry> menu, IEnumerable<CommandPaletteEntry> themes)
    {
        var navigation = main.Navigation;
        _closeCommand = navigation.CloseCommandPaletteCommand;
        _all.Clear();
        foreach (var item in menu)
        {
            if (!ReferenceEquals(item.Command, navigation.OpenCommandPaletteCommand))
                _all.Add(item with { IsEnabled = item.IsEnabled && item.Command.CanExecute(item.Parameter) });
        }

        var group = OpenVisionLanguageService.Tr("단계");
        Add(OpenVisionLanguageService.Tr("1단계 장비 배치"), "Ctrl+1", navigation.OpenEquipmentWorkspaceCommand, group);
        if (ModuleGate.IsLoaded("sequenceediting"))
            Add(OpenVisionLanguageService.Tr("2단계 시퀀스 편집"), "Ctrl+2", navigation.OpenProcessWorkspaceCommand, group);
        if (ModuleGate.IsLoaded("conditions"))
            Add(OpenVisionLanguageService.Tr("4단계 검증 조건"), "Ctrl+4", navigation.OpenExperimentWorkspaceCommand, group);

        foreach (var theme in themes)
            _all.Add(theme with { Label = $"{theme.Group}: {theme.Label}", IsEnabled = theme.IsEnabled && theme.Command.CanExecute(theme.Parameter) });

        Add(OpenVisionLanguageService.Tr("언어 / Language"), "Ctrl+Shift+L", navigation.ToggleLanguageCommand, OpenVisionLanguageService.Tr("보기"));
        var edit = OpenVisionLanguageService.Tr("편집");
        Add(OpenVisionLanguageService.Tr("실행 취소"), "Ctrl+Z", main.UndoLayoutEditCommand, edit);
        Add(OpenVisionLanguageService.T("Edit.RedoAgain", "다시 하기", "Redo"), "Ctrl+Y · Ctrl+Shift+Z", main.RedoLayoutEditCommand, edit);
        if (SearchText.Length == 0) ApplyFilter();
        else SearchText = string.Empty;
    }

    internal static IEnumerable<CommandPaletteEntry> DockEntries(ShellNavigationViewModel navigation, string group)
    {
        foreach (var pane in navigation.DockPaneMenuItems)
            yield return new(pane.Title, pane.GestureText, true, pane.Command, pane.Id, group);
    }

    private void Add(string label, string shortcut, ICommand command, string group) =>
        _all.Add(new(label, shortcut, command.CanExecute(null), command, null, group));

    private void ApplyFilter()
    {
        var text = SearchText.Trim();
        Entries.Clear();
        foreach (var entry in _all.Where(e => text.Length == 0
                     || e.Label.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                     || e.Shortcut.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
        {
            Entries.Add(entry);
        }
        Selected = Entries.FirstOrDefault(e => e.IsEnabled);
    }

    private static bool CanExecuteEntry(object? value) =>
        value is CommandPaletteEntry { IsEnabled: true } item && item.Command.CanExecute(item.Parameter);

    private void ExecuteEntry(object? value)
    {
        if (value is not CommandPaletteEntry item) return;
        _closeCommand?.Execute(null);
        item.Command.Execute(item.Parameter);
    }
}
