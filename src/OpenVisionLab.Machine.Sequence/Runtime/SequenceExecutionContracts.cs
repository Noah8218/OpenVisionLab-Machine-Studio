namespace OpenVisionLab.Machine.Sequence.Runtime;

public enum SequenceExecutionStatus
{
    Ready,
    Running,
    Completed,
    Faulted,
    Aborted
}

public enum SequenceExecutionErrorCode
{
    InvalidState,
    InvalidElapsedTime,
    InvalidProgram,
    SignalReadFailed,
    SignalWriteFailed,
    AxisMoveFailed,
    AxisStateReadFailed,
    AxisFaulted,
    StepTimedOut,
    SequenceWatchdogTimedOut,
    SubsequenceDepthExceeded,
    CameraTriggerFailed,
    WorkpieceOperationFailed,
    VisionResultNotTriggered,
    VisionResultReadFailed,
    VisionResultFaulted,
    VisionResultTimedOut,
    TriggerInputTimedOut,
    BranchInspectionMissing,
    FeatureInterrupted
}

public sealed record SequenceExecutionError(
    SequenceExecutionErrorCode Code,
    string SequenceId,
    string? StepId,
    string Message,
    SequenceContextError? ContextError = null,
    double? LimitMilliseconds = null)
{
    public string? UserMessageKey { get; init; }
}

public sealed record SequenceExecutionSnapshot(
    string SequenceId,
    SequenceExecutionStatus Status,
    string? CurrentStepId,
    int CurrentStepIndex,
    TimeSpan ElapsedInStep,
    TimeSpan TotalElapsed,
    long TickCount,
    SequenceExecutionError? LastError,
    TimeSpan WatchdogTimeout,
    string? ActiveSequenceId = null,
    IReadOnlyList<string>? CallStack = null,
    string? UnitId = null,
    int CompletedCycles = 0,
    int RepeatCount = 1,
    string? WaitingTriggerInputId = null);

public sealed record SequenceExecutionResult(
    SequenceExecutionSnapshot Snapshot,
    bool Transitioned,
    string? PreviousStepId,
    string? CurrentStepId,
    SequenceExecutionError? Error,
    string? PreviousSequenceId = null,
    string? CurrentSequenceId = null)
{
    public bool IsSuccess => Error is null;
}
