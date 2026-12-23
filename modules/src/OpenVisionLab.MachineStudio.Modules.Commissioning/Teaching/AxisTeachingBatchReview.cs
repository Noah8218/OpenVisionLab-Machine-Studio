using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Teaching;

/// <summary>One uncommitted review of existing positions. Rebuilt when any draft value changes.</summary>
public sealed class AxisTeachingBatchReview : ViewModelBase
{
    internal AxisTeachingBatchReview(MachineProjectDocument project, VirtualAxisDefinition axis,
        IReadOnlyList<TeachingPositionChange> changes)
    {
        _axisBasis = (axis.Id, axis.Kind, axis.Unit, axis.SoftLimitMin, axis.SoftLimitMax);
        string unit = axis.ResolveUnit();
        var steps = new List<AxisStepChoice>();
        foreach (var (sequence, target, value) in FindChangedTargets(project, axis, changes))
        {
            var label = $"{ScreenNames.Sequence(project, sequence.Id)} · {ScreenNames.Step(sequence, target.Step.Id)}";
            steps.Add(new AxisStepChoice(target, $"{label}   {target.OriginalGoal} → {value} {unit}", Refresh));
        }
        var targets = steps.ToLookup(item => item.Target.PositionName, StringComparer.Ordinal);
        Positions = changes.Select(change => new AxisPositionChoice(change, unit, targets[change.Name].ToArray(), Refresh)).ToArray();
    }

    internal static IEnumerable<(SequenceDefinition Sequence, TeachingStepTarget Target, double Value)> FindChangedTargets(
        MachineProjectDocument project, VirtualAxisDefinition axis, IReadOnlyList<TeachingPositionChange> changes)
    {
        var byName = changes.ToDictionary(change => change.Name, StringComparer.Ordinal);
        foreach (var sequence in project.Sequences)
        foreach (var step in sequence.Steps)
        {
            if (step.TargetId != axis.Id || step.TeachingPositionName is not { } name ||
                !byName.TryGetValue(name, out var change) ||
                TeachingStepTarget.FromStep(sequence, step.Id, axis) is not { } target ||
                target.OriginalGoal == change.After && change.Name == change.NewName) continue;
            yield return (sequence, target, change.After);
        }
    }

    public IReadOnlyList<AxisPositionChoice> Positions { get; }
    public bool HasRenamedLinks => Positions.Any(position => position.Change.Name != position.Change.NewName && position.Steps.Count != 0);
    private readonly (string Id, AxisKind Kind, string? Unit, double? Min, double? Max) _axisBasis;
    internal bool MatchesAxis(VirtualAxisDefinition axis) =>
        _axisBasis == (axis.Id, axis.Kind, axis.Unit, axis.SoftLimitMin, axis.SoftLimitMax);
    public string Summary => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.BatchSelection"),
        Positions.Count(item => item.Included), Positions.SelectMany(item => item.Steps).Count(step => step.Included));

    internal TeachingBatchSelection GetSelection(VirtualAxisDefinition axis, IReadOnlyDictionary<string, double> originalPositions)
    {
        var selected = Positions.Where(item => item.Included).ToArray();
        var steps = selected.SelectMany(item => item.Steps).ToArray();
        return new TeachingBatchSelection(axis, selected.Select(item => item.Change).ToArray(),
            steps.Where(step => step.Included).Select(step => step.Target).ToArray(),
            originalPositions, steps.Select(step => step.Target).ToArray());
    }

    private void Refresh() => OnPropertyChanged(nameof(Summary));
}

public sealed class TeachingLinkChoice : ViewModelBase
{
    private readonly Action _refresh;
    private bool? _relink;

    internal TeachingLinkChoice(TeachingStepTarget target, string? next, string label, string unit, Action refresh)
    {
        Target = target;
        NewName = next;
        _refresh = refresh;
        Change = next is null
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.LinkRemove"), target.PositionName)
            : $"{target.PositionName} → {next}";
        Goal = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.LinkGoal"), label, target.OriginalGoal, unit);
    }

    internal TeachingStepTarget Target { get; }
    internal string? NewName { get; }
    public string Change { get; }
    public string Goal { get; }
    public bool CanRelink => !string.IsNullOrEmpty(NewName);
    public bool Relink { get => _relink == true; set { if (value && CanRelink) Choose(true); } }
    public bool Unlink { get => _relink == false; set { if (value) Choose(false); } }

    private void Choose(bool relink)
    {
        if (_relink == relink) return;
        _relink = relink;
        OnPropertyChanged(nameof(Relink));
        OnPropertyChanged(nameof(Unlink));
        _refresh();
    }
}

public sealed class AxisPositionChoice : ViewModelBase
{
    private readonly Action _refresh;
    private bool _included;

    internal AxisPositionChoice(TeachingPositionChange change, string unit, IReadOnlyList<AxisStepChoice> steps, Action refresh)
    {
        Change = change;
        string name = change.Name == change.NewName ? change.Name : $"{change.Name} → {change.NewName}";
        Text = $"{name}   {change.Before} → {change.After} {unit}";
        Steps = steps;
        _refresh = refresh;
    }

    internal TeachingPositionChange Change { get; }
    public string Text { get; }
    public IReadOnlyList<AxisStepChoice> Steps { get; }
    public bool Included
    {
        get => _included;
        set
        {
            if (!SetProperty(ref _included, value)) return;
            foreach (var step in Steps) step.Enable(value);
            _refresh();
        }
    }
}

public sealed class AxisStepChoice : ViewModelBase
{
    private readonly Action _refresh;
    private bool _included;

    internal AxisStepChoice(TeachingStepTarget target, string text, Action refresh) =>
        (Target, Text, _refresh) = (target, text, refresh);

    internal TeachingStepTarget Target { get; }
    public string Text { get; }
    public bool Enabled { get; private set; }
    public bool Included
    {
        get => _included;
        set { if (SetProperty(ref _included, Enabled && value)) _refresh(); }
    }

    internal void Enable(bool enabled)
    {
        Enabled = enabled;
        if (!enabled) Included = false;
        OnPropertyChanged(nameof(Enabled));
    }
}
