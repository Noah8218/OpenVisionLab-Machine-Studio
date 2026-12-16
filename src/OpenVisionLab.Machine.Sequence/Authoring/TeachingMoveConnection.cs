using System.Globalization;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

/// <summary>단독 축의 투입과 배출 사이 이동 한 건. 검토는 복사본으로 끝내고 확정 시 같은 축·위치·순서인지 다시 확인한다.</summary>
public sealed class TeachingMoveConnection
{
    private const string InitialMoveId = "first-axis.move";
    private readonly MachineProjectDocument _project;
    private readonly VirtualAxisDefinition _axis;
    private readonly SequenceDefinition? _source;
    private readonly string _before;
    private readonly SequenceDefinition _proposed;
    private readonly int _moveIndex;
    private readonly string _axisUnit;
    private readonly double _home;

    private TeachingMoveConnection(MachineProjectDocument project, VirtualAxisDefinition axis, string componentId,
        string position, double target, SequenceDefinition? source, SequenceDefinition proposed)
    {
        _project = project;
        _axis = axis;
        ComponentId = componentId;
        Position = position;
        Target = target;
        _source = source;
        _before = JsonSerializer.Serialize(source);
        _proposed = proposed;
        _moveIndex = proposed.Steps.Count - 3;
        _axisUnit = axis.Unit;
        _home = axis.HomePosition;
    }

    public string ComponentId { get; }
    public string Position { get; }
    public double Target { get; }
    public bool CreatesSequence => _source is null || _source.Steps.Count == 0;
    public bool ReplacesHome => _moveIndex == 1 && _source?.Steps.Count == 4;
    public string? PreviousPosition => _moveIndex > 1 ? _proposed.Steps[_moveIndex - 1].TeachingPositionName : null;

    // 이 이동은 카메라 배치에서 계산한 값이 아니다. 생성 기준선 밖에 넣어 재생성 때 작성한 이동으로 보존한다.
    public static bool TryInsertHome(MachineProjectDocument project, string componentId, SequenceDefinition sequence, string moveName)
    {
        if (SingleStage(project, componentId) is not { } stage || stage.UnitId != sequence.UnitId
            || project.Axes.Single() is not { } axis || !InRange(axis, axis.HomePosition)
            || sequence.Steps.Count != 3 || !IsTransfer(sequence)) return false;
        return new SequenceDefinitionEditor().InsertAfter(sequence, sequence.Steps[0].Id, HomeMove(axis, moveName)).IsAccepted;
    }

    public static TeachingMoveConnection? Review(MachineProjectDocument project, string componentId, string position,
        string moveName, string sequenceName, Func<string, string, string> stepName)
    {
        if (SingleStage(project, componentId) is not { UnitId: { } unitId }
            || project.Axes.Single() is not { } axis || axis.TeachingPositions is not { } positions
            || !positions.TryGetValue(position, out var value) || !InRange(axis, value)) return null;
        var source = project.Sequences.SingleOrDefault();
        if (source is not null && source.UnitId != unitId) return null;
        var proposed = source is null
            ? new SequenceDefinition { Id = "sequence." + unitId, UnitId = unitId, Name = sequenceName }
            : JsonSerializer.Deserialize<SequenceDefinition>(JsonSerializer.Serialize(source))!;
        if (proposed.Steps.Count == 0)
            proposed.Steps = UnitSequenceGenerator.Generate(project, unitId, stepName: stepName).Steps.ToList();
        if (!IsTransfer(proposed)) return null;
        var steps = proposed.Steps;
        if (steps.Count == 4 && steps[1].TeachingPositionName is null)
        {
            // 언어 전환 뒤에도 기존 표시 이름은 유지한다. 사용자 지정 이름이나 직접 편집한 목표는 교체하지 않는다.
            var initial = HomeMove(axis, steps[1].Name);
            initial.NextStepId = steps[2].Id;
            if (JsonSerializer.Serialize(initial) != JsonSerializer.Serialize(steps[1])) return null;
        }
        else
        {
            if (!HasOnlyLinkedMoves(steps, axis, position)) return null;
            var next = HomeMove(axis, moveName);
            next.Id = MoveId(steps.Count - 2);
            if (!new SequenceDefinitionEditor().InsertAfter(proposed, steps[^3].Id, next).IsAccepted) return null;
        }
        var move = steps[^3];
        move.Parameter = value.ToString("R", CultureInfo.InvariantCulture);
        move.TeachingPositionName = position;
        return new(project, axis, componentId, position, value, source, proposed);
    }

