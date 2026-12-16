using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Compilation;

public enum CompiledSequenceStepKind
{
    WaitSignal,
    SetSignal,
    MoveAxis,
    WaitAxisDone,
    TriggerCamera,
    FeedWorkpiece,
    EjectWorkpiece,
    WaitVisionResult,
    CallSubsequence,
    Complete,
    Delay,
    UnitOperation,
    BranchInspection,
    IfSignal,
    Loop,
    MarkWorkpiece,
    CorrectPose,
    AnalogRange
}

public interface IAnalogInputStep
{
    string ChannelId { get; }
}

public abstract record CompiledSequenceStep(
    string Id,
    string Name,
    string? NextStepId,
    string? ErrorStepId,
    TimeSpan Timeout)
{
    public abstract CompiledSequenceStepKind Kind { get; }
    public IReadOnlyList<ProcessSignal>? Signals { get; init; }
    public bool AnySignal { get; init; }
}

public sealed record WaitSignalStep(
    string Id,
    string Name,
    string SignalId,
    bool ExpectedValue,
    string? NextStepId,
    string? ErrorStepId,
    TimeSpan Timeout)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.WaitSignal;
    public Extensions.IWaitSignalCondition? Condition { get; init; }
    internal bool MissingExtension { get; init; }
}

public sealed record SetSignalStep(
    string Id,
    string Name,
    string SignalId,
    bool Value,
    string? NextStepId,
    string? ErrorStepId,
    TimeSpan Timeout = default)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.SetSignal;
}

public sealed record MoveAxisStep(
    string Id,
    string Name,
    string AxisId,
    double TargetPosition,
    string? NextStepId,
    string? ErrorStepId,
    bool WaitForCompletion = false,
    TimeSpan MotionTimeout = default)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, MotionTimeout)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.MoveAxis;
    public string? MaterialPositionId { get; init; }
    public string? TeachingPositionName { get; init; }
    public ArrayMove? ArrayMove { get; init; }
}

public sealed record WaitAxisDoneStep(
    string Id,
    string Name,
    string AxisId,
    string? NextStepId,
    string? ErrorStepId,
    TimeSpan Timeout)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.WaitAxisDone;
}

public sealed record TriggerCameraStep(
    string Id,
    string Name,
    string CameraId,
    string RecipeId,
    string? NextStepId,
    string? ErrorStepId,
    string? WorkpieceComponentId = null,
    int ScanSign = 0)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.TriggerCamera;
}

public sealed record FeedWorkpieceStep(
    string Id,
    string Name,
    string WorkpieceComponentId,
    string? NextStepId,
    string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.FeedWorkpiece;
}

public sealed record EjectWorkpieceStep(
    string Id,
    string Name,
    string WorkpieceComponentId,
    string? NextStepId,
    string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.EjectWorkpiece;
}

public sealed record WaitVisionResultStep(
    string Id,
    string Name,
    string CameraId,
    string FailureStepId,
    string? NextStepId,
    string? ErrorStepId,
    TimeSpan Timeout)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.WaitVisionResult;
    public GeneratedVisionAggregation GeneratedVisionAggregation { get; init; }
}

public sealed record CallSubsequenceStep(
    string Id,
    string Name,
    string SequenceId,
    string? NextStepId,
    string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.CallSubsequence;
}

public sealed record UnitOperationStep(string Id, string Name, SequenceStepAction Action, string UnitId, string? DestinationUnitId,
    string? ConveyorId, string Route, TimeSpan Duration, string? NextStepId, string? ErrorStepId, TimeSpan Timeout, string? ExitId = null)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.UnitOperation;
    public string? FeedPositionId { get; init; }
    public string? MaterialPositionId { get; init; }
    public bool WaitForHandoffAcknowledgement { get; init; }
}

public sealed record BranchInspectionStep(string Id, string Name, string UnitId, string FailureStepId, string? NextStepId, string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.BranchInspection;
}

/// <summary>조건 분기: 입력 신호를 한 번 읽어 기대값과 같으면 NextStepId(OK), 다르면 FailureStepId(NG)로 간다. 기다리지 않는다.</summary>
public sealed record IfSignalStep(string Id, string Name, string SignalId, bool ExpectedValue, string FailureStepId, string? NextStepId, string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.IfSignal;
}

/// <summary>반복: 이 스텝에 도착한 횟수가 Count보다 작으면 LoopToStepId(앞쪽 스텝)로 되돌아가고, Count와 같아지면 횟수를 지우고 NextStepId로 간다. 몸통은 총 Count회 실행된다.</summary>
public sealed record LoopStep(string Id, string Name, int Count, string LoopToStepId, string? NextStepId, string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.Loop;
}

public sealed record DelayStep(string Id, string Name, TimeSpan Duration, string? NextStepId, string? ErrorStepId)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.Delay;
}

public sealed record CompleteStep(string Id, string Name)
    : CompiledSequenceStep(Id, Name, null, null, TimeSpan.Zero)
{
    public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.Complete;
}

public sealed class CompiledSequence
{
    private readonly IReadOnlyDictionary<string, CompiledSequenceStep> _stepsById;

    internal CompiledSequence(
        string id,
        string name,
        TimeSpan watchdogTimeout,
        IReadOnlyList<CompiledSequenceStep> steps,
        string? unitId = null,
        int repeatCount = 1)
    {
        Id = id;
        Name = name;
        WatchdogTimeout = watchdogTimeout;
        Steps = steps;
        UnitId = unitId;
        RepeatCount = repeatCount;
        EntryStepId = steps[0].Id;
        _stepsById = steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
    }

    public string Id { get; }

    public string Name { get; }
    public string? UnitId { get; }
    public int RepeatCount { get; }

    public TimeSpan WatchdogTimeout { get; }

    public string EntryStepId { get; }

    public IReadOnlyList<CompiledSequenceStep> Steps { get; }

    public bool TryGetStep(string stepId, out CompiledSequenceStep step)
    {
        return _stepsById.TryGetValue(stepId, out step!);
    }
}
