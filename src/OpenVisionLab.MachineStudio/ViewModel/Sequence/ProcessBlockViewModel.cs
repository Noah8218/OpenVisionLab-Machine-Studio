using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Sequence.Authoring;
using Kind = OpenVisionLab.Machine.Core.Sequences.SequenceStepAction;
using Step = OpenVisionLab.Machine.Core.Sequences.SequenceStepDefinition;
using static OpenVisionLab.MachineStudio.ViewModel.ProcessBlockPlanner;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class ProcessConnection(ProcessPort source, ProcessPort[] options, ProcessPort? initial, Action changed) : ViewModelBase
{
    private ProcessPort? _target = initial;
    public ProcessPort Source => source;
    public ProcessPort[] Options => options;
    public ProcessPort? Target { get => _target; set { if (SetProperty(ref _target, value)) changed(); } }
}

internal sealed class ProcessChoice(string id, string label, Action changed, bool selected = false) : ViewModelBase
{
    private bool _selected = selected;
    private bool _on = true;
    public string Id => id;
    public string Label => label;
    public bool Selected { get => _selected; set { if (SetProperty(ref _selected, value)) changed(); } }
    public bool On { get => _on; set { if (SetProperty(ref _on, value)) changed(); } }
}

internal sealed record ProcessGroup(string Title, List<ProcessChoice> Steps);
internal sealed record ProcessOperation(string Label, SequenceDraftAction? Action = null, RobotStepKindItem? Robot = null);
internal sealed record ProcessUnit(string Label, SequenceDefinition Sequence);

internal sealed record ProcessTeachingOption(bool UseTarget, string Label);

internal sealed class ProcessTeachingConflict(string stepId, string title, double original, double taught, string unit, Action changed) : ViewModelBase
{
    private bool? _useTarget;
    public string StepId => stepId;
    public string Title => title;
    public double Original => original;
    public double Taught => taught;
    public string Unit => unit;
    public IReadOnlyList<ProcessTeachingOption> Options { get; } =
    [
        new(false, ValueLabel("Process.SourceTeachingValue", original, unit)),
        new(true, ValueLabel("Process.TargetTeachingValue", taught, unit))
    ];
    public string Values => $"{Options[0].Label} · {Options[1].Label}";
    public bool? UseTarget { get => _useTarget; set { if (SetProperty(ref _useTarget, value)) changed(); } }
    public string SelectedValue => UseTarget is true ? Options[1].Label : Options[0].Label;

    private static string ValueLabel(string key, double value, string unit) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), value, unit);
}

