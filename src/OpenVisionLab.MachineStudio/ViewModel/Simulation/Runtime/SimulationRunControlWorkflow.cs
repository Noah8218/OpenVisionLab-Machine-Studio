using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>실행 수량: 연속(프로젝트 값) / 설정대로(반복 끔) / 1사이클(투입 1 · 반복 끔).</summary>
internal enum SimulationRunQuantity { Continuous, AsConfigured, OneCycle, UntilStopped }
internal enum ExecutionConditionSource { None, Current, Record, LocalBaseline }

/// <summary>실행 방식(세션 값, 저장하지 않음): 1사이클 / 설정대로 / 연속.</summary>
public enum RunExecutionMode { One, Recipe, Continuous }

internal enum SimulationRunFinish{ Completed, TimedOut, Stopped }

/// <summary>실행 요청. StartPausedForStep이면 일시정지 상태로 시작해 첫 스텝 하나만 진행한다. TimeLimit은 시뮬레이션 시간 한도이며 타이밍 기록 실행에만 둔다. Finished는 (결과, 타이밍 기록 유무).
/// PrepareRuntimeDefinition은 이번 실행에만 쓰는 런타임 정의를 적용한다(저장 이미지 재실행의 재생 입력). null이면 레시피 정의를 필요할 때만 적용한다.</summary>
internal sealed record SimulationRunRequest(
    SimulationRunQuantity Quantity = SimulationRunQuantity.Continuous,
    TimeSpan? TimeLimit = null,
    Action<SimulationRunFinish, bool>? Finished = null,
    bool NgSample = false,
    string? NgCameraId = null,
    bool StartPausedForStep = false,
    Func<CancellationToken, Task>? BeforeAutomaticStart = null,
    int? FeedCount = null,
    Action? Started = null,
    CaptureConditionValues? CaptureCondition = null,
    Func<CancellationToken, Task<bool>>? PrepareExternalInspection = null,
    SimulationResetRecoveryRequest? ResetRecovery = null,
    AuthoredAutomaticStart? AuthoredAutomaticStart = null,
    bool AllowStoppedRestart = false,
    Func<Task<bool>>? PrepareRuntimeDefinition = null,
    object? ExecutionOptions = null,
    bool UseLocalExternalResponder = false);

internal sealed record SimulationResetRecoveryRequest(
    SimulationRuntimeIdentity Runtime, string SequenceId, Func<bool> IsCurrent);

/// <summary>
/// Owns the Simulation run-control transaction. The shell supplies a current
/// state snapshot and presentation callbacks; this type owns engine command
/// ordering and cross-command serialization without WPF coupling.
/// </summary>
internal sealed class SimulationRunControlWorkflow : IDisposable
{
    private readonly ISimulationEngine _engine;
    private readonly TimeSpan _simulationFixedStep;
    private readonly Func<SimulationRunControlState> _getState;
    private readonly Func<Task<bool>> _ensureRuntimeDefinitionApplied;
    private readonly Func<CancellationToken, Task<bool>>? _prepareAutomaticExternalInspection;
    private readonly Func<Func<CancellationToken, Task<SimulationCommandResult>>, CancellationToken, Task<SimulationCommandResult?>>? _qualifyAutomaticStart;
    private readonly Action<bool> _setDesignMode;
    private readonly Action<bool> _setRunning;
    private readonly Action<SimulationSnapshot> _applySnapshot;
    private readonly Action _cancelVisionCapture;
    private readonly Action<string> _setStatus;
    private readonly Action<string, string> _log;
    private readonly Action _notifyCommandsChanged;
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private readonly TaskCompletionSource<bool> _operationsIdle = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _lifecycleGate = new();
    private int _isBusy;
    private int _activeOperations;
    private int _operationGeneration;
    private (SimulationRuntimeIdentity Runtime, string SequenceId)? _userStoppedRun;
    private (string? ProjectId, long Generation, string RunId)? _manualPauseReceipt;
    private (string? ProjectId, long Generation, string RunId)? _automaticRunReceipt;
    private bool _disposeRequested;
    private bool _executionGateDisposed;
    // 마지막으로 시작한 자동 실행의 모니터. 새 실행 · Reset · Abort가 이전 모니터를 끝낸다(CTS는 타이머가 없어 Dispose하지 않는다).
    private CancellationTokenSource? _monitorCts;

    internal SimulationRunControlWorkflow(
        ISimulationEngine engine,
        TimeSpan simulationFixedStep,
        Func<SimulationRunControlState> getState,
        Func<Task<bool>> ensureRuntimeDefinitionApplied,
        Action<bool> setDesignMode,
        Action<bool> setRunning,
        Action<SimulationSnapshot> applySnapshot,
        Action cancelVisionCapture,
        Action<string> setStatus,
        Action<string, string> log,
        Action notifyCommandsChanged,
        Func<CancellationToken, Task<bool>>? prepareAutomaticExternalInspection = null,
        Func<Func<CancellationToken, Task<SimulationCommandResult>>, CancellationToken, Task<SimulationCommandResult?>>? qualifyAutomaticStart = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _simulationFixedStep = simulationFixedStep;
        _getState = getState ?? throw new ArgumentNullException(nameof(getState));
        _ensureRuntimeDefinitionApplied = ensureRuntimeDefinitionApplied
            ?? throw new ArgumentNullException(nameof(ensureRuntimeDefinitionApplied));
        _prepareAutomaticExternalInspection = prepareAutomaticExternalInspection;
        _qualifyAutomaticStart = qualifyAutomaticStart;
        _setDesignMode = setDesignMode ?? throw new ArgumentNullException(nameof(setDesignMode));
        _setRunning = setRunning ?? throw new ArgumentNullException(nameof(setRunning));
        _applySnapshot = applySnapshot ?? throw new ArgumentNullException(nameof(applySnapshot));
        _cancelVisionCapture = cancelVisionCapture
            ?? throw new ArgumentNullException(nameof(cancelVisionCapture));
        _setStatus = setStatus ?? throw new ArgumentNullException(nameof(setStatus));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _notifyCommandsChanged = notifyCommandsChanged
            ?? throw new ArgumentNullException(nameof(notifyCommandsChanged));
    }

