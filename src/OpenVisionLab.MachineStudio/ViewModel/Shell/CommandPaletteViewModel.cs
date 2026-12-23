using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record CommandPaletteEntry(string Label, string Shortcut, bool IsEnabled, ICommand Command, object? Parameter, string Group = "")
{
    internal PaletteTarget? Target { get; init; }
    public bool CanPin => Target is not null;
    public bool IsFavorite { get; init; }
    public string FavoriteText => OpenVisionLanguageService.T(IsFavorite ? "CommandPalette.Unpin" : "CommandPalette.Pin");
    internal string MenuPath { get; init; } = string.Empty;
    internal string CustomShortcut { get; init; } = string.Empty;
    public string Hint => string.Join(" · ", new[] { Group, Shortcut, CustomShortcut }.Where(s => s.Length > 0));
}

internal sealed record PaletteTarget(string? Sequence, string Id, string Role, string? Binding);

/// <summary>메뉴를 열 때 받은 항목과 현재 사용 가능한 명령을 합쳐 검색한다.</summary>
public sealed class CommandPaletteViewModel : ViewModelBase
{
    private readonly List<CommandPaletteEntry> _all = [];
    private string _searchText = string.Empty;
    private CommandPaletteEntry? _selected;
    private ICommand? _closeCommand;
    private readonly List<CommandPaletteEntry> _targets = [];
    private bool _productsLoaded;
    private readonly HashSet<PaletteTarget> _favorites = [];
    private readonly RelayCommand _favorite;
    private MachineProjectDocument? _project;
    private MainViewModel? _main;
    private string? _preferenceKey;
    private CommandPaletteEntry? _shortcutTarget;
    private string? _shortcutGesture;
    private string _shortcutStatus = string.Empty;

    public CommandPaletteViewModel()
    {
        _favorite = new RelayCommand(value => ToggleFavorite(value as CommandPaletteEntry),
            value => value is CommandPaletteEntry { CanPin: true }, useCommandManagerRequery: false);
        ExecuteEntryCommand = new RelayCommand(ExecuteEntry, CanExecuteEntry, useCommandManagerRequery: false);
        AssignShortcutCommand = new RelayCommand(_ => { if (ShortcutGesture is { } gesture) SaveShortcut(gesture); },
            _ => ShortcutTarget is not null && ShortcutGesture is not null && ShortcutGesture != ShortcutTarget.CustomShortcut,
            useCommandManagerRequery: false);
        RemoveShortcutCommand = new RelayCommand(_ => SaveShortcut(null), _ => ShortcutTarget is { CustomShortcut.Length: > 0 },
            useCommandManagerRequery: false);
    }

    public ObservableCollection<CommandPaletteEntry> Entries { get; } = [];

