using System.Globalization;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;

namespace OpenVisionLab.Machine.Sequence.Runtime;

public sealed class DeterministicSequenceExecutor
{
    private const int MaximumCallDepth = 64;
    private readonly CompiledSequence _rootSequence;
    private readonly IReadOnlyDictionary<string, CompiledSequence> _sequenceCatalog;
    private readonly List<ExecutionFrame> _frames = new();
    private SequenceExecutionStatus _status = SequenceExecutionStatus.Ready;
    private TimeSpan _totalElapsed;
    private long _tickCount;
    private SequenceExecutionError? _lastError;
    private int _completedCycles;
    private int? _runRepeatCount;
    // spec5 R5ZK3: 이 사이클에 이미 들어온 트리거 입력(래치). 사이클 시작(Start · 반복 재시작 · Reset)에서 지운다.
    private readonly HashSet<string> _triggerLatch = new(StringComparer.Ordinal);
    // spec5 R5ZD1: 이 실행기가 자동으로 켠 입력. 다음 사이클 첫 틱에 꺼서 다음 사이클이 다시 기다리게 한다.
    private readonly HashSet<string> _autoSentInputs = new(StringComparer.Ordinal);
    private bool _cycleJustStarted;

    /// <summary>지금 트리거 입력 ON을 기다리는 입력 신호 id. 기다리지 않으면 null(화면 띠용).</summary>
    public string? WaitingTriggerInputId { get; private set; }
    public bool IsRunning => _status == SequenceExecutionStatus.Running;
    public Action<WaitVisionResultStep?>? GeneratedVisionReadScope { private get; set; }

    /// <summary>판정 대기가 NG 결과로 OK 경로와 다른 NG 경로(FailureStepId)로 갈라질 때 한 번 부른다.</summary>
    public Action<WaitVisionResultStep>? VisionFailureBranched { private get; set; }

    public DeterministicSequenceExecutor(CompiledSequence sequence)
        : this(sequence, SingleSequenceCatalog(sequence))
    {
    }

    public DeterministicSequenceExecutor(
        CompiledSequence sequence,
        IReadOnlyDictionary<string, CompiledSequence> sequenceCatalog)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(sequenceCatalog);