internal sealed class ProcessBlockViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly ProcessBlockStore _library;
    private SequenceDraftInsertion? _plan;
    private ProcessPort[] _ports = [];
    private ProcessBlock? _block;
    private string _search = "";
    private int _before = -1;
    private LayoutComponentDefinition? _device;
    private ProcessOperation? _operation;
    private string _name = "", _target = "0", _rows = "1", _columns = "2", _x = "0", _y = "0", _status = "";
    private bool _any, _replacing;
    private SequenceEditorViewModel Editor => _main.SequenceEditor;
    private MachineProjectDocument Project => _main.CurrentProject;
    private SequenceDefinition? Sequence => Editor.SelectedSequence;
    private IEnumerable<ProcessChoice> Checked => Groups.SelectMany(group => group.Steps).Where(row => row.Selected);

    public ProcessBlockViewModel(MainViewModel main) : this(main, new ProcessBlockStore(StudioUiPreferenceStore.ConfigDirectory())) { }

    internal ProcessBlockViewModel(MainViewModel main, ProcessBlockStore library)
    {
        _main = main;
        _library = library;
        ReviewCommand = new RelayCommand(action => Review((string)action!), _ => Unit is not null && Editor.IsEditable && !Editor.IsStepTestBusy);
        SaveCommand = new RelayCommand(_ => Save(), _ => Unit is not null && Checked.Any() && !string.IsNullOrWhiteSpace(Name));
        ApplyCommand = new RelayCommand(_ => Apply(), _ => _plan is not null && Editor.IsEditable);
        CancelCommand = new RelayCommand(_ => { Invalidate(); RefreshLinks(); });
        UndoCommand = new RelayCommand(_ => History(main.UndoLayoutEditCommand), _ => main.UndoLayoutEditCommand.CanExecute(null));
        RedoCommand = new RelayCommand(_ => History(main.RedoLayoutEditCommand), _ => main.RedoLayoutEditCommand.CanExecute(null));
        ClearCommand = new RelayCommand(_ => { foreach (var row in Checked.ToList()) row.Selected = false; });
        LoadUnits();
        AccessLibrary(() => Blocks = library.Load());
        FilterBlocks();
        if (Unit is null) Status = T("UnitRequired");
    }

    public IReadOnlyList<ProcessUnit> Units { get; private set; } = [];
    public ProcessUnit? Unit
    {
        get => Units.FirstOrDefault(item => item.Sequence == Sequence);
        set
        {
            if (value is null || value == Unit || !_main.CanNavigateSequenceUnits) return;
            Editor.SelectedSequence = value.Sequence;
            Refresh();
        }
    }

    public IReadOnlyList<ProcessGroup> Groups { get; private set; } = [];
    public IReadOnlyList<ProcessChoice> Signals { get; private set; } = [];
    public IReadOnlyList<LayoutComponentDefinition> Devices { get; private set; } = [];
    public IReadOnlyList<ProcessOperation> Operations { get; private set; } = [];
    public IReadOnlyList<ProcessConnection> Connections { get; private set; } = [];
    public IReadOnlyList<ProcessTeachingConflict> TeachingConflicts { get; private set; } = [];
    public IReadOnlyList<ProcessBlock> Blocks { get; private set; } = [];
    public IReadOnlyList<ProcessBlock> Matches { get; private set; } = [];
    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value ?? "")) FilterBlocks(); }
    }
    public string[] Destinations { get; private set; } = [];
    public int Before
    {
        get => _before;
        set { if (SetProperty(ref _before, value)) Invalidate(); }
    }
    public string BlockPreview
    {
        get
        {
            if (ReplaceSelected) return "";
            if (Block is not { } block) return T(Blocks.Count == 0 ? "EmptyLibrary" : "NoMatch");
            var sequence = new SequenceDefinition { Steps = block.Steps };
            return F("BlockPreview", block.Steps.Count, block.Ports.Count) + Environment.NewLine +
                string.Join(" → ", block.Steps.Select(step => ScreenNames.Step(sequence, step.Id)));
        }
    }
    public string Compatibility
    {
        get
        {
            if (MappingSteps() is not { Count: > 0 } steps) return "";
            var missing = Connections.Where(link => link.Options.Length == 0).Select(link => link.Source.Label).ToArray();
            if (missing.Length > 0) return F("NoTarget", string.Join(", ", missing));
            int remaining = Connections.Count(link => link.Target is null);
            if (remaining > 0) return F("MapRemaining", remaining);
            var issue = Remap(Project, Copy(steps), Connections, TeachingChoices());
            return issue is null ? T("Mapped") : OpenVisionLanguageService.T(issue);
        }
    }
    public string TimingSource { get; private set; } = "";
    public string Selection => F("Selection", Checked.Count(), Anchor is { } step ? $"#{step.Order:00}" : T("End"));
    private SequenceStepEditorItem? Anchor => Checked.LastOrDefault() is { } row ? Editor.Steps.FirstOrDefault(item => item.Id == row.Id) : null;
    public string Status
    {
        get => _status;
        private set
        {
            SetProperty(ref _status, value);
            foreach (var command in new[] { ReviewCommand, SaveCommand, ApplyCommand, UndoCommand, RedoCommand })
                if (command is RelayCommand relay) relay.RaiseCanExecuteChanged();
        }
    }
    public string Name { get => _name; set { if (SetProperty(ref _name, value)) Invalidate(); } }
    public string Target { get => _target; set { if (SetProperty(ref _target, value)) Invalidate(); } }
    public string Rows { get => _rows; set { if (SetProperty(ref _rows, value)) Invalidate(); } }
    public string Columns { get => _columns; set { if (SetProperty(ref _columns, value)) Invalidate(); } }
    public string XPitch { get => _x; set { if (SetProperty(ref _x, value)) Invalidate(); } }
    public string YPitch { get => _y; set { if (SetProperty(ref _y, value)) Invalidate(); } }
    public bool AnySignal { get => _any; set { if (SetProperty(ref _any, value)) Invalidate(); } }
    public bool ReplaceSelected
    {
        get => _replacing;
        set { if (SetProperty(ref _replacing, value)) { Invalidate(); RefreshLinks(); } }
    }
    public ProcessBlock? Block
    {
        get => _block;
        set { if (SetProperty(ref _block, value)) { Invalidate(); RefreshLinks(); } }
    }
    public LayoutComponentDefinition? Device
    {
        get => _device;
        set
        {
            if (!SetProperty(ref _device, value)) return;
            Invalidate();
            if (value is null) Operations = [];
            else if (value.Kind == LayoutComponentKind.Robot)
                Operations = Editor.RobotStepKinds.Where(item => item.Robot == SequenceDraftActions.Device(Project, value)?.Robot)
                    .Select(item => new ProcessOperation(item.Label, Robot: item)).ToArray();
            else Operations = SequenceDraftActions.Options(value.Kind)
                .Select(action => new ProcessOperation(SequenceDraftActions.CylinderCaption(value, action), action)).ToArray();
            OnPropertyChanged(nameof(Operations));
            Operation = Operations.FirstOrDefault();
        }
    }
    public ProcessOperation? Operation
    {
        get => _operation;
        set { if (SetProperty(ref _operation, value)) { Invalidate(); OnPropertyChanged(nameof(HasTarget)); } }
    }
    public bool HasTarget => Operation?.Action == SequenceDraftAction.MoveWait;
    public ICommand ReviewCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }

    private static string T(string key) => OpenVisionLanguageService.T("Process." + key);
    private static string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private void LoadUnits()
    {
        Units = Editor.Sequences.Where(s => !string.IsNullOrEmpty(s.UnitId))
            .Select(s => new ProcessUnit(ScreenNames.UnitOrSequence(Project, s.UnitId, s.Id), s)).ToArray();
        if (Unit is null && Units.Count > 0) Editor.SelectedSequence = Units[0].Sequence;
        Refresh();
    }

    private void Refresh()
    {
        Invalidate();
        var previous = Device?.Id;
        var unit = Unit;
        _ports = unit is null ? [] : Ports(Project, unit.Sequence);
        Destinations = unit is null ? [] : unit.Sequence.Steps.Select(step => ScreenNames.Step(unit.Sequence, step.Id)).ToArray();
        Before = Destinations.Length - 1;
        Devices = unit is null ? [] : SequenceDraftActions.Parts(Project, unit.Sequence.UnitId!)
            .Where(part => part.Kind == LayoutComponentKind.Robot || SequenceDraftActions.Options(part.Kind).Length != 0).ToArray();
        Device = Devices.FirstOrDefault(item => item.Id == previous) ?? Devices.FirstOrDefault();
        Signals = _ports.Where(port => port.Kind is nameof(SequenceAuthoringTargetKind.DigitalInput) or nameof(SequenceAuthoringTargetKind.DigitalOutput))
            .Select(port => new ProcessChoice(port.Id, port.Label, Invalidate)).ToArray();
        var groups = new List<ProcessGroup>();
        var run = _main.RunHistory.Runs.Where(entry => entry.Record.RecipeId == Project.Id &&
                (entry.Record.StepDurations?.Any(step => step.SequenceId == Sequence?.Id) == true ||
                 entry.Record.ConditionSteps?.Any(step => step.SequenceId == Sequence?.Id && step.End == RunConditionStepEnd.Completed) == true))
            .MaxBy(entry => entry.Record.StartedAtUtc);
        TimingSource = run is null ? T("NoRun") : F("Run", run.RunLabel);
        var prior = run?.AppliedRecipe?.Sequences.FirstOrDefault(s => s.Id == Sequence?.Id);
        var times = run?.Record.ConditionSteps?.Where(s => s.SequenceId == Sequence?.Id && s.End == RunConditionStepEnd.Completed && s.EndTime.HasValue)
            .GroupBy(s => s.StepId).ToDictionary(g => g.Key, g => g.Average(s => (s.EndTime!.Value - s.StartTime).TotalSeconds)) ?? [];
        foreach (var duration in run?.Record.StepDurations ?? [])
            if (duration.SequenceId == Sequence?.Id && duration.Completions > 0 && duration.Total >= TimeSpan.Zero)
                times[duration.StepId] = duration.Total.TotalSeconds / duration.Completions;
        foreach (var item in Editor.Steps.Where(item => !item.IsTerminal && unit is not null))
        {
            var step = unit!.Sequence.Steps.First(s => s.Id == item.Id);
            var title = step.ProcessName ?? T("Ungrouped");
            if (groups.Count == 0 || groups[^1].Title != title) groups.Add(new(title, []));
            var original = prior?.Steps.FirstOrDefault(s => s.Id == step.Id && s.Action == step.Action && s.TargetId == step.TargetId);
            string actual = original is not null && times.TryGetValue(step.Id, out var elapsed) && elapsed >= 0 ? $"{elapsed:0.###} s" : "—";
            var summary = $"#{item.Order:00}  {item.DisplayName}  ·  {item.StepListTargetText}";
            if (step.Action == Kind.Loop) summary += $"  ×{step.Parameter}";
            if (step.ArrayMove is { } grid) summary += $"  {(grid.IsRow ? "Y" : "X")} {grid.Pitch:+0.###;-0.###;0}";
            if (step.AdditionalSignals is { Count: > 0 } extra)
            {
                var conditions = step.Action == Kind.Loop ? extra : extra.Prepend(new(step.TargetId, step.Parameter is "true" or "1"));
                summary += "  ·  " + string.Join(step.AnySignal ? " OR " : " AND ", conditions.Select(c =>
                    $"{_ports.FirstOrDefault(p => p.Id == c.SignalId)?.Label ?? T("Missing")} {(c.ExpectedValue ? "ON" : "OFF")}"));
            }
            groups[^1].Steps.Add(new(item.Id, summary + Environment.NewLine + F("Time", Estimate(item, step), actual), SelectionChanged, Editor.SelectedStep?.Id == item.Id));
        }
        Groups = groups;
        RefreshLinks();
        if (unit is null) Status = T("UnitRequired");
        RaiseAllPropertiesChanged();
    }

    private string Estimate(SequenceStepEditorItem item, Step step)
    {
        if (step.Action == Kind.Delay && Number(step.Parameter, out var seconds)) return $"{seconds:0.###} s";
        if (step.Action == Kind.TriggerCamera && Project.Devices.FirstOrDefault(d => d.Id == step.TargetId)?.Camera is { } camera)
        {
            double exposure = camera.ExposureMicroseconds is int us ? us / 1000d : camera.ExposureDelayMilliseconds;
            return $"~{(exposure + camera.TransferDelayMilliseconds) / 1000d:0.###} s";
        }
        if (step.Action == Kind.WaitAxisDone && Editor.Steps.ElementAtOrDefault(item.Order - 2) is { Action: Kind.MoveAxis } move &&
            move.TargetId == step.TargetId && !move.WaitForAxisCompletion)
            return SequenceEditorViewModel.EstimateMoveDurationText(Editor.Steps, move) ?? "—";
        return SequenceEditorViewModel.EstimateMoveDurationText(Editor.Steps, item) ?? "—";
    }

    private void Invalidate()
    {
        _plan = null;
        Status = "";
    }

    private void SelectionChanged()
    {
        Invalidate();
        OnPropertyChanged(nameof(Selection));
        if (ReplaceSelected) RefreshLinks();
    }

    private List<Step> Selected(SequenceDefinition sequence)
    {
        var ids = Checked.Select(row => row.Id).ToHashSet();
        return sequence.Steps.Where(step => ids.Contains(step.Id)).ToList();
    }

    private IReadOnlyList<Step>? MappingSteps()
    {
        if (!ReplaceSelected) return Block?.Steps;
        return Sequence is { } sequence ? Selected(sequence) : null;
    }

    private IReadOnlyDictionary<string, bool> TeachingChoices() => TeachingConflicts.Where(item => item.UseTarget.HasValue)
        .ToDictionary(item => item.StepId, item => item.UseTarget!.Value, StringComparer.Ordinal);

    private void RefreshTeachingConflicts(bool resetChoices)
    {
        var conflicts = new List<ProcessTeachingConflict>();
        var steps = MappingSteps();
        if (steps is { Count: > 0 })
        {
            var sequence = ReplaceSelected ? Sequence! : new SequenceDefinition { Steps = steps.ToList() };
            foreach (var step in steps)
            {
                if (!TryGetTeachingConflict(Project, step, Connections, out var original, out var taught, out var unit)) continue;
                string title = $"{ScreenNames.Step(sequence, step.Id)} · {step.TeachingPositionName}";
                conflicts.Add(new(step.Id, title, original, taught, unit, () =>
                {
                    Invalidate();
                    OnPropertyChanged(nameof(Compatibility));
                }));
            }
        }

        if (!resetChoices && TeachingConflicts.Select(item => (item.StepId, item.Title, item.Original, item.Taught, item.Unit))
            .SequenceEqual(conflicts.Select(item => (item.StepId, item.Title, item.Original, item.Taught, item.Unit)))) return;
        TeachingConflicts = conflicts;
        OnPropertyChanged(nameof(TeachingConflicts));
        OnPropertyChanged(nameof(Compatibility));
    }

    private void FilterBlocks()
    {
        var previous = Block;
        string query = Search.Trim();
        bool MatchesQuery(string? value) => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        Matches = Blocks.Where(block => MatchesQuery(block.Name) || block.Steps.Any(step => MatchesQuery(step.Name)) ||
            block.Ports.Any(port => MatchesQuery(port.Label))).ToArray();
        OnPropertyChanged(nameof(Matches));
        Block = Matches.FirstOrDefault(block => block == previous) ?? Matches.FirstOrDefault();
        OnPropertyChanged(nameof(BlockPreview));
    }

    private void RefreshLinks()
    {
        IEnumerable<ProcessPort> sources = Block?.Ports ?? [];
        if (ReplaceSelected)
        {
            var references = Sequence is null ? [] : Selected(Sequence).SelectMany(References).ToHashSet();
            sources = _ports.Where(port => references.Contains(port.Id));
        }
        Connections = sources.Select(source =>
        {
            var options = _ports.Where(target => Compatible(source, target)).ToArray();
            var initial = ReplaceSelected || Block?.Recipe == Project.Id ? options.FirstOrDefault(item => item.Id == source.Id) : null;
            return new ProcessConnection(source, options, initial, () =>
            {
                Invalidate();
                RefreshTeachingConflicts(resetChoices: true);
            });
        }).ToArray();
        OnPropertyChanged(nameof(Connections));
        OnPropertyChanged(nameof(BlockPreview));
        RefreshTeachingConflicts(resetChoices: true);
    }

    private void Save()
    {
        Invalidate();
        if (Unit is null || Sequence is null || !Checked.Any() || string.IsNullOrWhiteSpace(Name)) { Status = T("NameRequired"); return; }
        var steps = Selected(Sequence);
        var ids = steps.Select(s => s.Id).ToHashSet();
        var refs = steps.SelectMany(References).ToHashSet();
        var ports = _ports.Where(port => refs.Contains(port.Id)).ToList();
        var terminal = Sequence.Steps.LastOrDefault(s => s.Action == Kind.Complete)?.Id;
        if (ports.Count != refs.Count || steps.Any(s => !string.IsNullOrEmpty(s.MaterialPositionId) ||
            (s.FailureStepId is { Length: > 0 } failure && failure != terminal && !ids.Contains(failure)) ||
            (s.ErrorStepId is { Length: > 0 } error && !ids.Contains(error)) ||
            (s.CorrectionCaptureStepId is { Length: > 0 } capture && !ids.Contains(capture)) ||
            (s.ArrayMove is { } grid && !ids.Contains(grid.LoopId)))) { Status = T("IncludeLinks"); return; }
        var block = new ProcessBlock(Name.Trim(), Project.Id, terminal, Copy(steps), ports);
        AccessLibrary(() =>
        {
            if (!_library.Add(block)) { Status = T("Duplicate"); return; }
            Blocks = _library.Load();
            OnPropertyChanged(nameof(Blocks));
            ReplaceSelected = false;
            _search = "";
            OnPropertyChanged(nameof(Search));
            FilterBlocks();
            Block = Blocks.First(item => item.Name == block.Name);
            Status = F("Saved", block.Name, steps.Count);
        });
    }

    private void AccessLibrary(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Status = T("LibraryError");
        }
    }

    private void Review(string action)
    {
        Invalidate();
        if (Unit is null || Sequence is not { } sequence || !Editor.CanOpenSequenceDraft()) { Status = T("UnitRequired"); return; }
        if (action == "Connect") RefreshTeachingConflicts(resetChoices: false);
        var signals = Signals.Where(s => s.Selected).Select(s => new ProcessSignal(s.Id, s.On)).ToList();
        string message;
        if (action == "Add" || action == "Wait")
        {
            IReadOnlyList<Step> steps;
            if (action == "Wait")
            {
                if (signals.Count == 0) { Status = T("NeedSignal"); return; }
                steps = [new() { Name = T("Wait"), Action = Kind.WaitSignal, TargetId = signals[0].SignalId,
                    Parameter = signals[0].ExpectedValue ? "true" : "false", TimeoutMs = 5000,
                    AdditionalSignals = signals.Count > 1 ? signals.Skip(1).ToList() : null, AnySignal = signals.Count > 1 && AnySignal }];
            }
            else if (Operation?.Robot is { } robot)
                steps = SequenceStepTemplateCatalog.CreateRobotSteps(robot.Kind, robot.RobotName, robot.Robot, robot.Point, 1, UnitSequenceGenerationWorkflow.StepName);
            else if (Device is { } device && Operation?.Action is { } code)
                steps = SequenceDraftActions.Build(Project, device, code, Number(Target, out double value) ? value : null);
            else steps = [];
            if (steps.Count == 0) { Status = T("NoCommand"); return; }
            if (!SequenceDraftInsertion.TryCreate(Project, sequence, Anchor?.Id, SequenceInsertBranchPath.None, steps,
                out _plan, out message, Editor.DraftRevision)) { Status = message; return; }
        }
        else if (action == "Connect" && !ReplaceSelected)
        {
            if (Block is null) { Status = T("ChooseBlock"); return; }
            var steps = Copy(Block.Steps);
            if (Remap(Project, steps, Connections, TeachingChoices()) is { } issue) { Status = OpenVisionLanguageService.T(issue); return; }
            if (!SequenceClipboardPaste.TryCreate(Project, sequence, Anchor?.Id, steps, Block.Terminal, Editor.DraftRevision, out _plan, out message) ||
                _plan!.Added.Count != steps.Count) { _plan = null; Status = T("MissingLink"); return; }
        }
        else
        {
            var store = new ProjectDocumentStore();
            string source = store.Serialize(Project);
            var candidate = store.Load(source);
            var graph = candidate.Sequences.Single(s => s.Id == sequence.Id);
            var selected = Selected(graph);
            if (selected.Count == 0 || graph.Steps.IndexOf(selected[^1]) - graph.Steps.IndexOf(selected[0]) != selected.Count - 1)
            { Status = T("Linear"); return; }
            string? issue = null;
            switch (action)
            {
                case "CopySection":
                case "MoveSection":
                    issue = PlaceSection(graph, selected, Before, action == "CopySection");
                    break;
                case "Group":
                    if (string.IsNullOrWhiteSpace(Name)) { Status = T("NameRequired"); return; }
                    foreach (var step in selected) step.ProcessName = Name.Trim();
                    break;
                case "Ungroup":
                    foreach (var step in selected) step.ProcessName = null;
                    break;
                case "Connect":
                    issue = Remap(Project, selected, Connections, TeachingChoices());
                    break;
                case "Repeat":
                    if (!int.TryParse(Rows, out int rows) || !int.TryParse(Columns, out int columns) || rows < 1 || columns < 1 ||
                        (long)rows * columns > 1000 || !Number(XPitch, out double dx) || !Number(YPitch, out double dy))
                    { Status = T("Count"); return; }
                    issue = Repeat(Project, graph, selected, rows, columns, dx, dy, signals, AnySignal);
                    break;
                case "Join":
                    issue = Join(graph, selected);
                    break;
                case "Condition":
                    if (selected.Count != 1 || selected[0].Action is not (Kind.WaitSignal or Kind.IfSignal or Kind.Loop))
                    { Status = T("SelectCondition"); return; }
                    var target = selected[0];
                    if (target.Action != Kind.Loop)
                    {
                        if (signals.Count == 0) { Status = T("NeedSignal"); return; }
                        target.TargetId = signals[0].SignalId;
                        target.Parameter = signals[0].ExpectedValue ? "true" : "false";
                        signals.RemoveAt(0);
                    }
                    target.AdditionalSignals = signals.Count == 0 ? null : signals;
                    target.AnySignal = signals.Count > 0 && AnySignal;
                    break;
                default: return;
            }
            if (issue is not null) { Status = OpenVisionLanguageService.T(issue); return; }
            if (SequenceDraftInsertion.IntroducedError(Project, candidate) is not null) { Status = T("Invalid"); return; }
            _plan = new(Project, source, Editor.DraftRevision, graph, selected, false);
        }
        var plan = _plan!;
        Status = F("Review", T(action), plan.Added.Count, plan.Definition.Steps.IndexOf(plan.Added[0]) + 1) + Environment.NewLine +
            string.Join(" → ", plan.Added.Select(s => ScreenNames.Step(plan.Definition, s.Id) + (s.Action == Kind.Loop ? $" ×{s.Parameter}" : "")));
        if (action == "Connect")
        {
            Status += Environment.NewLine + (TeachingConflicts.Count == 0 ? T("Kept") : T("TeachingReview")) + " " +
                string.Join(" · ", Connections.Select(link => $"{link.Source.Label} → {link.Target!.Label}"));
            foreach (var conflict in TeachingConflicts)
                Status += Environment.NewLine + $"{conflict.Title} · {conflict.SelectedValue}";
        }
    }

    private void Apply()
    {
        if (_plan is not { } plan) return;
        Invalidate();
        if (!Editor.TryApplySequenceDraft(plan, T("Edit"), T("Applied")))
        {
            LoadUnits();
            Status = OpenVisionLanguageService.T("Seq.Draft.Stale");
            return;
        }
        Refresh();
        Status = T("Applied");
    }

    private void History(ICommand command)
    {
        if (!command.CanExecute(null)) return;
        command.Execute(null);
        LoadUnits();
    }
}