    internal bool IsBusy => Volatile.Read(ref _isBusy) != 0;

    internal bool AreOperationsIdle
    {
        get
        {
            lock (_lifecycleGate)
            {
                return _activeOperations == 0;
            }
        }
    }

    internal Task WaitForOperationsAsync(CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            if (_activeOperations == 0)
            {
                return Task.CompletedTask;
            }
        }

        return cancellationToken.CanBeCanceled
            ? _operationsIdle.Task.WaitAsync(cancellationToken)
            : _operationsIdle.Task;
    }

    internal bool CanRun()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanRun(_getState());
    }

    internal bool CanStartNewCycleAfterReset(string sequenceId) =>
        !IsBusy && SimulationRunControlAdmissionPolicy.CanStartNewCycleAfterReset(_getState(), sequenceId);

    internal bool CanStartQuantityRun(bool allowStoppedRestart = false)
    {
        var state = _getState();
        return !IsBusy && (SimulationRunControlAdmissionPolicy.CanRun(state)
            || SimulationRunControlAdmissionPolicy.CanResetAndRun(state, allowStoppedRestart && IsUserStoppedRun(state))
            || SimulationRunControlAdmissionPolicy.CanEndAlarmStop(state));
    }

    internal bool CanEndAlarmStop() => !IsBusy && SimulationRunControlAdmissionPolicy.CanEndAlarmStop(_getState());

    /// <summary>[정지]를 알람 정지 · 재시도 대기에서 눌렀을 때: 그 실행을 끝내고 처음 상태로 둔다. 끝났으면 true.</summary>
    internal Task<bool> EndAlarmStopAsync(CancellationToken cancellationToken = default) =>
        IsBusy ? Task.FromResult(false) : ExecuteSerializedResultAsync(token =>
            SimulationRunControlAdmissionPolicy.CanEndAlarmStop(_getState())
                ? EndAlarmStopCoreAsync(token, Volatile.Read(ref _operationGeneration))
                : Task.FromResult(false), cancellationToken);

    internal bool CanRestartStoppedRun() => !IsBusy && _getState() is { } state && IsUserStoppedRun(state)
        && SimulationRunControlAdmissionPolicy.CanResetAndRun(state, allowStoppedRestart: true);

    private bool IsUserStoppedRun(SimulationRunControlState state)
    {
        var snapshot = _engine.CurrentSnapshot;
        return state.ActiveSequenceStatus == SequenceExecutionStatus.Aborted && !state.HasActiveFaults
            && MachineModules.Current.Get<IConditionsShellModule>()?.HasFaults(snapshot) != true && _userStoppedRun is { } stopped
            && stopped.Runtime == new SimulationRuntimeIdentity(snapshot.ProjectId, snapshot.RuntimeGeneration)
            && stopped.SequenceId == state.ActiveSequenceId;
    }

    internal bool CanPause()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanPause(_getState());
    }

    internal bool CanAbortSequence()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanAbortSequence(_getState());
    }

    internal bool CanRetrySequence()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanRetrySequence(_getState());
    }

    internal bool CanStep()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanStep(_getState());
    }

    internal bool CanCycleStart()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanCycleStart(_getState());
    }

    internal bool CanReset()
    {
        return !IsBusy && SimulationRunControlAdmissionPolicy.CanReset(_getState());
    }

    internal bool CanSetTimeScale() => !IsBusy && !_getState().IsApplyingProject && !_getState().IsValidationBusy;

    internal Task SetTimeScaleAsync(double timeScale, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(async token =>
        {
            var state = _getState();
            if (state.IsApplyingProject || state.IsValidationBusy) return;
            var generation = Volatile.Read(ref _operationGeneration);
            var result = await _engine.EnqueueCommandAsync(new SetSimulationTimeScaleCommand(timeScale), token);
            if (!IsOperationCurrent(generation)) return;
            if (result.IsAccepted) _applySnapshot(_engine.CurrentSnapshot);
            else _log("Simulation", $"Speed rejected · {result.ErrorCode}: {result.Detail}");
        }, cancellationToken);

    internal Task RunAsync(CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(token => RunCoreAsync(token, new SimulationRunRequest()), cancellationToken);

    internal Task RunAsync(SimulationRunRequest request, CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(token => RunCoreAsync(token, request), cancellationToken);

    /// <summary>투입 수량만큼 자동 실행을 시작해 끝날 때까지 기다린다. 시작이 거부되면 null, 취소하면 OperationCanceledException.</summary>
    internal async Task<SimulationRunFinish?> RunQuantityAndWaitAsync(int feedCount, Func<CancellationToken, Task>? beforeAutomaticStart, CancellationToken cancellationToken, CaptureConditionValues? captureCondition = null)
    {
        var finished = new TaskCompletionSource<SimulationRunFinish>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = false;
        var request = new SimulationRunRequest(
            SimulationRunQuantity.AsConfigured,
            Finished: (finish, _) => finished.TrySetResult(finish),
            BeforeAutomaticStart: beforeAutomaticStart,
            FeedCount: feedCount,
            Started: () => started = true,
            CaptureCondition: captureCondition);
        await RunAsync(request, cancellationToken);
        if (!started) return null;
        using var registration = cancellationToken.Register(() => finished.TrySetCanceled(cancellationToken));
        return await finished.Task;
    }

    // 자동 실행이 끝나거나 시간 한도를 넘을 때까지 스냅샷을 살핀다. 실행 요청의 직렬화 게이트는 잡지 않는다.
    private async Task MonitorAutomaticRunAsync(SimulationRunRequest request, SynchronizationContext? context, int generation,
        SimulationRuntimeIdentity runtime, CancellationToken monitorToken)
    {
        var seenActive = false;
        bool IsCurrent(SimulationSnapshot snapshot) => !monitorToken.IsCancellationRequested && IsOperationCurrent(generation)
            && snapshot.ProjectId == runtime.ProjectId && snapshot.RuntimeGeneration == runtime.RuntimeGeneration;

        try
        {
            while (true)
            {
                await Task.Delay(20, monitorToken);
                var snapshot = _engine.CurrentSnapshot;
                if (!IsCurrent(snapshot)) return;
                var active = snapshot.AutomaticRun.IsActive;
                seenActive |= active;
                var aborted = snapshot.SequenceDebug.PauseReason == SequenceDebugPauseReason.SequenceAborted;
                var faulted = snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Faulted);
                SimulationRunFinish? finish = null;
                // 이전 사이클의 완료 횟수가 남아 있어도 이번 실행이 중단되거나 알람으로 끝났으면 완료가 아니다.
                if (!active && (seenActive || aborted || faulted || snapshot.AutomaticRun.CompletedCycleCount > 0))
                {
                    finish = !aborted && !faulted && snapshot.AutomaticRun.CompletedCycleCount > 0
                        ? SimulationRunFinish.Completed : SimulationRunFinish.Stopped;
                    // 완료하면 엔진 진행을 멈춘다(실행 상태 해제, 시간 정지). 새 실행은 StartAutomaticRunCommand로 처음부터 시작한다.
                    if (finish == SimulationRunFinish.Completed)
                        await PauseCurrentRunAsync(runCompletion: true);
                }
                else if (active && request.TimeLimit is { } limit && snapshot.SimulationTime > limit)
                {
                    await PauseCurrentRunAsync(runCompletion: false);
                    finish = SimulationRunFinish.TimedOut;
                }

                if (finish is null) continue;
                var hasTrace = _engine is FixedStepSimulationEngine fixedStep && fixedStep.LastTimingTrace is not null;
                void PublishFinish()
                {
                    if (!IsCurrent(_engine.CurrentSnapshot)) return;
                    if (finish == SimulationRunFinish.Stopped && (faulted || aborted))
                        _setStatus(OpenVisionLanguageService.T(faulted ? "Shell.State.AlarmStopped" : "Equipment.State.Aborted"));
                    request.Finished?.Invoke(finish.Value, hasTrace);
                }
                if (context is null) PublishFinish();
                else context.Post(_ => PublishFinish(), null);
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log("Simulation", $"Run monitor failed · {ex.GetType().Name}: {ex.Message}");
        }

        Task PauseCurrentRunAsync(bool runCompletion) => ExecuteSerializedAsync(token =>
            IsCurrent(_engine.CurrentSnapshot) ? PauseCoreAsync(token, userRequest: false, runCompletion) : Task.CompletedTask, monitorToken);
    }

    internal Task PauseAsync(CancellationToken cancellationToken = default, bool userRequest = false, bool runCompletion = false) =>
        ExecuteSerializedAsync(token => PauseCoreAsync(token, userRequest, runCompletion), cancellationToken);

    internal bool TryGetCurrentTerminalAutomaticFault(SequenceExecutionError error, out SimulationSnapshot snapshot)
    {
        snapshot = _engine.CurrentSnapshot;
        // 알람 종류와 관계없이 자동 실행이 알람으로 끝났으면 같은 정리(엔진 일시정지 · 실행 중 해제)를 한다(예전에는 센서 대기 시간 초과만).
        return _automaticRunReceipt is { } receipt && receipt.ProjectId == snapshot.ProjectId && receipt.Generation == snapshot.RuntimeGeneration
            && snapshot.ControlOwner == SimulationControlOwner.EmbeddedSequence && !snapshot.AutomaticRun.IsActive && snapshot.ResetRetrySequenceId is null
            && _engine is ISimulationRunRecordSource { ActiveRunId: null, LastTerminalRun: { } terminal }
            && terminal.RunId == receipt.RunId && terminal.RuntimeGeneration == receipt.Generation
            && snapshot.Sequences.All(sequence => sequence.Status != SequenceExecutionStatus.Running)
            && snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Faulted && sequence.LastError == error)
            && terminal.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Faulted && sequence.LastError == error);
    }

    internal Task ReconcileTerminalSensorTimeoutAsync(SequenceExecutionError error) => ExecuteSerializedAsync(async token =>
    {
        if (!TryGetCurrentTerminalAutomaticFault(error, out var snapshot)) return;
        var generation = Volatile.Read(ref _operationGeneration);
        if (snapshot.RunMode != SimulationRunMode.Paused)
        {
            var pause = new PauseCommand { ExpectedRuntime = new SimulationRuntimeIdentity(snapshot.ProjectId, snapshot.RuntimeGeneration) };
            var result = await _engine.EnqueueCommandAsync(pause, token);
            if (!result.IsAccepted || !TryGetCurrentTerminalAutomaticFault(error, out snapshot) || snapshot.RunMode != SimulationRunMode.Paused) return;
        }
        if (!IsOperationCurrent(generation)) return;
        _setRunning(false);
        _applySnapshot(snapshot);
    }, CancellationToken.None);

    internal bool CanTogglePauseShortcut(string projectId, bool allowAutomaticResume = false) =>
        !IsBusy && ReadPauseShortcutIntent(projectId, allowAutomaticResume) is not null;

    internal Task TogglePauseShortcutAsync(string projectId, Func<bool> isCurrent, bool allowAutomaticResume = false)
    {
        if (IsBusy || !isCurrent() || ReadPauseShortcutIntent(projectId, allowAutomaticResume) is not { } intent)
            return Task.CompletedTask;

        return ExecuteSerializedAsync(async token =>
        {
            if (!isCurrent() || ReadPauseShortcutIntent(projectId, allowAutomaticResume) != intent) return;
            if (intent.Pause)
                await PauseCoreAsync(token, userRequest: true);
            else
                await DispatchPlayAsync(OpenVisionLanguageService.T(intent.Automatic ? "Shell.Status.AutomaticRunning" : "Shell.Status.ManualRunning"),
                    OpenVisionLanguageService.T(intent.Automatic ? "Shell.Status.Resumed" : "Shell.Status.ManualResumed"),
                    Volatile.Read(ref _operationGeneration), token);
        }, CancellationToken.None);
    }

    private (bool Pause, bool Automatic, string RunId, long Generation)? ReadPauseShortcutIntent(string projectId, bool allowAutomaticResume)
    {
        var snapshot = _engine.CurrentSnapshot;
        var state = _getState();
        if ((_engine as ISimulationRunRecordSource)?.ActiveRunId is not { } runId || snapshot.ProjectId != projectId
            || state.RuntimeDefinitionDirty || state.HasActiveFaults || snapshot.ResetRetrySequenceId is not null
            || state.AutomaticExternalInspectionWaiting
            || snapshot.Cameras.Any(camera => camera.State == VirtualCameraState.AwaitingExternalResult)
            || snapshot.SequenceDebug.PauseReason is SequenceDebugPauseReason.SequenceCompleted
                or SequenceDebugPauseReason.SequenceFaulted or SequenceDebugPauseReason.SequenceAborted)
            return null;

        if (snapshot.RunMode is SimulationRunMode.RealTime or SimulationRunMode.FastForward)
            return SimulationRunControlAdmissionPolicy.CanPause(state) ? (true, snapshot.AutomaticRun.IsActive, runId, snapshot.RuntimeGeneration) : null;

        if (allowAutomaticResume && snapshot.RunMode == SimulationRunMode.Paused
            && (snapshot.ControlOwner is SimulationControlOwner.Definition or SimulationControlOwner.EmbeddedSequence)
            && snapshot.AutomaticRun.IsActive
            && (snapshot.SequenceDebug.PauseReason is SequenceDebugPauseReason.User or SequenceDebugPauseReason.SemanticStep)
            && SimulationRunControlAdmissionPolicy.CanRun(state))
            return (false, true, runId, snapshot.RuntimeGeneration);

        // Only an accepted user pause of this manual run qualifies for the shortcut.
        return snapshot.RunMode == SimulationRunMode.Paused
            && snapshot.ControlOwner == SimulationControlOwner.Manual && state.IsRunMode
            && !snapshot.AutomaticRun.IsActive && snapshot.SequenceDebug.PauseReason == SequenceDebugPauseReason.User
            && _manualPauseReceipt == (projectId, snapshot.RuntimeGeneration, runId)
            && SimulationRunControlAdmissionPolicy.CanRun(state)
            ? (false, false, runId, snapshot.RuntimeGeneration) : null;
    }

    internal Task<bool> ResetForDesignModeAsync(CancellationToken cancellationToken = default,
        SimulationRuntimeIdentity? expectedRuntime = null, string? endFaultRetrySequenceId = null) =>
        IsBusy ? Task.FromResult(false) : ExecuteSerializedResultAsync(
            token => ResetForDesignModeCoreAsync(token, expectedRuntime, endFaultRetrySequenceId), cancellationToken);

    internal Task AbortSequenceAsync(CancellationToken cancellationToken = default, bool userStop = false) =>
        ExecuteSerializedAsync(token => AbortSequenceCoreAsync(token, userStop), cancellationToken);

    internal Task RetrySequenceAsync(CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(RetrySequenceCoreAsync, cancellationToken);

    internal Task StepAsync(CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(StepCoreAsync, cancellationToken);

    internal Task ResetAsync(CancellationToken cancellationToken = default,
        Action<SimulationCommandResult, SimulationSnapshot, SimulationSnapshot>? explicitResetAccepted = null) =>
        ExecuteSerializedAsync(token => ResetCoreAsync(token, explicitResetAccepted), cancellationToken);

    internal Task CycleStartAsync(CancellationToken cancellationToken = default) =>
        ExecuteSerializedAsync(CycleStartCoreAsync, cancellationToken);

    private async Task RunCoreAsync(CancellationToken cancellationToken, SimulationRunRequest request)
    {
        if (request.ResetRecovery is { } recovery && !IsReadyToReplaceRetry(recovery)) return;
        var stateAtRequest = _getState();
        bool ordinaryStart = request.PrepareExternalInspection is null && !request.UseLocalExternalResponder;
        if (stateAtRequest.RequiresLineStartQualification && !stateAtRequest.AutomaticRunActive
            && (!ordinaryStart || request.PrepareRuntimeDefinition is not null || request.NgSample))
        {
            _setStatus(OpenVisionLanguageService.T("Shell.Status.LineQualificationUnavailable"));
            return;
        }

        var authoredStart = ordinaryStart && SimulationRunControlAdmissionPolicy.IsNewAutomaticStart(stateAtRequest)
            ? request.AuthoredAutomaticStart ?? stateAtRequest.AuthoredAutomaticStart : null;
        if (!AdmitAuthoredStart(stateAtRequest)) return;

        bool AdmitAuthoredStart(SimulationRunControlState state)
        {
            if (!ordinaryStart) return true;
            var current = SimulationRunControlAdmissionPolicy.IsNewAutomaticStart(state) ? state.AuthoredAutomaticStart : null;
            if (authoredStart != current)
            {
                _setStatus(current?.Rejection ?? $"{OpenVisionLanguageService.T("Shell.Run.BlockingTitle")} · "
                    + OpenVisionLanguageService.T("Integration.ExternalSetup"));
                return false;
            }
            if (current?.Rejection is not { } rejection) return true;
            _setStatus(rejection);
            _log("Vision", rejection);
            return false;
        }

        if (!await (request.PrepareRuntimeDefinition ?? _ensureRuntimeDefinitionApplied)())
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        if (cancellationToken.IsCancellationRequested || !AdmitAuthoredStart(_getState())) return;
        SimulationRuntimeIdentity? resetRuntime = null;
        // 알람 정지 · 재시도 대기에서 새 실행을 누르면 그 실행을 끝내는 정리(초기화 + 재시도 대기 해제)를 먼저 하고 처음부터 시작한다.
        // 튜토리얼의 재시도 대기 교체 실행(ResetRecovery)과 예전 연속 실행 경로(Continuous)는 그대로 둔다.
        if (request.ResetRecovery is null && request.Quantity != SimulationRunQuantity.Continuous
            && SimulationRunControlAdmissionPolicy.CanEndAlarmStop(_getState())
            && !await EndAlarmStopCoreAsync(cancellationToken, operationGeneration))
        {
            return;
        }

        // 1사이클 · 설정대로 실행은 직전 실행이 끝난 상태면 초기화한 뒤 시작한다. 연속 실행은 해당하지 않는다.
        if (request.ResetRecovery is null && request.Quantity != SimulationRunQuantity.Continuous
            && _getState() is { } resetState
            && SimulationRunControlAdmissionPolicy.CanResetAndRun(resetState, request.AllowStoppedRestart && IsUserStoppedRun(resetState)))
        {
            var before = _engine.CurrentSnapshot;
            var reset = await ResetCoreAsync(cancellationToken,
                expectedRuntime: new(before.ProjectId, before.RuntimeGeneration));
            if (reset is null || !IsOperationCurrent(operationGeneration) || cancellationToken.IsCancellationRequested
                || reset.RuntimeGeneration != before.RuntimeGeneration + 1 || reset.TickIndex != 0
                || !string.Equals(reset.ProjectId, before.ProjectId, StringComparison.Ordinal)
                || !ReferenceEquals(reset, _engine.CurrentSnapshot))
            {
                return;
            }

            // The dispatcher can deliver the reset snapshot after this command continuation.
            _applySnapshot(reset);
            resetRuntime = new(reset.ProjectId, reset.RuntimeGeneration);
        }

        if (!IsOperationCurrent(operationGeneration)
            || (request.ResetRecovery is { } pending ? !IsReadyToReplaceRetry(pending) : !SimulationRunControlAdmissionPolicy.CanRun(_getState())))
        {
            return;
        }

        var state = _getState();
        if (!AdmitAuthoredStart(state)) return;
        bool requiresQualification = stateAtRequest.RequiresLineStartQualification || state.RequiresLineStartQualification;
        if (requiresQualification && !state.AutomaticRunActive
            && (!state.HasAutomaticRun || stateAtRequest.RequiresLineStartQualification != state.RequiresLineStartQualification
                || _qualifyAutomaticStart is null))
        {
            _setStatus(OpenVisionLanguageService.T("Shell.Status.LineQualificationUnavailable"));
            return;
        }

        if (state.IsRunMode && state.ControlOwner == SimulationControlOwner.Manual)
        {
            await DispatchPlayAsync(OpenVisionLanguageService.T("Shell.Status.ManualRunning"), OpenVisionLanguageService.T("Shell.Status.ManualResumed"), operationGeneration, cancellationToken);
            return;
        }

        if (state.HasAutomaticRun)
        {
            var preparingSnapshot = _engine.CurrentSnapshot;
            SimulationRuntimeIdentity? authoredRuntime = authoredStart is not null
                ? new(preparingSnapshot.ProjectId, preparingSnapshot.RuntimeGeneration) : null;
            bool useExternalInspection = !request.UseLocalExternalResponder && (authoredStart is not null
                || request.PrepareExternalInspection is not null || state.AutomaticExternalInspectionEnabled);
            if (useExternalInspection && !state.AutomaticRunActive)
            {
                var prepare = request.PrepareExternalInspection ?? _prepareAutomaticExternalInspection;
                if (prepare is null || !await prepare(cancellationToken))
                {
                    _setStatus(OpenVisionLanguageService.T("Shell.Status.ExternalInspectionNotPrepared"));
                    return;
                }

                state = _getState();
                if (!IsOperationCurrent(operationGeneration) || !AdmitAuthoredStart(state)
                    || !SimulationRunControlAdmissionPolicy.CanRun(state))
                {
                    return;
                }
            }

            if (state.AutomaticRunActive)
            {
                await DispatchPlayAsync(
                    OpenVisionLanguageService.T("Shell.Status.AutomaticRunning"),
                    OpenVisionLanguageService.T("Shell.Status.Resumed"),
                    operationGeneration,
                    cancellationToken);
                return;
            }

            // 세션 강제값을 자동 실행 시작 직전에 엔진에 보낸다. 실패해도 실행 시작은 막지 않는다.
            if (request.BeforeAutomaticStart is { } beforeStart)
            {
                try
                {
                    await beforeStart(cancellationToken);
                }
                catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
                {
                    _log("Simulation", $"Session force apply failed: {exception.Message}");
                    if (request.ResetRecovery is not null) return;
                }
            }

            if (!IsOperationCurrent(operationGeneration) || cancellationToken.IsCancellationRequested
                || !AdmitAuthoredStart(_getState())
                || (request.ResetRecovery is { } afterPreparation && !IsReadyToReplaceRetry(afterPreparation))) return;
            var latest = _engine.CurrentSnapshot;
            if (authoredRuntime is { } expected && (latest.ProjectId != expected.ProjectId || latest.RuntimeGeneration != expected.RuntimeGeneration)) return;
            var automaticCommand = new StartAutomaticRunCommand(
                waitForExternalResult: useExternalInspection,
                feedCountOverride: request.FeedCount ?? (request.Quantity == SimulationRunQuantity.OneCycle ? 1 : null),
                repeatOverride: request.Quantity switch
                {
                    SimulationRunQuantity.Continuous => null,
                    SimulationRunQuantity.UntilStopped => true,
                    _ => false
                },
                ngSampleOverride: request.NgSample,
                ngSampleCameraId: request.NgCameraId,
                captureCondition: request.CaptureCondition,
                // 실시간으로 전환하지 않고 일시정지 상태로 시작한다. 엔진 루프가 틱을 돌리기 전에 첫 스텝 명령이 들어간다.
                beginRealTime: !request.StartPausedForStep)
            {
                ExpectedRuntime = request.ResetRecovery?.Runtime ?? authoredRuntime ?? resetRuntime
                    ?? (requiresQualification ? new SimulationRuntimeIdentity(latest.ProjectId, latest.RuntimeGeneration) : null),
                ReplaceResetRetrySequenceId = request.ResetRecovery?.SequenceId,
                ExecutionOptions = request.ExecutionOptions
            };
            var records = _engine as ISimulationRunRecordSource;
            var priorRun = records?.LastTerminalRun?.RunId;
            Task<SimulationCommandResult> Submit(CancellationToken token)
            {
                if (requiresQualification && (!IsOperationCurrent(operationGeneration)
                    || !AdmitAuthoredStart(_getState())
                    || !SimulationRunControlAdmissionPolicy.IsNewAutomaticStart(_getState())
                    || (request.ResetRecovery is { } retry && !IsReadyToReplaceRetry(retry))))
                {
                    throw new InvalidOperationException("Automatic start changed during qualification.");
                }

                return _engine.EnqueueCommandAsync(automaticCommand, token);
            }

            var automaticResult = requiresQualification
                ? await _qualifyAutomaticStart!(Submit, cancellationToken)
                : await Submit(cancellationToken);
            if (automaticResult is null) return;
            if (!IsOperationCurrent(operationGeneration))
            {
                return;
            }

            if (!automaticResult.IsAccepted)
            {
                _log(
                    "Simulation",
                    $"Automatic run rejected · {automaticResult.ErrorCode}: {automaticResult.Detail}");
                return;
            }

            var startedSnapshot = _engine.CurrentSnapshot;
            var runId = records?.ActiveRunId ?? (records?.LastTerminalRun is { } terminal && terminal.RunId != priorRun
                && terminal.RuntimeGeneration == startedSnapshot.RuntimeGeneration ? terminal.RunId : null);
            _automaticRunReceipt = runId is null ? null : (startedSnapshot.ProjectId, startedSnapshot.RuntimeGeneration, runId);
            var monitorCts = request.Quantity != SimulationRunQuantity.Continuous ? new CancellationTokenSource() : null;
            Interlocked.Exchange(ref _monitorCts, monitorCts)?.Cancel();
            _setDesignMode(false);
            _setRunning(!request.StartPausedForStep);
            _setStatus(OpenVisionLanguageService.T(request.StartPausedForStep ? "Shell.Status.Paused" : "Shell.Status.AutomaticRunning"));
            request.Started?.Invoke();
            _log("Simulation", $"Simulation ON requested · {ShortCommandId(automaticCommand)}");
            if (monitorCts is not null)
            {
                _ = MonitorAutomaticRunAsync(request, SynchronizationContext.Current, operationGeneration,
                    new SimulationRuntimeIdentity(startedSnapshot.ProjectId, startedSnapshot.RuntimeGeneration), monitorCts.Token);
            }

            if (request.StartPausedForStep)
            {
                _log("Simulation", "Started by one-step advance — paused.");
                var running = _engine.CurrentSnapshot.Sequences.FirstOrDefault(sequence => sequence.Status == SequenceExecutionStatus.Running);
                if (running is not null)
                {
                    var stepResult = await _engine.EnqueueCommandAsync(new StepSequenceCommand(running.SequenceId), cancellationToken);
                    if (!stepResult.IsAccepted && IsOperationCurrent(operationGeneration))
                    {
                        _log("Simulation", $"Step rejected · {stepResult.ErrorCode}: {stepResult.Detail}");
                    }
                }
            }

            return;
        }

        if (!await EnsureActiveSequenceStartedAsync(
                operationGeneration,
                cancellationToken))
        {
            return;
        }

        if (state.HasEmbeddedSequence)
        {
            _setDesignMode(false);
        }

        await DispatchPlayAsync(
            OpenVisionLanguageService.T("Shell.Status.Running"),
            OpenVisionLanguageService.T("Shell.Status.RunRequested"),
            operationGeneration,
            cancellationToken);
    }

    private bool IsReadyToReplaceRetry(SimulationResetRecoveryRequest recovery) =>
        recovery.IsCurrent() && SimulationRunControlAdmissionPolicy.CanStartNewCycleAfterReset(_getState(), recovery.SequenceId)
        && _engine.CurrentSnapshot.ProjectId == recovery.Runtime.ProjectId
        && _engine.CurrentSnapshot.RuntimeGeneration == recovery.Runtime.RuntimeGeneration;

    private async Task DispatchPlayAsync(
        string acceptedStatus,
        string acceptedLogPrefix,
        int operationGeneration,
        CancellationToken cancellationToken)
    {
        var command = new PlayCommand();
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        if (!result.IsAccepted)
        {
            _log("Simulation", $"Run rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        _manualPauseReceipt = null;
        _setDesignMode(false);
        _setRunning(true);
        _setStatus(acceptedStatus);
        _log("Simulation", $"{acceptedLogPrefix} · {ShortCommandId(command)}");
    }

    private async Task PauseCoreAsync(CancellationToken cancellationToken, bool userRequest, bool runCompletion = false)
    {
        if (!SimulationRunControlAdmissionPolicy.CanPause(_getState()))
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var beforePause = _engine.CurrentSnapshot;
        var manualRun = userRequest && !runCompletion && beforePause.ControlOwner == SimulationControlOwner.Manual
            ? (_engine as ISimulationRunRecordSource)?.ActiveRunId : null;
        var command = new PauseCommand { IsUserRequest = userRequest, IsRunCompletion = runCompletion };
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        if (!result.IsAccepted)
        {
            _log("Simulation", $"Pause rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        _manualPauseReceipt = manualRun is null ? null
            : (beforePause.ProjectId, beforePause.RuntimeGeneration, manualRun);
        _setRunning(false);
        _setStatus(OpenVisionLanguageService.T("Shell.Status.Paused"));
        _log("Simulation", $"Pause requested · {ShortCommandId(command)}");
    }

    private async Task<bool> ResetForDesignModeCoreAsync(CancellationToken cancellationToken,
        SimulationRuntimeIdentity? expectedRuntime, string? endFaultRetrySequenceId)
    {
        var state = _getState();
        if (!state.IsRunMode)
        {
            return endFaultRetrySequenceId is null;
        }

        if (state.IsApplyingProject || state.IsValidationBusy)
        {
            _log("Simulation", "Design mode reset rejected by the current run-control state.");
            return false;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var command = new ResetCommand { ExpectedRuntime = expectedRuntime, EndFaultRetryForEditingSequenceId = endFaultRetrySequenceId };
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return false;
        }

        if (!result.IsAccepted)
        {
            _log("Simulation", $"Design mode reset rejected · {result.ErrorCode}: {result.Detail}");
            return false;
        }

        Interlocked.Exchange(ref _monitorCts, null)?.Cancel();
        _setRunning(false);
        _cancelVisionCapture();
        _applySnapshot(_engine.CurrentSnapshot);
        _setStatus(OpenVisionLanguageService.T("Shell.Status.EndedForDesign"));
        _log("Simulation", $"Design mode reset requested · {ShortCommandId(command)}");
        return true;
    }

    private async Task AbortSequenceCoreAsync(CancellationToken cancellationToken, bool userStop)
    {
        var state = _getState();
        if (!SimulationRunControlAdmissionPolicy.CanAbortSequence(state))
        {
            return;
        }

        var sequenceId = state.ActiveSequenceId;
        if (sequenceId is null)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var before = _engine.CurrentSnapshot;
        var command = new AbortSequenceCommand(sequenceId);
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        if (!result.IsAccepted)
        {
            _setStatus(OpenVisionLanguageService.T(
                "Shell.SequenceAbortRejectedStatus",
                "시퀀스 중단이 거부되었습니다.",
                "Sequence abort was rejected."));
            _log("Sequence", $"Abort rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        var stopped = _engine.CurrentSnapshot;
        _userStoppedRun = userStop && state.AutomaticRunActive && !state.HasActiveFaults
            && MachineModules.Current.Get<IConditionsShellModule>()?.HasFaults(before) != true && MachineModules.Current.Get<IConditionsShellModule>()?.HasFaults(stopped) != true
            && before.ProjectId == stopped.ProjectId && before.RuntimeGeneration == stopped.RuntimeGeneration
            ? (new SimulationRuntimeIdentity(stopped.ProjectId, stopped.RuntimeGeneration), sequenceId) : null;
        Interlocked.Exchange(ref _monitorCts, null)?.Cancel();
        _setRunning(false);
        _applySnapshot(stopped);
        _setStatus(OpenVisionLanguageService.T(
            "Shell.SequenceAbortedStatus",
            "시퀀스가 중단되었습니다. Reset 후 다시 시작할 수 있습니다.",
            "The sequence was aborted. Reset is required before starting again."));
        _log("Sequence", $"Abort applied · {ShortCommandId(command)}");
    }

    private async Task RetrySequenceCoreAsync(CancellationToken cancellationToken)
    {
        var state = _getState();
        if (!SimulationRunControlAdmissionPolicy.CanRetrySequence(state))
        {
            return;
        }

        if (state.RequiresLineStartQualification)
        {
            _setStatus(OpenVisionLanguageService.T("Shell.Status.LineQualificationHeld"));
            return;
        }

        var sequenceId = state.ResetRetrySequenceId ?? state.ActiveSequenceId;
        if (sequenceId is null)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var command = new RetrySequenceCommand(sequenceId);
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        if (!result.IsAccepted)
        {
            _setStatus(OpenVisionLanguageService.T(
                "Shell.SequenceRetryRejectedStatus",
                "시퀀스 재시도가 거부되었습니다.",
                "Sequence retry was rejected."));
            _log("Sequence", $"Retry rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        _applySnapshot(_engine.CurrentSnapshot);
        _setStatus(OpenVisionLanguageService.T(
            "Shell.SequenceRetriedStatus",
            "시퀀스를 재시도했습니다. 자동 반복은 중지된 상태입니다.",
            "The sequence was retried from its entry step. Automatic continuation remains stopped."));
        _log("Sequence", $"Retry applied · {ShortCommandId(command)}");
    }

    private async Task StepCoreAsync(CancellationToken cancellationToken)
    {
        var state = _getState();
        if (!SimulationRunControlAdmissionPolicy.CanStep(state))
        {
            return;
        }

        if (state.ControlOwner != SimulationControlOwner.Manual
            && state.HasAutomaticRun
            && !state.AutomaticRunActive)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        if (state.ControlOwner != SimulationControlOwner.Manual
            && !state.HasAutomaticRun
            && !await EnsureActiveSequenceStartedAsync(
                operationGeneration,
                cancellationToken))
        {
            return;
        }

        var command = new StepCommand();
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        if (!result.IsAccepted)
        {
            _log("Simulation", $"Step rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        _log(
            "Simulation",
            $"Single {_simulationFixedStep.TotalMilliseconds:G0} ms tick applied · {ShortCommandId(command)}");
    }

    private async Task<SimulationSnapshot?> ResetCoreAsync(CancellationToken cancellationToken,
        Action<SimulationCommandResult, SimulationSnapshot, SimulationSnapshot>? explicitResetAccepted = null,
        SimulationRuntimeIdentity? expectedRuntime = null)
    {
        var state = _getState();
        if (!SimulationRunControlAdmissionPolicy.CanReset(state))
        {
            return null;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var before = _engine.CurrentSnapshot;
        var command = new ResetCommand { ExpectedRuntime = expectedRuntime };
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration) || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (!result.IsAccepted)
        {
            _log("Simulation", $"Reset rejected · {result.ErrorCode}: {result.Detail}");
            return null;
        }

        var resetSnapshot = result.CommandId == command.CommandId ? _engine.CurrentSnapshot : null;
        Interlocked.Exchange(ref _monitorCts, null)?.Cancel();
        _setRunning(false);
        _cancelVisionCapture();
        _setStatus(OpenVisionLanguageService.T("Shell.Status.Reset"));
        if (explicitResetAccepted is not null && resetSnapshot is not null
            && IsOperationCurrent(operationGeneration) && !cancellationToken.IsCancellationRequested
            && ReferenceEquals(resetSnapshot, _engine.CurrentSnapshot))
        {
            _applySnapshot(resetSnapshot);
            explicitResetAccepted(result, before, resetSnapshot);
        }
        _log("Simulation", $"Reset applied · {ShortCommandId(command)}");
        return resetSnapshot;
    }

    // 알람 정지한 실행을 끝낸다. 엔진 초기화 뒤 알람 시퀀스는 재시도 대기로 남으므로, 재시도 대기가 있으면 그것을 끝내는 초기화를 한 번 더 보낸다.
    // 두 번째 초기화는 엔진이 이상 조건 · 강제 신호가 남았거나 시퀀스가 준비 상태가 아니면 거부한다. 그때는 재시도 대기로 두고 false를 돌려준다.
    private async Task<bool> EndAlarmStopCoreAsync(CancellationToken cancellationToken, int operationGeneration)
    {
        var before = _engine.CurrentSnapshot;
        if (before.ResetRetrySequenceId is null)
        {
            var reset = new ResetCommand { ExpectedRuntime = new(before.ProjectId, before.RuntimeGeneration) };
            var result = await _engine.EnqueueCommandAsync(reset, cancellationToken);
            if (!IsOperationCurrent(operationGeneration) || cancellationToken.IsCancellationRequested) return false;
            if (!result.IsAccepted)
            {
                _log("Simulation", $"Alarm stop reset rejected · {result.ErrorCode}: {result.Detail}");
                return false;
            }
        }

        if (_engine.CurrentSnapshot is { ResetRetrySequenceId: { } retryId } pending)
        {
            var end = new ResetCommand
            {
                ExpectedRuntime = new(pending.ProjectId, pending.RuntimeGeneration),
                EndFaultRetryForEditingSequenceId = retryId
            };
            var result = await _engine.EnqueueCommandAsync(end, cancellationToken);
            if (!IsOperationCurrent(operationGeneration) || cancellationToken.IsCancellationRequested) return false;
            if (!result.IsAccepted) _log("Simulation", $"Alarm stop retry end rejected · {result.ErrorCode}: {result.Detail}");
        }

        Interlocked.Exchange(ref _monitorCts, null)?.Cancel();
        _setRunning(false);
        _cancelVisionCapture();
        var after = _engine.CurrentSnapshot;
        _applySnapshot(after);
        _log("Simulation", "Alarm stop ended by reset");
        return after.ResetRetrySequenceId is null;
    }

    private async Task CycleStartCoreAsync(CancellationToken cancellationToken)
    {
        if (!SimulationRunControlAdmissionPolicy.CanCycleStart(_getState()))
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var command = new SetVirtualInputCommand("di.cycle-start", true);
        var result = await _engine.EnqueueCommandAsync(command, cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        if (!result.IsAccepted)
        {
            _log("I/O", $"Cycle Start rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        _setStatus(OpenVisionLanguageService.T("Shell.Status.CycleStartSent"));
        _log("I/O", $"Cycle Start input requested · {ShortCommandId(command)}");
    }

    private async Task<bool> EnsureActiveSequenceStartedAsync(
        int operationGeneration,
        CancellationToken cancellationToken)
    {
        var state = _getState();
        if (!state.HasEmbeddedSequence)
        {
            return true;
        }

        var sequence = state.ActiveSequenceStatus;
        if (state.ActiveSequenceId is null || sequence is null)
        {
            _log("Sequence", "Active sequence is not available in the runtime snapshot.");
            return false;
        }

        if (sequence == SequenceExecutionStatus.Running)
        {
            return true;
        }

        if (sequence != SequenceExecutionStatus.Ready)
        {
            _log("Sequence", $"Sequence cannot start from {sequence}.");
            return false;
        }

        if (state.RequiresLineStartQualification)
        {
            _setStatus(OpenVisionLanguageService.T("Shell.Status.LineQualificationUnavailable"));
            return false;
        }

        var result = await _engine.EnqueueCommandAsync(
            new StartSequenceCommand(state.ActiveSequenceId),
            cancellationToken);
        if (!IsOperationCurrent(operationGeneration))
        {
            return false;
        }

        if (result.IsAccepted)
        {
            return true;
        }

        _log("Sequence", $"Start rejected · {result.ErrorCode}: {result.Detail}");
        return false;
    }

    private async Task ExecuteSerializedAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        var operationGeneration = BeginOperation();
        try
        {
            await _executionGate.WaitAsync(cancellationToken);
            try
            {
                if (!IsOperationCurrent(operationGeneration))
                {
                    return;
                }

                SetBusy(true);
                await operation(cancellationToken);
            }
            finally
            {
                try
                {
                    SetBusy(false);
                }
                finally
                {
                    _executionGate.Release();
                }
            }
        }
        finally
        {
            EndOperation();
        }
    }

    private bool IsOperationCurrent(int operationGeneration)
    {
        lock (_lifecycleGate)
        {
            return !_disposeRequested
                && operationGeneration == _operationGeneration;
        }
    }

    private async Task<bool> ExecuteSerializedResultAsync(
        Func<CancellationToken, Task<bool>> operation,
        CancellationToken cancellationToken)
    {
        var operationGeneration = BeginOperation();
        try
        {
            await _executionGate.WaitAsync(cancellationToken);
            try
            {
                if (!IsOperationCurrent(operationGeneration))
                {
                    return false;
                }

                SetBusy(true);
                return await operation(cancellationToken);
            }
            finally
            {
                try
                {
                    SetBusy(false);
                }
                finally
                {
                    _executionGate.Release();
                }
            }
        }
        finally
        {
            EndOperation();
        }
    }

    internal void InvalidatePendingExecution()
    {
        lock (_lifecycleGate)
        {
            if (!_disposeRequested)
            {
                Interlocked.Increment(ref _operationGeneration);
            }
        }
    }

    private int BeginOperation()
    {
        lock (_lifecycleGate)
        {
            if (_disposeRequested)
            {
                throw new ObjectDisposedException(nameof(SimulationRunControlWorkflow));
            }

            _activeOperations++;
            return _operationGeneration;
        }
    }

    private void EndOperation()
    {
        var disposeGate = false;
        var operationsIdle = false;
        lock (_lifecycleGate)
        {
            _activeOperations--;
            if (_disposeRequested && _activeOperations == 0 && !_executionGateDisposed)
            {
                _executionGateDisposed = true;
                disposeGate = true;
            }

            operationsIdle = _disposeRequested && _activeOperations == 0;
        }

        if (operationsIdle)
        {
            _operationsIdle.TrySetResult(true);
        }

        if (disposeGate)
        {
            _executionGate.Dispose();
        }
    }

    private void SetBusy(bool value)
    {
        var next = value ? 1 : 0;
        if (Interlocked.Exchange(ref _isBusy, next) != next)
        {
            _notifyCommandsChanged();
        }
    }

    private static string ShortCommandId(SimulationCommand command) =>
        $"CMD-{command.CommandId[..8].ToUpperInvariant()}";

    public void Dispose()
    {
        var disposeGate = false;
        lock (_lifecycleGate)
        {
            if (_disposeRequested)
            {
                return;
            }

            _disposeRequested = true;
            Interlocked.Increment(ref _operationGeneration);
            if (_activeOperations == 0)
            {
                _executionGateDisposed = true;
                disposeGate = true;
                _operationsIdle.TrySetResult(true);
            }
        }

        if (disposeGate)
        {
            _executionGate.Dispose();
        }
    }
}
