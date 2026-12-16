using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.Sequences;

public enum RecipeDryRunOutcome
{
    Completed,
    CompletedWithIssue,
    CompletedWithMismatch,
    LimitReached,
    Faulted,
    Rejected,
    RangeCompleted
}

public sealed record RecipeDryRunIssue(
    string StepId,
    long Tick,
    string Code,
    string Detail);

public sealed record RecipeDryRunStepCheckpoint(
    string TargetId,
    string ExpectedState,
    string ActualState,
    bool IsPassed,
    string Detail);

public sealed record RecipeDryRunCheckpointMismatch(
    string StepId,
    long Tick,
    string TargetId,
    string ExpectedState,
    string ActualState,
    string Detail);

public sealed record RecipeDryRunStepTrace(
    string StepId,
    string Name,
    SequenceStepAction Action,
    long StartedTick,
    long EndedTick,
    bool HasIssue,
    SimulationSnapshot BoundarySnapshot,
    RecipeDryRunStepCheckpoint? Checkpoint)
{
    public bool HasCheckpoint => Checkpoint is not null;
    public bool HasCheckpointMismatch => Checkpoint is { IsPassed: false };
}

public sealed record RecipeDryRunResult(
    RecipeDryRunOutcome Outcome,
    string SequenceId,
    string SequenceName,
    long ExecutedTicks,
    int MaximumTicks,
    IReadOnlyList<RecipeDryRunStepTrace> Timeline,
    RecipeDryRunIssue? FirstIssue,
    RecipeDryRunCheckpointMismatch? FirstCheckpointMismatch,
    SimulationSnapshot? FinalSnapshot,
    string Detail)
{
    public bool IsCompleted => Outcome is RecipeDryRunOutcome.Completed
        or RecipeDryRunOutcome.CompletedWithIssue
        or RecipeDryRunOutcome.CompletedWithMismatch;

    /// <summary>
    /// 거절 뒤 계속 관찰(continueAfterCaptureRejection)로 돌렸을 때 기록한 시야 경계 거절. 실제 실행은 첫 거절에서 알람으로 멈춘다.
    /// 이 목록이 비어 있지 않으면 Outcome · Timeline은 거절 뒤 이어 본 관찰의 결과다.
    /// </summary>
    public IReadOnlyList<RecipeDryRunCaptureRejection> CaptureRejections { get; init; } = [];
}

/// <summary>
/// 장면 기준 촬영이 제품이 시야에 다 들어오지 않아 거절한 촬영 한 건(SequenceContextErrorCode.FieldOfViewBoundary).
/// Detail은 엔진의 문맥 오류 원문(FieldOfViewBoundaryMessage 형식)이고, Trace는 거절한 틱의 스냅숏을 가진 촬영 스텝 기록이다.
/// </summary>
public sealed record RecipeDryRunCaptureRejection(
    string StepId,
    string CameraId,
    long Tick,
    string Detail,
    RecipeDryRunStepTrace Trace);
