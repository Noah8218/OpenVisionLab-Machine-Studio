using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Vision.Generation;

using OpenVisionLab.Machine.Simulation.Sequences;

namespace OpenVisionLab.Machine.Modules.Analysis.DryRun;

/// <summary>
/// Executes one complete authored sequence in an isolated production engine and
/// reduces its snapshots to a bounded step timeline.
/// </summary>
public sealed class DeterministicRecipeDryRunRunner : IRecipeDryRun
{
    public const int DefaultMaximumTicks = RecipeDryRunLimits.DefaultMaximumTicks;

    /// <summary>레시피 하나를 끝까지 시험 실행할 때 허용하는 시뮬레이션 시간. 예제 일괄 검증과 편집기의 전체 레시피 검증이 함께 쓴다.</summary>
    public static TimeSpan FullRecipeTimeBudget => RecipeDryRunLimits.FullRecipeTimeBudget;

    /// <summary>시간 한도를 고정 스텝 기준 틱 상한으로 바꾼다. 고정 스텝이 0 이하이면 실행이 거절되도록 기본 상한을 돌려준다.</summary>
    public static int MaximumTicksFor(TimeSpan budget, int fixedStepMilliseconds) => RecipeDryRunLimits.MaximumTicksFor(budget, fixedStepMilliseconds);

    /// <param name="readHeightReference">
    /// 등록 높이 기준 카메라의 자산 읽기. 앱의 실행처럼 저장된 프로젝트 폴더에서 읽게 할 때 넘긴다.
    /// null이면 높이 기준 카메라가 있는 레시피는 컴파일에서 거절된다(기존 동작).
    /// </param>
    /// <param name="useSequenceCapture">
    /// true면 컴파일러가 만든 장면 기준 촬영 문맥(SequenceCapture)을 그대로 써서, 장착 · 소유 제품 · 라인스캔 카메라가
    /// 앱의 실행과 같은 제품 자리로 촬영한다. false(기본)는 이 문맥 없이 카메라 설정 오프셋으로 촬영하는 기존 동작이다.
    /// </param>
    /// <param name="continueAfterCaptureRejection">
    /// 실행 전 촬영 점검용. useSequenceCapture와 함께 true면, 장면 기준 촬영이 시야 경계로 거절되어 멈출 때 그 거절을
    /// CaptureRejections에 남기고 그 카메라만 장면 문맥에서 빼(설정 오프셋 촬영) 처음부터 다시 돌려 뒤 촬영까지 관찰한다.
    /// 다시 돌린 실행이 거절한 촬영 스텝에 같은 틱으로 오지 않으면(앞부분이 달라짐) 거절까지의 결과로 멈춘다.
    /// false(기본)는 실행과 같이 첫 거절에서 Faulted로 끝난다. 엔진의 거절 · 알람 동작은 바꾸지 않는다.
    /// </param>
    public Task<RecipeDryRunResult> RunAsync(
        MachineProjectDocument project,
        string sequenceId,
        int maximumTicks = DefaultMaximumTicks,
        CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null,
        bool useSequenceCapture = false,
        bool continueAfterCaptureRejection = false, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null) =>
        RunCoreAsync(project, sequenceId, maximumTicks, cancellationToken, readHeightReference, useSequenceCapture,
            continueAfterCaptureRejection, readGeneratedRaster, null);

