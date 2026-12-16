using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Sequences;

/// <summary>A snapshot for one explicit copy. A display name or matching number never creates a link.</summary>
public sealed class TeachingStepTarget
{
    private readonly VirtualAxisDefinition _axis;
    private readonly SequenceDefinition _sequence;
    private readonly SequenceStepDefinition _step;
    private readonly string _parameter;
    private readonly string _axisId;
    private readonly string _sequenceId;
    private readonly string _stepId;

    private TeachingStepTarget(VirtualAxisDefinition axis, SequenceDefinition sequence, SequenceStepDefinition step, string name, double position, double goal)
    {
        _axis = axis;
        _sequence = sequence;
        _step = step;
        _parameter = step.Parameter;
        _axisId = step.TargetId;
        _sequenceId = sequence.Id;
        _stepId = step.Id;
        PositionName = name;
        OriginalPosition = position;
        OriginalGoal = goal;
        Number = sequence.Steps.IndexOf(step) + 1;
    }

    public string PositionName { get; }
    public double OriginalPosition { get; }
    public double OriginalGoal { get; }
    public int Number { get; }

    public static TeachingStepTarget? FromStep(SequenceDefinition sequence, string stepId, VirtualAxisDefinition axis)
    {
        var step = sequence.Steps.FirstOrDefault(item => item.Id == stepId);
        if (step is not { Action: SequenceStepAction.MoveAxis, TeachingPositionName: { Length: > 0 } name }
            || step.TargetId != axis.Id || axis.TeachingPositions is null || !axis.TeachingPositions.TryGetValue(name, out var position)
            || !double.IsFinite(position) || !double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal)
            || !double.IsFinite(goal) || sequence.Steps.Count(item => item.Id == stepId) != 1) return null;
        return new TeachingStepTarget(axis, sequence, step, name, position, goal);
    }

    public bool IsCurrent(MachineProjectDocument project, VirtualAxisDefinition axis) =>
        ReferenceEquals(axis, _axis) && project.Axes.Contains(axis) && axis.Id == _axisId && project.Axes.Count(item => item.Id == _axisId) == 1 &&
        project.Sequences.Contains(_sequence) && _sequence.Id == _sequenceId && project.Sequences.Count(item => item.Id == _sequenceId) == 1 &&
        _sequence.Steps.ElementAtOrDefault(Number - 1) == _step &&
        _sequence.Steps.Count(item => item.Id == _stepId) == 1 && _step.Id == _stepId &&
        _step.Action == SequenceStepAction.MoveAxis && _step.TargetId == _axisId && _step.Parameter == _parameter &&
        _step.TeachingPositionName == PositionName && axis.TeachingPositions is { } positions &&
        positions.TryGetValue(PositionName, out var value) && value == OriginalPosition;

    public SequenceStepDefinition Step => _step;
}
