using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class CommissioningDeskViewModel : ViewModelBase, IDisposable
{
    private readonly MachineProjectDocument _project;
    private readonly string _session;
    private readonly DispatcherTimer _timer;
    private readonly List<SequenceStepDefinition> _recorded = [];
    private readonly Dictionary<string, LayoutClearance> _travel = [];
    private readonly MachineLayoutDefinition? _layout;
    private SimulationSnapshot? _observed;
    private long _revision;
    private bool _disposed;
    private bool _sending;
    private CancellationTokenSource? _trial;
    private SequenceDefinition? _review;
    private string? _reviewSource;
    private DeskChoice? _axis;
    private DeskChoice? _sequence;
    private string _target = "0";
    private bool _hasTargetError;
    private string _notice = "";
    private string _log = "";
    private string _rangeResult = "";
    private string _waiting = "";
    private string _overlap = "";
    private string _forced = "";
    private string _feedback = "";
    private int _first;
    private int _last;
    private string _repeat = "2";
    private DeskBranchChoice _branchChoice;
    private DeskRangeImage? _rangeImage;

    public CommissioningDeskViewModel(MainViewModel main)
    {
        Main = main;
        _project = main.CurrentProject;
        _revision = main._projectLifecycle.Revision;
        _session = main._projectLifecycle.SessionId;
        _layout = MachineLayoutViewModel.ResolveDefinition(_project);
        var parts = _layout?.Components ?? [];
        Axes = parts.Where(item => item.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)
            .Where(item => _project.Axes.Any(axis => axis.Id == item.BehaviorBindingId)).Select(Choice).ToArray();
        Cylinders = parts.Where(item => item.Kind == LayoutComponentKind.PneumaticCylinder).Select(Choice).ToArray();
        Conveyors = parts.Where(item => item.Kind == LayoutComponentKind.Conveyor).Select(Choice).ToArray();
        Axis = Axes.FirstOrDefault();
        Cylinder = Cylinders.FirstOrDefault();
        Conveyor = Conveyors.FirstOrDefault();
        Input = Inputs.FirstOrDefault();
        History = new CommissioningHistory(main.RunHistory.Selected ?? main.RunHistory.Runs.FirstOrDefault());
        BranchChoices = [new(null, Text("BranchActual")), new(true, Text("BranchForceOk")), new(false, Text("BranchForceNg"))];
        _branchChoice = BranchChoices[0];
        SendCommand = new(parameter => SendAsync(parameter as string ?? ""),
            parameter => CanSend(parameter as string ?? ""), _ => Notice = Text("Rejected"));
        ReviewCommand = new(_ => Review(), _ => CanConvert);
        ApplyCommand = new(_ => Apply(), _ => _review is not null && CanConvert);
        ClearCommand = new(_ => Clear(), _ => _recorded.Count > 0 && !Sending);
        RepeatCommand = new(_ => RepeatAsync(), _ => CanEdit && Sequence is not null && Runner is not null,
            _ => RangeResult = WithRangeContext(RangeContext(), Text("TrialFailed")));
        CancelCommand = new(_ => _trial?.Cancel(), _ => _trial is not null);
        LoadSequences();
        if (Runner is null) RangeResult = Text("NoTrial");
        _timer = new DispatcherTimer(DispatcherPriority.Background, main._uiDispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += Tick;
        Refresh();
        _timer.Start();
    }

    public MainViewModel Main { get; }
    public CommissioningHistory History { get; }
    public IReadOnlyList<DeskChoice> Axes { get; }
    public IReadOnlyList<DeskChoice> Cylinders { get; }
    public IReadOnlyList<DeskChoice> Conveyors { get; }
    public IEnumerable<DigitalIoSignalItemViewModel> Inputs => Main.DigitalIo.Signals.Where(signal => signal.IsInput);
    public DigitalIoSignalItemViewModel? Input { get; set; }
    public DeskChoice? Axis
    {
        get => _axis;
        set
        {
            if (!SetProperty(ref _axis, value)) return;
            ClearTargetError();
            OnPropertyChanged(nameof(TargetUnit));
            OnPropertyChanged(nameof(TargetRange));
        }
    }

    private VirtualAxisDefinition? SelectedAxis
    {
        get
        {
            var id = _layout?.Components.FirstOrDefault(part => part.Id == Axis?.Id)?.BehaviorBindingId;
            return id is null ? null : _project.Axes.FirstOrDefault(axis => axis.Id == id);
        }
    }

    public string TargetUnit => SelectedAxis is { } axis ? AxisDisplay.Unit(axis) : "";
    public string TargetRange => SelectedAxis is { } axis ? AxisDisplay.Range(axis) : "";


    public DeskChoice? Cylinder { get; set; }
    public DeskChoice? Conveyor { get; set; }
    public string Target
    {
        get => _target;
        set
        {
            if (SetProperty(ref _target, value)) ClearTargetError();
        }
    }
    public bool Sending { get => _sending; private set { if (SetProperty(ref _sending, value)) UpdateCommands(); } }
    public bool Idle => !Sending && _trial is null;
    public bool IsReviewSuggested => _review is null && CanConvert;
    public string Forced { get => _forced; private set => SetProperty(ref _forced, value); }
    public string Waiting { get => _waiting; private set => SetProperty(ref _waiting, value); }
    public string Overlap { get => _overlap; private set => SetProperty(ref _overlap, value); }
    public string Feedback { get => _feedback; private set => SetProperty(ref _feedback, value); }
    public string Notice
    {
        get => _notice;
        private set => SetNotice(value);
    }
    public string Log { get => _log; private set => SetProperty(ref _log, value); }
    public string RangeResult { get => _rangeResult; private set => SetProperty(ref _rangeResult, value); }
    public IReadOnlyList<DeskChoice> Sequences { get; private set; } = [];
    public IReadOnlyList<DeskChoice> Steps { get; private set; } = [];
    public IReadOnlyList<DeskBranchChoice> BranchChoices { get; }
    public IReadOnlyList<DeskRangeImage> RangeImages { get; private set; } = [];
    public bool HasInspectionBranch => IsRangeSelected && Definition is { } sequence &&
        sequence.Steps.Take(LastTrialIndex + 1).Any(step => step.Action == SequenceStepAction.BranchInspection);
    public bool HasRangeImages => RangeImages.Count > 0;
    public bool IsBranchForced => HasInspectionBranch && BranchChoice.ForcePass.HasValue;
    public bool CanChooseRangeImage => Idle && !IsBranchForced;
    public DeskBranchChoice BranchChoice
    {
        get => _branchChoice;
        set
        {
            if (_trial is not null || !HasInspectionBranch || value is null || !BranchChoices.Contains(value) ||
                !SetProperty(ref _branchChoice, value)) return;
            if (IsBranchForced) SetProperty(ref _rangeImage, null, nameof(RangeImage));
            OnPropertyChanged(nameof(IsBranchForced));
            OnPropertyChanged(nameof(CanChooseRangeImage));
            OnPropertyChanged(nameof(RangeReview));
            RangeResult = "";
        }
    }
    public DeskRangeImage? RangeImage
    {
        get => _rangeImage;
        set
        {
            if (!CanChooseRangeImage || value is not null && !RangeImages.Contains(value) || !SetProperty(ref _rangeImage, value)) return;
            OnPropertyChanged(nameof(RangeReview));
            RangeResult = "";
        }
    }
    public DeskChoice? Sequence
    {
        get => _sequence;
        set
        {
            if (_trial is not null || !SetProperty(ref _sequence, value)) return;
            _review = null;
            Log = string.Join(Environment.NewLine, _recorded.Select(step => step.Name));
            Steps = Definition is { } sequence ? sequence.Steps.Where(step => step.Action is not
                (SequenceStepAction.Complete or SequenceStepAction.None)).Select(step => new DeskChoice(step.Id, ScreenNames.Step(sequence, step.Id))).ToArray() : [];
            OnPropertyChanged(nameof(Steps));
            SetProperty(ref _first, 0, nameof(First));
            SetProperty(ref _last, Math.Min(Steps.Count - 1, 1), nameof(Last));
            RangeChanged();
            UpdateCommands();
        }
    }
    public int First { get => _first; set { if (_trial is null && SetProperty(ref _first, value)) RangeChanged(); } }
    public int Last { get => _last; set { if (_trial is null && SetProperty(ref _last, value)) RangeChanged(); } }
    public string Repeat { get => _repeat; set { if (_trial is null && SetProperty(ref _repeat, value)) RangeResult = ""; } }
    public string RangeReview
    {
        get
        {
            if (!IsRangeSelected || Definition is not { } sequence) return OpenVisionLanguageService.T("Sequence.Range.Select");
            if (HasInspectionBranch || HasRangeImages)
            {
                var trial = PrepareRange(sequence, out var error);
                return trial?.Review ?? WithRangeContext(RangeContext(), error ?? Text("TrialFailed"));
            }
            return string.Join(Environment.NewLine, Steps.Take(Last + 1).Select((step, index) =>
                (index == First ? OpenVisionLanguageService.T("Sequence.Range.Selected") + Environment.NewLine : "") + step.Label));
        }
    }
    public AsyncRelayCommand SendCommand { get; }
    public RelayCommand ReviewCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand ClearCommand { get; }
    public AsyncRelayCommand RepeatCommand { get; }
    public RelayCommand CancelCommand { get; }
    private SequenceDefinition? Definition => _project.Sequences.FirstOrDefault(item => item.Id == Sequence?.Id);
    private bool IsRangeSelected => First >= 0 && Last > First && Last < Steps.Count;
    private int LastTrialIndex => IsRangeSelected && Definition is { } sequence ? sequence.Steps.FindIndex(step => step.Id == Steps[Last].Id) : -1;
    private static IRecipeDryRun? Runner => MachineModules.Current.Get<IRecipeDryRun>();
    private SimulationSnapshot Snapshot => Main._simulationSession.Engine.CurrentSnapshot;
    private bool Current => !_disposed && _project == Main.CurrentProject && _session == Main._projectLifecycle.SessionId &&
        _revision == Main._projectLifecycle.Revision && Main.CanNavigateSequenceUnits && !Main.HasPendingPropertyInput &&
        !Main.SequenceEditor.HasPendingStepDraft && !Main.IsValidationBusy && !Main.IsStationUnitEditorOpen &&
        !Main.IsBulkMoveEditorOpen && !Main.Layout.IsHintPicking && !Main.Layout.IsHintDragging &&
        Main.Layout.SelectedComponentEditor?.Teaching?.IsBatchReview != true && !Main.IsDryRunPlaybackActive;
    private bool CanEdit => Current && Idle && Main.IsSceneEditable && !Main.IsEditLockedByRun &&
        !Main.HasActiveSimulationRun && Main._layoutAuthoring.CanApplyDefinitionChange;
    private bool CanConvert => CanEdit && Main.Navigation.HasSequenceEditing && _recorded.Count > 0;

    private void LoadSequences()
    {
        Sequences = _project.Sequences.Select(item => new DeskChoice(item.Id, ScreenNames.Sequence(_project, item.Id))).ToArray();
        OnPropertyChanged(nameof(Sequences));
        _sequence = null;
        Sequence = Sequences.FirstOrDefault(item => item.Id == Main.SequenceEditor.SelectedSequence?.Id) ?? Sequences.FirstOrDefault();
    }

    private static DeskChoice Choice(LayoutComponentDefinition component) => new(component.Id,
        string.IsNullOrWhiteSpace(component.Name) || component.Name == component.Id ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : component.Name);

    private void SetNotice(string message, bool targetError = false)
    {
        _hasTargetError = targetError;
        SetProperty(ref _notice, message, nameof(Notice));
    }

    private void ClearTargetError()
    {
        if (_hasTargetError) Notice = "";
    }

    private bool CanSend(string action)
    {
        // SimulationRunRecorder also assigns an active run to real-time manual control.
        if (!Current || !Idle || Main.HasActiveSimulationRun && Snapshot.ControlOwner != SimulationControlOwner.Manual ||
            Main._simulationSession.RunControl.IsBusy ||
            Snapshot.AutomaticRun.IsActive || Snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running)) return false;
        if (action == "end") return Snapshot.ControlOwner == SimulationControlOwner.Manual;
        if (Main.IsRunning && Snapshot.ControlOwner != SimulationControlOwner.Manual) return false;
        return action switch
        {
            "move" or "stop" => Axis is not null,
            "extend" or "retract" => Cylinder is not null,
            "run" or "reverse" or "halt" => Conveyor is not null,
            "start" => Snapshot.ControlOwner != SimulationControlOwner.Manual && _layout?.Components.Any(item =>
                item.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage or LayoutComponentKind.DigitalSensor
                    or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.Conveyor) == true,
            _ => false
        };
    }

    internal async Task SendAsync(string action)
    {
        if (!CanSend(action)) return;
        Sending = true;
        try
        {
            if (action == "end")
            {
                var runtime = Snapshot;
                if (!await Main.ManualEquipment.PauseInspectorControlAsync() || !Current ||
                    Snapshot.RuntimeGeneration != runtime.RuntimeGeneration || Snapshot.ControlOwner != SimulationControlOwner.Manual)
                {
                    Notice = Text("Rejected");
                    return;
                }
                await Main.BeginDesignModeTransitionAsync(new(runtime.ProjectId, runtime.RuntimeGeneration));
                Notice = Main.IsSceneEditable ? Text("Ended") : Text("Rejected");
                return;
            }
            var choice = action switch
            {
                "move" or "stop" => Axis,
                "extend" or "retract" => Cylinder,
                "start" => Axis ?? Cylinder ?? Conveyor ?? _layout?.Components.Where(item => item.Kind == LayoutComponentKind.DigitalSensor).Select(Choice).FirstOrDefault(),
                _ => Conveyor
            };
            var part = _layout?.Components.FirstOrDefault(item => item.Id == choice?.Id);
            if (part is null || choice is null) return;
            var axis = _project.Axes.FirstOrDefault(item => item.Id == part.BehaviorBindingId);
            double target = 0;
            if (action == "move" && (axis is null ||
                !(double.TryParse(Target, NumberStyles.Float, CultureInfo.CurrentCulture, out target) ||
                  double.TryParse(Target, NumberStyles.Float, CultureInfo.InvariantCulture, out target)) || !TeachingPath.InRange(axis, target)))
            {
                SetNotice(Text("InvalidTarget", TargetRange), targetError: true);
                return;
            }

            Main.Navigation.IsEquipmentWorkspace = true;
            Main.Layout.Select(part.Id, singleDevice: true);
            if (Main.Layout.SelectedItem?.Id != part.Id || !await Main.ManualEquipment.PrepareInspectorActionAsync() ||
                !Current || Main.Layout.SelectedItem?.Id != part.Id || Snapshot.ControlOwner != SimulationControlOwner.Manual ||
                Snapshot.ProjectId != _project.Id)
            {
                Notice = Main.ManualEquipment.ManualControlHintText;
                return;
            }

            if (action == "start") { Notice = Text("Started"); return; }
            var expected = new SimulationRuntimeIdentity(_project.Id, Snapshot.RuntimeGeneration);
            string key = action switch
            {
                "move" => "Axis.ActionMove", "stop" => "Axis.ActionStop",
                "extend" => "Cylinder.ActionExtend", "retract" => "Cylinder.ActionRetract",
                "run" => "Conveyor.ActionRunForward", "reverse" => "Conveyor.ActionRunReverse", _ => "Conveyor.ActionStop"
            };
            var commands = Main.StudioHost.Commands;
            var result = action switch
            {
                "move" => await commands.SendAsync(new MoveAbsoluteCommand(axis!.Id, target) { ExpectedRuntime = expected }, key, StudioCommandTarget.Axis),
                "stop" => await commands.SendAsync(new StopAxisCommand(axis!.Id) { ExpectedRuntime = expected }, key, StudioCommandTarget.Axis),
                "extend" or "retract" => await commands.SendAsync(new SetCylinderCommand(part.Id, action == "extend") { ExpectedRuntime = expected }, key, StudioCommandTarget.Cylinder),
                _ => await commands.SendAsync(new SetConveyorCommand(part.Id, action != "halt", action == "reverse" ? ConveyorDirection.Reverse : ConveyorDirection.Forward)
                    { ExpectedRuntime = expected }, key, StudioCommandTarget.Conveyor)
            };
            if (!Current || !result.IsAccepted || Snapshot.RuntimeGeneration != expected.RuntimeGeneration)
            {
                Notice = Text("Rejected");
                return;
            }
            var title = $"{choice.Label} · {OpenVisionLanguageService.T(key)}";
            Notice = title + " · " + Text("Accepted");
            if (action == "move")
                _recorded.Add(new() { Name = $"{title} {target} {axis!.Unit}", Action = SequenceStepAction.MoveAxis, TargetId = axis.Id,
                    Parameter = target.ToString("R", CultureInfo.InvariantCulture), WaitForAxisCompletion = true });
            else if (action == "stop")
                _recorded.Remove(_recorded.LastOrDefault(step => step.TargetId == axis!.Id)!);
            else if (action is "extend" or "retract")
            {
                var cylinder = _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Cylinder;
                var sensor = action == "extend" ? cylinder?.ExtendedSensorChannelId : cylinder?.RetractedSensorChannelId;
                if (cylinder is null || string.IsNullOrWhiteSpace(cylinder.ExtendCommandChannelId) || string.IsNullOrWhiteSpace(sensor))
                {
                    Notice = Text("Unlinked");
                    return;
                }
                _recorded.Add(new() { Name = title, Action = SequenceStepAction.SetSignal, TargetId = cylinder.ExtendCommandChannelId, Parameter = action == "extend" ? "true" : "false" });
                _recorded.Add(new() { Name = Text("WaitFor", ScreenNames.Signal(_project, sensor)), Action = SequenceStepAction.WaitSignal, TargetId = sensor, Parameter = "true" });
            }
            _review = null;
            Log = string.Join(Environment.NewLine, _recorded.Select(step => step.Name));
        }
        finally { Sending = false; if (!_disposed) Refresh(); }
    }

    private void Review()
    {
        if (!CanConvert) return;
        _review = null;
        var original = Definition;
        if (original is null && _project.Sequences.Count != 0) { Notice = Text("SelectSequence"); return; }
        _reviewSource = JsonSerializer.Serialize(original);
        var sequence = original is null
            ? new SequenceDefinition { Id = Guid.NewGuid().ToString("N"), Name = Text("NewSequence"),
                Steps = [new() { Id = "end", Action = SequenceStepAction.Complete, Name = Text("Complete") }] }
            : JsonSerializer.Deserialize<SequenceDefinition>(_reviewSource)!;
        var editor = new SequenceDefinitionEditor();
        string? previous = null;
        foreach (var recorded in _recorded)
        {
            var step = JsonSerializer.Deserialize<SequenceStepDefinition>(JsonSerializer.Serialize(recorded))!;
            step.Id = Guid.NewGuid().ToString("N");
            var added = previous is null ? editor.InsertAtFront(sequence, step) : editor.InsertAfterKeepingLinks(sequence, previous, step);
            if (!added.IsAccepted) { Notice = Text("Unlinked"); return; }
            previous = step.Id;
        }
        if (!new SequenceCompiler().Compile(sequence, new SequenceAuthoringTargetCatalog().BuildCompilationTargets(_project)).IsSuccess)
        {
            Notice = Text("Unlinked");
            return;
        }
        _review = sequence;
        Log = Text("Insert", Sequence?.Label ?? sequence.Name, _recorded.Count) + Environment.NewLine +
            string.Join(Environment.NewLine, sequence.Steps.Take(_recorded.Count).Select(step => ScreenNames.Step(sequence, step.Id)));
        Notice = Text("ReviewFirst");
        UpdateCommands();
    }

    private void Apply()
    {
        if (!CanConvert || _review is not { } proposal || JsonSerializer.Serialize(Definition) != _reviewSource) return;
        if (!Main._layoutAuthoring.TryCommitSequenceEdit(() =>
        {
            if (Definition is { } original) original.Steps = proposal.Steps;
            else _project.Sequences.Add(proposal);
        })) return;
        Main.RefreshDefinitionPresentation(Main.Layout.SelectedItem?.Id);
        if (_revision == Main._projectLifecycle.Revision) Main.MarkProjectChanged();
        _revision = Main._projectLifecycle.Revision;
        Main.InvalidateCommands();
        Clear();
        LoadSequences();
        Notice = Text("Applied");
    }

    private void Clear()
    {
        _review = null;
        _recorded.Clear();
        Log = Notice = "";
        UpdateCommands();
    }

    private void RangeChanged()
    {
        SetProperty(ref _branchChoice, BranchChoices[0], nameof(BranchChoice));
        SetProperty(ref _rangeImage, null, nameof(RangeImage));
        int last = LastTrialIndex;
        RangeImages = last >= 0 && Definition is { } sequence
            ? SequenceRangeTrial.TrialImages(_project, sequence, last).Select((item, index) =>
                new DeskRangeImage(item.File, $"{index + 1} · {Path.GetFileName(item.File)}")).ToArray() : [];
        OnPropertyChanged(nameof(HasInspectionBranch));
        OnPropertyChanged(nameof(IsBranchForced));
        OnPropertyChanged(nameof(RangeImages));
        OnPropertyChanged(nameof(HasRangeImages));
        OnPropertyChanged(nameof(CanChooseRangeImage));
        OnPropertyChanged(nameof(RangeReview));
        RangeResult = "";
    }

    private SequenceRangeTrial? PrepareRange(SequenceDefinition sequence, out string? error)
    {
        var ids = Steps.Skip(First).Take(Last - First + 1).Select(step => step.Id).ToArray();
        return SequenceRangeTrial.Prepare(_project, sequence, ids, out error, allowStandalone: true,
            forcePass: HasInspectionBranch ? BranchChoice.ForcePass : null, projectPath: Main.CurrentProjectPath, imageFile: RangeImage?.File);
    }

    private string RangeContext()
    {
        var labels = new List<string>();
        if (HasInspectionBranch) labels.Add(IsBranchForced ? Text("BranchForcedResult", BranchChoice.Label) : BranchChoice.Label);
        if (RangeImage is { } image) labels.Add(Text("RangeImageResult", image.Label));
        return string.Join(Environment.NewLine, labels);
    }

    private static string WithRangeContext(string context, string details) => context.Length == 0 ? details : context + Environment.NewLine + details;

    internal async Task RepeatAsync()
    {
        if (!CanEdit || Runner is not { } runner || Definition is not { } sequence) return;
        string context = RangeContext();
        if (!int.TryParse(Repeat, out var repetitions) || repetitions is < 1 or > 100) { RangeResult = WithRangeContext(context, Text("Count")); return; }
        if (!IsRangeSelected) { RangeResult = OpenVisionLanguageService.T("Sequence.Range.Select"); return; }
        var trial = PrepareRange(sequence, out var error);
        if (trial is null) { RangeResult = WithRangeContext(context, error ?? Text("TrialFailed")); return; }
        using var token = _trial = new CancellationTokenSource();
        var results = new List<string>();
        int started = 0, completed = 0;
        string Summary(int stopped = 0) => Text("RepeatSummary",
            repetitions, started, completed, stopped, repetitions - started);
        try
        {
            RangeResult = WithRangeContext(context, Summary());
            UpdateCommands();
            for (int i = 1; i <= repetitions && Current; i++)
            {
                token.Token.ThrowIfCancellationRequested();
                started++;
                var outcome = await Task.Run(() => trial.ExecuteAsync(runner, token.Token), token.Token);
                if (_disposed || !Current) return;
                results.Add($"{i}/{repetitions} · {outcome.Text}");
                if (outcome.Completed) completed++;
                var details = Summary(started - completed) + Environment.NewLine + string.Join(Environment.NewLine, results);
                RangeResult = outcome.Completed ? details : WithRangeContext(context, details);
                if (!outcome.Completed) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            results.Add(Text("Stopped"));
            RangeResult = WithRangeContext(context, Summary(started - completed) + Environment.NewLine + string.Join(Environment.NewLine, results));
        }
        finally { _trial = null; if (!_disposed) UpdateCommands(); }
    }

    private void Tick(object? sender, EventArgs args) => Refresh();

    private void Refresh()
    {
        var snapshot = Snapshot;
        Forced = string.Join(Environment.NewLine, Main.DigitalIo.Signals.Where(signal => signal.OverrideValue.HasValue)
            .Select(signal => $"{signal.DisplayName} · {signal.ForceText}"));
        if (Input is null || !Main.DigitalIo.Signals.Contains(Input))
        {
            Input = Inputs.FirstOrDefault();
            OnPropertyChanged(nameof(Inputs));
            OnPropertyChanged(nameof(Input));
        }
        if (!Main.AreSimulationObservationsCurrent || snapshot.ProjectId != _project.Id)
        {
            _observed = null;
            Feedback = Waiting = Text("NoLive");
            return;
        }
        var feedback = new List<string>();
        foreach (var axis in snapshot.Axes)
        {
            var definition = _project.Axes.FirstOrDefault(item => item.Id == axis.Id);
            feedback.Add($"{ScreenNames.AxisName(_project, axis.Id)} {axis.Position:0.###} {(definition is null ? "" : AxisDisplay.Unit(definition))}");
        }
        foreach (var part in snapshot.LayoutComponents)
        {
            if (part.CylinderState is not null) feedback.Add($"{part.Name} {part.MotionProgress:P0}");
            else if (part.ConveyorRunning is { } running) feedback.Add($"{part.Name} {(running ? "ON" : "OFF")}");
        }
        Feedback = string.Join(" · ", feedback);
        Waiting = Waits(_project, snapshot);
        if (_layout is null || ReferenceEquals(_observed, snapshot)) return;
        var previous = _observed;
        _observed = snapshot;
        var (device, product) = LayoutClearance.ProductOverlaps(_project, _layout, snapshot, previous).FirstOrDefault();
        if (product is not null)
        {
            string number = EquipmentUnitSlotItem.ProductNumber(product.InstanceId, Main.SceneProductRunNumber);
            if (number == product.InstanceId) number = "";
            Overlap = Text("ProductOverlap", snapshot.SimulationTime.TotalSeconds, Choice(device).Label, number);
            return;
        }
        var moving = snapshot.Axes.Where(axis => axis.State == AxisState.Moving).Select(axis => axis.Id).ToHashSet();
        var cylinders = snapshot.LayoutComponents.Where(item => item.CylinderState is PneumaticCylinderState.Extending or PneumaticCylinderState.Retracting)
            .Select(item => item.Id).ToHashSet();
        if (moving.Count == 0 && cylinders.Count == 0) return;
        foreach (var item in _layout.Components.Where(item => cylinders.Contains(item.Id) || item.Kind == LayoutComponentKind.Camera ||
            item.Kind == LayoutComponentKind.LinearStage && item.BehaviorBindingId is { } id && moving.Contains(id)))
        {
            if (!_travel.TryGetValue(item.Id, out var clearance))
                _travel[item.Id] = clearance = LayoutClearance.Check(_project, _layout, item);
            if (clearance.MovingOverlaps(snapshot).FirstOrDefault() is not { } other) continue;
            Overlap = Text("Overlap", snapshot.SimulationTime.TotalSeconds, Choice(item).Label, Choice(other.Part).Label);
            if (item.VerticalEnvelope is null || other.Part.VerticalEnvelope is null)
                Overlap += " · " + OpenVisionLanguageService.T("Layout.Clearance.Estimate");
            break;
        }
    }

    internal static string Waits(MachineProjectDocument project, SimulationSnapshot snapshot)
    {
        var lines = new List<string>();
        foreach (var cycle in MutualSignalWaitPresentation.Create(project, snapshot))
        {
            lines.Add(cycle.Title);
            lines.AddRange(cycle.Paths.Select(path => path.Text));
        }
        foreach (var active in snapshot.Sequences.Where(item => item.Status == SequenceExecutionStatus.Running))
        {
            var sequence = project.Sequences.FirstOrDefault(item => item.Id == (active.ActiveSequenceId ?? active.SequenceId));
            var step = sequence?.Steps.FirstOrDefault(item => item.Id == active.CurrentStepId);
            if (sequence is null || step is null) continue;
            string reason = "";
            if (step.Action == SequenceStepAction.WaitSignal)
            {
                string Signal(string id, bool expected) => Text("Signal", ScreenNames.Signal(project, id), expected ? "ON" : "OFF",
                    snapshot.Signals.FirstOrDefault(item => item.Id == id) is { } signal ? (signal.Value ? "ON" : "OFF") : "—");
                reason = Signal(step.TargetId, step.Parameter.Trim().ToLowerInvariant() is "true" or "1" or "on");
                foreach (var other in step.AdditionalSignals ?? []) reason += " · " + Signal(other.SignalId, other.ExpectedValue);
            }
            else if (step.Action is SequenceStepAction.WaitAxisDone or SequenceStepAction.MoveAxis)
                reason = ScreenNames.AxisName(project, step.TargetId) + " · " + snapshot.Axes.FirstOrDefault(axis => axis.Id == step.TargetId)?.Position.ToString("0.###");
            else if (step.Action is SequenceStepAction.WaitVisionResult or SequenceStepAction.TriggerCamera)
                reason = ScreenNames.Device(project, step.TargetId);
            lines.Add($"{ScreenNames.Sequence(project, sequence.Id)} · {ScreenNames.Step(sequence, step.Id)} · {active.ElapsedInStep.TotalSeconds:0.###} s  {reason}");
        }
        return lines.Count == 0 ? Text("NoWait") : string.Join(Environment.NewLine, lines);
    }

    private void UpdateCommands()
    {
        OnPropertyChanged(nameof(Idle));
        OnPropertyChanged(nameof(CanChooseRangeImage));
        OnPropertyChanged(nameof(IsReviewSuggested));
        SendCommand.RaiseCanExecuteChanged();
        ReviewCommand.RaiseCanExecuteChanged();
        ApplyCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
        RepeatCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }

    internal static string Text(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Desk." + key), values);

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Tick;
        _trial?.Cancel();
    }
}

internal sealed record DeskChoice(string Id, string Label);
internal sealed record DeskBranchChoice(bool? ForcePass, string Label);
internal sealed record DeskRangeImage(string File, string Label);