        _rootSequence = sequence;
        var catalog = new Dictionary<string, CompiledSequence>(StringComparer.Ordinal);
        foreach (var pair in sequenceCatalog)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                throw new ArgumentException(
                    "The compiled Sequence catalog cannot contain an empty id or null value.",
                    nameof(sequenceCatalog));
            }

            catalog.Add(pair.Key, pair.Value);
        }

        catalog.TryAdd(sequence.Id, sequence);
        _sequenceCatalog = catalog;
    }

    public SequenceExecutionResult Start()
    {
        if (_status != SequenceExecutionStatus.Ready)
        {
            return InvalidState("Sequence can start only from Ready state.");
        }

        if (Extensions.SequenceStepHandlers.RequiresWaitExtension(_sequenceCatalog.Values))
        {
            var error = Error(SequenceExecutionErrorCode.InvalidProgram, "The required input module is unavailable.")
                with { UserMessageKey = "Sequence.StepIssue.WaitExtensionRequired" };
            return Result(false, null, _rootSequence.Id, null, error);
        }

        _frames.Clear();
        _frames.Add(new ExecutionFrame(_rootSequence, _rootSequence.EntryStepId, null));
        StartTriggerCycle();
        _status = SequenceExecutionStatus.Running;
        return Result(false, null, _rootSequence.Id, _rootSequence.EntryStepId, null);
    }

    public SequenceExecutionResult Abort()
    {
        if (_status != SequenceExecutionStatus.Running)
        {
            return InvalidState("Sequence can abort only while Running.");
        }

        _status = SequenceExecutionStatus.Aborted;
        ClearCameraCorrelation();
        return Result(
            false,
            CurrentFrame?.CurrentStepId,
            CurrentFrame?.Sequence.Id,
            CurrentFrame?.CurrentStepId,
            null);
    }

    public SequenceExecutionResult Retry()
    {
        if (_status != SequenceExecutionStatus.Faulted)
        {
            return InvalidState("Sequence can retry only from Faulted state.");
        }

        Reset();
        return Start();
    }

    public SequenceExecutionResult Tick(TimeSpan elapsed, ISequenceRuntimeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_status != SequenceExecutionStatus.Running)
        {
            return InvalidState("Sequence can tick only while Running.");
        }

        if (elapsed < TimeSpan.Zero)
        {
            var error = Error(SequenceExecutionErrorCode.InvalidElapsedTime, "Tick elapsed time cannot be negative.");
            return Result(
                false,
                CurrentFrame?.CurrentStepId,
                CurrentFrame?.Sequence.Id,
                CurrentFrame?.CurrentStepId,
                error);
        }

        if (_cycleJustStarted)
        {
            _cycleJustStarted = false;
            foreach (var inputId in _autoSentInputs) context.SendTriggerInput(inputId, inputId, false);
            _autoSentInputs.Clear();
        }

        if (_tickCount == 0) _runRepeatCount = context.RootRepeatCountOverride;
        _tickCount++;
        _totalElapsed += elapsed;
        foreach (var frame in _frames)
        {
            frame.TotalElapsed += elapsed;
        }

        var activeFrame = CurrentFrame;
        if (activeFrame is null || activeFrame.CurrentStepId is null
            || !activeFrame.Sequence.TryGetStep(activeFrame.CurrentStepId, out var step))
        {
            return Fault(Error(SequenceExecutionErrorCode.InvalidProgram, "Current step is missing from the compiled sequence."));
        }

        activeFrame.ElapsedInStep += elapsed;
        var execution = step switch
        {
            { Signals: { Count: > 0 } signals } => TickSignals(step, signals, context),
            WaitSignalStep waitSignal => waitSignal.Condition?.Tick(waitSignal, new StepExecution(this, activeFrame, elapsed), context)
                ?? TickWaitSignal(waitSignal, context),
            SetSignalStep setSignal => TickSetSignal(setSignal, context),
            MoveAxisStep moveAxis => TickMoveAxis(moveAxis, context),
            WaitAxisDoneStep waitAxis => TickWaitAxisDone(waitAxis, context),
            TriggerCameraStep triggerCamera => TickTriggerCamera(triggerCamera, context),
            // 등록된 단계 처리기가 만든 단계(내장 등록 · 확장 모듈)는 단계가 스스로 진행한다.
            Extensions.ExtensionSequenceStep extension => extension.Tick(new StepExecution(this, activeFrame, elapsed), context),
            FeedWorkpieceStep feedWorkpiece => TickFeedWorkpiece(feedWorkpiece, context),
            EjectWorkpieceStep ejectWorkpiece => TickEjectWorkpiece(ejectWorkpiece, context),
            WaitVisionResultStep waitVision => TickWaitVisionResult(waitVision, context),
            CallSubsequenceStep callSubsequence => TickCallSubsequence(callSubsequence),
            DelayStep delay => CurrentFrame!.ElapsedInStep >= delay.Duration ? Advance(delay) : CheckTimeout(delay),
            UnitOperationStep operation => TickUnitOperation(operation, context),
            BranchInspectionStep branch => TickInspectionBranch(branch, context),
            IfSignalStep ifSignal => TickIfSignal(ifSignal, context),
            LoopStep loop => TickLoop(loop),
            CompleteStep => Complete(),
            _ => Fault(Error(SequenceExecutionErrorCode.InvalidProgram, $"Step type '{step.GetType().Name}' is not supported."))
        };

        if (_status == SequenceExecutionStatus.Running)
        {
            var watchdogFrame = _frames
                .AsEnumerable()
                .Reverse()
                .FirstOrDefault(frame =>
                    frame.Sequence.WatchdogTimeout > TimeSpan.Zero
                    && frame.TotalElapsed >= frame.Sequence.WatchdogTimeout);
            if (watchdogFrame is not null)
            {
                var milliseconds = watchdogFrame.Sequence.WatchdogTimeout.TotalMilliseconds.ToString(
                    "0.###",
                    CultureInfo.InvariantCulture);
                execution = Fault(ErrorFor(
                    SequenceExecutionErrorCode.SequenceWatchdogTimedOut,
                    watchdogFrame.Sequence.Id,
                    watchdogFrame.CurrentStepId,
                    $"Sequence watchdog timed out after {milliseconds} ms."));
            }
        }

        return execution;
    }

    public void Reset()
    {
        _status = SequenceExecutionStatus.Ready;
        _frames.Clear();
        _totalElapsed = TimeSpan.Zero;
        _tickCount = 0;
        _lastError = null;
        _completedCycles = 0;
        _runRepeatCount = null;
        _triggerLatch.Clear();
        WaitingTriggerInputId = null;
    }

    private void StartTriggerCycle()
    {
        _triggerLatch.Clear();
        _cycleJustStarted = true;
        WaitingTriggerInputId = null;
    }

    public SequenceExecutionSnapshot CaptureSnapshot()
    {
        var frame = CurrentFrame;
        var index = frame?.CurrentStepId is { } stepId
            ? IndexOf(frame.Sequence.Steps, stepId)
            : -1;
        var nested = _frames.Count > 1;
        return new SequenceExecutionSnapshot(
            _rootSequence.Id,
            _status,
            frame?.CurrentStepId,
            index,
            frame?.ElapsedInStep ?? TimeSpan.Zero,
            _totalElapsed,
            _tickCount,
            _lastError,
            _rootSequence.WatchdogTimeout,
            nested ? frame!.Sequence.Id : null,
            nested ? _frames.Select(item => item.Sequence.Id).ToArray() : null,
            _rootSequence.UnitId, _completedCycles, _runRepeatCount ?? _rootSequence.RepeatCount, WaitingTriggerInputId);
    }

    private SequenceExecutionResult TickUnitOperation(UnitOperationStep step, ISequenceRuntimeContext context)
    {
        var result = context.ExecuteUnitOperation(step, CurrentFrame!.ElapsedInStep);
        if (result.IsSuccess && result.EndSequence)
        {
            return CompleteSupply();
        }
        return !result.IsSuccess
            ? RouteOrFault(step, Error(SequenceExecutionErrorCode.WorkpieceOperationFailed, "Unit material operation failed.", result.Error))
            : result.IsComplete ? Advance(step) : CheckTimeout(step);
    }

    private SequenceExecutionResult CompleteSupply()
    {
        var previous = CurrentFrame!.CurrentStepId;
        _frames.RemoveRange(1, _frames.Count - 1);
        CurrentFrame.ElapsedInStep = TimeSpan.Zero;
        CurrentFrame.CameraAcquisitionIds.Clear();
        _status = SequenceExecutionStatus.Completed;
        return Result(true, previous, _rootSequence.Id, CurrentFrame.CurrentStepId, null);
    }

    public SequenceExecutionResult RejectMaterialCompletion(string message)
    {
        if (_status != SequenceExecutionStatus.Completed) return InvalidState("Only a completed sequence can reject its material completion.");
        return Fault(Error(SequenceExecutionErrorCode.WorkpieceOperationFailed, message));
    }

    public SequenceExecutionResult Interrupt(string message, string userMessageKey, SequenceContextError detail) =>
        Fault(Error(SequenceExecutionErrorCode.FeatureInterrupted, message, detail) with { UserMessageKey = userMessageKey });

    private SequenceExecutionResult TickInspectionBranch(BranchInspectionStep step, ISequenceRuntimeContext context)
    {
        var result = context.ReadUnitInspection(step.UnitId);
        // 판정 분기 전에 끝난 필수 검사가 없는 경우(spec5 1893)만 별도 코드로 구분한다.
        if (result.IsSuccess && result.State == SequenceVisionResultState.NotTriggered)
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.BranchInspectionMissing, "Inspection must finish before branching.", result.Error));
        if (!result.IsSuccess || result.State is not (SequenceVisionResultState.Passed or SequenceVisionResultState.Failed))
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.VisionResultNotTriggered, "Inspection must finish before branching.", result.Error));
        return Advance(result.State == SequenceVisionResultState.Failed ? step with { NextStepId = step.FailureStepId } : step);
    }

    // 조건 분기: 신호를 한 번만 읽는다(기다리지 않음). 기대값과 같으면 OK(NextStepId), 다르면 NG(FailureStepId).
    private SequenceExecutionResult TickSignals(CompiledSequenceStep step, IReadOnlyList<ProcessSignal> signals, ISequenceRuntimeContext context)
    {
        bool matched = !step.AnySignal;
        foreach (var signal in signals)
        {
            var read = context.ReadSignal(signal.SignalId);
            if (!read.IsSuccess) return RouteOrFault(step, Error(SequenceExecutionErrorCode.SignalReadFailed, "Signal read failed.", read.Error));
            if (context.ReadSignalSourceFault(signal.SignalId) is { } fault)
                return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisFaulted, "Signal source axis is faulted.", fault));
            bool equal = read.Value == signal.ExpectedValue;
            matched = step.AnySignal ? matched || equal : matched && equal;
        }
        return step switch
        {
            LoopStep loop => TickLoop(loop, matched),
            IfSignalStep branch => Advance(matched ? branch : branch with { NextStepId = branch.FailureStepId }),
            _ => matched ? Advance(step) : CheckTimeout(step)
        };
    }

    private SequenceExecutionResult TickIfSignal(IfSignalStep step, ISequenceRuntimeContext context)
    {
        var read = context.ReadSignal(step.SignalId);
        if (!read.IsSuccess) return RouteOrFault(step, Error(SequenceExecutionErrorCode.SignalReadFailed, "Signal read failed.", read.Error));
        return Advance(read.Value == step.ExpectedValue ? step : step with { NextStepId = step.FailureStepId });
    }

    // 반복: 도착 횟수 n이 Count보다 작으면 앞쪽 스텝으로 되돌아가고, 같아지면 횟수를 지우고 다음으로 간다(몸통 총 Count회, 되돌아가는 횟수 Count-1).
    private SequenceExecutionResult TickLoop(LoopStep step, bool exit = false)
    {
        var frame = CurrentFrame!;
        frame.LoopArrivals.TryGetValue(step.Id, out int arrivals);
        arrivals++;
        if (!exit && arrivals < step.Count)
        {
            frame.LoopArrivals[step.Id] = arrivals;
            return Advance(step with { NextStepId = step.LoopToStepId });
        }
        frame.LoopArrivals.Remove(step.Id);
        return Advance(step);
    }

    private SequenceExecutionResult TickWaitSignal(WaitSignalStep step, ISequenceRuntimeContext context)
    {
        // R5ZK3 · R5ZD1: 카메라 HW 트리거 입력을 기다리는 스텝도 같은 래치 · 자동 입력을 쓴다.
        if (step.ExpectedValue && context.ReadSignalTriggerInput(step.SignalId) is { } trigger)
        {
            return PendingTriggerInput(trigger, context) is null ? Advance(step) : CheckTimeout(step);
        }

        var read = context.ReadSignal(step.SignalId);
        if (!read.IsSuccess)
        {
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.SignalReadFailed, "Signal read failed.", read.Error));
        }

        // 값 비교보다 먼저 본다: 축이 서지 못한 테이블의 위치 도달 OFF를 "회전 시작"으로 읽어 지나가지 않게 한다.
        if (context.ReadSignalSourceFault(step.SignalId) is { } sourceFault)
        {
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisFaulted, "Signal source axis is faulted.", sourceFault));
        }

        if (read.Value == step.ExpectedValue)
        {
            return Advance(step);
        }

        return CheckTimeout(step);
    }

    private SequenceExecutionResult TickSetSignal(SetSignalStep step, ISequenceRuntimeContext context)
    {
        var frame = CurrentFrame!;
        if (!frame.AxisMoveRequested)
        {
            var write = context.SetSignal(step.SignalId, step.Value);
            if (!write.IsSuccess)
            {
                return RouteOrFault(step, Error(SequenceExecutionErrorCode.SignalWriteFailed, "Signal write failed.", write.Error));
            }
            frame.AxisMoveRequested = true; // 출력은 스텝 첫 틱에 한 번만 쓴다(응답 대기 중 재쓰기 방지).
        }

        // 타임아웃이 0이거나 응답 신호가 없는 장치는 기다리지 않는다.
        if (step.Timeout <= TimeSpan.Zero || context.ResponseSignalFor(step.SignalId, step.Value) is not { } response)
        {
            return Advance(step);
        }

        var read = context.ReadSignal(response);
        if (!read.IsSuccess)
        {
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.SignalReadFailed, "Signal read failed.", read.Error));
        }

        return read.Value ? Advance(step) : CheckTimeout(step);
    }

    private SequenceExecutionResult TickMoveAxis(MoveAxisStep step, ISequenceRuntimeContext context)
    {
        var frame = CurrentFrame!;
        if (!frame.AxisMoveRequested)
        {
            var target = step.TargetPosition;
            if (step.ArrayMove is { } grid)
            {
                target += grid.Offset(frame.LoopArrivals.GetValueOrDefault(grid.LoopId));
                if (!double.IsFinite(target))
                    return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisMoveFailed, "Array position is not finite."));
            }
            if (step.MaterialPositionId is { } materialPositionId)
            {
                var resolved = context.ResolveMaterialPosition(materialPositionId, out _, out _, out target);
                if (!resolved.IsSuccess)
                    return RouteOrFault(step, Error(SequenceExecutionErrorCode.WorkpieceOperationFailed, "Material position could not be resolved.", resolved.Error));
                if (resolved.EndSequence) return CompleteSupply();
                if (!resolved.IsComplete) return CheckTimeout(step);
                if (!double.IsFinite(target))
                    return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisMoveFailed, "Material position is not finite."));
            }
            var move = context.RequestAxisMove(step.AxisId, target, step.TeachingPositionName);
            if (!move.IsSuccess) return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisMoveFailed, "Axis move request failed.", move.Error));
            frame.AxisMoveRequested = true;
        }
        if (!step.WaitForCompletion) return Advance(step);
        var read = context.ReadAxisMotionState(step.AxisId);
        if (!read.IsSuccess) return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisStateReadFailed, "Axis state read failed.", read.Error));
        return read.State switch
        {
            SequenceAxisMotionState.Completed => Advance(step),
            SequenceAxisMotionState.Faulted => RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisFaulted, "Axis entered a faulted state.")),
            _ => CheckTimeout(step)
        };
    }


    private SequenceExecutionResult TickWaitAxisDone(WaitAxisDoneStep step, ISequenceRuntimeContext context)
    {
        var read = context.ReadAxisMotionState(step.AxisId);
        if (!read.IsSuccess)
        {
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisStateReadFailed, "Axis state read failed.", read.Error));
        }

        return read.State switch
        {
            SequenceAxisMotionState.Completed => Advance(step),
            SequenceAxisMotionState.Faulted => RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisFaulted, "Axis entered a faulted state.")),
            _ => CheckTimeout(step)
        };
    }

    private static readonly TimeSpan TriggerInputTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TriggerAutoSendDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>입력이 아직 안 들어왔고 이 사이클에 래치도 없으면 입력을, 아니면 null. 자동이면 0.5 s 뒤 입력을 ON으로 둔다.</summary>
    private SequenceCameraTriggerInput? PendingTriggerInput(SequenceCameraTriggerInput? input, ISequenceRuntimeContext context)
    {
        WaitingTriggerInputId = null;
        if (input is null) return null;
        if (input.RequiresPhysicalSensor) return input.IsOn ? null : input;
        var key = input.SignalId ?? input.SignalName;
        if (input.IsOn) { _triggerLatch.Add(key); return null; }
        if (_triggerLatch.Contains(key)) return null;
        WaitingTriggerInputId = key;
        if (input.AutoSend && input.SignalId is { } signalId && CurrentFrame!.ElapsedInStep >= TriggerAutoSendDelay)
        {
            context.SendTriggerInput(signalId, input.SignalName, true);
            _autoSentInputs.Add(signalId);
        }
        return input;
    }

    private SequenceExecutionResult TickTriggerCamera(TriggerCameraStep step, ISequenceRuntimeContext context)
    {
        var frame = CurrentFrame!;
        // R117b: HW 트리거 입력이 OFF인 동안 이 스텝에 머문다. 10 s(step 시간 제한과 무관)가 지나면 고장.
        // shortcut: 유닛 대기 문구 체계 없음, 대기 표시가 생기면 "〈카메라〉 트리거 입력 대기 (〈신호〉)" 추가. 입력 펄스가 짧게 지나가면 놓친다(사이클 래치는 R5ZK3에서 같은 입력의 두 번째 기다림만 없앤다).
        if (PendingTriggerInput(context.ReadCameraTriggerInput(step.CameraId), context) is { } waiting)
        {
            return frame.ElapsedInStep < TriggerInputTimeout
                ? Result(false, step.Id, frame.Sequence.Id, step.Id, null)
                : RouteOrFault(step, Error(SequenceExecutionErrorCode.TriggerInputTimedOut, $"{step.Name}: {waiting.CameraName} 트리거 입력 {waiting.SignalName} ON 대기 — 타임아웃 (10 s)"));
        }

        // 축 이송 라인스캔: 첫 틱에 스캔 이동을 시작하고(AxisMoveRequested를 스캔 시작 표시로 재사용), 축이 멈출 때까지 같은 스텝에 머문 뒤 한 장 촬영한다.
        if (!frame.AxisMoveRequested)
        {
            var scan = context.BeginCameraScan(step.CameraId, step.ScanSign);
            if (!scan.IsSuccess)
                return RouteOrFault(step, Error(SequenceExecutionErrorCode.CameraTriggerFailed, "Camera scan start failed.", scan.Error));
            if (scan.AxisId is { } startedAxisId)
            {
                frame.AxisMoveRequested = true;
                frame.ScanAxisId = startedAxisId;
            }
        }
        if (frame.AxisMoveRequested)
        {
            var read = context.ReadAxisMotionState(frame.ScanAxisId!);
            if (!read.IsSuccess) return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisStateReadFailed, "Axis state read failed.", read.Error));
            if (read.State == SequenceAxisMotionState.Faulted) return RouteOrFault(step, Error(SequenceExecutionErrorCode.AxisFaulted, "Axis entered a faulted state."));
            if (read.State == SequenceAxisMotionState.Moving) return CheckTimeout(step);
        }

        frame.CameraAcquisitionIds.Remove(step.CameraId);
        var trigger = context.TriggerCamera(
            step.CameraId,
            step.RecipeId,
            step.WorkpieceComponentId,
            frame.Sequence.Id,
            step.Id,
            (long)_completedCycles + 1,
            _totalElapsed - frame.ElapsedInStep);
        if (trigger.IsWaiting) return CheckTimeout(step);
        if (!trigger.IsSuccess || string.IsNullOrWhiteSpace(trigger.AcquisitionId))
        {
            return RouteOrFault(
                step,
                Error(SequenceExecutionErrorCode.CameraTriggerFailed, "Camera trigger failed.", trigger.Error));
        }

        frame.CameraAcquisitionIds[step.CameraId] = trigger.AcquisitionId;
        return Advance(step);
    }

    private SequenceExecutionResult TickFeedWorkpiece(FeedWorkpieceStep step, ISequenceRuntimeContext context)
    {
        var feed = context.FeedWorkpiece(step.WorkpieceComponentId);
        return feed.IsSuccess
            ? Advance(step)
            : RouteOrFault(step, Error(SequenceExecutionErrorCode.WorkpieceOperationFailed, "Workpiece feed failed.", feed.Error));
    }

    private SequenceExecutionResult TickEjectWorkpiece(EjectWorkpieceStep step, ISequenceRuntimeContext context)
    {
        var eject = context.EjectWorkpiece(step.WorkpieceComponentId);
        return eject.IsSuccess
            ? Advance(step)
            : RouteOrFault(step, Error(SequenceExecutionErrorCode.WorkpieceOperationFailed, "Workpiece ejection failed.", eject.Error));
    }

    private SequenceExecutionResult TickWaitVisionResult(
        WaitVisionResultStep step,
        ISequenceRuntimeContext context)
    {
        var frame = CurrentFrame!;
        if (!frame.CameraAcquisitionIds.TryGetValue(step.CameraId, out var acquisitionId))
        {
            return RouteOrFault(
                step,
                Error(SequenceExecutionErrorCode.VisionResultNotTriggered, "Camera has not been triggered by this sequence execution."));
        }

        var scope = step.GeneratedVisionAggregation == GeneratedVisionAggregation.None ? null : GeneratedVisionReadScope;
        SequenceVisionResultReadResult read;
        scope?.Invoke(step);
        try { read = context.ReadVisionResult(step.CameraId, acquisitionId); }
        finally { scope?.Invoke(null); }
        if (!read.IsSuccess)
        {
            return RouteVisionError(
                step,
                Error(SequenceExecutionErrorCode.VisionResultReadFailed, "Vision result read failed.", read.Error));
        }

        return read.State switch
        {
            SequenceVisionResultState.Pending => CheckVisionTimeout(step),
            SequenceVisionResultState.Passed => AdvanceVisionSuccess(step),
            SequenceVisionResultState.Failed => AdvanceVisionFailure(step),
            SequenceVisionResultState.NotTriggered => RouteVisionError(
                step,
                Error(SequenceExecutionErrorCode.VisionResultNotTriggered, "Camera has not been triggered.")),
            SequenceVisionResultState.Faulted => RouteVisionError(
                step,
                Error(SequenceExecutionErrorCode.VisionResultFaulted, "Vision result entered a faulted state.")),
            _ => RouteVisionError(
                step,
                Error(SequenceExecutionErrorCode.VisionResultReadFailed, "Vision result state is not supported."))
        };
    }

    private SequenceExecutionResult TickCallSubsequence(CallSubsequenceStep step)
    {
        if (!_sequenceCatalog.TryGetValue(step.SequenceId, out var child))
        {
            return RouteOrFault(
                step,
                Error(SequenceExecutionErrorCode.InvalidProgram, $"Subsequence '{step.SequenceId}' is not present in the compiled catalog."));
        }

        if (_frames.Count >= MaximumCallDepth)
        {
            return RouteOrFault(
                step,
                Error(
                    SequenceExecutionErrorCode.SubsequenceDepthExceeded,
                    $"Subsequence call depth exceeded the deterministic limit of {MaximumCallDepth}."));
        }

        var parent = CurrentFrame!;
        if (step.NextStepId is null || !parent.Sequence.TryGetStep(step.NextStepId, out _))
        {
            return Fault(Error(SequenceExecutionErrorCode.InvalidProgram, "Subsequence caller successor is missing from the compiled sequence."));
        }

        var previousSequenceId = parent.Sequence.Id;
        var previousStepId = parent.CurrentStepId;
        parent.ElapsedInStep = TimeSpan.Zero;
        _frames.Add(new ExecutionFrame(child, child.EntryStepId, step.NextStepId));
        return Result(
            true,
            previousStepId,
            previousSequenceId,
            child.EntryStepId,
            null,
            child.Id);
    }

    private SequenceExecutionResult CheckTimeout(CompiledSequenceStep step)
    {
        var frame = CurrentFrame!;
        if (step.Timeout > TimeSpan.Zero && frame.ElapsedInStep >= step.Timeout)
        {
            var milliseconds = step.Timeout.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture);
            return RouteOrFault(step, Error(SequenceExecutionErrorCode.StepTimedOut, $"Step timed out after {milliseconds} ms.")
                with { LimitMilliseconds = step.Timeout.TotalMilliseconds });
        }

        return Result(false, step.Id, frame.Sequence.Id, step.Id, null);
    }

    private SequenceExecutionResult CheckVisionTimeout(WaitVisionResultStep step)
    {
        var frame = CurrentFrame!;
        if (frame.ElapsedInStep >= step.Timeout)
        {
            var milliseconds = step.Timeout.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture);
            return RouteVisionError(
                step,
                Error(
                    SequenceExecutionErrorCode.VisionResultTimedOut,
                    $"Vision result timed out after {milliseconds} ms.") with { LimitMilliseconds = step.Timeout.TotalMilliseconds });
        }

        return Result(false, step.Id, frame.Sequence.Id, step.Id, null);
    }

    private SequenceExecutionResult AdvanceVisionSuccess(WaitVisionResultStep step)
    {
        CurrentFrame!.CameraAcquisitionIds.Remove(step.CameraId);
        return Advance(step);
    }

    private SequenceExecutionResult Advance(CompiledSequenceStep step)
    {
        var frame = CurrentFrame!;
        if (step.NextStepId is null || !frame.Sequence.TryGetStep(step.NextStepId, out _))
        {
            return Fault(Error(SequenceExecutionErrorCode.InvalidProgram, "Step successor is missing from the compiled sequence."));
        }

        var previous = step.Id;
        frame.CurrentStepId = step.NextStepId;
        frame.ElapsedInStep = TimeSpan.Zero;
        frame.AxisMoveRequested = false;
        return Result(true, previous, frame.Sequence.Id, frame.CurrentStepId, null);
    }

    private SequenceExecutionResult AdvanceVisionFailure(WaitVisionResultStep step)
    {
        var frame = CurrentFrame!;
        frame.CameraAcquisitionIds.Remove(step.CameraId);
        if (!frame.Sequence.TryGetStep(step.FailureStepId, out _))
        {
            return Fault(Error(SequenceExecutionErrorCode.InvalidProgram, "Vision failure successor is missing from the compiled sequence."));
        }

        // NG 경로가 OK 경로와 같은 스텝이면 갈라진 것이 아니다(여러 위치 촬영을 이어 가는 경우). 그때는 알리지 않아
        // 같은 카메라 여러 위치 촬영의 "하나라도 NG면 NG"가 유지된다.
        if (!string.Equals(step.FailureStepId, step.NextStepId, StringComparison.Ordinal)) VisionFailureBranched?.Invoke(step);
        var previous = step.Id;
        frame.CurrentStepId = step.FailureStepId;
        frame.ElapsedInStep = TimeSpan.Zero;
        frame.AxisMoveRequested = false;
        return Result(true, previous, frame.Sequence.Id, frame.CurrentStepId, null);
    }

    private SequenceExecutionResult RouteVisionError(
        WaitVisionResultStep step,
        SequenceExecutionError error)
    {
        CurrentFrame!.CameraAcquisitionIds.Remove(step.CameraId);
        return RouteOrFault(step, error);
    }

    private SequenceExecutionResult Complete()
    {
        var completedFrame = CurrentFrame!;
        var previous = completedFrame.CurrentStepId;
        completedFrame.ElapsedInStep = TimeSpan.Zero;
        completedFrame.CameraAcquisitionIds.Clear();
        if (_frames.Count == 1)
        {
            _completedCycles++;
            if (_completedCycles < (_runRepeatCount ?? _rootSequence.RepeatCount))
            {
                completedFrame.CurrentStepId = completedFrame.Sequence.EntryStepId;
                StartTriggerCycle();
                return Result(true, previous, completedFrame.Sequence.Id, completedFrame.CurrentStepId, null);
            }
            _status = SequenceExecutionStatus.Completed;
            return Result(true, previous, completedFrame.Sequence.Id, completedFrame.CurrentStepId, null);
        }

        var completedSequenceId = completedFrame.Sequence.Id;
        var returnStepId = completedFrame.ReturnStepId;
        _frames.RemoveAt(_frames.Count - 1);
        var parent = CurrentFrame!;
        if (returnStepId is null || !parent.Sequence.TryGetStep(returnStepId, out _))
        {
            return Fault(Error(SequenceExecutionErrorCode.InvalidProgram, "Subsequence return successor is missing from the compiled sequence."));
        }

        parent.CurrentStepId = returnStepId;
        parent.ElapsedInStep = TimeSpan.Zero;
        return Result(
            true,
            previous,
            completedSequenceId,
            parent.CurrentStepId,
            null,
            parent.Sequence.Id);
    }

    private SequenceExecutionResult RouteOrFault(CompiledSequenceStep step, SequenceExecutionError error)
    {
        var frame = CurrentFrame!;
        _lastError = error;
        if (step.ErrorStepId is null)
        {
            return Fault(error);
        }

        if (!frame.Sequence.TryGetStep(step.ErrorStepId, out _))
        {
            return Fault(Error(SequenceExecutionErrorCode.InvalidProgram, "Step error successor is missing from the compiled sequence."));
        }

        var previous = step.Id;
        frame.CurrentStepId = step.ErrorStepId;
        frame.ElapsedInStep = TimeSpan.Zero;
        frame.AxisMoveRequested = false;
        return Result(true, previous, frame.Sequence.Id, frame.CurrentStepId, error);
    }

    private SequenceExecutionResult Fault(SequenceExecutionError error)
    {
        _lastError = error;
        // A watchdog exhausts the execution budget, including nested calls.
        // Only ordinary step failures may recover through a caller's error route.
        if (error.Code is not (SequenceExecutionErrorCode.SequenceWatchdogTimedOut or SequenceExecutionErrorCode.FeatureInterrupted) && _frames.Count > 1)
        {
            var child = CurrentFrame!;
            var parent = _frames[^2];
            if (parent.CurrentStepId is { } callStepId
                && parent.Sequence.TryGetStep(callStepId, out var callStep)
                && callStep.ErrorStepId is { } parentErrorStepId
                && parent.Sequence.TryGetStep(parentErrorStepId, out _))
            {
                var previousStepId = child.CurrentStepId;
                var previousSequenceId = child.Sequence.Id;
                child.CameraAcquisitionIds.Clear();
                _frames.RemoveAt(_frames.Count - 1);
                parent.CurrentStepId = parentErrorStepId;
                parent.ElapsedInStep = TimeSpan.Zero;
                return Result(
                    true,
                    previousStepId,
                    previousSequenceId,
                    parent.CurrentStepId,
                    error,
                    parent.Sequence.Id);
            }
        }

        _status = SequenceExecutionStatus.Faulted;
        ClearCameraCorrelation();
        return Result(
            false,
            CurrentFrame?.CurrentStepId,
            CurrentFrame?.Sequence.Id,
            CurrentFrame?.CurrentStepId,
            error);
    }

    private SequenceExecutionResult InvalidState(string message)
    {
        var error = Error(SequenceExecutionErrorCode.InvalidState, message);
        return Result(
            false,
            CurrentFrame?.CurrentStepId,
            CurrentFrame?.Sequence.Id,
            CurrentFrame?.CurrentStepId,
            error);
    }

    private SequenceExecutionError Error(
        SequenceExecutionErrorCode code,
        string message,
        SequenceContextError? contextError = null) =>
        ErrorFor(
            code,
            CurrentFrame?.Sequence.Id ?? _rootSequence.Id,
            CurrentFrame?.CurrentStepId,
            message,
            contextError);

    private static SequenceExecutionError ErrorFor(
        SequenceExecutionErrorCode code,
        string sequenceId,
        string? stepId,
        string message,
        SequenceContextError? contextError = null) =>
        new(code, sequenceId, stepId, message, contextError);

    private SequenceExecutionResult Result(
        bool transitioned,
        string? previousStepId,
        string? previousSequenceId,
        string? currentStepId,
        SequenceExecutionError? error,
        string? currentSequenceId = null) =>
        new(
            CaptureSnapshot(),
            transitioned,
            previousStepId,
            currentStepId,
            error,
            previousSequenceId,
            currentSequenceId ?? CurrentFrame?.Sequence.Id);

    private void ClearCameraCorrelation()
    {
        foreach (var frame in _frames)
        {
            frame.CameraAcquisitionIds.Clear();
        }
    }

    private static IReadOnlyDictionary<string, CompiledSequence> SingleSequenceCatalog(
        CompiledSequence sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        return new Dictionary<string, CompiledSequence>(StringComparer.Ordinal)
        {
            [sequence.Id] = sequence
        };
    }

    private ExecutionFrame? CurrentFrame => _frames.Count == 0 ? null : _frames[^1];

    private static int IndexOf(IReadOnlyList<CompiledSequenceStep> steps, string stepId)
    {
        for (var index = 0; index < steps.Count; index++)
        {
            if (string.Equals(steps[index].Id, stepId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    // 확장 단계가 한 틱 동안 쓰는 실행기 기능. 실행기의 기존 진행 · 대기 · 오류 경로를 그대로 부른다(동작이 내장 단계와 같아야 한다).
    private sealed class StepExecution(DeterministicSequenceExecutor executor, ExecutionFrame frame, TimeSpan elapsed) : Extensions.ISequenceStepExecution
    {
        public TimeSpan ElapsedInStep => frame.ElapsedInStep;
        public bool IsFirstTick => frame.ElapsedInStep == elapsed;

        public bool ActionIssued
        {
            get => frame.AxisMoveRequested;
            set => frame.AxisMoveRequested = value;
        }

        public bool TryGetCameraAcquisition(string cameraId, out string acquisitionId) =>
            frame.CameraAcquisitionIds.TryGetValue(cameraId, out acquisitionId!);

        public T? GetState<T>(string key) => frame.ExtensionState.TryGetValue(key, out var value) && value is T typed ? typed : default;
        public void SetState<T>(string key, T value) => frame.ExtensionState[key] = value;
        public void RemoveState(string key) => frame.ExtensionState.Remove(key);

        public SequenceExecutionResult Advance(CompiledSequenceStep step) => executor.Advance(step);
        public SequenceExecutionResult AdvanceTo(CompiledSequenceStep step, string? nextStepId) => executor.Advance(step with { NextStepId = nextStepId });
        public SequenceExecutionResult Wait(CompiledSequenceStep step) => executor.CheckTimeout(step);

        public SequenceExecutionResult RouteOrFault(CompiledSequenceStep step, SequenceExecutionErrorCode code, string message, SequenceContextError? detail = null) =>
            executor.RouteOrFault(step, executor.Error(code, message, detail));
    }

    private sealed class ExecutionFrame
    {
        public ExecutionFrame(CompiledSequence sequence, string currentStepId, string? returnStepId)
        {
            Sequence = sequence;
            CurrentStepId = currentStepId;
            ReturnStepId = returnStepId;
        }

        public CompiledSequence Sequence { get; }

        public string? CurrentStepId { get; set; }

        public string? ReturnStepId { get; }

        public TimeSpan ElapsedInStep { get; set; }
        public bool AxisMoveRequested { get; set; }
        public string? ScanAxisId { get; set; }

        /// <summary>확장 단계(<see cref="Extensions.ExtensionSequenceStep"/>)의 상태 칸. 프레임이 끝나면 함께 사라진다.</summary>
        public Dictionary<string, object?> ExtensionState { get; } = new(StringComparer.Ordinal);

        public TimeSpan TotalElapsed { get; set; }

        public Dictionary<string, string> CameraAcquisitionIds { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> LoopArrivals { get; } = new(StringComparer.Ordinal);
    }
}