    public CommandPaletteEntry? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value) && value is not null)
                ShortcutTarget = ShortcutTargets.FirstOrDefault(item => ReferenceEquals(item, value));
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty)) ApplyFilter();
        }
    }

    public string UndoHistory => HistoryText(false);
    public string RedoHistory => HistoryText(true);
    public CommandPaletteEntry? UndoEntry { get; private set; }
    public CommandPaletteEntry? RedoEntry { get; private set; }

    private string HistoryText(bool redo)
    {
        var names = _main?.LayoutEditNames(redo);
        return names is not { Count: > 0 } ? OpenVisionLanguageService.T(redo ? "R5E7.NothingToRedo" : "R5E7.NothingToUndo")
            : string.Join(Environment.NewLine, names.Select((name, index) => $"{index + 1}. {name}"));
    }

    public ICommand ExecuteEntryCommand { get; }
    public ICommand ToggleFavoriteCommand => _favorite;
    public RelayCommand AssignShortcutCommand { get; }
    public RelayCommand RemoveShortcutCommand { get; }
    public IReadOnlyList<string> ShortcutGestures => CommandShortcuts.Gestures;
    public IReadOnlyList<CommandPaletteEntry> ShortcutTargets { get; private set; } = [];
    public CommandPaletteEntry? ShortcutTarget
    {
        get => _shortcutTarget;
        set
        {
            if (value is not null && !ShortcutTargets.Contains(value) || !SetProperty(ref _shortcutTarget, value)) return;
            ShortcutGesture = value is { CustomShortcut.Length: > 0 } ? value.CustomShortcut : null;
            ShortcutStatus = value is null ? OpenVisionLanguageService.T("Shortcut.Select")
                : value.CustomShortcut.Length == 0 ? OpenVisionLanguageService.T("Shortcut.None")
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shortcut.Current"), value.CustomShortcut);
            AssignShortcutCommand.RaiseCanExecuteChanged();
            RemoveShortcutCommand.RaiseCanExecuteChanged();
        }
    }

    public string? ShortcutGesture
    {
        get => _shortcutGesture;
        set
        {
            if (value is not null && !ShortcutGestures.Contains(value)) return;
            if (!SetProperty(ref _shortcutGesture, value)) return;
            if (value is not null) ShortcutStatus = OpenVisionLanguageService.T("Shortcut.Pending");
            AssignShortcutCommand.RaiseCanExecuteChanged();
        }
    }

    public string ShortcutStatus { get => _shortcutStatus; private set => SetProperty(ref _shortcutStatus, value); }

    internal void Open(MainViewModel main, IEnumerable<CommandPaletteEntry> menu, IEnumerable<CommandPaletteEntry> themes)
    {
        var navigation = main.Navigation;
        _closeCommand = navigation.CloseCommandPaletteCommand;
        _all.Clear();
        LoadTargets(main);
        foreach (var item in menu)
        {
            if (ReferenceEquals(item.Command, navigation.OpenCommandPaletteCommand)) continue;
            // 같은 저장·불러오기 명령이 네 번 나오므로 어느 작업용 배치인지 함께 표시한다.
            var groupName = item.Group;
            if (ReferenceEquals(item.Command, main.WorkspaceMemory.Command) && item.MenuPath.Length > 0)
                groupName = item.MenuPath;
            else if (ReferenceEquals(item.Command, main.WorkspaceMemory.SetDensityCommand)
                && item.Parameter as string == main.WorkspaceMemory.Density.ToString())
                groupName = OpenVisionLanguageService.T("Workspace.Memory.CurrentDensity");
            _all.Add(item with { Group = groupName, IsEnabled = item.IsEnabled && item.Command.CanExecute(item.Parameter) });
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
        UndoEntry = _all[^1];
        Add(OpenVisionLanguageService.T("Edit.RedoAgain", "다시 하기", "Redo"), "Ctrl+Y · Ctrl+Shift+Z", main.RedoLayoutEditCommand, edit);
        RedoEntry = _all[^1];
        OnPropertyChanged(nameof(UndoHistory));
        OnPropertyChanged(nameof(RedoHistory));
        OnPropertyChanged(nameof(UndoEntry));
        OnPropertyChanged(nameof(RedoEntry));
        main.UserShortcuts.Reload();
        RefreshShortcuts();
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

    private void RefreshShortcuts()
    {
        var shortcuts = _main!.UserShortcuts;
        Selected = null;
        ShortcutTarget = null;
        ShortcutGesture = null;
        ShortcutStatus = OpenVisionLanguageService.T("Shortcut.Select");
        for (int i = 0; i < _all.Count; i++)
            if (shortcuts.Supports(_all[i]))
                _all[i] = _all[i] with { CustomShortcut = shortcuts.Shortcut(_all[i].Command) };
        ShortcutTargets = _all.Where(shortcuts.Supports).DistinctBy(item => item.Command).ToArray();
        OnPropertyChanged(nameof(ShortcutTargets));
    }

    private void SaveShortcut(string? gesture)
    {
        if (_main is null || ShortcutTarget is not { } target || !ShortcutTargets.Contains(target)) return;
        var status = _main.UserShortcuts.Save(target, gesture);
        if (status is "Shortcut.Saved" or "Shortcut.Removed")
        {
            RefreshShortcuts();
            ApplyFilter();
            ShortcutTarget = ShortcutTargets.First(item => ReferenceEquals(item.Command, target.Command));
        }
        ShortcutStatus = status == "Shortcut.Saved"
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T(status), target.Label, gesture)
            : OpenVisionLanguageService.T(status);
    }

    private void ApplyFilter()
    {
        var words = SearchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Matches(CommandPaletteEntry entry) => words.All(word =>
            entry.Label.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
            entry.Shortcut.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
            entry.CustomShortcut.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
            entry.Group.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
            entry.MenuPath.Contains(word, StringComparison.CurrentCultureIgnoreCase));

        var favorites = _targets.Where(row => _favorites.Contains(row.Target!))
            .Select(entry => entry with { IsFavorite = true, Group = OpenVisionLanguageService.T("CommandPalette.Favorites") + " · " + entry.Group });
        var matches = favorites.Concat(_all).Where(Matches);
        var query = NormalizeTitle(SearchText);
        CommandPaletteEntry[] exactMenus = query.Length == 0 ? [] : _all.Where(entry =>
            string.Equals(NormalizeTitle(entry.Label), query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        if (words.Length > 0)
        {
            matches = exactMenus.Concat(matches.Where(entry => !exactMenus.Contains(entry)));
            if (!_productsLoaded && _main is { } main && ReferenceEquals(main.CurrentProject, _project) && ModuleGate.IsLoaded("history"))
            {
                LoadProductTargets(main);
                _productsLoaded = true;
            }
            matches = matches.Concat(_targets.Where(row => !_favorites.Contains(row.Target!) && Matches(row)));
        }

        Entries.Clear();
        foreach (var entry in matches) Entries.Add(entry);
        Selected = exactMenus.Length > 0 ? exactMenus.FirstOrDefault(entry => entry.IsEnabled) : Entries.FirstOrDefault(entry => entry.IsEnabled);
    }

    private static string NormalizeTitle(string text)
    {
        text = text.Trim();
        if (text.EndsWith('…')) text = text[..^1];
        else if (text.EndsWith("...", StringComparison.Ordinal)) text = text[..^3];
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private void LoadTargets(MainViewModel main)
    {
        var project = main.CurrentProject;
        var key = main.CurrentProjectPath is { Length: > 0 } path
            ? "machine.favorites.v1." + Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(path.ToUpperInvariant() + "\n" + project.Id))) : null;
        // 같은 문서를 다른 창에서 관리한 뒤 열어도 저장된 즐겨찾기를 기준으로 한다.
        if (key is not null || !ReferenceEquals(_project, project) || _preferenceKey is not null)
        {
            _favorites.Clear();
            if (key is not null && StudioUiPreferenceStore.CreateDefault().Read().ExtensionData?.TryGetValue(key, out var saved) == true)
            {
                try { _favorites.UnionWith(saved.Deserialize<PaletteTarget[]>() ?? []); }
                catch (JsonException) { main.ShowToast(OpenVisionLanguageService.T("CommandPalette.ReadFailed")); }
            }
        }
        (_main, _project, _preferenceKey) = (main, project, key);
        _targets.Clear();
        _productsLoaded = false;
        var revision = main.RecipeRevisionNumber;
        var go = new RelayCommand(value =>
        {
            if (value is not PaletteTarget target || !ReferenceEquals(main.CurrentProject, project) || revision != main.RecipeRevisionNumber ||
                !main.IsSceneEditable || main.IsEditLockedByRun || main.SequenceEditor.HasPendingStepDraft) return;
            if (target.Role == "TaughtPosition" && target.Binding is { } name)
            {
                if (!main.NavigateVerificationDevice(target.Id)) return;
                main.Navigation.IsInspectorOpen = true;
                if (main.OpenEquipmentDriveTabCommand.CanExecute(null)) main.OpenEquipmentDriveTabCommand.Execute(null);
                main.Layout.SelectedComponentEditor?.Teaching?.TrySelectPosition(name);
            }
            else if (target.Sequence is { } sequence)
                main.NavigateVerificationStep(sequence, target.Id);
            else
                main.NavigateVerificationDevice(target.Id);
        });
        var editable = main.IsSceneEditable && !main.IsEditLockedByRun && !main.SequenceEditor.HasPendingStepDraft;
        var tags = DeviceDisplayTag.ForLayout(project, main.Layout.Definition);
        var units = project.Stations.SelectMany(station => station.Units).ToLookup(unit => unit.Id);
        var items = main.Layout.Items.Where(item => item.Component is not null).ToArray();
        var identities = items.SelectMany(item => new[] { item.Id, item.BehaviorBindingId }.Distinct()).ToLookup(id => id);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || identities[item.Id].Count() != 1) continue;
            var name = string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Id || item.Name == item.BehaviorBindingId
                ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : item.Name;
            var unit = units[item.UnitId ?? string.Empty].FirstOrDefault()?.Name;
            var label = string.Join(" · ", new[] { unit, name, tags.GetValueOrDefault(item.Id) }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var target = new PaletteTarget(null, item.Id, item.Component!.Kind.ToString(), item.BehaviorBindingId);
            _targets.Add(new(label, "", editable, go, target, OpenVisionLanguageService.T("CommandPalette.Device")) { Target = target });
        }

        if (ModuleGate.IsLoaded("commissioning"))
        {
            foreach (var axis in project.Axes)
            {
                if (axis.TeachingPositions is not { Count: > 0 } positions ||
                    items.Where(row => row.BehaviorBindingId == axis.Id).Take(2).ToArray() is not [var component]) continue;
                foreach (var (name, position) in positions)
                {
                    var target = new PaletteTarget(null, component.Id, "TaughtPosition", name);
                    var label = $"{ScreenNames.AxisName(project, axis.Id)} · {name} · {position:G} {axis.Unit}";
                    _targets.Add(new(label, "", editable, go, target, OpenVisionLanguageService.T("CommandPalette.Position")) { Target = target });
                }
            }
        }

        bool Current() => ReferenceEquals(main.CurrentProject, project) && revision == main.RecipeRevisionNumber;
        var debugger = main.RuntimeDebugger;
        var signals = SequenceAuthoringTargetCatalog.SignalNames(project);
        var live = main.DigitalIo.Signals.ToLookup(signal => signal.Id);
        var owners = project.Devices.SelectMany(device => device.ChannelIds.Select(id => (id, device.Id))).ToLookup(pair => pair.id);
        var watch = new RelayCommand(parameter =>
        {
            if (!Current() || parameter is not string id) return;
            if (main.DigitalIo.Signals.FirstOrDefault(signal => signal.Id == id) is { } input
                && main.Navigation.OpenLiveIoPanelCommand.CanExecute(null))
            {
                main.Navigation.OpenLiveIoPanelCommand.Execute(null);
                main.DigitalIo.SelectedSignal = input;
            }
            else if (debugger.WatchTargets.FirstOrDefault(t => t.Kind == RuntimeWatchKind.Signal && t.Id == id) is { } signal
                && main.OpenRuntimeDebuggerCommand.CanExecute(null))
            {
                debugger.SelectedWatchTarget = signal;
                main.OpenRuntimeDebuggerCommand.Execute(null);
            }
            else if (owners[id].ToArray() is [var owner] && main.IsSceneEditable && !main.IsEditLockedByRun)
                main.NavigateVerificationDevice(owner.Id);
        });
        var watched = debugger.WatchTargets.Where(t => t.Kind == RuntimeWatchKind.Signal).Select(t => t.Id).ToHashSet();
        foreach (var channel in project.Channels)
        {
            string title = signals.GetValueOrDefault(channel.Id) ?? ScreenNames.ChannelName(project, channel.Id);
            if (string.IsNullOrWhiteSpace(title) || title == channel.Id) continue;
            var available = live.Contains(channel.Id) && main.Navigation.OpenLiveIoPanelCommand.CanExecute(null)
                || watched.Contains(channel.Id) && main.OpenRuntimeDebuggerCommand.CanExecute(null)
                || editable && owners[channel.Id].Count() == 1;
            _targets.Add(new(title, "", available, watch, channel.Id, OpenVisionLanguageService.T("CommandPalette.Signal")));
        }

        var alarmCommand = new RelayCommand(parameter =>
        {
            if (!Current() || parameter is not RuntimeAlarmItem alarm || !debugger.AlarmHistory.Contains(alarm)) return;
            if (alarm.ErrorLocation is { } location && main.NavigateRuntimeAlarmListErrorCommand.CanExecute(location))
                main.NavigateRuntimeAlarmListErrorCommand.Execute(location);
            else if (main.OpenRuntimeDebuggerCommand.CanExecute(null)) main.OpenRuntimeDebuggerCommand.Execute(null);
        });
        foreach (var alarm in debugger.AlarmHistory.OrderByDescending(a => a.LastSeenTick))
        {
            _targets.Add(new($"{alarm.LastSeenTime.TotalSeconds:0.###} s · {alarm.Source} · {alarm.State}", "",
                main.OpenRuntimeDebuggerCommand.CanExecute(null), alarmCommand, alarm, OpenVisionLanguageService.T("CommandPalette.Alarm")));
        }

        if (!ModuleGate.IsLoaded("sequenceediting")) return;
        foreach (var sequence in project.Sequences.GroupBy(row => row.Id).Where(group => group.Count() == 1).Select(group => group.First()))
        {
            var title = ScreenNames.Sequence(project, sequence.Id);
            var ids = sequence.Steps.ToLookup(step => step.Id);
            for (var i = 0; i < sequence.Steps.Count; i++)
            {
                var step = sequence.Steps[i];
                if (string.IsNullOrWhiteSpace(step.Id) || ids[step.Id].Count() != 1) continue;
                var label = $"{title} · {ScreenNames.Step(sequence, step.Id)}";
                var target = new PaletteTarget(sequence.Id, step.Id, step.Action.ToString(), step.TargetId);
                _targets.Add(new(label, "", editable, go, target, OpenVisionLanguageService.T("CommandPalette.Step")) { Target = target });
            }
        }
    }

    private sealed record ProductTarget(WeakReference<RunHistoryEntry> Entry, int Number, RunProductRecord Product);

    private void LoadProductTargets(MainViewModel main)
    {
        var project = main.CurrentProject;
        var history = main.RunHistory;
        var navigation = main.Navigation;
        bool Available() => ReferenceEquals(main.CurrentProject, project) && !main.IsEditLockedByRun && !main.HasActiveSimulationRun
            && !main.IsValidationBusy && !main.HasPendingPropertyInput && !main.SequenceEditor.HasPendingStepDraft
            && !history.IsBusy && !history.HasUnfinishedChange && navigation.OpenResultsWorkspaceCommand.CanExecute(null);
        // A history refresh can replace entries and a deletion can renumber them. Never resolve an old result by number alone.
        bool Retained(object? value) => value is ProductTarget target && Available() && target.Entry.TryGetTarget(out var run)
            && run.Number == target.Number && history.Runs.Contains(run) && run.Record.Products.Any(row => ReferenceEquals(row, target.Product));
        var open = new RelayCommand(value =>
        {
            if (value is not ProductTarget target || !Retained(target) || !target.Entry.TryGetTarget(out var run)) return;
            navigation.OpenResultsWorkspaceCommand.Execute(null);
            if (!navigation.IsResultsWorkspace || !Retained(target)) return;
            history.SearchText = string.Empty;
            history.Selected = run;
            history.ClearProductTrace();
            var row = history.ProductRows.FirstOrDefault(item => ReferenceEquals(item.Record, target.Product));
            if (row is null) return;
            history.SelectedProductRow = row;
            if (row.Captures is { Count: > 0 }) history.OpenSelectedProductTraceCommand.Execute(null);
            else history.SelectedEvidenceTabIndex = 0;
        }, Retained);
        bool enabled = Available();
        var group = OpenVisionLanguageService.T("CommandPalette.Product");
        foreach (var run in history.Runs.Where(entry => entry.Record.RecipeId == project.Id))
        {
            var reference = new WeakReference<RunHistoryEntry>(run);
            var products = run.Record.Products.ToLookup(product => product.Id);
            foreach (var product in run.Record.Products)
            {
                if (string.IsNullOrWhiteSpace(product.Id) || products[product.Id].Count() != 1) continue;
                var number = ScreenNames.Product(run.Record, product.Id, run.Number,
                    product.IdentityKind == "Instance" || product.UnitId is not null ? null : run.AppliedRecipe);
                var name = ScreenNames.WorkpieceName(product.Name);
                if (name == product.Id || name == number || name.Contains('/') || name.Contains('\\') || Guid.TryParse(name, out _)) name = string.Empty;
                var verdict = product.Verdict is "OK" or "NG" ? product.Verdict : string.Empty;
                var label = string.Join(" · ", new[] { number, name, verdict, run.RunLabel }.Where(text => !string.IsNullOrWhiteSpace(text)));
                _targets.Add(new(label, "", enabled, open, new ProductTarget(reference, run.Number, product), group));
            }
        }
    }

    private void ToggleFavorite(CommandPaletteEntry? entry)
    {
        if (entry?.Target is not { } target || !Entries.Contains(entry) || _main is null || !ReferenceEquals(_main.CurrentProject, _project)) return;
        var add = !_favorites.Remove(target);
        if (add) _favorites.Add(target);
        if (_preferenceKey is { } key)
        {
            var store = StudioUiPreferenceStore.CreateDefault();
            var serialized = JsonSerializer.SerializeToElement(_favorites);
            store.Update(settings =>
            {
                var data = new Dictionary<string, JsonElement>(settings.ExtensionData ?? []);
                if (_favorites.Count == 0) data.Remove(key);
                else data[key] = serialized;
                return settings with { ExtensionData = data };
            });
            var written = store.Read().ExtensionData?.GetValueOrDefault(key);
            if (_favorites.Count == 0 ? written?.ValueKind == JsonValueKind.Array
                : written?.ValueKind != JsonValueKind.Array || JsonSerializer.Serialize(written) != JsonSerializer.Serialize(serialized))
            {
                if (add) _favorites.Remove(target);
                else _favorites.Add(target);
                _main.ShowToast(OpenVisionLanguageService.T("CommandPalette.SaveFailed"));
                return;
            }
        }
        else if (add) _main.ShowToast(OpenVisionLanguageService.T("CommandPalette.SessionOnly"));
        ApplyFilter();
        if (Entries.FirstOrDefault(entry => entry.Target == target) is { } selected) Selected = selected;
    }

    private static bool CanExecuteEntry(object? value) =>
        value is CommandPaletteEntry { IsEnabled: true } item && item.Command.CanExecute(item.Parameter);

    private void ExecuteEntry(object? value)
    {
        if (value is not CommandPaletteEntry item || !CanExecuteEntry(item)) return;
        _closeCommand?.Execute(null);
        item.Command.Execute(item.Parameter);
    }
}
