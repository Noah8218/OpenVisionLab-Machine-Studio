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
        _axisBasis = (axis.Id, axis.Unit, axis.SoftLimitMin, axis.SoftLimitMax);
        var byName = changes.ToDictionary(change => change.Name, StringComparer.Ordinal);
        var steps = new List<AxisStepChoice>();
        foreach (var sequence in project.Sequences)
        foreach (var step in sequence.Steps)
        {
            if (step.TargetId != axis.Id || step.TeachingPositionName is not { } name ||
                !byName.TryGetValue(name, out var change) ||
                TeachingStepTarget.FromStep(sequence, step.Id, axis) is not { } target ||
                target.OriginalGoal == change.After) continue;
            var label = $"{ScreenNames.Sequence(project, sequence.Id)} · {ScreenNames.Step(sequence, step.Id)}";
            steps.Add(new AxisStepChoice(target, $"{label}   {target.OriginalGoal} → {change.After} {axis.Unit}", Refresh));
        }
        var targets = steps.ToLookup(item => item.Target.PositionName, StringComparer.Ordinal);
        Positions = changes.Select(change => new AxisPositionChoice(change, axis.Unit, targets[change.Name].ToArray(), Refresh)).ToArray();
    }

    public IReadOnlyList<AxisPositionChoice> Positions { get; }
    private readonly (string Id, string? Unit, double? Min, double? Max) _axisBasis;
    internal bool MatchesAxis(VirtualAxisDefinition axis) =>
        _axisBasis == (axis.Id, axis.Unit, axis.SoftLimitMin, axis.SoftLimitMax);
    public string Summary => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.BatchSelection"),
        Positions.Count(item => item.Included), Positions.SelectMany(item => item.Steps).Count(step => step.Included));

    internal TeachingBatchSelection GetSelection(VirtualAxisDefinition axis)
    {
        var selected = Positions.Where(item => item.Included).ToArray();
        return new TeachingBatchSelection(axis, selected.Select(item => item.Change).ToArray(),
            selected.SelectMany(item => item.Steps).Where(step => step.Included).Select(step => step.Target).ToArray());
    }

    private void Refresh() => OnPropertyChanged(nameof(Summary));
}

public sealed class AxisPositionChoice : ViewModelBase
{
    private readonly Action _refresh;
    private bool _included;

    internal AxisPositionChoice(TeachingPositionChange change, string unit, IReadOnlyList<AxisStepChoice> steps, Action refresh)
    {
        Change = change;
        Text = $"{change.Name}   {change.Before} → {change.After} {unit}";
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