    public bool TryApply(MachineProjectDocument project, bool wait, Func<Action, bool> commit)
    {
        if (!ReferenceEquals(project, _project) || SingleStage(project, ComponentId) is not { } stage
            || stage.UnitId != _proposed.UnitId || !ReferenceEquals(project.Axes.Single(), _axis)
            || !ReferenceEquals(project.Sequences.SingleOrDefault(), _source) || JsonSerializer.Serialize(_source) != _before
            || _axis.TeachingPositions?.TryGetValue(Position, out var target) != true || target != Target
            || _axis.Unit != _axisUnit || _axis.HomePosition != _home || !InRange(_axis, target)
            || _proposed.Steps[_moveIndex].TargetId != _axis.Id
            || _moveIndex > 1 && !HasOnlyLinkedMoves(_source!.Steps, _axis, Position)) return false;
        return commit(() =>
        {
            _proposed.Steps[_moveIndex].WaitForAxisCompletion = wait;
            if (CreatesSequence) project.MaterialFlow.Enabled = true;
            if (_source is null) project.Sequences.Add(_proposed);
            else project.Sequences[0] = _proposed;
        });
    }

    private static LayoutComponentDefinition? SingleStage(MachineProjectDocument project, string componentId)
    {
        if (project.Axes is not [var axis] || axis.Kind != AxisKind.Linear || project.Sequences.Count > 1
            || project.Stations is not [{ Units: [var unit] }] || unit.FixedJigEnabled == true
            || !string.IsNullOrEmpty(unit.ReceiveFromUnitId)) return null;
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var devices = layout?.Components.Where(c => c.Kind != LayoutComponentKind.MachineFrame).ToArray();
        return devices is [{ Kind: LayoutComponentKind.LinearStage } stage] && stage.Id == componentId
            && stage.BehaviorBindingId == axis.Id && stage.UnitId == unit.Id ? stage : null;
    }

    private static bool InRange(VirtualAxisDefinition axis, double value) =>
        double.IsFinite(value) && value >= (axis.SoftLimitMin ?? 0) && value <= (axis.SoftLimitMax ?? 300);

    private static bool IsTransfer(SequenceDefinition sequence) => SequenceDefinitionEditor.IsStrictLinear(sequence)
        && sequence.Steps is [{ Action: SequenceStepAction.FeedUnitWorkpiece }, .., { Action: SequenceStepAction.EjectUnitWorkpiece },
            { Action: SequenceStepAction.Complete }];

    private static string MoveId(int number) => number == 1 ? InitialMoveId : $"{InitialMoveId}.{number}";

    private static bool HasOnlyLinkedMoves(List<SequenceStepDefinition> steps, VirtualAxisDefinition axis, string newPosition)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { newPosition };
        for (int i = 1; i < steps.Count - 2; i++)
        {
            var move = steps[i];
            if (move.Id != MoveId(i) || move.Action != SequenceStepAction.MoveAxis || move.TargetId != axis.Id
                || move.TeachingPositionName is not { Length: > 0 } name || !names.Add(name)
                || axis.TeachingPositions?.TryGetValue(name, out var position) != true || !InRange(axis, position)
                || move.Parameter != position.ToString("R", CultureInfo.InvariantCulture)) return false;
        }
        return true;
    }

    private static SequenceStepDefinition HomeMove(VirtualAxisDefinition axis, string name) => new()
    {
        Id = InitialMoveId, Name = name, Action = SequenceStepAction.MoveAxis, TargetId = axis.Id,
        Parameter = axis.HomePosition.ToString("R", CultureInfo.InvariantCulture), WaitForAxisCompletion = true
    };
}