    public Task<RecipeDryRunResult> RunThroughStepAsync(MachineProjectDocument project, string sequenceId, string lastStepId,
        int maximumTicks, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lastStepId);
        return RunCoreAsync(project, sequenceId, maximumTicks, cancellationToken, null, true, false, null, lastStepId);
    }

    public Task<RecipeDryRunResult> RunThroughStepAsync(MachineProjectDocument project, string sequenceId, string lastStepId,
        int maximumTicks, CancellationToken cancellationToken, RecipeRangeImage image)
    {
        if (image.Selection.TrialItemIndex is null || image.Path.Count < 2 || image.Path[^2] != lastStepId ||
            !System.IO.Path.IsPathFullyQualified(image.ProjectPath))
            return Task.FromResult(Rejected(sequenceId, string.Empty, maximumTicks, "Invalid image range."));
        return RunCoreAsync(project, sequenceId, maximumTicks, cancellationToken, null, true, false, null, lastStepId, image);
    }

    private static async Task<RecipeDryRunResult> RunCoreAsync(MachineProjectDocument project, string sequenceId,
        int maximumTicks, CancellationToken cancellationToken, Func<string, int, byte[]>? readHeightReference, bool useSequenceCapture,
        bool continueAfterCaptureRejection, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster, string? lastStepId,
        RecipeRangeImage? image = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (maximumTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumTicks));
        }

        var definition = project.Sequences.FirstOrDefault(sequence =>
            string.Equals(sequence.Id, sequenceId, StringComparison.Ordinal));
        if (definition is null)
        {
            return Rejected(sequenceId, string.Empty, maximumTicks, $"Sequence '{sequenceId}' was not found.");
        }

        var fixedStepMilliseconds = project.Simulation?.FixedStepMilliseconds ?? 0;
        if (fixedStepMilliseconds <= 0)
        {
            return Rejected(sequenceId, definition.Name, maximumTicks, "Project fixed step must be positive.");
        }

        var fixedStep = TimeSpan.FromMilliseconds(fixedStepMilliseconds);
        var compilation = new MachineProjectRuntimeCompiler(fixedStep).Compile(
            project, projectPath: image?.ProjectPath, buildIdentity: null, imageSetJudgments: image is null ? null : [image.Selection],
            mockGenerator: false, readHeightReference,
            readGeneratedRaster: readGeneratedRaster);
        if (!compilation.IsSuccess)
        {
            return Rejected(
                sequenceId,
                definition.Name,
                maximumTicks,
                string.Join("; ", compilation.Errors.Select(error => error.Message)));
        }

        var sourceRuntime = compilation.Configuration!;
        SimulationRuntimeConfiguration Runtime(SequenceCaptureContext? capture) => new(
            sourceRuntime.Axes,
            sourceRuntime.Channels,
            // 구간 시험에서 다른 유닛의 루트가 자동으로 시작되면 선택 구간의 입력까지 달라진다.
            lastStepId is null ? sourceRuntime.Sequences : sourceRuntime.Sequences.Where(item => item.Id == sequenceId || item.UnitId is null),
            sourceRuntime.Cameras,
            automaticRun: null,
            sourceRuntime.Layout,
            sourceRuntime.PickPlaceWorkpiece,
            sourceRuntime.TimeScale,
            sourceRuntime.UnitMaterialFlow,
            capture);
        var capture = useSequenceCapture ? sourceRuntime.SequenceCapture : null;
        var steps = definition.Steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        if (lastStepId is not null && (!steps.TryGetValue(lastStepId, out var last) || last.Action is SequenceStepAction.None or SequenceStepAction.Complete))
            return Rejected(sequenceId, definition.Name, maximumTicks, "The range must end on an existing non-terminal step.");
        var result = await RunConfiguredAsync(definition, steps, Runtime(capture), fixedStep, maximumTicks, cancellationToken, lastStepId, image?.Path).ConfigureAwait(false);
        if (!continueAfterCaptureRejection || capture is null)
        {
            return result;
        }

        // 거절한 카메라를 하나씩 장면 문맥에서 빼므로 다시 돌리는 횟수는 장면 촬영 카메라 수를 넘지 않는다.
        var rejections = new List<RecipeDryRunCaptureRejection>();
        while (CaptureRejectionOf(result, steps) is { } rejection && capture.CameraIds.Contains(rejection.CameraId))
        {
            rejections.Add(rejection);
            capture = new SequenceCaptureContext(capture.Project,
                capture.CameraIds.Where(id => !string.Equals(id, rejection.CameraId, StringComparison.Ordinal)));
            var continued = await RunConfiguredAsync(definition, steps, Runtime(capture), fixedStep, maximumTicks, cancellationToken).ConfigureAwait(false);
            // 결정적 엔진이라 앞부분이 같으면 거절한 촬영 스텝이 같은 틱에 시작한다. 그 카메라가 앞서 장면 촬영을 했으면 설정 촬영으로 바뀐
            // 판정이 경로를 바꿀 수 있어, 같은 자리에 오지 않으면 이어 본 관찰을 버리고 거절까지의 결과를 쓴다.
            if (!continued.Timeline.Any(trace => string.Equals(trace.StepId, rejection.StepId, StringComparison.Ordinal)
                    && trace.StartedTick == rejection.Trace.StartedTick))
            {
                break;
            }

            result = continued;
        }

        return result with { CaptureRejections = rejections };
    }

    private static async Task<RecipeDryRunResult> RunConfiguredAsync(
        SequenceDefinition definition,
        IReadOnlyDictionary<string, SequenceStepDefinition> steps,
        SimulationRuntimeConfiguration runtime,
        TimeSpan fixedStep,
        int maximumTicks,
        CancellationToken cancellationToken,
        string? lastStepId = null, IReadOnlyList<string>? expectedPath = null)
    {
        var sequenceId = definition.Id;
        var timeline = new List<RecipeDryRunStepTrace>();
        RecipeDryRunIssue? firstIssue = null;

        using var engine = new FixedStepSimulationEngine(new SimulationSettings { FixedStep = fixedStep });
        await engine.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var configure = await engine.EnqueueCommandAsync(
                new ConfigureRuntimeCommand(runtime), cancellationToken).ConfigureAwait(false);
            if (!configure.IsAccepted)
            {
                return Rejected(
                    sequenceId,
                    definition.Name,
                    maximumTicks,
                    $"Runtime configuration was rejected: {configure.Detail}");
            }

            var start = await engine.EnqueueCommandAsync(
                new StartSequenceCommand(sequenceId), cancellationToken).ConfigureAwait(false);
            if (!start.IsAccepted)
            {
                return Rejected(
                    sequenceId,
                    definition.Name,
                    maximumTicks,
                    $"Sequence start was rejected: {start.Detail}");
            }

            var sequence = FindSequence(engine.CurrentSnapshot, sequenceId);
            var activeStepId = sequence?.CurrentStepId;
            if (expectedPath is not null && activeStepId != expectedPath[0])
                return Rejected(sequenceId, definition.Name, maximumTicks, "Unexpected range entry.");
            var activeStepStart = 0L;
            for (var tick = 1; tick <= maximumTicks; tick++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = await engine.EnqueueCommandAsync(
                    new StepCommand(), cancellationToken).ConfigureAwait(false);
                if (!step.IsAccepted)
                {
                    firstIssue ??= new RecipeDryRunIssue(
                        activeStepId ?? string.Empty,
                        tick - 1,
                        step.ErrorCode.ToString(),
                        step.Detail ?? "Fixed-step command was rejected.");
                    AddTrace(
                        timeline,
                        steps,
                        activeStepId,
                        activeStepStart,
                        tick - 1,
                        firstIssue,
                        engine.CurrentSnapshot);
                    return Result(
                        RecipeDryRunOutcome.Rejected,
                        definition,
                        tick - 1,
                        maximumTicks,
                        timeline,
                        firstIssue,
                        engine.CurrentSnapshot,
                        firstIssue.Detail);
                }

                var snapshot = engine.CurrentSnapshot;
                sequence = FindSequence(snapshot, sequenceId);
                if (sequence?.LastError is { } error && firstIssue is null)
                {
                    firstIssue = new RecipeDryRunIssue(
                        error.StepId ?? activeStepId ?? string.Empty,
                        tick,
                        error.Code.ToString(),
                        error.Message);
                }

                if (!string.Equals(activeStepId, sequence?.CurrentStepId, StringComparison.Ordinal))
                {
                    AddTrace(timeline, steps, activeStepId, activeStepStart, tick, firstIssue, snapshot);
                    if (expectedPath is not null && firstIssue is null &&
                        (timeline.Count >= expectedPath.Count || sequence?.CurrentStepId != expectedPath[timeline.Count]))
                        return Result(RecipeDryRunOutcome.Rejected, definition, tick, maximumTicks, timeline, null, snapshot,
                            "Unexpected range transition.");
                    // 구간 끝에서 다음 스텝을 실행하기 전에 멈춘다. 제품 배출 등 전체 사이클의 완료 조건은 건드리지 않는다.
                    if (lastStepId is not null && activeStepId == lastStepId && firstIssue is null
                        && sequence is { Status: SequenceExecutionStatus.Running, CurrentStepId: not null })
                        return Result(RecipeDryRunOutcome.RangeCompleted, definition, tick, maximumTicks, timeline,
                            null, snapshot, "Reached the requested step boundary.");
                    activeStepId = sequence?.CurrentStepId;
                    activeStepStart = tick;
                }

                if (sequence?.Status == SequenceExecutionStatus.Faulted)
                {
                    AddTrace(timeline, steps, activeStepId, activeStepStart, tick, firstIssue, snapshot);
                    return Result(
                        RecipeDryRunOutcome.Faulted,
                        definition,
                        tick,
                        maximumTicks,
                        timeline,
                        firstIssue,
                        snapshot,
                        firstIssue?.Detail ?? "The recipe dry run faulted.");
                }

                if (sequence?.Status == SequenceExecutionStatus.Completed)
                {
                    AddTrace(timeline, steps, activeStepId, activeStepStart, tick, firstIssue, snapshot);
                    RecipeDryRunCheckpointMismatch? mismatch = FindFirstCheckpointMismatch(timeline);
                    return Result(
                        firstIssue is not null
                            ? RecipeDryRunOutcome.CompletedWithIssue
                            : mismatch is not null
                                ? RecipeDryRunOutcome.CompletedWithMismatch
                                : RecipeDryRunOutcome.Completed,
                        definition,
                        tick,
                        maximumTicks,
                        timeline,
                        firstIssue,
                        snapshot,
                        firstIssue is not null
                            ? "The recipe reached Complete after routing an issue."
                            : mismatch is not null
                                ? "The recipe reached Complete with an expected-state mismatch."
                                : "The isolated recipe dry run completed.");
                }
            }

            firstIssue ??= new RecipeDryRunIssue(
                activeStepId ?? string.Empty,
                maximumTicks,
                RecipeDryRunOutcome.LimitReached.ToString(),
                $"Recipe dry run stopped at the hard limit of {maximumTicks} ticks.");
            AddTrace(
                timeline,
                steps,
                activeStepId,
                activeStepStart,
                maximumTicks,
                firstIssue,
                engine.CurrentSnapshot);
            return Result(
                RecipeDryRunOutcome.LimitReached,
                definition,
                maximumTicks,
                maximumTicks,
                timeline,
                firstIssue,
                engine.CurrentSnapshot,
                firstIssue.Detail);
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static SequenceExecutionSnapshot? FindSequence(
        SimulationSnapshot snapshot,
        string sequenceId) =>
        snapshot.Sequences.FirstOrDefault(sequence =>
            string.Equals(sequence.SequenceId, sequenceId, StringComparison.Ordinal));

    // 이 시퀀스의 촬영 스텝이 시야 경계 거절(FieldOfViewBoundary)로 멈춘 결과만 거절 기록으로 바꾼다. 다른 고장은 null(관찰을 이어 가지 않는다).
    private static RecipeDryRunCaptureRejection? CaptureRejectionOf(
        RecipeDryRunResult result,
        IReadOnlyDictionary<string, SequenceStepDefinition> steps)
    {
        if (result.Outcome != RecipeDryRunOutcome.Faulted || result.FinalSnapshot is not { } snapshot
            || FindSequence(snapshot, result.SequenceId)?.LastError is not
            {
                Code: SequenceExecutionErrorCode.CameraTriggerFailed,
                StepId: { } stepId,
                ContextError: { Code: SequenceContextErrorCode.FieldOfViewBoundary } context
            }
            || !steps.TryGetValue(stepId, out var step) || step.Action != SequenceStepAction.TriggerCamera
            || string.IsNullOrWhiteSpace(step.TargetId))
        {
            return null;
        }

        var trace = result.Timeline.LastOrDefault(item => string.Equals(item.StepId, stepId, StringComparison.Ordinal));
        return trace is null ? null : new RecipeDryRunCaptureRejection(stepId, step.TargetId, result.ExecutedTicks, context.Message, trace);
    }

    private static void AddTrace(
        ICollection<RecipeDryRunStepTrace> timeline,
        IReadOnlyDictionary<string, SequenceStepDefinition> steps,
        string? stepId,
        long startedTick,
        long endedTick,
        RecipeDryRunIssue? issue,
        SimulationSnapshot boundarySnapshot)
    {
        if (stepId is null || timeline.Any(trace =>
                string.Equals(trace.StepId, stepId, StringComparison.Ordinal)
                && trace.StartedTick == startedTick))
        {
            return;
        }

        steps.TryGetValue(stepId, out var step);
        RecipeDryRunStepCheckpoint? checkpoint = EvaluateCheckpoint(step, boundarySnapshot);
        timeline.Add(new RecipeDryRunStepTrace(
            stepId,
            string.IsNullOrWhiteSpace(step?.Name) ? stepId : step.Name,
            step?.Action ?? SequenceStepAction.None,
            startedTick,
            endedTick,
            string.Equals(issue?.StepId, stepId, StringComparison.Ordinal),
            boundarySnapshot,
            checkpoint));
    }

    private static RecipeDryRunStepCheckpoint? EvaluateCheckpoint(
        SequenceStepDefinition? step,
        SimulationSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(step?.ExpectedTargetId)
            || string.IsNullOrWhiteSpace(step.ExpectedState))
        {
            return null;
        }

        string targetId = step.ExpectedTargetId.Trim();
        string expected = step.ExpectedState.Trim();
        string actual = snapshot.ResolveEquipmentState(targetId)
            ?? "Unavailable";
        bool passed = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        return new RecipeDryRunStepCheckpoint(
            targetId,
            expected,
            actual,
            passed,
            passed
                ? $"Equipment '{targetId}' matched expected state '{expected}'."
                : $"Equipment '{targetId}' expected state '{expected}', observed '{actual}'.");
    }

    private static RecipeDryRunCheckpointMismatch? FindFirstCheckpointMismatch(
        IEnumerable<RecipeDryRunStepTrace> timeline)
    {
        RecipeDryRunStepTrace? trace = timeline.FirstOrDefault(item => item.HasCheckpointMismatch);
        return trace?.Checkpoint is not { } checkpoint
            ? null
            : new RecipeDryRunCheckpointMismatch(
                trace.StepId,
                trace.EndedTick,
                checkpoint.TargetId,
                checkpoint.ExpectedState,
                checkpoint.ActualState,
                checkpoint.Detail);
    }

    private static RecipeDryRunResult Result(
        RecipeDryRunOutcome outcome,
        SequenceDefinition definition,
        long executedTicks,
        int maximumTicks,
        IEnumerable<RecipeDryRunStepTrace> timeline,
        RecipeDryRunIssue? firstIssue,
        SimulationSnapshot? finalSnapshot,
        string detail)
    {
        RecipeDryRunStepTrace[] traces = timeline.ToArray();
        return new(
            outcome,
            definition.Id,
            definition.Name,
            executedTicks,
            maximumTicks,
            traces,
            firstIssue,
            FindFirstCheckpointMismatch(traces),
            finalSnapshot,
            detail);
    }

    private static RecipeDryRunResult Rejected(
        string sequenceId,
        string sequenceName,
        int maximumTicks,
        string detail) =>
        new(
            RecipeDryRunOutcome.Rejected,
            sequenceId,
            sequenceName,
            0,
            maximumTicks,
            Array.Empty<RecipeDryRunStepTrace>(),
            null,
            null,
            null,
            detail);
}
