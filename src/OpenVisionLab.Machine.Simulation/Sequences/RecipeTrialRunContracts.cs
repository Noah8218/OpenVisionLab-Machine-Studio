using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Simulation.Sequences;

public enum SequenceStepPreviewOutcome
{
    Completed,
    LimitReached,
    Faulted,
    Rejected
}

public sealed record SequenceStepPreviewResult(
    SequenceStepPreviewOutcome Outcome,
    SequenceStepAction Action,
    string TargetId,
    long ExecutedTicks,
    int MaximumTicks,
    SimulationSnapshot? FinalSnapshot,
    string Detail)
{
    public bool IsCompleted => Outcome == SequenceStepPreviewOutcome.Completed;
    public double? PreviousAxisTargetMm { get; init; }
    public TimeSpan SimulationTime { get; init; }
    public VirtualCameraAcquisitionResult? Acquisition { get; init; }
    public bool UsedLocalInspection { get; init; }
}

/// <summary>레시피 시험 실행(드라이런)의 시간 한도. 예제 일괄 검증과 편집기의 전체 레시피 검증이 함께 쓴다.</summary>
public static class RecipeDryRunLimits
{
    public const int DefaultMaximumTicks = 4000;

    /// <summary>스텝 시험 하나의 기본 틱 상한.</summary>
    public const int StepPreviewMaximumTicks = 2000;

    /// <summary>레시피 하나를 끝까지 시험 실행할 때 허용하는 시뮬레이션 시간.</summary>
    public static TimeSpan FullRecipeTimeBudget { get; } = TimeSpan.FromSeconds(120);

    /// <summary>시간 한도를 고정 스텝 기준 틱 상한으로 바꾼다. 고정 스텝이 0 이하이면 실행이 거절되도록 기본 상한을 돌려준다.</summary>
    public static int MaximumTicksFor(TimeSpan budget, int fixedStepMilliseconds) =>
        fixedStepMilliseconds > 0 ? (int)Math.Ceiling(budget.TotalMilliseconds / fixedStepMilliseconds) : DefaultMaximumTicks;
}

/// <summary>
/// 레시피 시퀀스 하나를 격리 엔진으로 끝까지 돌려 스텝 타임라인을 만드는 시험 실행. 모듈이 등록한다.
/// 등록이 없으면(공개판) 시험 실행 · 예제 일괄 검증이 없다.
/// </summary>
public interface IRecipeDryRun
{
    Task<RecipeDryRunResult> RunThroughStepAsync(MachineProjectDocument project, string sequenceId, string lastStepId,
        int maximumTicks, CancellationToken cancellationToken, RecipeRangeImage image) =>
        Task.FromResult(new RecipeDryRunResult(RecipeDryRunOutcome.Rejected, sequenceId, string.Empty, 0, maximumTicks,
            [], null, null, null, "This module does not support image range tests."));

    /// <summary>지정한 스텝에서 다음 스텝으로 넘어간 직후 멈춘다. 구간 시험이 없는 모듈은 전체 실행으로 대신하지 않는다.</summary>
    Task<RecipeDryRunResult> RunThroughStepAsync(MachineProjectDocument project, string sequenceId, string lastStepId,
        int maximumTicks, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RecipeDryRunResult(RecipeDryRunOutcome.Rejected, sequenceId, string.Empty, 0, maximumTicks,
            [], null, null, null, "This module does not support range tests."));

    Task<RecipeDryRunResult> RunAsync(
        MachineProjectDocument project,
        string sequenceId,
        int maximumTicks = RecipeDryRunLimits.DefaultMaximumTicks,
        CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null,
        bool useSequenceCapture = false,
        bool continueAfterCaptureRejection = false,
        Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null);
}

public sealed record RecipeRangeImage(string ProjectPath, VirtualCameraImageSetJudgment Selection, IReadOnlyList<string> Path);

/// <summary>연결 스텝 하나를 격리 엔진으로 돌려 보는 스텝 시험. 모듈이 등록한다. 등록이 없으면 스텝 시험이 없다.</summary>
public interface ISequenceStepPreview
{
    bool Supports(SequenceStepAction action);

    Task<SequenceStepPreviewResult> RunAsync(
        MachineProjectDocument project,
        string sequenceId,
        string stepId,
        string componentId,
        int maximumTicks = RecipeDryRunLimits.StepPreviewMaximumTicks,
        CancellationToken cancellationToken = default,
        string? projectPath = null,
        IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments = null,
        Action<SimulationSnapshot>? onStarted = null,
        Action<SimulationSnapshot>? onStepSnapshot = null);
}
