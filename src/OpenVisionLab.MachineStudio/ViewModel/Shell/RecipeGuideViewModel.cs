using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record RecipeGuideStep(string Name, string State, string Help, ICommand Open, bool Required);
internal sealed record RecipeGuideIssue(string Message, ICommand Open);

internal sealed class RecipeSetting : ViewModelBase
{
    private readonly Action _changed;
    private readonly string _field;
    private string _value;
    private bool _pinned;
    private bool _focus;

    internal RecipeSetting(DeviceDefinition device, string field, string name, bool pinned, Action changed)
    {
        Device = device;
        _field = field;
        _changed = changed;
        _pinned = pinned;
        Name = name + " · " + OpenVisionLanguageService.T("R24.Field." + field);
        Help = OpenVisionLanguageService.T(field == "speed" ? "Guide.HelpSpeed" : "Guide.HelpDelay");
        Original = Current();
        _value = Original.ToString("R", CultureInfo.CurrentCulture);
    }

    internal DeviceDefinition Device { get; }
    internal double Original { get; }
    internal string Key => Device.Id + "/" + _field;
    public string Name { get; }
    public string Help { get; }
    public bool Pinned { get => _pinned; set => SetProperty(ref _pinned, value); }
    public bool FocusRequested { get => _focus; internal set => SetProperty(ref _focus, value); }
    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value)) return;
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(Preview));
            _changed();
        }
    }
    public string Error => TryRead(out _) ? string.Empty :
        OpenVisionLanguageService.T(_field == "speed" ? "Guide.InvalidSpeed" : "Guide.InvalidDelay");
    public string Preview => TryRead(out double proposed) && proposed != Original ? $"{Original} → {proposed}" : string.Empty;
    internal bool Advanced => _field == "offDelay";
    internal bool Changed => !TryRead(out double value) || value != Original;
    internal double Current() => _field switch
    {
        "speed" => Device.Conveyor?.SpeedUnitsPerSecond ?? double.NaN,
        "onDelay" => Device.Sensor?.OnDelayMilliseconds ?? double.NaN,
        _ => Device.Sensor?.OffDelayMilliseconds ?? double.NaN
    };
    private bool TryRead(out double value) =>
        double.TryParse(Value, NumberStyles.Float, CultureInfo.CurrentCulture, out value) &&
        (_field == "speed" ? value is >= 1 and <= 3000 : value is >= 0 and <= 2000 && value == Math.Truncate(value));

    internal void Apply()
    {
        if (!TryRead(out double value) || value == Original) return;
        if (_field == "speed") Device.Conveyor!.SpeedUnitsPerSecond = value;
        else
        {
            if (_field == "onDelay") Device.Sensor!.OnDelayMilliseconds = (int)value;
            else Device.Sensor!.OffDelayMilliseconds = (int)value;
            Device.Sensor.UseMillisecondDelays = true;
        }
    }
}

