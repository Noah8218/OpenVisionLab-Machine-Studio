using System.Text.Json;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.MachineStudio.Model;
using static OpenVisionLab.MachineStudio.ViewModel.CommissioningDeskViewModel;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>All event views use the recipe saved with the run. A missing pose or image clears only its own view.</summary>
internal sealed class CommissioningHistory : ViewModelBase
{
    private RunHistoryEntry? _run;
    private DeskEvent? _selected;
    private IReadOnlyList<ObservedStep> _intervals = [];

    internal CommissioningHistory(RunHistoryEntry? run) => Run = run;

    public RunHistoryEntry? Run
    {
        get => _run;
        set
        {
            if (!SetProperty(ref _run, value)) return;
            var layout = Recipe is { } project ? MachineLayoutViewModel.ResolveDefinition(project) : null;
            Items = layout?.Components.Select(part => new LayoutItem(part, layout.GridSize, layout.SnapToGrid)).ToArray() ?? [];
            Events = value?.Record.SceneEvents?.Where(item => double.IsFinite(item.SimulationSeconds) && item.SimulationSeconds >= 0 &&
                item.SimulationSeconds < TimeSpan.MaxValue.TotalSeconds)
                .Select(item => new DeskEvent(item, $"{item.Ordinal} · {item.SimulationSeconds:0.000} s · " +
                    (string.IsNullOrWhiteSpace(item.CameraId) ? Text("Scene") : ScreenNames.Device(Recipe, item.CameraId)))).ToArray() ?? [];
            _intervals = Recipe is { } applied && value is not null ? Intervals(applied, value.Record) : [];
            Timing = string.Join(Environment.NewLine, _intervals.GroupBy(item => item.SequenceId)
                .Select(group => new
                {
                    Id = group.Key,
                    Work = group.Where(item => item.Class == Activity.Work).Sum(item => item.Duration),
                    Wait = group.Where(item => item.Class == Activity.Wait).Sum(item => item.Duration),
                    Transfer = group.Where(item => item.Class == Activity.Transfer).Sum(item => item.Duration)
                }).OrderByDescending(item => item.Work + item.Wait + item.Transfer)
                .Select((item, index) => Text("Timing", ScreenNames.Sequence(Recipe, item.Id), item.Work, item.Wait, item.Transfer,
                    index == 0 ? Text("Candidate") : "")));
            if (Timing.Length == 0) Timing = Text("Missing");
            _selected = Events.FirstOrDefault();
            Present();
            RaiseAllPropertiesChanged();
        }
    }
    public MachineProjectDocument? Recipe => Run?.AppliedRecipe;
    public IReadOnlyList<LayoutItem> Items { get; private set; } = [];
    public IReadOnlyList<DeskEvent> Events { get; private set; } = [];
    public DeskEvent? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) Present(); }
    }
    public SceneSnapshotStore? Scene { get; private set; }
    public RunCaptureDisplay? Capture { get; private set; }
    public string CaptureLabel { get; private set; } = Text("Missing");
    public string Signals { get; private set; } = Text("Missing");
    public string Steps { get; private set; } = Text("Missing");
    public string Timing { get; private set; } = Text("Missing");

    private void Present()
    {
        Scene = null;
        Capture = null;
        CaptureLabel = Signals = Steps = Text("Missing");
        if (Selected?.Item is { } item && Recipe is { } recipe && Run?.Record is { } run)
        {
            if (item.Scene.ValueKind == JsonValueKind.Object)
            {
                try
                {
                    if (item.Scene.Deserialize<RunScenePose>() is { Axes: not null, Parts: not null, Robots: not null,
                        Workpieces: not null, Slots: not null, Signals: not null } pose && pose.Axes.All(axis => axis is not null) &&
                        pose.Parts.All(part => part is not null) && pose.Signals.All(signal => signal is not null))
                    {
                        var snapshot = pose.ToSnapshot(item.Tick, item.SimulationSeconds);
                        Scene = new SceneSnapshotStore();
                        Scene.Publish(snapshot);
                        if (pose.Signals.Count > 0) Signals = string.Join(Environment.NewLine,
                            pose.Signals.Select(signal => $"{ScreenNames.Signal(recipe, signal.Id)} · {(signal.Value ? "ON" : "OFF")}"));
                    }
                }
                catch (JsonException) { Signals = Text("Missing"); }
            }
            var atTime = _intervals.Where(step => step.Start <= item.SimulationSeconds && step.End >= item.SimulationSeconds)
                .GroupBy(step => step.SequenceId).Select(group => group.First())
                .Select(step => $"{ScreenNames.Sequence(recipe, step.SequenceId)} · {ScreenNames.Step(recipe, step.SequenceId, step.StepId)}").ToList();
            if (atTime.Count > 0) Steps = string.Join(Environment.NewLine, atTime);
            var captures = run.Captures.Where(capture => (string.IsNullOrEmpty(item.CameraId) || item.CameraId == capture.CameraId) &&
                (item.AcquisitionId is { Length: > 0 } id ? capture.AcquisitionId == id : capture.Tick > 0 && capture.Tick == item.Tick)).Take(2).ToArray();
            if (captures is [var matched])
            {
                Capture = RunCaptureDisplay.CreateForResult(matched);
                CaptureLabel = $"{ScreenNames.Device(recipe, matched.CameraId)} · {Capture.CaptureText} · {matched.Verdict ?? "—"}";
                if (matched.SequenceLocation is { } location)
                    CaptureLabel += " · " + ScreenNames.Step(recipe, location.SequenceId, location.StepId);
            }
        }
        foreach (string name in new[] { nameof(Scene), nameof(Capture), nameof(CaptureLabel), nameof(Signals), nameof(Steps) })
            OnPropertyChanged(name);
    }

    internal enum Activity { Work, Wait, Transfer }
    internal sealed record ObservedStep(string SequenceId, string StepId, double Start, double End, Activity Class)
    {
        public double Duration => End - Start;
    }

    internal static IReadOnlyList<ObservedStep> Intervals(MachineProjectDocument recipe, MachineRunRecord record)
    {
        var previous = new Dictionary<string, double>();
        var results = new List<ObservedStep>();
        foreach (var step in record.Steps ?? [])
        {
            double start = previous.GetValueOrDefault(step.SequenceId, record.StartedSimulationSeconds);
            if (!double.IsFinite(step.EndSeconds) || !double.IsFinite(start) || step.EndSeconds < start) continue;
            previous[step.SequenceId] = step.EndSeconds;
            if (recipe.Sequences.FirstOrDefault(sequence => sequence.Id == step.SequenceId)?.Steps
                .FirstOrDefault(item => item.Id == step.StepId) is not { } definition) continue;
            var activity = definition.Action switch
            {
                SequenceStepAction.Delay or SequenceStepAction.Wait or SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone
                    or SequenceStepAction.WaitVisionResult or SequenceStepAction.WaitAnalogRange => Activity.Wait,
                SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.FeedUnitWorkpiece
                    or SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece or SequenceStepAction.EjectUnitWorkpiece => Activity.Transfer,
                _ => Activity.Work
            };
            results.Add(new(step.SequenceId, step.StepId, start, step.EndSeconds, activity));
        }
        return results;
    }
}

internal sealed record DeskEvent(RunSceneEvent Item, string Label);