/// <summary>Open snapshots are revalidated against the current document before navigation or a single undoable edit.</summary>
internal sealed class RecipeGuideViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly MachineProjectDocument _project;
    private readonly Action<Action> _return;
    private readonly string _key;
    private readonly StudioUiPreferenceStore _store;
    private long _revision;
    private bool _all;
    private bool _advanced;
    private bool _review;
    private string _status = string.Empty;
    private RecipeSetting[] _settings = [];

    internal RecipeGuideViewModel(MainViewModel main, Action<Action> navigate)
    {
        _main = main;
        _project = main.CurrentProject;
        _store = main._runConfirmationPreferences;
        _key = "machine.favorite-properties.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            (main.CurrentProjectPath ?? string.Empty).ToUpperInvariant() + "\n" + _project.Id)));
        _return = navigate;
        ReviewCommand = new RelayCommand(_ => Review(), _ => Dirty && !Reviewing);
        ApplyCommand = new RelayCommand(_ => Apply(), _ => Reviewing && Dirty);
        DiscardCommand = new RelayCommand(_ => ResetValues(), _ => Dirty);
        SavePinsCommand = new RelayCommand(_ => SavePins(), _ => _settings.Length > 0);
        FirstErrorCommand = new RelayCommand(_ => LocateError(), _ => HasError);
        var pins = ReadPins();
        _all = pins.Count == 0;
        Refresh(pins);
    }

    public IReadOnlyList<RecipeGuideStep> Steps { get; private set; } = [];
    public IReadOnlyList<RecipeGuideIssue> Issues { get; private set; } = [];
    public string Next { get; private set; } = string.Empty;
    public bool NoIssues => Issues.Count == 0;
    public bool HasError => _settings.Any(s => s.Error.Length > 0);
    public bool Dirty => _settings.Any(s => s.Changed);
    public bool IsReviewSuggested => Dirty && !Reviewing && !HasError && Current;
    public bool Advanced
    {
        get => _advanced;
        set { if (SetProperty(ref _advanced, value)) ShowSettings(); }
    }
    public bool Reviewing { get => _review; private set => SetProperty(ref _review, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool ShowAll
    {
        get => _all;
        set
        {
            if (SetProperty(ref _all, value)) ShowSettings();
        }
    }
    public IReadOnlyList<RecipeSetting> Settings { get; private set; } = [];
    public string Empty { get; private set; } = string.Empty;
    public RelayCommand SavePinsCommand { get; }
    public RelayCommand ReviewCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand DiscardCommand { get; }
    public RelayCommand FirstErrorCommand { get; }

    private static string T(string key) => OpenVisionLanguageService.T("Guide." + key);
    private bool Current => _main.CurrentProject == _project && _main.RecipeRevisionNumber == _revision
        && _main.CanChangeWorkspaceMemory && _main.Layout.CanApplyBatchSettings;

    private void Refresh(HashSet<string> pins)
    {
        _revision = _main.RecipeRevisionNumber;
        var settings = new List<RecipeSetting>();
        foreach (var d in _project.Devices)
        {
            if (d.Conveyor is not null) Add("speed");
            if (d.Sensor is not null) { Add("onDelay"); Add("offDelay"); }
            void Add(string field) => settings.Add(new(d, field, ScreenNames.Device(_project, d.Id),
                pins.Contains(d.Id + "/" + field), Changed));
        }
        _settings = settings.ToArray();
        ShowSettings();
        var nav = _main.Navigation;
        var items = RunCheckItemBuilder.Build(_project, camera => LibraryAutoPlacement.DescribeInspectionMove(_project, camera));
        Issues = items.Select(item =>
        {
            var fix = item.Fixes.FirstOrDefault(f => f.Kind == RunCheckFixKind.GoToTarget);
            return new RecipeGuideIssue(RunCheckListViewModel.ConclusionText(item, id => RunCheckListViewModel.ArgumentName(_project, id)),
                Navigate(() =>
                {
                    if (fix is null || !_main.TryNavigateRunCheckTarget(fix)) Run(_main.CheckSimulationReadinessCommand);
                }));
        }).ToArray();
        var moves = _project.Sequences.SelectMany(seq => seq.Steps).Where(step => step.Action == SequenceStepAction.MoveAxis).ToArray();
        bool linked = _project.Axes.All(axis => moves.Any(s => s.TargetId == axis.Id))
            && moves.All(step => _project.Axes.Any(axis => axis.Id == step.TargetId &&
                (string.IsNullOrEmpty(step.TeachingPositionName) || axis.TeachingPositions?.ContainsKey(step.TeachingPositionName) == true)));
        var run = _main.RunHistory.SessionRun;
        var devices = _project.Devices;
        var cameras = devices.Where(device => device.Camera is not null).ToArray();
        var sequence = _project.Sequences.Any(s => s.Steps.Count > 0);
        Steps = new RecipeGuideStep[]
        {
            Step("Equipment", "HelpLayout", _main.Layout.Items.Any(i => i.Component is not null), false, () => Run(nav.OpenEquipmentWorkspaceCommand)),
            Step("Moves", "HelpAxis", linked, _project.Axes.Count == 0, () => Run(_main.OpenWorkbenchCommand, "Positions")),
            Step("Steps", "HelpSequence", sequence, false, () => Run(nav.OpenProcessWorkspaceCommand)),
            Step("Camera", "HelpCamera", cameras.All(device => _project.Sequences.Any(seq => seq.Steps.Any(s =>
                s.Action == SequenceStepAction.TriggerCamera && s.TargetId == device.Id))), cameras.Length == 0, () => Run(nav.OpenInspectionWorkspaceCommand)),
            Step("Check", "HelpChecks", NoIssues && sequence, false, () => Run(_main.CheckSimulationReadinessCommand)),
            new(T("Cycle"), run is null ? T("Unrun") : OpenVisionLanguageService.T("RunHistory." + run.Record.Outcome),
                T("HelpRun"), Navigate(() => Run(run is null ? _main.CheckSimulationReadinessCommand : nav.OpenResultsWorkspaceCommand)),
                run?.Record.Outcome != "Completed")
        };
        var next = Steps.FirstOrDefault(s => s.Required);
        Next = next is null ? _project.Name : string.Format(CultureInfo.CurrentCulture, T("Next"), next.Name);
        OnPropertyChanged(nameof(Next));
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(Issues));
        OnPropertyChanged(nameof(NoIssues));
        Changed();
    }

    private RecipeGuideStep Step(string name, string help, bool configured, bool optional, Action open) =>
        new(T(name), T(optional ? "Optional" : configured ? "Set" : "Pending"), T(help), Navigate(open), !configured && !optional);

    private ICommand Navigate(Action open) => new RelayCommand(_ =>
    {
        if (!Current || Dirty) { Status = T(Dirty ? "Draft" : "Stale"); return; }
        _return(() => { if (Current) open(); });
    });
    private void Run(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter)) command.Execute(parameter);
        else _main.ShowToast(T("Stale"));
    }

    private void Changed()
    {
        Reviewing = false;
        Status = Dirty ? T("Draft") : string.Empty;
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(Dirty));
        OnPropertyChanged(nameof(IsReviewSuggested));
        foreach (var cmd in new[] { ReviewCommand, ApplyCommand, DiscardCommand, FirstErrorCommand, SavePinsCommand })
            cmd.RaiseCanExecuteChanged();
    }
    private void Review()
    {
        if (!Dirty) return;
        if (HasError) { LocateError(); return; }
        if (!Current) { Status = T("Stale"); return; }
        Reviewing = true;
        OnPropertyChanged(nameof(IsReviewSuggested));
        Status = T("Reviewed");
        ReviewCommand.RaiseCanExecuteChanged();
        ApplyCommand.RaiseCanExecuteChanged();
    }

    private void Apply()
    {
        if (!Reviewing || !Dirty || HasError) return;
        var edited = _settings.Where(s => s.Changed).ToArray();
        if (!Current || edited.Any(s => !_project.Devices.Contains(s.Device) || s.Current() != s.Original))
        {
            Status = T("Stale");
            return;
        }
        var pins = Pins();
        _main.Layout.ApplyBatchSettings(() => { foreach (var item in edited) item.Apply(); });
        Refresh(pins);
        Status = T("Done");
    }

    private void ResetValues()
    {
        foreach (var setting in _settings) setting.Value = setting.Original.ToString("R", CultureInfo.CurrentCulture);
        ShowSettings();
        Changed();
    }

    private void LocateError()
    {
        if (_settings.FirstOrDefault(s => s.Error.Length > 0) is not { } invalid) return;
        if (!Settings.Contains(invalid)) ShowAll = true;
        invalid.FocusRequested = false;
        invalid.FocusRequested = true;
        Status = invalid.Name + " · " + invalid.Error;
    }
    private void ShowSettings()
    {
        Settings = _settings.Where(s => (ShowAll && (Advanced || !s.Advanced)) || s.Pinned || s.Changed).ToArray();
        Empty = Settings.Count > 0 ? string.Empty : T(_settings.Length == 0 ? "NoSettings" : "NoPins");
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(Empty));
    }
    private HashSet<string> Pins() => _settings.Where(x => x.Pinned).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
    private HashSet<string> ReadPins()
    {
        if (_store.Read().ExtensionData?.TryGetValue(_key, out var data) == true)
        {
            try { return data.Deserialize<HashSet<string>>() ?? []; }
            catch (JsonException) { Status = T("WriteError"); }
        }
        return [];
    }
    private void SavePins()
    {
        if (!Current) { Status = T("Stale"); return; }
        var selected = Pins();
        _store.Update(prefs =>
        {
            var data = new Dictionary<string, JsonElement>(prefs.ExtensionData ?? []);
            if (selected.Count == 0) data.Remove(_key);
            else data[_key] = JsonSerializer.SerializeToElement(selected);
            return prefs with { ExtensionData = data };
        });
        Status = T(ReadPins().SetEquals(selected) ? "Pinned" : "WriteError");
        ShowSettings();
    }
}
