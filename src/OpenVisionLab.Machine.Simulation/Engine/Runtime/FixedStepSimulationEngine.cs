using System.Collections.Immutable;
using System.Globalization;
using System.Threading.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Analysis;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Events;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Scenarios;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Engine.Features;

namespace OpenVisionLab.Machine.Simulation.Engine;

public sealed partial class FixedStepSimulationEngine : ISimulationEngine, ISimulationEventJournalSource, ISimulationRunRecordSource
{
    private readonly SimulationSettings _settings;
    private readonly Channel<SimulationCommand> _commandChannel;
    private readonly SimulationEventPublisher _eventPublisher;
    private readonly LatestSnapshotStore _snapshotStore;
    private readonly SimulationEngineLifecycle _lifecycle;
    private readonly SimulationPhysicalRuntimeTick _physicalRuntimeTick;
    private readonly IHardwareLineScanRuntime? _hardwareLineScan;
    private readonly SimulationRuntimeState _runtimeState;
    private readonly DeterministicSimulationCommandTraceStore _commandTraceStore;
    private readonly SimulationManualControlCommandHandler _manualControlCommandHandler = new();
    // 조건 실행 처리기(C4): 실행 조건 모듈이 만든다. 없으면(공개판) null이고 시작 · 정지 명령을 거절하므로 예약 처리기도 불리지 않는다.
    private readonly ConditionScenarioHandlers? _conditionScenarioHandlers = ExecutionConditionProviders.Factory?.CreateConditionScenarioHandlers();
    private readonly SimulationAutomaticRunCommandHandler _automaticRunCommandHandler = new();
    private readonly SimulationAutomaticRunCycleHandler _automaticRunCycleHandler = new();
    private readonly SimulationSequenceCommandHandler _sequenceCommandHandler = new();
    private readonly SimulationRunControlCommandHandler _runControlCommandHandler = new();
    private readonly SimulationRunRecorder _runRecorder;
    private (RunCylinderStopRecord Record, PneumaticCylinderRuntimeConfiguration Cylinder, string? RunId)? _cylinderStop;
    private readonly ISimulationTimingTraceRecorder? _timingTrace = RunHistoryProviders.Current?.CreateTrace();
    private string? _timingTraceRunId;
    private SimulationTimingTrace? _lastTimingTrace;
    private readonly Action<SimulationEngineFaultPoint>? _faultInjector;
    private SimulationCommand? _currentCommand;
    private string? _operationContext;
    private SequenceCaptureContext? _sequenceCapture;
    private SimulationRuntimeConfiguration? _executionConditionConfiguration;
    private IExecutionConditionPort? _executionConditions;
    private ICameraExecutionConditionPort? _cameraExecutionConditions;
    private long _executionConditionTick;
    private TimeSpan _executionConditionTime;
    private (string ProjectSchema, IReadOnlyList<OwnedHeightInspectionRoute> Routes)? _ownedHeightInspection;
    private bool _disposed;
    private readonly SimulationFeaturePipeline _features;

    private SimulationClock Clock => _runtimeState.Clock;
    private List<ServoAxisComponent> Axes => _runtimeState.Axes;
    private List<DeterministicVirtualCamera> Cameras => _runtimeState.Cameras;
    private SimulationSequenceRuntime SequenceRuntime => _runtimeState.SequenceRuntime;
    private IConditionScenarioState ConditionScenarioRuntime => _runtimeState.ConditionScenarioRuntime;
    private SimulationAutomaticRunRuntime AutomaticRunRuntime => _runtimeState.AutomaticRunRuntime;
    private IFaultRuntimePort FaultRuntime => _runtimeState.FaultRuntime;
    private DeterministicSignalHub SignalHub => _runtimeState.SignalHub;
    private DeterministicMachineLayout? MachineLayout => _runtimeState.MachineLayout;
    private IPickPlaceRuntime? PickPlaceWorkpiece => _runtimeState.PickPlaceWorkpiece;
    private double _timeScale
    {
        get => _runtimeState.TimeScale;
        set => _runtimeState.TimeScale = value;
    }
    private SimulationRunMode _runMode
    {
        get => _runtimeState.RunMode;
        set => _runtimeState.RunMode = value;
    }
    private SimulationControlOwner _controlOwner
    {
        get => _runtimeState.ControlOwner;
        set => _runtimeState.ControlOwner = value;
    }
    private string? _activeSequenceId
    {
        get => _runtimeState.ActiveSequenceId;
        set => _runtimeState.ActiveSequenceId = value;
    }
    private int _pendingSteps
    {
        get => _runtimeState.PendingSteps;
        set => _runtimeState.PendingSteps = value;
    }
    private long TickIndex => _runtimeState.TickIndex;
    private long CommandBoundaryTick => _runtimeState.CommandBoundaryTick;
    private TimeSpan CommandBoundaryTime => _runtimeState.CommandBoundaryTime;
    private string? ProjectId => _runtimeState.ProjectId;
    private long RuntimeGeneration => _runtimeState.RuntimeGeneration;

    public FixedStepSimulationEngine(SimulationSettings settings)
        : this(settings, null)
    {
    }

    internal FixedStepSimulationEngine(
        SimulationSettings settings,
        Action<SimulationEngineFaultPoint>? faultInjector,
        Action<SimulationCommand>? commandAdmissionObserver = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _faultInjector = faultInjector;
        if (settings.FixedStep <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "FixedStep must be positive.");
        }
        if (!double.IsFinite(settings.TimeScale) || settings.TimeScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "TimeScale must be finite and positive.");
        }
        if (settings.CommandQueueCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "CommandQueueCapacity must be positive.");
        }
        if (settings.EventBufferCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "EventBufferCapacity must be positive.");
        }
        if (settings.CommandTraceEntryCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings),
                "CommandTraceEntryCapacity must be positive.");
        }
        if (settings.AutomaticExternalInspectionWallTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings),
                "AutomaticExternalInspectionWallTimeout must be positive.");
        }
        if (settings.CanonicalEventJournalCapacity is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings),
                "CanonicalEventJournalCapacity must be positive when configured.");
        }

        _commandTraceStore = new(settings.CommandTraceEntryCapacity);
        _runtimeState = new SimulationRuntimeState(settings.FixedStep, settings.TimeScale);
        _runRecorder = new();
        _commandChannel = Channel.CreateBounded<SimulationCommand>(
            new BoundedChannelOptions(settings.CommandQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
        _eventPublisher = new SimulationEventPublisher(
            settings.EventBufferCapacity,
            settings.CanonicalEventJournalCapacity ?? settings.EventBufferCapacity);
        _snapshotStore = new LatestSnapshotStore(CreateSnapshot());
        _hardwareLineScan = AcquisitionRuntime.Provider?.CreateLineScan(() => _sequenceCapture, CreateSnapshot, EmitPhysicalRuntimeEvent,
            (unit, product) => MachineLayout?.IsUnitProductSlipping(unit, product) == true);
        _physicalRuntimeTick = new SimulationPhysicalRuntimeTick(EmitPhysicalRuntimeEvent, _runRecorder.RecordCapture, _hardwareLineScan,
            (code, camera, tick, time) =>
            {
                if (_runRecorder.ActiveRunId is not null)
                    _runRecorder.RecordCaptureScene(code, camera, tick, time, CreateSnapshot());
            });
        _lifecycle = new SimulationEngineLifecycle(
            _commandChannel,
            _eventPublisher,
            _snapshotStore,
            (outcome, exception) => CreateTerminationResult(
                outcome,
                exception,
                _currentCommand?.CommandId,
                _operationContext),
            () => CurrentSnapshot,
            commandAdmissionObserver);
        _features = new SimulationFeaturePipeline(CreateBuiltInFeatures()
            .Concat(SimulationFeatures.Factories.Select(factory => factory.Create(new FeatureHost(this)))));
    }

    public SimulationSnapshot CurrentSnapshot => _snapshotStore.Current;

    // Only the isolated trial queries this between completed single steps, with no other command producer.
    internal bool IsOnPausedBelt(string unit, string instance, string conveyor) =>
        CurrentSnapshot.RunMode == SimulationRunMode.Paused && MachineLayout?.IsOnNamedFeedBelt(unit, instance, conveyor) == true;

    public TimeSpan FixedStep => _settings.FixedStep;
    public ChannelReader<SimulationSnapshot> SnapshotReader => _snapshotStore.Reader;
    public ChannelReader<SimulationEvent> EventReader => _eventPublisher.Reader;
    public ChannelReader<MachineRunRecord> RunRecordReader => _runRecorder.Reader;

    /// <summary>Enables optional reset observations for future archived cylinder stops.</summary>
    public Func<RunCylinderStopRecord, Task<CylinderStopSignals?>?> ObserveCylinderResets() => _runRecorder.ObserveCylinderResets();
    public string? ActiveRunId => _runRecorder.ActiveRunId;
    public ActiveRunCaptureSnapshot? ActiveCaptures => _runRecorder.ActiveCaptures;

    public bool TrySetLiveCaptureMailbox(LiveCaptureMailbox? mailbox) => _runRecorder.TrySetLiveCaptureMailbox(mailbox);
    public SimulationRunTerminal? LastTerminalRun => _runRecorder.LastTerminalRun;
    public SimulationTimingTrace? LastTimingTrace => Volatile.Read(ref _lastTimingTrace);
    // 실행 중에만 값이 있다(끝나면 LastTimingTrace가 이어받는다). UI 스레드에서 불러도 되도록 기록기가 잠금을 쓴다.
    public SimulationTimingTrace? LiveTimingTrace => Volatile.Read(ref _timingTraceRunId) is null ? null : _timingTrace?.ToTrace();
    public SimulationEventJournalSnapshot EventJournal => _eventPublisher.JournalSnapshot;
    public Task<SimulationEngineTerminationResult> Termination => _lifecycle.Termination;

    public IAsyncEnumerable<SimulationEvent> ReadCanonicalEventsAsync(
        CancellationToken cancellationToken = default) =>
        _eventPublisher.ReadJournalAsync(cancellationToken);

    public ImmutableArray<DeterministicSimulationCommandTraceEntry> CommandTrace => _commandTraceStore.Snapshot();

    public int CommandTraceCount => _commandTraceStore.Count;

    public int CommandTraceCapacity => _commandTraceStore.Capacity;

    public bool CommandTraceIsComplete => _commandTraceStore.IsComplete;

    public long CommandTraceDroppedEntryCount => _commandTraceStore.DroppedEntryCount;

    public DeterministicSimulationCommandTracePackage CreateCommandTracePackage()
    {
        if (!CommandTraceIsComplete)
        {
            throw new InvalidOperationException(
                $"The command trace is incomplete; {CommandTraceDroppedEntryCount} entries were dropped.");
        }

        return _commandTraceStore.CreatePackage(FixedStep);
    }

    public void ClearCommandTrace()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _commandTraceStore.Clear();
    }

    public void AddAxis(ServoAxisComponent axis)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(axis);
        if (_lifecycle.HasStarted)
        {
            throw new InvalidOperationException("Axes cannot be added directly after the engine starts.");
        }

        _runtimeState.AddAxis(axis);
        _snapshotStore.SetCurrent(CreateSnapshot());
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _lifecycle.StartAsync(RunLoop, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        _lifecycle.StopAsync(cancellationToken);

    public Task<SimulationCommandResult> EnqueueCommandAsync(
        SimulationCommand command,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(command);
        return _lifecycle.EnqueueCommandAsync(command, cancellationToken);
    }

    private async Task RunLoop(CancellationToken cancellationToken)
    {
        // Canonical events include numeric messages. Keep this worker's async
        // context deterministic without changing the caller's UI culture.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var timing = new SimulationRunLoopTiming(_settings.FixedStep, _settings.MaxCatchUpTicks);
        timing.Reset(stopwatch.Elapsed);
        var pendingCommands = new List<PendingSimulationCommand>();
        TimeSpan? automaticExternalWaitStartedAt = null;
        SimulationEngineTerminationResult? termination = null;

        try
        {
            _operationContext = "SnapshotPublication";
            InjectFault(SimulationEngineFaultPoint.BeforeSnapshotPublication);
            PublishSnapshot();
            InjectFault(SimulationEngineFaultPoint.AfterSnapshotPublication);
            _operationContext = null;
            while (!cancellationToken.IsCancellationRequested)
            {
                var wasPaused = _runMode == SimulationRunMode.Paused;
                var previousTimeScale = _timeScale;
                while (_commandChannel.Reader.TryRead(out var command))
                {
                    _currentCommand = command;
                    _operationContext = "ApplyCommand";
                    var pendingCommand = new PendingSimulationCommand(command);
                    pendingCommands.Add(pendingCommand);
                    InjectFault(SimulationEngineFaultPoint.BeforeCommandApplication);
                    pendingCommand.Result = ApplyCommand(command);
                    InjectFault(SimulationEngineFaultPoint.AfterCommandApplication);
                    _currentCommand = null;
                    _operationContext = null;
                }

                PauseForImageGenerationIfNeeded(TickIndex, Clock.Time);
                if (!_runtimeState.IsAutomaticExternalInspectionWaiting && !_runtimeState.IsImageGenerationWaiting)
                {
                    automaticExternalWaitStartedAt = null;
                }

                if ((wasPaused && _runMode != SimulationRunMode.Paused) || previousTimeScale != _timeScale)
                {
                    timing.Reset(stopwatch.Elapsed);
                }

                if (_runMode == SimulationRunMode.Paused)
                {
                    if (pendingCommands.Count > 0)
                    {
                        _operationContext = "SnapshotPublication";
                        InjectFault(SimulationEngineFaultPoint.BeforeSnapshotPublication);
                        PublishSnapshot();
                        InjectFault(SimulationEngineFaultPoint.AfterSnapshotPublication);
                    }

                    _operationContext = "CommandCompletion";
                    _lifecycle.CompleteAppliedCommands(pendingCommands);
                    pendingCommands.Clear();
                    _operationContext = null;
                    timing.Reset(stopwatch.Elapsed);
                    _operationContext = "CommandWait";
                    if (_runtimeState.IsAutomaticExternalInspectionWaiting || _runtimeState.IsImageGenerationWaiting)
                    {
                        automaticExternalWaitStartedAt ??= stopwatch.Elapsed;
                        var generationWaiting = _runtimeState.IsImageGenerationWaiting;
                        var wallTimeout = ResolveAutomaticExternalInspectionWallTimeout(
                            _settings.AutomaticExternalInspectionWallTimeout,
                            generationWaiting
                                ? TimeSpan.FromSeconds(_runtimeState.ImageGenerationTimeoutSeconds)
                                : _runtimeState.AutomaticExternalInspectionSimulationTimeout);
                        var wake = await WaitForAutomaticExternalInspectionAsync(
                                stopwatch,
                                automaticExternalWaitStartedAt.Value,
                                wallTimeout,
                                cancellationToken)
                            .ConfigureAwait(false);
                        if (wake == AutomaticExternalInspectionWaitWake.WallTimeout && generationWaiting)
                        {
                            FailImageGenerationTimeout(stopwatch.Elapsed - automaticExternalWaitStartedAt.Value, wallTimeout);
                            PublishSnapshotAfterWait();
                        }
                        else if (wake == AutomaticExternalInspectionWaitWake.WallTimeout)
                        {
                            FailAutomaticExternalInspectionTimeout(
                                AutomaticExternalInspectionClosureReason.WallTimeout,
                                wallTimeout,
                                stopwatch.Elapsed - automaticExternalWaitStartedAt.Value);
                            PublishSnapshotAfterWait();
                        }
                        else if (wake == AutomaticExternalInspectionWaitWake.LogicalTick && !generationWaiting)
                        {
                            // The step timeout closes only in real time above; the logical wait just records elapsed time so two limits never race on one value.
                            _runtimeState.AdvanceAutomaticExternalInspectionWait(_settings.FixedStep);
                            PublishSnapshotAfterWait();
                        }
                    }
                    else
                    {
                        await _commandChannel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false);
                    }
                    _operationContext = null;
                    continue;
                }

                var ticksToRun = 0;
                var stopTickBatchWhenPaused = _runMode != SimulationRunMode.SingleStep;
                if (_runMode == SimulationRunMode.SingleStep)
                {
                    ticksToRun = Math.Max(1, _pendingSteps);
                    _pendingSteps = 0;
                    _runMode = SimulationRunMode.Paused;
                    timing.AlignToWallTime(stopwatch.Elapsed);
                }
                else if (_runMode == SimulationRunMode.SequenceStep)
                {
                    ticksToRun = _settings.MaxCatchUpTicks;
                }
                else if (_runMode == SimulationRunMode.FastForward)
                {
                    ticksToRun = Math.Min(_settings.MaxCatchUpTicks, _pendingSteps);
                }
                else
                {
                    ticksToRun = timing.CalculateRealTimeTicks(stopwatch.Elapsed, _timeScale);
                }

                var fastForwardBatch = _runMode == SimulationRunMode.FastForward;
                var ticksExecuted = 0;
                for (var index = 0; index < ticksToRun; index++)
                {
                    _operationContext = "Tick";
                    InjectFault(SimulationEngineFaultPoint.BeforeTick);
                    Tick();
                    InjectFault(SimulationEngineFaultPoint.AfterTick);
                    ticksExecuted++;
                    if (stopTickBatchWhenPaused && _runMode == SimulationRunMode.Paused)
                    {
                        break;
                    }
                }

                if (fastForwardBatch && ticksExecuted > 0)
                {
                    _pendingSteps = Math.Max(0, _pendingSteps - ticksExecuted);
                    if (_pendingSteps == 0 && _runMode == SimulationRunMode.FastForward)
                    {
                        _runMode = SimulationRunMode.Paused;
                        Emit(
                            "Runtime",
                            "FastForwardCompleted",
                            "Finite FastForward tick budget completed; Simulation is paused.",
                            tickIndex: TickIndex,
                            simulationTime: Clock.Time);
                        PublishSnapshot();
                    }
                }

                if (ticksToRun == 0 && pendingCommands.Count > 0)
                {
                    _operationContext = "SnapshotPublication";
                    InjectFault(SimulationEngineFaultPoint.BeforeSnapshotPublication);
                    PublishSnapshot();
                    InjectFault(SimulationEngineFaultPoint.AfterSnapshotPublication);
                }
                _operationContext = "CommandCompletion";
                _lifecycle.CompleteAppliedCommands(pendingCommands);
                pendingCommands.Clear();
                _operationContext = null;

                if (_runMode == SimulationRunMode.RealTime && ticksToRun == 0)
                {
                    var delay = timing.CalculateRealTimeDelay(_timeScale);
                    _operationContext = "RealTimeDelay";
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    _operationContext = null;
                }
            }

            termination = CreateTerminationResult(
                _lifecycle.GetRequestedTermination(),
                exception: null,
                _currentCommand?.CommandId,
                _operationContext);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            termination = CreateTerminationResult(
                _lifecycle.GetRequestedTermination(),
                exception: null,
                _currentCommand?.CommandId,
                _operationContext);
        }
        catch (Exception exception)
        {
            termination = CreateTerminationResult(
                SimulationEngineTerminationOutcome.Faulted,
                exception,
                _currentCommand?.CommandId,
                _operationContext);
        }
        finally
        {
            _features.OnRunClosed();
            if (_hardwareLineScan?.Cancel(SignalHub, CommandBoundaryTick, CommandBoundaryTime, "engine terminated") == true) PublishSnapshot();
            _runRecorder.Complete(termination?.Outcome == SimulationEngineTerminationOutcome.Faulted);
            _lifecycle.FinalizeRun(
                termination ?? CreateTerminationResult(
                    SimulationEngineTerminationOutcome.Faulted,
                    new InvalidOperationException("The simulation engine terminated without a result."),
                    _currentCommand?.CommandId,
                    _operationContext),
                pendingCommands);
        }
    }

    private async Task<AutomaticExternalInspectionWaitWake> WaitForAutomaticExternalInspectionAsync(
        System.Diagnostics.Stopwatch stopwatch,
        TimeSpan waitStartedAt,
        TimeSpan wallTimeout,
        CancellationToken cancellationToken)
    {
        var wallElapsed = stopwatch.Elapsed - waitStartedAt;
        if (wallElapsed >= wallTimeout)
        {
            return AutomaticExternalInspectionWaitWake.WallTimeout;
        }

        var wallRemaining = wallTimeout - wallElapsed;
        var delay = wallRemaining < _settings.FixedStep
            ? wallRemaining
            : _settings.FixedStep;
        using var wakeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var commandTask = _commandChannel.Reader.WaitToReadAsync(wakeCancellation.Token).AsTask();
        var timerTask = Task.Delay(delay, wakeCancellation.Token);
        var completed = await Task.WhenAny(commandTask, timerTask).ConfigureAwait(false);
        var wallTimedOut = stopwatch.Elapsed - waitStartedAt >= wallTimeout;
        var commandReady = commandTask.IsCompletedSuccessfully && commandTask.Result;
        wakeCancellation.Cancel();
        try
        {
            await Task.WhenAll(commandTask, timerTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (wallTimedOut)
        {
            return AutomaticExternalInspectionWaitWake.WallTimeout;
        }

        return ResolveAutomaticExternalInspectionWaitWake(
            wallTimedOut,
            completed == commandTask,
            commandReady);
    }

    private void PublishSnapshotAfterWait()
    {
        _operationContext = "SnapshotPublication";
        InjectFault(SimulationEngineFaultPoint.BeforeSnapshotPublication);
        PublishSnapshot();
        InjectFault(SimulationEngineFaultPoint.AfterSnapshotPublication);
    }

    private void FailAutomaticExternalInspectionTimeout(
        AutomaticExternalInspectionClosureReason reason,
        TimeSpan timeout,
        TimeSpan elapsed)
    {
        if (_runtimeState.PendingOwnedHeightInspections.Count > 0)
        {
            string detail = string.Join(", ", _runtimeState.PendingOwnedHeightInspections.Values
                .Select(pending => $"{pending.Acquisition.Route.CameraId}/{pending.Acquisition.AcquisitionId}"));
            Emit("Vision", "AutomaticExternalInspectionTimedOut",
                $"Automatic external height inspection timed out: timeoutKind=WallClock; pending={detail}; " +
                $"elapsedMs={FormatMilliseconds(elapsed)}; limitMs={FormatMilliseconds(timeout)}.",
                tickIndex: TickIndex, simulationTime: Clock.Time);
            CloseOwnedHeightRun(detail);
            return;
        }

        if (_runtimeState.PendingImageInspections.Count > 0)
        {
            Emit("Vision", "AutomaticExternalInspectionTimedOut",
                $"External image inspection timed out: elapsedMs={FormatMilliseconds(elapsed)}; limitMs={FormatMilliseconds(timeout)}.");
            CloseImageInspectionRun("A required external image result timed out.");
            return;
        }

        var camera = Cameras.FirstOrDefault(candidate =>
            candidate.State == VirtualCameraState.AwaitingExternalResult);
        var cameraSnapshot = camera?.CaptureSnapshot();
        var sequenceId = _activeSequenceId ?? string.Empty;
        var stepId = CurrentSequenceStepId() ?? string.Empty;
        // The step timeout is measured in real time, so the message reports the real elapsed wait, not the logical accumulation.
        var waitElapsed = elapsed;
        if (cameraSnapshot is not null
            && !string.IsNullOrWhiteSpace(sequenceId)
            && !string.IsNullOrWhiteSpace(stepId)
            && !string.IsNullOrWhiteSpace(cameraSnapshot.CurrentAcquisitionId)
            && !string.IsNullOrWhiteSpace(cameraSnapshot.FrameEvidence?.FrameId))
        {
            _runtimeState.RecordAutomaticExternalInspectionClosure(
                new AutomaticExternalInspectionClosure(
                    sequenceId,
                    stepId,
                    cameraSnapshot.Id,
                    cameraSnapshot.CurrentAcquisitionId!,
                    cameraSnapshot.FrameEvidence!.FrameId,
                    reason,
                    waitElapsed,
                    timeout));
        }

        if (camera is not null)
        {
            camera.Fault();
        }

        AbortSequenceAndPauseAfterClosure(sequenceId);
        if (SequenceRuntime.UnitRunActive)
        {
            SequenceRuntime.AbortUnitRun();
            _runtimeState.UnitMaterialFlow?.CancelTransfers();
        }

        var timeoutKind = reason == AutomaticExternalInspectionClosureReason.WallTimeout
            ? "WallClock"
            : "SimulationClock";
        var timeoutMessage =
            $"Automatic external inspection timed out: timeoutKind={timeoutKind}; " +
            $"sequence={sequenceId}; step={stepId}; camera={cameraSnapshot?.Id ?? "<none>"}; " +
            $"acquisition={cameraSnapshot?.CurrentAcquisitionId ?? "<none>"}; " +
            $"elapsedMs={FormatMilliseconds(waitElapsed)}; limitMs={FormatMilliseconds(timeout)}.";
        Emit(
            "Vision",
            "AutomaticExternalInspectionTimedOut",
            timeoutMessage,
            tickIndex: TickIndex,
            simulationTime: Clock.Time);
        Emit(
            "AutomaticRun",
            "AutomaticExternalInspectionFailedClosed",
            timeoutMessage + " The Sequence was aborted; automatic retry is disabled.",
            tickIndex: TickIndex,
            simulationTime: Clock.Time);
        Emit(
            "AutomaticRun",
            "AutomaticRunAborted",
            $"Automatic sequence '{sequenceId}' was aborted after the external inspection timeout.",
            tickIndex: TickIndex,
            simulationTime: Clock.Time);
    }

    private void AbortSequenceAndPauseAfterClosure(string sequenceId)
    {
        if (!string.IsNullOrWhiteSpace(sequenceId)
            && SequenceRuntime.SequenceExecutors.TryGetValue(sequenceId, out var executor)
            && executor.CaptureSnapshot().Status == SequenceExecutionStatus.Running)
        {
            var aborted = executor.Abort();
            SequenceRuntime.DebugState.ClearPendingSemanticStep();
            SequenceRuntime.DebugState.SetPause(
                SequenceDebugPauseReason.SequenceAborted,
                aborted.CurrentStepId);
        }

        AutomaticRunRuntime.MarkFaulted();
        _features.OnRunClosed();
        _runMode = SimulationRunMode.Paused;
        _pendingSteps = 0;
        _controlOwner = SimulationControlOwner.Definition;
        _runtimeState.ClearAutomaticExternalInspection(clearSources: true);
    }

    // 생성 기다림 닫힘: 카메라 고장 + 실행 중단 + 늦은 응답 격리 기록. commandId가 있으면 명령 경계 이벤트로 낸다.
    private void CloseImageGeneration(string eventCode, string message, string? commandId)
    {
        var camera = Cameras.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, _runtimeState.ImageGenerationCameraId, StringComparison.Ordinal));
        if (_runtimeState.ImageGenerationCameraId is { } cameraId && _runtimeState.ImageGenerationAcquisitionId is { } acquisitionId)
        {
            _runtimeState.RecordImageGenerationClosure(cameraId, acquisitionId);
        }

        camera?.Fault();
        _runtimeState.EndImageGenerationWait();
        var sequenceId = _activeSequenceId ?? string.Empty;
        AbortSequenceAndPauseAfterClosure(sequenceId);
        var abortMessage = $"Automatic sequence '{sequenceId}' was aborted after the image generation closed.";
        if (commandId is null)
        {
            Emit("Vision", eventCode, message, tickIndex: TickIndex, simulationTime: Clock.Time);
            Emit("AutomaticRun", "AutomaticRunAborted", abortMessage, tickIndex: TickIndex, simulationTime: Clock.Time);
        }
        else
        {
            EmitAtCommandBoundary("Vision", eventCode, message, commandId);
            EmitAtCommandBoundary("AutomaticRun", "AutomaticRunAborted", abortMessage, commandId);
        }
    }

    private void CloseImageGenerationAfterAbort()
    {
        if (_runtimeState.ImageGenerationCameraId is { } cameraId && _runtimeState.ImageGenerationAcquisitionId is { } acquisitionId)
        {
            _runtimeState.RecordImageGenerationClosure(cameraId, acquisitionId);
            Cameras.FirstOrDefault(candidate => string.Equals(candidate.Id, cameraId, StringComparison.Ordinal))?.Fault();
        }

        _runtimeState.EndImageGenerationWait();
    }

    private void FailImageGenerationTimeout(TimeSpan elapsed, TimeSpan timeout) =>
        CloseImageGeneration(
            "ImageGenerationTimedOut",
            $"Image generation timed out: timeoutKind=WallClock; camera={_runtimeState.ImageGenerationCameraId}; " +
            $"acquisition={_runtimeState.ImageGenerationAcquisitionId}; " +
            $"elapsedMs={FormatMilliseconds(elapsed)}; limitMs={FormatMilliseconds(timeout)}.",
            commandId: null);

    private bool PauseForImageGenerationIfNeeded(long eventTick, TimeSpan eventTime)
    {
        if (_runtimeState.IsImageGenerationWaiting)
        {
            return false;
        }

        var camera = Cameras.FirstOrDefault(candidate => candidate.AwaitingGeneratedImage);
        if (camera is null || camera.ImageGeneratorTimeoutSeconds is not { } timeoutSeconds)
        {
            return false;
        }

        var snapshot = camera.CaptureSnapshot();
        // 실시간으로 달리던 실행만 응답 뒤 자동으로 이어 간다. 단계 실행 · 사용자 멈춤은 멈춘 채로 둔다.
        _runtimeState.BeginImageGenerationWait(camera.Id, snapshot.CurrentAcquisitionId!, timeoutSeconds, _runMode == SimulationRunMode.RealTime);
        _runMode = SimulationRunMode.Paused;
        Emit(
            "Vision",
            "ImageGenerationRequestReady",
            $"Image generation is waiting for camera {camera.Id} acquisition {snapshot.CurrentAcquisitionId}; " +
            $"ordinal={snapshot.AcquisitionOrdinal}; workpiece={camera.CurrentWorkpieceInstanceId ?? "<none>"}; " +
            $"timeoutMs={timeoutSeconds * 1000}.",
            tickIndex: eventTick,
            simulationTime: eventTime);
        return true;
    }

    private SimulationCommandResult ApplyGeneratedImage(ApplyGeneratedImageCommand command)
    {
        if (_runtimeState.IsImageGenerationClosed(command.CameraId, command.AcquisitionId))
        {
            var closedDetail =
                $"Late generated image was quarantined: camera={command.CameraId}; acquisition={command.AcquisitionId}; " +
                "no runtime mutation was performed.";
            EmitAtCommandBoundary("Vision", "ImageGenerationLateResultQuarantined", closedDetail, command.CommandId);
            return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, closedDetail);
        }

        var camera = Cameras.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, command.CameraId, StringComparison.Ordinal));
        if (camera is null)
        {
            return Reject(command, SimulationCommandErrorCode.CameraNotFound, $"Virtual camera '{command.CameraId}' was not found.");
        }

        if (!string.Equals(camera.CaptureSnapshot().CurrentAcquisitionId, command.AcquisitionId, StringComparison.Ordinal))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.ExternalInspectionAcquisitionMismatch,
                $"Virtual camera '{command.CameraId}' is not working on acquisition '{command.AcquisitionId}'.");
        }

        if (!_runtimeState.IsImageGenerationWaiting
            || !camera.AwaitingGeneratedImage
            || !string.Equals(_runtimeState.ImageGenerationAcquisitionId, command.AcquisitionId, StringComparison.Ordinal))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.ExternalInspectionNotPending,
                $"Virtual camera '{command.CameraId}' is not waiting for a generated image.");
        }

        if (command.Frame is null)
        {
            var failureDetail =
                $"Image generation failed: camera={command.CameraId}; acquisition={command.AcquisitionId}; message={command.FailureMessage}";
            CloseImageGeneration("ImageGenerationFailed", failureDetail, command.CommandId);
            return Accept(command, failureDetail);
        }

        var admission = camera.ApplyGeneratedImage(command.Frame, command.Judgment);
        if (!admission.IsApplied)
        {
            return Reject(
                command,
                SimulationCommandErrorCode.ExternalInspectionAcquisitionMismatch,
                $"Virtual camera '{command.CameraId}' rejected the generated image: {admission.ErrorCode}.");
        }

        var resumeRealTime = _runtimeState.ImageGenerationResumeRealTime;
        _runtimeState.EndImageGenerationWait();
        var detail = $"Generated image applied to camera {command.CameraId} acquisition {command.AcquisitionId}.";
        EmitAtCommandBoundary("Vision", "ImageGenerationApplied", detail, command.CommandId);
        var userPaused = SequenceRuntime.DebugState.CreateSnapshot().PauseReason == SequenceDebugPauseReason.User;
        if (resumeRealTime && !userPaused)
        {
            _runMode = SimulationRunMode.RealTime;
            EmitAtCommandBoundary("AutomaticRun", "ImageGenerationResumed", "The Simulation resumed after the generated image was applied.", command.CommandId);
        }

        return Accept(command, detail);
    }

    private void CloseOwnedHeightRun(string detail)
    {
        foreach (var camera in Cameras.Where(camera => _runtimeState.OwnedHeightBindings.ContainsKey(camera.Id)
            && camera.CaptureSnapshot().WaitingForExternalResult))
            camera.Fault();
        SequenceRuntime.AbortUnitRun();
        _runtimeState.UnitMaterialFlow?.CancelTransfers();
        AbortSequenceAndPauseAfterClosure(_activeSequenceId ?? string.Empty);
        Emit("AutomaticRun", "AutomaticExternalInspectionFailedClosed", detail);
        Emit("AutomaticRun", "AutomaticRunAborted", detail);
    }

    private void CloseImageInspectionRun(string detail)
    {
        foreach (var camera in Cameras.Where(camera => camera.State == VirtualCameraState.AwaitingExternalResult))
            camera.Fault();
        SequenceRuntime.AbortUnitRun();
        _runtimeState.UnitMaterialFlow?.CancelTransfers();
        AbortSequenceAndPauseAfterClosure(_activeSequenceId ?? string.Empty);
        Emit("AutomaticRun", "AutomaticExternalInspectionFailedClosed", detail);
        Emit("AutomaticRun", "AutomaticRunAborted", detail);
    }

    private void CloseAutomaticExternalInspectionAfterAbort()
    {
        if (!_runtimeState.AutomaticExternalInspectionEnabled)
        {
            return;
        }

        var camera = _runtimeState.IsAutomaticExternalInspectionWaiting
            ? Cameras.FirstOrDefault(candidate =>
                candidate.State == VirtualCameraState.AwaitingExternalResult)
            : null;
        var snapshot = camera?.CaptureSnapshot();
        var sequenceId = _activeSequenceId ?? string.Empty;
        var stepId = CurrentSequenceStepId() ?? string.Empty;
        if (_runtimeState.IsAutomaticExternalInspectionWaiting
            && snapshot is not null
            && !string.IsNullOrWhiteSpace(sequenceId)
            && !string.IsNullOrWhiteSpace(stepId)
            && !string.IsNullOrWhiteSpace(snapshot.CurrentAcquisitionId)
            && !string.IsNullOrWhiteSpace(snapshot.FrameEvidence?.FrameId))
        {
            _runtimeState.RecordAutomaticExternalInspectionClosure(
                new AutomaticExternalInspectionClosure(
                    sequenceId,
                    stepId,
                    snapshot.Id,
                    snapshot.CurrentAcquisitionId!,
                    snapshot.FrameEvidence!.FrameId,
                    AutomaticExternalInspectionClosureReason.Aborted,
                    _runtimeState.AutomaticExternalInspectionWaitElapsed,
                    _runtimeState.AutomaticExternalInspectionSimulationTimeout));
        }

        foreach (var pendingCamera in Cameras.Where(candidate =>
                     candidate.State == VirtualCameraState.AwaitingExternalResult))
        {
            pendingCamera.Fault();
        }

        _runtimeState.ClearAutomaticExternalInspection(clearSources: true);
    }

    private void FailAutomaticExternalInspectionConfiguration(
        long eventTick,
        TimeSpan eventTime,
        string cameraId,
        string detail)
    {
        foreach (var camera in Cameras.Where(candidate =>
                     candidate.State == VirtualCameraState.AwaitingExternalResult))
        {
            camera.Fault();
        }

        var sequenceId = _activeSequenceId ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(sequenceId)
            && SequenceRuntime.SequenceExecutors.TryGetValue(sequenceId, out var executor)
            && executor.CaptureSnapshot().Status == SequenceExecutionStatus.Running)
        {
            var aborted = executor.Abort();
            SequenceRuntime.DebugState.ClearPendingSemanticStep();
            SequenceRuntime.DebugState.SetPause(
                SequenceDebugPauseReason.SequenceAborted,
                aborted.CurrentStepId);
        }

        AutomaticRunRuntime.MarkFaulted();
        _features.OnRunClosed();
        _runMode = SimulationRunMode.Paused;
        _pendingSteps = 0;
        _controlOwner = SimulationControlOwner.Definition;
        _runtimeState.ClearAutomaticExternalInspection(clearSources: true);
        Emit(
            "Vision",
            "AutomaticExternalInspectionFailedClosed",
            $"Automatic external inspection for camera '{cameraId}' failed closed: {detail}",
            tickIndex: eventTick,
            simulationTime: eventTime);
        Emit(
            "AutomaticRun",
            "AutomaticExternalInspectionFailedClosed",
            $"Automatic sequence '{sequenceId}' was aborted because the external inspection timeout " +
            $"could not be established: {detail}",
            tickIndex: eventTick,
            simulationTime: eventTime);
    }

    private static string FormatMilliseconds(TimeSpan value) =>
        value.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture);

    // The step timeoutMs is measured in real time; the engine setting is only a safety cap. Line E (E6) reuses this for image-generation waits.
    internal static TimeSpan ResolveAutomaticExternalInspectionWallTimeout(TimeSpan cap, TimeSpan? stepTimeout) =>
        stepTimeout is { } step && step > TimeSpan.Zero && step < cap ? step : cap;

    internal static AutomaticExternalInspectionWaitWake ResolveAutomaticExternalInspectionWaitWake(
        bool wallTimedOut,
        bool commandTaskCompleted,
        bool commandReady) => wallTimedOut
            ? AutomaticExternalInspectionWaitWake.WallTimeout
            : commandTaskCompleted || commandReady
                ? AutomaticExternalInspectionWaitWake.Command
                : AutomaticExternalInspectionWaitWake.LogicalTick;

    internal enum AutomaticExternalInspectionWaitWake
    {
        Command,
        LogicalTick,
        WallTimeout
    }

    private SimulationCommandResult ApplyCommand(SimulationCommand command)
    {
        _runtimeState.SetCommandBoundary();
        if (_executionConditions is not null) SetExecutionConditionBoundary(CommandBoundaryTick, CommandBoundaryTime);
        SimulationCommandResult result;
        switch (command)
        {
            case var _ when _features.RejectCommand(command) is { } featureRejection:
                result = Reject(command, SimulationCommandErrorCode.InvalidRunMode, featureRejection);
                break;

            // Check owned state at application time, before any handler mutates it.
            // CurrentSnapshot may still describe the previous configuration here.
            case { ExpectedRuntime: { } expected } when !_runtimeState.Matches(expected):
                result = Reject(
                    command,
                    SimulationCommandErrorCode.RuntimeIdentityMismatch,
                    $"Command expects project '{expected.ProjectId ?? "<none>"}' generation {expected.RuntimeGeneration}, " +
                    $"but current runtime is project '{ProjectId ?? "<none>"}' generation {RuntimeGeneration}.");
                break;

            case StartAutomaticRunCommand when SequenceRuntime.UnitRunActive:
                result = Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, "A unit sequence run is already active.");
                break;

            case StartAutomaticRunCommand when _runtimeState.MissingModuleReason is { } automaticRequirement:
                result = Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, automaticRequirement);
                break;
            case StartAutomaticRunCommand { NgSampleOverride: true } when !MaterialFlowRuntimeProviders.IsAvailable:
                result = Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, "NG sampling requires the Material Handling module.");
                break;
            case StartSequenceCommand when _runtimeState.MissingModuleReason is { } sequenceRequirement:
                result = Reject(command, SimulationCommandErrorCode.SequenceStartRejected, sequenceRequirement);
                break;
            case RetrySequenceCommand when _runtimeState.MissingModuleReason is { } retryRequirement:
                result = Reject(command, SimulationCommandErrorCode.SequenceRetryRejected, retryRequirement);
                break;
            case StepSequenceCommand when _runtimeState.MissingModuleReason is { } stepRequirement:
                result = Reject(command, SimulationCommandErrorCode.SequenceStepRejected, stepRequirement);
                break;

            case SetSimulationTimeScaleCommand:
            case PlayCommand:
            case PauseCommand:
            case FastForwardCommand:
            case StepCommand:
            case StepSequenceCommand:
            case SetSequenceBreakpointCommand:
                result = ApplyRunControlCommand(command);
                break;

            case ResetCommand reset:
                if (_features.RejectReset(reset) is { } resetRejection)
                {
                    result = Reject(command, SimulationCommandErrorCode.InvalidRunMode, resetRejection);
                    break;
                }
                if (reset.EndFaultRetryForEditingSequenceId is { } retryId)
                {
                    if (!CanEndFaultRetryForEditing(reset, retryId))
                    {
                        result = Reject(command, SimulationCommandErrorCode.InvalidRunMode,
                            "The requested editing return no longer matches the ready post-reset retry state.");
                        break;
                    }

                    _runtimeState.ClearResetRetrySequence();
                }
                ResetRuntime();
                result = Accept(command, "Runtime state reset to authored initial values.");
                if (ConditionScenarioRuntime.ResetMessage is { } scenarioResetDetail)
                    EmitAtCommandBoundary("Condition", "ConditionScenarioReset", scenarioResetDetail, command.CommandId);
                EmitAtCommandBoundary(
                    "Runtime",
                    "RuntimeReset",
                    "Axes, I/O, workpiece, faults, cameras, sequence, condition scenario, clock, and tick index reset.",
                    command.CommandId);
                break;

            case ConfigureRuntimeCommand configureRuntime:
                result = ApplyRuntimeConfiguration(command, configureRuntime);
                break;

            case ConfigureAxesCommand configureAxes:
                result = ApplyAxisConfiguration(command, configureAxes.Axes);
                break;

            case StartSequenceCommand:
            case AbortSequenceCommand:
            case RetrySequenceCommand:
                result = ApplySequenceCommand(command);
                break;

            case StartAutomaticRunCommand:
                result = ApplyAutomaticRunCommand(command);
                break;

            case ArmAutomaticExternalInspectionCommand armAutomaticExternalInspection:
                result = ApplyArmAutomaticExternalInspection(armAutomaticExternalInspection);
                break;

            case ApplyGeneratedImageCommand generatedImage:
                result = ApplyGeneratedImage(generatedImage);
                break;

            case ApplyExternalInspectionResultCommand externalInspectionResult:
                result = ApplyExternalInspectionResult(externalInspectionResult);
                break;

            case StartManualControlCommand:
            case TriggerVirtualCameraCommand:
            case MoveAbsoluteCommand:
            case MoveAxesAbsoluteCommand:
            case MoveRelativeCommand:
            case MoveVelocityCommand:
            case HomeAxisCommand:
            case JogAxisCommand:
            case StopAxisCommand:
            case StopAxesCommand:
            case SetAxisPositionForceCommand:
            case SetCylinderCommand:
            case SetConveyorCommand:
            case SetManualOutputCommand:
            case SetManualSampleCommand:
            case SetVirtualInputCommand:
            case SetVirtualInputForceCommand:
            case SetDigitalSensorForceCommand:
                result = ApplyManualControlCommand(command);
                break;

            case SetVisionResponseConditionsCommand visionConditions:
                result = ApplyVisionResponseConditions(visionConditions);
                break;

            default:
                if (_features.TryApplyCommand(command, out result)) break;
                result = Reject(
                    command,
                    SimulationCommandErrorCode.UnsupportedCommand,
                    $"Command '{command.GetType().Name}' is not supported.");
                break;
        }

        if (result.IsAccepted
            && (command is StartSequenceCommand or StartAutomaticRunCommand or RetrySequenceCommand))
        {
            if (_activeSequenceId is { } guardedRoot) _features.OnSequenceRunStarted(guardedRoot);
            _runtimeState.EnsureWorkpieceRunStarted();
            if (_activeSequenceId is { } rootId && SequenceRuntime.CompiledSequences[rootId].UnitId is not null)
            {
                _runtimeState.BeginUnitRun();
                SequenceRuntime.BeginUnitRun(rootId);
            }
            // 최초 시작만 검사한다. 재시도와 재개는 이미 진입한 스텝에서 진행한다.
            if (command is StartSequenceCommand or StartAutomaticRunCommand)
                PauseAtInitialBreakpoint(CommandBoundaryTick, CommandBoundaryTime);
            if (command is StartAutomaticRunCommand && _executionConditions is not null)
                PublishSnapshot();
        }
        if (result.IsAccepted && command is AbortSequenceCommand)
        {
            _features.OnRunClosed();
            SequenceRuntime.AbortUnitRun();
            _runtimeState.UnitMaterialFlow?.CancelTransfers();
            _hardwareLineScan?.Cancel(SignalHub, CommandBoundaryTick, CommandBoundaryTime, "sequence aborted");
        }

        if (result.IsAccepted && _features.RequestRuntimeReset(command) is { } resetMessage)
        {
            ResetRuntime();
            EmitAtCommandBoundary("Runtime", "RuntimeReset", resetMessage, command.CommandId);
        }

        EmitAtCommandBoundary(
            "Command",
            result.IsAccepted ? "CommandAccepted" : "CommandRejected",
            result.Detail ?? command.GetType().Name,
            command.CommandId);
        if (!_commandTraceStore.Capture(command, result)
            && _commandTraceStore.DroppedEntryCount == 1)
        {
            EmitAtCommandBoundary(
                "Diagnostics",
                "CommandTraceOverflow",
                $"Command trace capacity {_commandTraceStore.Capacity} was reached; " +
                "subsequent command boundaries are not retained and trace evidence is incomplete.",
                command.CommandId);
        }
        return result;
    }

    private SimulationCommandResult ApplyRunControlCommand(SimulationCommand command)
    {
        if (_runtimeState.IsImageGenerationWaiting && command is PlayCommand or FastForwardCommand or StepCommand or StepSequenceCommand)
        {
            return Reject(command, SimulationCommandErrorCode.InvalidRunMode, "Image generation is waiting for a generated image; apply the image or abort the Sequence first.");
        }

        if (_runtimeState.AutomaticExternalInspectionEnabled
            && _runtimeState.AutomaticExternalRequestPublished
            && command is PlayCommand or FastForwardCommand or StepCommand or StepSequenceCommand)
        {
            return Reject(
                command,
                SimulationCommandErrorCode.InvalidRunMode,
                "Automatic external inspection is waiting for a Result; apply the Result or abort the Sequence first.");
        }

        var outcome = _runControlCommandHandler.Apply(
            command,
            new SimulationRunControlContext(
                _runMode,
                _pendingSteps,
                _activeSequenceId,
                CurrentSequenceStepId(),
                SequenceRuntime.CompiledSequences,
                SequenceRuntime.SequenceExecutors,
                SequenceRuntime.DebugState,
                CommandBoundaryTick,
                CommandBoundaryTime,
                _controlOwner,
                id => SignalHub.ReadDigitalSignal(id).Kind is OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalInput or OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalOutput,
                _runtimeState.UnitMaterialFlow?.Enabled == true, BreakpointMatches));
        if (outcome.TimeScale.HasValue) _timeScale = outcome.TimeScale.Value;
        if (outcome.RunMode.HasValue)
        {
            _runMode = outcome.RunMode.Value;
        }
        if (outcome.ControlOwner.HasValue)
        {
            _controlOwner = outcome.ControlOwner.Value;
        }
        if (outcome.PendingSteps.HasValue)
        {
            _pendingSteps = outcome.PendingSteps.Value;
        }
        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationRunControlEvent>())
        {
            EmitAtCommandBoundary(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                command.CommandId);
        }

        return outcome.Result;
    }

    private bool BreakpointMatches(BreakpointCondition condition, string sequenceId)
    {
        if (condition.Trigger == BreakpointTrigger.Always) return true;
        if (condition.Trigger is BreakpointTrigger.SignalOn or BreakpointTrigger.SignalOff)
            return SignalHub.ReadDigitalSignal(condition.ChannelId).Value == (condition.Trigger == BreakpointTrigger.SignalOn);

        var unitId = SequenceRuntime.CompiledSequences.GetValueOrDefault(sequenceId)?.UnitId;
        var slot = _runtimeState.UnitMaterialFlow?.CaptureSlots().FirstOrDefault(item => item.UnitId == unitId);
        if (slot is null) return false;
        return condition.Trigger switch
        {
            BreakpointTrigger.ProductPresent => slot.InstanceId is not null,
            BreakpointTrigger.ProductAbsent => slot.InstanceId is null,
            BreakpointTrigger.VerdictOk => slot.Verdict == "OK",
            BreakpointTrigger.VerdictNg => slot.Verdict == "NG" || slot.Verdict is null && slot.InstanceId is { } product
                && _runtimeState.UnitMaterialFlow!.HasConfirmedExitNg(slot.UnitId, product),
            _ => false
        };
    }

    private bool PauseAtInitialBreakpoint(long eventTick, TimeSpan eventTime)
    {
        if (!SequenceRuntime.DebugState.HasBreakpoints) return false;
        foreach (var id in SequenceRuntime.TickSequenceIds(_activeSequenceId))
        {
            var state = SequenceRuntime.SequenceExecutors[id].CaptureSnapshot();
            if (state.Status == SequenceExecutionStatus.Running && state.CurrentStepId is { } first
                && PauseIfBreakpointMatches(state.ActiveSequenceId ?? id, first, eventTick, eventTime)) return true;
        }
        return false;
    }

    private bool PauseIfBreakpointMatches(string sequenceId, string stepId, long eventTick, TimeSpan eventTime)
    {
        if (SequenceRuntime.DebugState.ConditionFor(sequenceId, stepId) is not { } condition
            || !BreakpointMatches(condition, sequenceId)) return false;
        PauseForSequenceDebug(SequenceDebugPauseReason.Breakpoint, sequenceId, stepId, "SequenceBreakpointHit",
            $"{sequenceId} paused before {stepId} executes.", eventTick, eventTime);
        return true;
    }

    private void PauseAtSequenceDebugBoundary(
        SequenceExecutionResult execution,
        long eventTick,
        TimeSpan eventTime)
    {
        var rootSequenceId = execution.Snapshot.SequenceId;
        var sequenceId = execution.CurrentSequenceId
            ?? execution.Snapshot.ActiveSequenceId
            ?? rootSequenceId;
        var stepId = execution.CurrentStepId;
        if (execution.Snapshot.Status == SequenceExecutionStatus.Running && stepId is not null
            && PauseIfBreakpointMatches(sequenceId, stepId, eventTick, eventTime)) return;

        if (SequenceRuntime.DebugState.IsSemanticStepBoundary(execution, rootSequenceId))
        {
            PauseForSequenceDebug(
                SequenceDebugPauseReason.SemanticStep,
                sequenceId,
                stepId,
                "SequenceSemanticStepPaused",
                $"{sequenceId} advanced one semantic step and paused at {stepId}.",
                eventTick,
                eventTime);
        }
    }

    private void PauseCompletedSemanticStep(
        SequenceDebugPauseReason reason,
        string? stepId,
        long eventTick,
        TimeSpan eventTime)
    {
        var sequenceId = SequenceRuntime.DebugState.GetActiveSemanticStepSequenceId(_activeSequenceId);
        if (sequenceId is null)
        {
            return;
        }

        PauseForSequenceDebug(
            reason,
            sequenceId,
            stepId,
            reason == SequenceDebugPauseReason.SequenceCompleted
                ? "SequenceSemanticStepCompleted"
                : "SequenceSemanticStepFaulted",
            reason == SequenceDebugPauseReason.SequenceCompleted
                ? $"{sequenceId} completed and paused."
                : $"{sequenceId} faulted and paused.",
            eventTick,
            eventTime);
    }

    private void PauseForSequenceDebug(
        SequenceDebugPauseReason reason,
        string sequenceId,
        string? stepId,
        string eventCode,
        string message,
        long eventTick,
        TimeSpan eventTime)
    {
        _runMode = SimulationRunMode.Paused;
        SequenceRuntime.DebugState.ClearPendingSemanticStep();
        SequenceRuntime.DebugState.SetPause(reason, stepId);
        Emit(
            "Sequence",
            eventCode,
            message,
            tickIndex: eventTick,
            simulationTime: eventTime);
    }

    private string? CurrentSequenceStepId() => SequenceRuntime.CurrentStepId(_activeSequenceId);

    private void ClearSequenceDebugConfiguration() => SequenceRuntime.DebugState.Clear();

    private SimulationCommandResult ApplyStopConditionScenario(SimulationCommand command)
    {
        if (_conditionScenarioHandlers is null)
            return Reject(command, SimulationCommandErrorCode.UnsupportedCommand, "Condition scenarios need the execution-condition module.");
        var outcome = _conditionScenarioHandlers.Stop.Apply(
            command,
            new SimulationConditionScenarioStopContext(
                ConditionScenarioRuntime.IsActive,
                ConditionScenarioRuntime.Profile,
                ConditionScenarioRuntime.ExecutedTicks,
                CreateConditionScheduledFaultRecoveryContext(
                    restartSequence: false,
                    command.CommandId),
                _conditionScenarioHandlers.Recover));
        if (outcome.State is { } state)
        {
            ConditionScenarioRuntime.ApplyStopState(state);
            _activeSequenceId = state.RecoveryState.ActiveSequenceId;
            _controlOwner = state.RecoveryState.ControlOwner;
            AutomaticRunRuntime.ApplyRecoveryState(state.RecoveryState);
        }

        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationConditionScenarioStopEvent>())
        {
            Emit(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                operationEvent.CommandId,
                CommandBoundaryTick,
                CommandBoundaryTime);
        }

        return outcome.Result;
    }

    private SimulationCommandResult ApplyRuntimeConfiguration(
        SimulationCommand command,
        ConfigureRuntimeCommand configureRuntime)
    {
        var configuration = configureRuntime.Configuration;
        var previousHub = SignalHub;
        if (!_runtimeState.TryApplyRuntimeConfiguration(
                configuration,
                configureRuntime.ProjectId,
                out var configurationError))
        {
            return Reject(command, SimulationCommandErrorCode.RuntimeConfigurationInvalid, configurationError);
        }

        _hardwareLineScan?.Cancel(previousHub, CommandBoundaryTick, CommandBoundaryTime, "runtime replaced");
        _features.OnRunClosed();
        _executionConditionConfiguration = configuration;
        _cylinderStop = null;
        _features.OnRuntimeReset();
        var configurationSummary =
            $"Configured {Axes.Count} axis/axes, {configuration.Channels.Count} signal(s), " +
            $"{Cameras.Count} camera(s), {SequenceRuntime.SequenceExecutors.Count} sequence(s), and " +
            $"{configuration.Layout?.Components.Count ?? 0} layout component(s).";
        _runRecorder.Configure(configuration.RunRecording, configuration.SequenceSignalConnections,
            configuration.Sequences.ToDictionary(sequence => sequence.Id, sequence => sequence.UnitId, StringComparer.Ordinal), configuration);
        _sequenceCapture = configuration.SequenceCapture;
        _ownedHeightInspection = configuration.OwnedHeightInspection;
        if (PickPlaceWorkpiece is not null)
        {
            configurationSummary += " Configured 1 Pick-and-Place workpiece.";
        }

        EmitAtCommandBoundary(
            "Runtime",
            "RuntimeConfigured",
            configurationSummary,
            command.CommandId);
        return Accept(command, "Runtime configuration applied atomically.");
    }

    private SimulationCommandResult ApplyAxisConfiguration(
        SimulationCommand command,
        IReadOnlyList<AxisConfiguration> configurations)
    {
        var previousHub = SignalHub;
        if (!_runtimeState.TryApplyAxisConfiguration(configurations, out var error))
        {
            return Reject(command, SimulationCommandErrorCode.RuntimeConfigurationInvalid, error);
        }

        _hardwareLineScan?.Cancel(previousHub, CommandBoundaryTick, CommandBoundaryTime, "axis runtime replaced");
        _features.OnRunClosed();
        _executionConditionConfiguration = null;
        EmitAtCommandBoundary(
            "Runtime",
            "AxesConfigured",
            $"Configured {Axes.Count} axis/axes; I/O, camera, and sequence runtime were cleared.",
            command.CommandId);
        return Accept(command, "Axis configuration replaced.");
    }

    private SimulationCommandResult ApplyManualControlCommand(SimulationCommand command)
    {
        var outcome = _manualControlCommandHandler.Apply(
            command,
            new SimulationManualControlContext(
                _runMode,
                _controlOwner,
                AutomaticRunRuntime.IsActive,
                Axes,
                Cameras,
                SequenceRuntime.SequenceExecutors,
                SignalHub,
                MachineLayout,
                FaultRuntime,
                CommandBoundaryTick,
                CommandBoundaryTime,
                FormatSignal,
                ProjectId,
                RuntimeGeneration));
        if (outcome.RunMode.HasValue)
        {
            _runMode = outcome.RunMode.Value;
        }
        if (outcome.ControlOwner.HasValue)
        {
            _controlOwner = outcome.ControlOwner.Value;
        }
        if (outcome.PendingSteps.HasValue)
        {
            _pendingSteps = outcome.PendingSteps.Value;
        }
        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationManualControlEvent>())
        {
            EmitAtCommandBoundary(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                command.CommandId);
        }
        if (command is SetVirtualInputForceCommand { ForcedValue: bool forcedValue } forceCommand
            && outcome.Result.IsAccepted
            && _timingTraceRunId is not null)
        {
            // 입력 강제 시점을 타이밍 기록에 남긴다(spec5 A절).
            _timingTrace?.RecordForce(CommandBoundaryTick, CommandBoundaryTime, forceCommand.ChannelId, forcedValue);
        }

        return outcome.Result;
    }

    private SimulationCommandResult ApplyExternalInspectionResult(
        ApplyExternalInspectionResultCommand command, bool localResponse = false)
    {
        if (!localResponse && _cameraExecutionConditions?.UsesLocalExternalResponder == true)
            return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, "The active run accepts only its local simulation replies.");

        if (command.ImageAcquisition is not null && !_runtimeState.PendingImageInspections.ContainsKey(command.ExpectedCorrelation.CameraId))
            return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, "The external image acquisition is closed.");

        if (!localResponse && _runMode != SimulationRunMode.Paused)
        {
            return Reject(
                command,
                SimulationCommandErrorCode.InvalidRunMode,
                "An external inspection Result can be applied only while Simulation is paused.");
        }

        var expected = command.ExpectedCorrelation;
        if (command.ExpectedRuntime != new SimulationRuntimeIdentity(ProjectId, RuntimeGeneration)
            || !command.AcknowledgementAccepted
            || !command.MessageChain.IsExactlyCorrelated
            || expected != command.ResultCorrelation
            || expected.ConsumerBuild != command.AcknowledgementProducer
            || expected.ConsumerBuild != command.ResultProducer
            || !string.Equals(expected.ProjectId, ProjectId, StringComparison.Ordinal))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.ExternalInspectionCorrelationMismatch,
                "The external inspection message chain, correlation, or consumer build does not match exactly.");
        }

        if (_runtimeState.TryGetAutomaticExternalInspectionClosure(
                expected.SequenceId,
                expected.CameraId,
                expected.AcquisitionId,
                expected.FrameId,
                out var closure))
        {
            var timeoutKind = closure.Reason switch
            {
                AutomaticExternalInspectionClosureReason.WallTimeout => "WallClock",
                AutomaticExternalInspectionClosureReason.SimulationTimeout => "SimulationClock",
                _ => "RunClosed"
            };
            var closureDetail =
                $"Late external Result {command.MessageChain.ResultMessageId:D} was quarantined: " +
                $"reason={closure.Reason}; timeoutKind={timeoutKind}; " +
                $"sequence={closure.SequenceId}; step={closure.StepId}; " +
                $"camera={closure.CameraId}; acquisition={closure.AcquisitionId}; " +
                "no runtime mutation was performed.";
            EmitAtCommandBoundary(
                "Vision",
                "AutomaticExternalInspectionLateResultQuarantined",
                closureDetail,
                command.CommandId);
            return Reject(
                command,
                SimulationCommandErrorCode.ExternalInspectionNotPending,
                closureDetail);
        }

        var camera = Cameras.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, expected.CameraId, StringComparison.Ordinal));
        if (camera is null)
        {
            return Reject(
                command,
                SimulationCommandErrorCode.CameraNotFound,
                $"Virtual camera '{expected.CameraId}' was not found.");
        }

        bool imageInspection = _runtimeState.AutomaticExternalInspectionEnabled && _runtimeState.AutomaticImageRoutes.Length > 0
            || command.ImageAcquisition is not null;
        if (imageInspection)
        {
            if (!_runtimeState.PendingImageInspections.TryGetValue(camera.Id, out var pending))
                return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, "The external image acquisition is closed.");
            var acquired = pending.Acquisition;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(pending.StartedAt) >= pending.Timeout)
            {
                FailAutomaticExternalInspectionTimeout(AutomaticExternalInspectionClosureReason.WallTimeout, pending.Timeout,
                    System.Diagnostics.Stopwatch.GetElapsedTime(pending.StartedAt));
                return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, "The external image acquisition timed out.");
            }
            if (localResponse || command.ImageAcquisition != acquired
                || expected.SequenceId != acquired.Route.SequenceId || expected.StepId != acquired.Route.TriggerStepId
                || expected.AcquisitionId != acquired.AcquisitionId || expected.FrameId != acquired.AcquisitionId
                || expected.InputSha256 != acquired.InputSha256 || expected.Modality != "TwoD" || expected.InputKind != "Image"
                || camera.CurrentWorkpieceInstanceId != acquired.ProductId
                || _runtimeState.UnitMaterialFlow?.InstanceId(acquired.Route.UnitId) != acquired.ProductId
                || _runtimeState.UnitMaterialFlow?.ImageInspectionPath(acquired.Route.UnitId)?.IsAwaiting(acquired) != true)
                return Reject(command, SimulationCommandErrorCode.ExternalInspectionCorrelationMismatch,
                    "The result does not match the active external image acquisition.");
        }

        if (localResponse && (_cameraExecutionConditions?.RejectionReason(command, camera) ??
            (_cameraExecutionConditions is null ? "RunClosed" : null)) is { } reason)
        {
            EmitAtCommandBoundary("Vision", "LocalInspectionReplyIgnored",
                $"request={command.MessageChain.HandoffMessageId:N};acquisition={expected.AcquisitionId};reason={reason}", command.CommandId);
            return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, reason);
        }

        var registeredHeight = camera.CaptureSnapshot().NumericalInput?.IsRegisteredExternalHeight == true;
        if (registeredHeight && _runtimeState.PendingOwnedHeightInspections.Values
            .FirstOrDefault(item => System.Diagnostics.Stopwatch.GetElapsedTime(item.StartedAt) >= item.Timeout) is { } elapsed)
        {
            FailAutomaticExternalInspectionTimeout(AutomaticExternalInspectionClosureReason.WallTimeout, elapsed.Timeout,
                System.Diagnostics.Stopwatch.GetElapsedTime(elapsed.StartedAt));
        }
        if (registeredHeight || command.OwnedHeightAcquisition is not null)
        {
            if (!_runtimeState.PendingOwnedHeightInspections.TryGetValue(camera.Id, out var pending))
                return Reject(command, SimulationCommandErrorCode.ExternalInspectionNotPending, "The owned height acquisition is closed.");
            var route = pending.Binding.Route;
            if (command.OwnedHeightAcquisition != pending.Acquisition
                || expected.ProjectSchema != pending.Binding.ProjectSchema || expected.SequenceId != route.SequenceId
                || expected.StepId != route.TriggerStepId || expected.AcquisitionId != pending.Acquisition.AcquisitionId
                || expected.FrameId != pending.Acquisition.FrameId || expected.InputSha256 != pending.Acquisition.InputSha256
                || expected.RecipeSha256 != pending.Binding.RecipeSha256 || expected.ConsumerBuild != pending.Binding.Consumer
                || expected.Unit != "mm" || expected.Modality != "ThreeD" || expected.InputKind != "HeightMap")
                return Reject(command, SimulationCommandErrorCode.ExternalInspectionCorrelationMismatch, "The result does not match its armed owned height acquisition.");
        }

        var decision = command.Status == ExternalInspectionResultStatus.Completed
            ? command.Outcome switch
            {
                ExternalInspectionOutcome.Pass => PlaceholderInspectionDecision.Pass,
                ExternalInspectionOutcome.Ng => PlaceholderInspectionDecision.Fail,
                _ => (PlaceholderInspectionDecision?)null
            }
            : null;
        var evidence = new VirtualCameraExternalResultEvidence(
            command.MessageChain.HandoffTransactionId,
            command.MessageChain.HandoffMessageId,
            command.MessageChain.AcknowledgementMessageId,
            command.MessageChain.ResultMessageId,
            command.MessageChain.ResultDocumentSha256,
            expected,
            command.Status,
            command.Outcome,
            command.RunId,
            decision);
        var admission = camera.ApplyExternalResult(evidence);
        if (!admission.IsAccepted)
        {
            var errorCode = admission.ErrorCode switch
            {
                VirtualCameraExternalResultAdmissionErrorCode.ConflictingDuplicate =>
                    SimulationCommandErrorCode.ExternalInspectionConflictingDuplicate,
                VirtualCameraExternalResultAdmissionErrorCode.AcquisitionMismatch or
                    VirtualCameraExternalResultAdmissionErrorCode.FrameMismatch =>
                    SimulationCommandErrorCode.ExternalInspectionAcquisitionMismatch,
                _ => SimulationCommandErrorCode.ExternalInspectionNotPending
            };
            return Reject(
                command,
                errorCode,
                $"Virtual camera '{expected.CameraId}' rejected the external Result: {admission.ErrorCode}.");
        }

        var detail = admission.IsIdempotent
            ? $"External Result {command.MessageChain.ResultMessageId:D} was already applied; no state changed."
            : admission.IsTerminalFailure
                ? $"External Result {command.MessageChain.ResultMessageId:D} entered fail-closed camera state; Reset is required."
                : $"External Result {command.MessageChain.ResultMessageId:D} applied to acquisition '{expected.AcquisitionId}'.";
        if (!admission.IsIdempotent && !admission.IsTerminalFailure && decision is not null)
            _runRecorder.Timing?.AcceptResponse(camera.Id, expected.AcquisitionId, camera.CurrentWorkpieceInstanceId,
                command.MessageChain.HandoffMessageId.ToString("N"),
                localResponse ? _runtimeState.NextTickIndex : CommandBoundaryTick,
                localResponse ? _runtimeState.NextSimulationTime : CommandBoundaryTime);
        if (localResponse)
            detail += $" request={command.MessageChain.HandoffMessageId:N}; frame={expected.FrameId}; product={camera.CurrentWorkpieceInstanceId}";
        EmitAtCommandBoundary(
            "Vision",
            admission.IsIdempotent
                ? "ExternalVisionResultReplayIgnored"
                : admission.IsTerminalFailure
                    ? "ExternalVisionResultFailedClosed"
                    : "ExternalVisionResultApplied",
            detail,
            command.CommandId);
        if (!localResponse && !admission.IsIdempotent
            && _runtimeState.AutomaticExternalInspectionEnabled
            && AutomaticRunRuntime.IsActive
            && !admission.IsTerminalFailure)
        {
            if (registeredHeight)
            {
                _runtimeState.CompleteOwnedHeightInspection(camera.Id);
                if (_runtimeState.IsAutomaticExternalInspectionWaiting) return Accept(command, detail);
            }
            else if (imageInspection)
            {
                _runtimeState.CompleteImageInspectionResponse(camera.Id);
                if (_runtimeState.IsAutomaticExternalInspectionWaiting) return Accept(command, detail);
            }
            else
                _runtimeState.ClearAutomaticExternalRequestPublished();
            var userPaused = SequenceRuntime.DebugState.CreateSnapshot().PauseReason
                == SequenceDebugPauseReason.User;
            _runMode = _runtimeState.AutomaticExternalResumeRealTime && !userPaused
                ? SimulationRunMode.RealTime
                : SimulationRunMode.Paused;
            EmitAtCommandBoundary(
                "AutomaticRun",
                _runMode == SimulationRunMode.RealTime
                    ? "AutomaticExternalInspectionResumed"
                    : "AutomaticExternalInspectionApplied",
                _runMode == SimulationRunMode.RealTime
                    ? "The automatic Sequence resumed after the external Result was applied."
                    : "The external Result was applied; the automatic Sequence remains paused.",
                command.CommandId);
        }
        else if (!localResponse && !admission.IsIdempotent
            && admission.IsTerminalFailure
            && _runtimeState.AutomaticExternalInspectionEnabled
            && AutomaticRunRuntime.IsActive)
        {
            if (registeredHeight)
            {
                CloseOwnedHeightRun(detail);
                return Accept(command, detail);
            }
            if (imageInspection)
            {
                CloseImageInspectionRun(detail);
                return Accept(command, detail);
            }

            if (command.Status == ExternalInspectionResultStatus.Failed
                && command.Outcome == ExternalInspectionOutcome.ExecutionError)
            {
                _runtimeState.MarkExternalInspectionFailureForRetry(expected.SequenceId);
            }

            _runtimeState.ClearAutomaticExternalRequestPublished();
            EmitAtCommandBoundary(
                "AutomaticRun",
                "AutomaticExternalInspectionFailedClosed",
                "The external Result failed closed; abort or reset is required before automatic continuation.",
                command.CommandId);
        }
        return Accept(command, detail);
    }

    private SimulationCommandResult ApplyArmAutomaticExternalInspection(
        ArmAutomaticExternalInspectionCommand command)
    {
        if (_runMode != SimulationRunMode.Paused)
        {
            return Reject(
                command,
                SimulationCommandErrorCode.InvalidRunMode,
                "Automatic external inspection can be armed only while the simulation is paused.");
        }

        var isAutomaticExternalInspectionRearm =
            _runtimeState.AutomaticExternalInspectionRearmRequired;
        if (AutomaticRunRuntime.IsActive
            && !isAutomaticExternalInspectionRearm)
        {
            return Reject(
                command,
                SimulationCommandErrorCode.AutomaticRunStartRejected,
                "Automatic external inspection cannot be armed while an automatic run is active.");
        }

        if (!SequenceRuntime.SequenceExecutors.ContainsKey(command.SequenceId))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.SequenceNotFound,
                $"Automatic sequence '{command.SequenceId}' is not configured.");
        }

        var authored = _ownedHeightInspection?.Routes ?? [];
        var bindings = command.OwnedHeightBindings.ToArray();
        if (authored.Count != bindings.Length || (authored.Count > 0 &&
            (command.SequenceId != AutomaticRunRuntime.Configuration?.SequenceId
                || command.Sources.Count != 0 || command.NumericalCameraIds.Count != authored.Count
                || authored.Any(route => bindings.Count(binding => binding.Route == route) != 1
                    || !command.NumericalCameraIds.Contains(route.CameraId))
                || bindings.Any(binding => binding.ProjectSchema != _ownedHeightInspection?.ProjectSchema
                    || binding.RecipeSha256.Length != 64 || !binding.RecipeSha256.All(Uri.IsHexDigit)))))
            return Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, "Owned height inspection requires all current lane bindings.");

        var imageRoutes = command.ImageRoutes.ToArray();
        if (imageRoutes.Length > 0 && (authored.Count > 0 || !AreValidImageInspectionRoutes(command, imageRoutes)))
            return Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, "External image inspection requires unambiguous blocking unit captures.");

        if (!_runtimeState.TryArmAutomaticExternalInspection(
            command.SequenceId,
            command.Sources,
            command.NumericalCameraIds,
            command.SingleStaticSourceTimeout,
            out var error))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.AutomaticRunStartRejected,
                error);
        }

        _runtimeState.OwnedHeightBindings = bindings.ToDictionary(binding => binding.Route.CameraId, StringComparer.Ordinal);
        _runtimeState.AutomaticImageRoutes = imageRoutes;

        if (isAutomaticExternalInspectionRearm)
        {
            _runtimeState.BeginAutomaticExternalInspection(
                command.SequenceId,
                resumeRealTime: true);
        }

        EmitAtCommandBoundary(
            "Vision",
            "AutomaticExternalInspectionArmed",
            $"Automatic external inspection sources were armed for sequence '{command.SequenceId}'.",
            command.CommandId);
        return Accept(command, "Automatic external inspection sources armed.");
    }

    private SimulationCommandResult ApplyFaultCommand(SimulationCommand command)
    {
        var outcome = FaultRuntime.Apply(
            command,
            new SimulationFaultCommandContext(
                Axes,
                SignalHub,
                MachineLayout,
                CommandBoundaryTick,
                CommandBoundaryTime, signalId => _executionConditions?.OwnsAnalog(signalId) == true));
        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationFaultCommandEvent>())
        {
            EmitAtCommandBoundary(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                command.CommandId);
        }

        return outcome.Result;
    }

    private SimulationCommandResult ApplyConditionScenarioCommand(SimulationCommand command)
    {
        if (_conditionScenarioHandlers is null)
            return Reject(command, SimulationCommandErrorCode.UnsupportedCommand, "Condition scenarios need the execution-condition module.");
        var outcome = _conditionScenarioHandlers.Start.Apply(
            command,
            new SimulationConditionScenarioCommandContext(
                ConditionScenarioRuntime.IsActive,
                CreateSnapshot(),
                SequenceRuntime.SequenceExecutors,
                CommandBoundaryTick,
                CommandBoundaryTime));
        if (outcome.State is { } state)
        {
            ConditionScenarioRuntime.ApplyStartState(state);
        }

        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationConditionScenarioCommandEvent>())
        {
            EmitAtCommandBoundary(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                command.CommandId);
        }

        return outcome.Result;
    }

    private SimulationCommandResult ApplySequenceCommand(SimulationCommand command)
    {
        if (command is StartSequenceCommand or RetrySequenceCommand && _executionConditionConfiguration is { } configuration
            && LocalInspectionRoute.RequiresLocalExternalResponder(configuration))
            return Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, "Start this recipe as an automatic run with the local inspection responder.");
        if (command is AbortSequenceCommand abort && _runtimeState.AutomaticExternalInspectionEnabled
            && _runtimeState.OwnedHeightBindings.Values.Any(binding => binding.Route.SequenceId == abort.SequenceId))
        {
            CloseOwnedHeightRun("The owned height inspection run was stopped.");
            return Accept(command, "The owned height inspection run was stopped.");
        }
        if (command is AbortSequenceCommand imageAbort && _runtimeState.AutomaticExternalInspectionEnabled
            && _runtimeState.AutomaticImageRoutes.Length > 0
            && (imageAbort.SequenceId == _activeSequenceId || _runtimeState.AutomaticImageRoutes.Any(route => route.SequenceId == imageAbort.SequenceId)))
        {
            CloseImageInspectionRun("The external image inspection run was stopped.");
            return Accept(command, "The external image inspection run was stopped.");
        }

        var outcome = _sequenceCommandHandler.Apply(
            command,
            new SimulationSequenceCommandContext(
                new SimulationSequenceCommandState(
                    _runMode,
                    _controlOwner,
                    _pendingSteps,
                    _activeSequenceId,
                    AutomaticRunRuntime.IsActive,
                    AutomaticRunRuntime.WaitingForRepeat,
                    AutomaticRunRuntime.RemainingDelayTicks,
                    ConditionScenarioRuntime.ScheduledFaultInterruptedAutomaticRun),
                SequenceRuntime.SequenceExecutors,
                FaultRuntime,
                SequenceRuntime.DebugState,
                CommandBoundaryTick,
                CommandBoundaryTime,
                _runtimeState.ResetRetrySequenceId,
                AutomaticRunRuntime.Configuration is not null,
                SequenceRuntime.UnitRunActive));
        if (outcome.State is { } state)
        {
            _runMode = state.RunMode;
            _controlOwner = state.ControlOwner;
            _pendingSteps = state.PendingSteps;
            _activeSequenceId = state.ActiveSequenceId;
            AutomaticRunRuntime.ApplySequenceState(state);
            ConditionScenarioRuntime.SetAutomaticRunInterruption(
                state.ConditionScheduledFaultInterruptedAutomaticRun);
            if (command is RetrySequenceCommand retrySequence
                && outcome.Result.IsAccepted
                && string.Equals(
                    _runtimeState.ResetRetrySequenceId,
                    retrySequence.SequenceId,
                    StringComparison.Ordinal))
            {
                _runtimeState.ClearResetRetrySequence();
                if (state.AutomaticRunActive)
                {
                    _runtimeState.MarkAutomaticExternalInspectionRearmRequired();
                }
            }
            if (command is AbortSequenceCommand && _runtimeState.IsImageGenerationWaiting)
            {
                CloseImageGenerationAfterAbort();
            }
            if (command is AbortSequenceCommand
                && _runtimeState.AutomaticExternalInspectionEnabled)
            {
                CloseAutomaticExternalInspectionAfterAbort();
            }
        }

        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationSequenceCommandEvent>())
        {
            EmitAtCommandBoundary(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                command.CommandId);
        }

        return outcome.Result;
    }

    private SimulationCommandResult ApplyAutomaticRunCommand(SimulationCommand command)
    {
        Action? activateExecutionConditions = null;
        if (command is StartAutomaticRunCommand runStart)
        {
            var start = _features.OnRunStarting(runStart);
            if (start.RejectionMessage is { } rejection)
                return Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, rejection);
            activateExecutionConditions = start.Activate;
        }
        bool localRequested = command is StartAutomaticRunCommand localStart
            && ExecutionConditionProviders.Factory?.DescribeOptions(localStart.ExecutionOptions)?.RequestsLocalResponder == true;
        if (command is StartAutomaticRunCommand { WaitForExternalResult: false }
            && _ownedHeightInspection is not null && !localRequested)
            return Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected, "Owned height inspection requires armed external results.");

        if (command is StartAutomaticRunCommand startCommand
            && startCommand.WaitForExternalResult
            && !_runtimeState.HasArmedAutomaticExternalInspection(
                AutomaticRunRuntime.Configuration?.SequenceId ?? string.Empty))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.AutomaticRunStartRejected,
                "Automatic external inspection must be armed with preflighted frame sources before the run starts.");
        }

        if (command is StartAutomaticRunCommand { FeedCountOverride: < 1 or > 100 })
        {
            return Reject(
                command,
                SimulationCommandErrorCode.AutomaticRunStartRejected,
                "Feed count override must be from 1 to 100.");
        }

        if (command is StartAutomaticRunCommand { CaptureCondition: { } capture }
            && (!double.IsFinite(capture.WpDx) || !double.IsFinite(capture.WpDz)))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.AutomaticRunStartRejected,
                "Capture condition workpiece offsets must be finite.");
        }

        if (command is StartAutomaticRunCommand { NgSampleOverride: false, NgSampleCameraId: not null })
        {
            return Reject(
                command,
                SimulationCommandErrorCode.AutomaticRunStartRejected,
                "NG sample camera requires the NG sample override.");
        }

        if (command is StartAutomaticRunCommand { ReplaceResetRetrySequenceId: { } retryId } recovery
            && (recovery.ExpectedRuntime is null
                || !string.Equals(_runtimeState.ResetRetrySequenceId, retryId, StringComparison.Ordinal)
                || !string.Equals(AutomaticRunRuntime.Configuration?.SequenceId, retryId, StringComparison.Ordinal)
                || recovery.WaitForExternalResult || recovery.FeedCountOverride != 1 || recovery.RepeatOverride != false
                || !recovery.BeginRealTime
                || _controlOwner != SimulationControlOwner.Definition || _runRecorder.ActiveRunId is not null
                || FaultRuntime.HasActiveFaults || _runtimeState.IsAutomaticExternalInspectionWaiting
                || _runtimeState.IsImageGenerationWaiting || _runtimeState.AutomaticExternalInspectionRearmRequired))
        {
            return Reject(command, SimulationCommandErrorCode.AutomaticRunStartRejected,
                "The explicit new cycle no longer matches the ready post-reset retry state.");
        }

        var outcome = _automaticRunCommandHandler.Apply(
            command,
            new SimulationAutomaticRunCommandContext(
                AutomaticRunRuntime.Configuration,
                AutomaticRunRuntime.CreateCommandState(
                    _runMode,
                    _controlOwner,
                    _pendingSteps,
                    _activeSequenceId),
                SignalHub,
                SequenceRuntime.SequenceExecutors,
                CommandBoundaryTick,
                CommandBoundaryTime,
                activateExecutionConditions));
        if (!outcome.Result.IsAccepted && !AutomaticRunRuntime.IsActive)
        {
            _features.OnRunStartFailed();
        }
        if (outcome.State is { } state)
        {
            _runMode = state.RunMode;
            _controlOwner = state.ControlOwner;
            _pendingSteps = state.PendingSteps;
            _activeSequenceId = state.ActiveSequenceId;
            AutomaticRunRuntime.ApplyCommandState(state);
            if (command is StartAutomaticRunCommand overrideCommand && outcome.Result.IsAccepted)
            {
                if (overrideCommand.ReplaceResetRetrySequenceId is not null)
                    _runtimeState.ClearResetRetrySequence();
                _features.OnRunStarted(overrideCommand);
                AutomaticRunRuntime.SetRepeatOverride(overrideCommand.RepeatOverride);
                _runtimeState.UnitMaterialFlow?.SetFeedCountOverride(overrideCommand.FeedCountOverride);
                _runtimeState.UnitMaterialFlow?.SetNgSampleOverride(overrideCommand.NgSampleOverride, overrideCommand.NgSampleCameraId);
                _runtimeState.UnitMaterialFlow?.SetCaptureCondition(overrideCommand.CaptureCondition);
            }

            if (command is StartAutomaticRunCommand acceptedStartCommand
                && acceptedStartCommand.WaitForExternalResult
                && outcome.Result.IsAccepted)
            {
                _runtimeState.BeginAutomaticExternalInspection(
                    state.ActiveSequenceId
                        ?? throw new InvalidOperationException(
                            "An accepted automatic external run must have an active sequence."),
                    acceptedStartCommand.BeginRealTime);
            }
        }

        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationAutomaticRunCommandEvent>())
        {
            EmitAtCommandBoundary(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                command.CommandId);
        }

        return outcome.Result;
    }

    private void Tick()
    {
        var eventTick = _runtimeState.NextTickIndex;
        var eventTime = _runtimeState.NextSimulationTime;
        var tickPoint = new SimulationTickPoint(eventTick, eventTime);

        _features.BeforePhysicalTick(tickPoint);

        if (_features.TryInterrupt(tickPoint) is { } interruption)
        {
            foreach (var axis in Axes) axis.Stop();
            interruption.StopRunningSequences?.Invoke();
            _runtimeState.UnitMaterialFlow?.CancelTransfers();
            _hardwareLineScan?.Cancel(SignalHub, eventTick, eventTime, interruption.CancelReason);
            TurnOffStrobeLights(eventTick, eventTime);
            FaultAutomaticRun(eventTick, eventTime, interruption.Message);
            _runMode = SimulationRunMode.Paused;
            _pendingSteps = 0;
            Emit("Sequence", "SequenceFaulted", interruption.Message, tickIndex: eventTick, simulationTime: eventTime);
            _runtimeState.AdvanceTick();
            PublishSnapshot();
            return;
        }

        var cylinderEffects = MachineLayout is null ? default : FaultRuntime.GetCylinderEffects();
        _physicalRuntimeTick.Advance(
            new SimulationPhysicalRuntimeTickContext(
                _settings.FixedStep,
                eventTick,
                eventTime,
                Axes,
                MachineLayout,
                cylinderEffects.TravelBlocked,
                Cameras,
                UnitCarrierInstanceIds: _runtimeState.UnitMaterialFlow?.CaptureSlots()
                    .Where(slot => slot.State == "Occupied" && slot.InstanceId is not null)
                    .ToDictionary(slot => slot.UnitId, slot => slot.InstanceId!, StringComparer.Ordinal),
                SignalHub: _runtimeState.SignalHub,
                LostExtendedSensorCylinderIds: cylinderEffects.ExtendedSensorLost,
                ExecutionConditions: _executionConditions));

        _features.AfterPhysicalTick(tickPoint);

        var pausedForAutomaticExternalInspection =
            PauseForAutomaticExternalInspectionIfNeeded(eventTick, eventTime);

        bool pausedAtEntry = AdvanceAutomaticRunRepeat(eventTick, eventTime);

        foreach (string tickSequenceId in pausedForAutomaticExternalInspection || pausedAtEntry ? Array.Empty<string>() : SequenceRuntime.TickSequenceIds(_activeSequenceId))
        {
            if (SequenceRuntime.SequenceExecutors.TryGetValue(tickSequenceId, out var executor)
                && executor.CaptureSnapshot() is { Status: SequenceExecutionStatus.Running } sequenceSnapshot)
            {
                var unitId = SequenceRuntime.CompiledSequences[tickSequenceId].UnitId;
                var materialFlow = _runtimeState.UnitMaterialFlow;
                var pendingBefore = unitId is null ? null : materialFlow?.PendingHandoffProduct(unitId, sequenceSnapshot.CurrentStepId);
                var productBefore = unitId is null ? null : pendingBefore ?? materialFlow?.InstanceId(unitId);
                string activeProgramId = sequenceSnapshot.ActiveSequenceId ?? tickSequenceId;
                var location = new StepLocation(activeProgramId, sequenceSnapshot.CurrentStepId);
                var stepTick = new SimulationSequenceStepTick(tickPoint, tickSequenceId, activeProgramId,
                    SequenceRuntime.CompiledSequences.GetValueOrDefault(activeProgramId), unitId, sequenceSnapshot, productBefore);
                bool tracksImagePath = _runtimeState.AutomaticExternalInspectionEnabled && _runtimeState.AutomaticImageRoutes.Length > 0;
                var imagePath = tracksImagePath && unitId is not null ? materialFlow?.ImageInspectionPath(unitId) : null;
                CompiledSequenceStep? currentStep = null;
                if (tracksImagePath && sequenceSnapshot.CurrentStepId is { } stepId
                    && stepTick.ActiveProgram?.TryGetStep(stepId, out currentStep) == true)
                {
                    if (sequenceSnapshot.ElapsedInStep == TimeSpan.Zero && currentStep is TriggerCameraStep trigger
                        && IsBlockingExternalImageCamera(trigger.CameraId))
                    {
                        var route = _runtimeState.AutomaticImageRoutes.FirstOrDefault(candidate => candidate.UnitId == unitId
                            && candidate.SequenceId == activeProgramId && candidate.TriggerStepId == stepId);
                        if (route is null || imagePath?.Require(route) != true)
                        {
                            CloseImageInspectionRun("A required image inspection could not be assigned to the product in its unit.");
                            break;
                        }
                    }
                    if (productBefore is not null && currentStep is UnitOperationStep { Action: SequenceStepAction.EjectUnitWorkpiece }
                        && (imagePath is null || imagePath.HasPending))
                    {
                        CloseImageInspectionRun("A product reached the exit before all required image inspections completed.");
                        break;
                    }
                }
                _features.BeforeSequenceStep(stepTick);
                var cycleOffset = AutomaticRunRuntime.IsActive && _activeSequenceId == tickSequenceId
                    ? AutomaticRunRuntime.CompletedCycleCount * sequenceSnapshot.RepeatCount : 0;
                var context = new DeterministicSequenceRuntimeContext(
                    SignalHub,
                    Axes,
                    Cameras,
                    eventTick,
                    eventTime,
                    EmitSequenceRuntimeEvent,
                    _runtimeState.AutomaticExternalInspectionEnabled,
                    _runtimeState.AutomaticExternalSources,
                    workpieceInstanceIdAccessor: componentId =>
                        _runtimeState.MachineLayout?.GetWorkpieceInstanceId(componentId),
                    workpieceFeedHandler: _runtimeState.FeedWorkpiece,
                    workpieceEjectHandler: _runtimeState.EjectWorkpiece,
                    unitMaterialFlow: _runtimeState.UnitMaterialFlow,
                    unitId: unitId,
                    numericalCameraIds: _runtimeState.AutomaticNumericalCameraIds,
                    captureInputProvider: _sequenceCapture is { } capture ? (cameraId => capture.CameraIds.Contains(cameraId)
                        && CameraCaptureInputResolver.Resolve(capture.Project, _runtimeState.CreateSnapshot(), cameraId, VirtualCameraCaptureMode.Scene) is { Error: CameraCaptureInputError.None, Input: { } input } ? input : null) : null,
                    captureWaitProvider: _sequenceCapture is { } waitCapture ? (cameraId => waitCapture.CameraIds.Contains(cameraId)
                        && AcquisitionRuntime.Provider?.ShouldWait(waitCapture.Project, _runtimeState.CreateSnapshot(), cameraId) == true) : null,
                    responseSignalProvider: _sequenceCapture is { } responseCapture ? ((signalId, on) =>
                        responseCapture.Project.Devices.Select(device => device.Cylinder)
                            .FirstOrDefault(cylinder => cylinder?.ExtendCommandChannelId == signalId) is { } cylinder
                            ? (on ? cylinder.ExtendedSensorChannelId : cylinder.RetractedSensorChannelId) is { Length: > 0 } sensor ? sensor : null : null) : null,
                    hardwareLineScan: _hardwareLineScan,
                    ownedCaptureInputProvider: _sequenceCapture is { } ownedCapture
                        ? ((cameraId, unitId, componentId, instanceId, useUnitSlot) =>
                            ownedCapture.CameraIds.Contains(cameraId) && ownedCapture.Project.Devices.Any(device =>
                                device.Id == cameraId && CameraCaptureInputResolver.RequestsOwnedScene(device))
                                ? CameraCaptureInputResolver.ResolveOwnedSequence(ownedCapture.Project, _runtimeState.CreateSnapshot(),
                                    cameraId, unitId, componentId, instanceId, useUnitSlot)
                                : null)
                        : null,
                    recordAcceptedCapture: RecordAcceptedSequenceCapture,
                    cycleOffset: cycleOffset,
                    signalSourceFaultProvider: signalId => _runtimeState.MachineLayout?.IndexTableFault(signalId),
                    executionConditions: _executionConditions,
                    location: location,
                    cameraConditions: _cameraExecutionConditions,
                    timing: _runRecorder.Timing,
                    recordAnalogComparison: _runRecorder.RecordAnalogComparison);
                // A replay mismatch must stop even when this step or a parent call has an error route.
                var execution = MatchesReplayCapture(stepTick, cycleOffset)
                    ? executor.Tick(_settings.FixedStep, context)
                    : executor.Interrupt("Saved capture path changed.", "RunHistory.Replay.PathInterrupted",
                        new SequenceContextError(SequenceContextErrorCode.Rejected, "No matching recorded capture."));
                var productAfter = unitId is null ? null : materialFlow?.PendingHandoffProduct(unitId, sequenceSnapshot.CurrentStepId)
                    ?? pendingBefore ?? materialFlow?.InstanceId(unitId);
                _features.AfterSequenceTick(stepTick, execution, productAfter);
                if (imagePath is not null && execution.Transitioned && execution.Error is not null
                    && execution.Snapshot.Status == SequenceExecutionStatus.Running)
                {
                    _runRecorder.RecordConditionStep(sequenceSnapshot, execution, productBefore, productAfter, eventTime, _settings.FixedStep, true, _runtimeState.Axes);
                    CloseImageInspectionRun("An execution error interrupted the product inspection path.");
                    break;
                }
                bool stoppedOnFault = false;
                if (execution.Transitioned)
                {
                    if (imagePath is not null && unitId is not null && execution.Error is null)
                    {
                        if (currentStep is WaitVisionResultStep wait && wait.FailureStepId != wait.NextStepId && execution.CurrentStepId == wait.FailureStepId)
                            imagePath.AllowReinspection(unitId, wait.CameraId);
                        if (currentStep is BranchInspectionStep branch && branch.FailureStepId != branch.NextStepId && execution.CurrentStepId == branch.FailureStepId)
                            imagePath.AllowReinspection(unitId, cameraId: null);
                    }
                    var previousSequenceId = execution.PreviousSequenceId ?? tickSequenceId;
                    var currentSequenceId = execution.CurrentSequenceId ?? tickSequenceId;
                    var transitionMessage = string.Equals(
                            previousSequenceId,
                            currentSequenceId,
                            StringComparison.Ordinal)
                        ? $"{currentSequenceId}: {execution.PreviousStepId} -> {execution.CurrentStepId}."
                        : $"{previousSequenceId}:{execution.PreviousStepId} -> "
                          + $"{currentSequenceId}:{execution.CurrentStepId}.";
                    Emit(
                        "Sequence",
                        "SequenceStepTransition",
                        transitionMessage,
                        tickIndex: eventTick,
                        simulationTime: eventTime);
                    PauseAtSequenceDebugBoundary(execution, eventTick, eventTime);
                }

                if (execution.Snapshot.Status == SequenceExecutionStatus.Completed && !SequenceRuntime.UnitRunActive)
                {
                    if (_runtimeState.UnitMaterialFlow is { Enabled: true, Supply.TargetCount: not null } material
                        && (material.Supply.FedCount != material.Supply.TargetCount || material.HasInFlight &&
                            !material.CanCompleteAtNamedFeedLimit(SequenceRuntime.CompiledSequences[tickSequenceId].UnitId, execution.PreviousStepId)))
                    {
                        var rejected = executor.RejectMaterialCompletion("Supply sequences ended before the requested quantity was fed and every product exited.");
                        Emit("Sequence", "SequenceFaulted", rejected.Error!.Message, tickIndex: eventTick, simulationTime: eventTime);
                        FaultAutomaticRun(eventTick, eventTime);
                        PauseCompletedSemanticStep(SequenceDebugPauseReason.SequenceFaulted, execution.Snapshot.CurrentStepId, eventTick, eventTime);
                        _runMode = SimulationRunMode.Paused;
                        continue;
                    }
                    Emit(
                        "Sequence",
                        "SequenceCompleted",
                        $"{_activeSequenceId} completed.",
                        tickIndex: eventTick,
                        simulationTime: eventTime);
                    CompleteAutomaticRunCycle(eventTick, eventTime);
                    PauseCompletedSemanticStep(
                        SequenceDebugPauseReason.SequenceCompleted,
                        execution.Snapshot.CurrentStepId,
                        eventTick,
                        eventTime);
                }
                else if (execution.Snapshot.Status == SequenceExecutionStatus.Faulted)
                {
                    bool wasExecuting = AutomaticRunRuntime.IsActive || SequenceRuntime.UnitRunActive;
                    SequenceRuntime.AbortUnitRun();
                    _runtimeState.UnitMaterialFlow?.CancelTransfers();
                    _hardwareLineScan?.Cancel(SignalHub, eventTick, eventTime, "sequence faulted");
                    TurnOffStrobeLights(eventTick, eventTime); // spec5 551: 알람이면 스트로브 조명 OFF(상시 조명은 그대로)
                    Emit(
                        "Sequence",
                        "SequenceFaulted",
                        execution.Error?.Message ?? $"{_activeSequenceId} faulted.",
                        tickIndex: eventTick,
                        simulationTime: eventTime);
                    FaultAutomaticRun(eventTick, eventTime);
                    stoppedOnFault = wasExecuting && !AutomaticRunRuntime.IsActive && !SequenceRuntime.UnitRunActive;
                    if (stoppedOnFault || !wasExecuting && sequenceSnapshot.Status == SequenceExecutionStatus.Running)
                        CaptureCylinderStop(execution.Error, eventTick, eventTime);
                    PauseCompletedSemanticStep(
                        SequenceDebugPauseReason.SequenceFaulted,
                        execution.Snapshot.CurrentStepId,
                        eventTick,
                        eventTime);
                }
                _runRecorder.RecordConditionStep(sequenceSnapshot, execution, productBefore, productAfter, eventTime, _settings.FixedStep, stoppedOnFault, _runtimeState.Axes);
            }

        }
        AdvancePickPlaceWorkpiece(eventTick, eventTime);
        PauseForImageGenerationIfNeeded(eventTick, eventTime);

        _runtimeState.AdvanceTick();
        PublishSnapshot();
    }

    private bool MatchesReplayCapture(in SimulationSequenceStepTick tick, long cycleOffset)
    {
        if (tick.Snapshot.CurrentStepId is not { } id || tick.ActiveProgram is not { } program
            || !program.TryGetStep(id, out var step) || step is not TriggerCameraStep trigger) return true;
        var camera = Cameras.FirstOrDefault(item => item.Id == trigger.CameraId);
        if (camera?.Configuration.ReplayLocations is not { } locations) return true;
        if (camera.AcceptedCaptureCount >= locations.Count || camera.Configuration.ImageSet?.Items.Count != locations.Count
            || camera.Configuration.PixelInspection?.Kind == CameraPixelInspectionKind.Text) return false;
        var expected = locations[(int)camera.AcceptedCaptureCount];
        return expected.SequenceId == tick.ActiveProgramId && expected.StepId == id && expected.UnitId == tick.UnitId
            && expected.Cycle == cycleOffset + tick.Snapshot.CompletedCycles + 1;
    }

    private bool PauseForAutomaticExternalInspectionIfNeeded(
        long eventTick,
        TimeSpan eventTime)
    {
        if (!_runtimeState.AutomaticExternalInspectionEnabled
            || !AutomaticRunRuntime.IsActive
            || _runMode == SimulationRunMode.Paused
            || _runtimeState.AutomaticExternalRequestPublished)
        {
            return false;
        }

        if (_runtimeState.OwnedHeightBindings.Count > 0)
            return PauseForOwnedHeightInspection(eventTick, eventTime);
        if (_runtimeState.AutomaticImageRoutes.Length > 0)
            return PauseForImageInspections(eventTick, eventTime);

        var camera = Cameras.FirstOrDefault(candidate =>
            candidate.State == VirtualCameraState.AwaitingExternalResult);
        if (camera is null)
        {
            return false;
        }

        _runMode = SimulationRunMode.Paused;
        if (!SequenceRuntime.TryGetCurrentVisionWaitTimeout(
                _activeSequenceId,
                out var sequenceId,
                out var stepId,
                out var simulationTimeout))
        {
            FailAutomaticExternalInspectionConfiguration(
                eventTick,
                eventTime,
                camera.Id,
                "The active automatic Sequence is not waiting on a positively timed WaitVisionResult step.");
            return true;
        }

        // 카메라별 검사 설정이 있으면 그 응답 타임아웃이 스텝 타임아웃보다 우선한다.
        if (camera.ExternalResultTimeoutSeconds is { } cameraTimeoutSeconds) simulationTimeout = TimeSpan.FromSeconds(cameraTimeoutSeconds);
        _runtimeState.MarkAutomaticExternalRequestPublished(_runtimeState.SingleStaticSourceInspectionTimeout ?? simulationTimeout);
        Emit(
            "Vision",
            "AutomaticExternalInspectionRequestReady",
            $"Automatic external inspection is waiting for {camera.Id} frame " +
            $"{camera.CaptureSnapshot().CurrentAcquisitionId}; sequence={sequenceId}; " +
            $"step={stepId}; simulationTimeoutMs={FormatMilliseconds(_runtimeState.SingleStaticSourceInspectionTimeout ?? simulationTimeout)}.",
            tickIndex: eventTick,
            simulationTime: eventTime);
        return true;
    }

    private bool PauseForOwnedHeightInspection(long eventTick, TimeSpan eventTime)
    {
        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var camera in Cameras.Where(camera => camera.State == VirtualCameraState.AwaitingExternalResult))
        {
            var frame = camera.CaptureSnapshot();
            if (!_runtimeState.OwnedHeightBindings.TryGetValue(camera.Id, out var binding)
                || !SequenceRuntime.TryGetCurrentVisionWaitTimeout(binding.Route.SequenceId, out var sequenceId, out var waitId, out var timeout)
                || sequenceId != binding.Route.SequenceId || waitId != binding.Route.WaitStepId
                || frame.NumericalInput?.RegisteredExternalPayloadSha256 is not { } hash
                || frame.FrameEvidence is not { } evidence || frame.CurrentAcquisitionId != evidence.FrameId
                || frame.WorkpieceId is not { } productId
                || _runtimeState.UnitMaterialFlow?.CaptureSlots().Any(slot =>
                    slot.UnitId == binding.Route.UnitId && slot.InstanceId == productId) != true)
            {
                CloseOwnedHeightRun($"The registered height acquisition for '{camera.Id}' did not match its armed lane.");
                return true;
            }

            if (camera.ExternalResultTimeoutSeconds is { } seconds) timeout = TimeSpan.FromSeconds(seconds);
            _runtimeState.PendingOwnedHeightInspections.Add(camera.Id, new(binding,
                new(binding.Route, productId, evidence.FrameId, evidence.FrameId, hash),
                ResolveAutomaticExternalInspectionWallTimeout(_settings.AutomaticExternalInspectionWallTimeout, timeout), startedAt));
        }

        var pending = _runtimeState.PendingOwnedHeightInspections.Values;
        if (pending.Count == 0) return false;
        _runMode = SimulationRunMode.Paused;
        _runtimeState.MarkAutomaticExternalRequestPublished(pending.Min(item => item.Timeout));
        Emit("Vision", "AutomaticExternalInspectionRequestReady",
            $"Automatic external height inspection waiting for {string.Join(", ", pending.Select(item => item.Acquisition.Route.CameraId))}.",
            tickIndex: eventTick, simulationTime: eventTime);
        return true;
    }

    private bool AreValidImageInspectionRoutes(ArmAutomaticExternalInspectionCommand command, AutomaticImageInspectionRoute[] routes) =>
        _runtimeState.UnitMaterialFlow?.Enabled == true && command.SequenceId == AutomaticRunRuntime.Configuration?.SequenceId
        && command.Sources.Count == 0 && command.SingleStaticSourceTimeout is null
        && command.NumericalCameraIds.ToHashSet(StringComparer.Ordinal).SetEquals(routes.Select(route => route.CameraId))
        && routes.DistinctBy(route => (route.SequenceId, route.WaitStepId)).Count() == routes.Length
        && routes.GroupBy(route => route.CameraId).All(camera => camera.Select(route => route.SequenceId).Distinct(StringComparer.Ordinal).Count() == 1
            && IsBlockingExternalImageCamera(camera.Key))
        && SequenceRuntime.CompiledSequences.Values.Where(sequence => sequence.UnitId is not null).All(sequence =>
            sequence.Steps.OfType<TriggerCameraStep>().Where(step => IsBlockingExternalImageCamera(step.CameraId)).All(step =>
                routes.Any(route => route.SequenceId == sequence.Id && route.TriggerStepId == step.Id)))
        && routes.All(route => SequenceRuntime.CompiledSequences.TryGetValue(route.SequenceId, out var sequence)
            && sequence.UnitId == route.UnitId
            && sequence.TryGetStep(route.TriggerStepId, out var triggerStep)
            && triggerStep is TriggerCameraStep trigger && trigger.CameraId == route.CameraId
            && trigger.RecipeId == route.CameraRecipe && trigger.NextStepId == route.WaitStepId
            && sequence.TryGetStep(route.WaitStepId, out var waitStep)
            && waitStep is WaitVisionResultStep wait && wait.CameraId == route.CameraId && wait.Timeout > TimeSpan.Zero);

    private bool IsBlockingExternalImageCamera(string cameraId) => Cameras.Any(camera => camera.Id == cameraId
        && camera.InspectionProvider == CameraInspectionProvider.External2D && !camera.SkipsExternalInspection);

    private void RecordAcceptedSequenceCapture(string camera, string acquisition, string? unit, string sequence, string step, long cycle)
    {
        _runRecorder.RecordAcceptedSequenceCapture(camera, acquisition, unit, sequence, step, cycle);
        if (_runtimeState.AutomaticExternalInspectionEnabled
            && _runtimeState.AutomaticImageRoutes.FirstOrDefault(route => route.UnitId == unit && route.SequenceId == sequence
                && route.TriggerStepId == step && route.CameraId == camera) is { } route)
            _runtimeState.ImageInspectionCaptures[camera] = (route, acquisition);
    }

    private bool PauseForImageInspections(long eventTick, TimeSpan eventTime)
    {
        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var camera in Cameras.Where(camera => camera.State == VirtualCameraState.AwaitingExternalResult))
        {
            var frame = camera.CaptureSnapshot();
            if (!_runtimeState.ImageInspectionCaptures.Remove(camera.Id, out var capture)
                || frame.CurrentAcquisitionId != capture.AcquisitionId || frame.FrameEvidence is not { } evidence
                || evidence.FrameId != capture.AcquisitionId || frame.WorkpieceId is not { } productId
                || _runtimeState.UnitMaterialFlow?.InstanceId(capture.Route.UnitId) != productId
                || !SequenceRuntime.TryGetCurrentVisionWaitTimeout(capture.Route.SequenceId, out var sequenceId, out var waitId, out var timeout)
                || sequenceId != capture.Route.SequenceId || waitId != capture.Route.WaitStepId)
            {
                CloseImageInspectionRun("An external image acquisition did not match its armed unit and wait step.");
                return true;
            }

            if (camera.ExternalResultTimeoutSeconds is { } seconds) timeout = TimeSpan.FromSeconds(seconds);
            var wallTimeout = ResolveAutomaticExternalInspectionWallTimeout(_settings.AutomaticExternalInspectionWallTimeout, timeout);
            int timeoutMs = (int)Math.Clamp(Math.Ceiling(wallTimeout.TotalMilliseconds), 1, int.MaxValue);
            var acquisition = new AutomaticImageInspectionAcquisition(capture.Route, productId, capture.AcquisitionId, evidence.ContentSha256, timeoutMs);
            if (_runtimeState.UnitMaterialFlow?.ImageInspectionPath(capture.Route.UnitId)?.Bind(acquisition) != true)
            {
                CloseImageInspectionRun("An external image acquisition did not match a pending inspection for its product.");
                return true;
            }
            _runtimeState.PendingImageInspections.Add(camera.Id, new(acquisition, wallTimeout, startedAt));
        }

        var pending = _runtimeState.PendingImageInspections.Values;
        if (pending.Count == 0) return false;
        _runMode = SimulationRunMode.Paused;
        _runtimeState.MarkAutomaticExternalRequestPublished(pending.Min(item => item.Timeout));
        Emit("Vision", "AutomaticExternalInspectionRequestReady", "The automatic run is awaiting external image results.",
            tickIndex: eventTick, simulationTime: eventTime);
        return true;
    }

    private void AdvanceConditionScenario(long eventTick, TimeSpan eventTime)
    {
        if (!ConditionScenarioRuntime.IsActive)
        {
            return;
        }

        var scenarioTick = ConditionScenarioRuntime.ExecutedTicks;
        AdvanceConditionScheduledFault(scenarioTick, eventTick, eventTime);
        foreach (var operationEvent in ConditionScenarioRuntime.Advance())
        {
            Emit(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                tickIndex: eventTick,
                simulationTime: eventTime);
        }
    }

    private void AdvanceConditionScheduledFault(
        long scenarioTick,
        long eventTick,
        TimeSpan eventTime)
    {
        var schedule = ConditionScenarioRuntime.Schedule;
        if (schedule is null)
        {
            return;
        }

        if (scenarioTick == ConditionScenarioRuntime.ScheduledInjectionTick)
        {
            _runtimeState.SetCommandBoundary(eventTick, eventTime);
            var outcome = _conditionScenarioHandlers!.Inject.Apply(
                new SimulationConditionScheduledFaultInjectionContext(
                    schedule,
                    scenarioTick,
                    Axes,
                    SignalHub,
                    MachineLayout,
                    FaultRuntime,
                    CommandBoundaryTick,
                    CommandBoundaryTime));
            ConditionScenarioRuntime.ApplyScheduledFaultInjectionOutcome(outcome);
            foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationConditionScheduledFaultInjectionEvent>())
            {
                Emit(
                    operationEvent.Category,
                    operationEvent.Code,
                    operationEvent.Message,
                    operationEvent.CommandId,
                    eventTick,
                    eventTime);
            }

            return;
        }

        if (ConditionScenarioRuntime.ScheduledFaultActive
            && scenarioTick == ConditionScenarioRuntime.ScheduledRecoveryTick)
        {
            ClearConditionScheduledFault(eventTick, eventTime, restartSequence: true);
        }
    }

    private void ClearConditionScheduledFault(
        long eventTick,
        TimeSpan eventTime,
        bool restartSequence,
        string? commandId = null)
    {
        var schedule = ConditionScenarioRuntime.Schedule;
        if (!ConditionScenarioRuntime.ScheduledFaultActive || schedule is null)
        {
            return;
        }

        _runtimeState.SetCommandBoundary(eventTick, eventTime);
        var outcome = _conditionScenarioHandlers!.Recover.Apply(
            CreateConditionScheduledFaultRecoveryContext(restartSequence, commandId));
        if (outcome.State is { } state)
        {
            ConditionScenarioRuntime.ApplyScheduledFaultRecoveryState(
                state.ScheduledFaultActive,
                state.InterruptedAutomaticRun);
            _activeSequenceId = state.ActiveSequenceId;
            _controlOwner = state.ControlOwner;
            AutomaticRunRuntime.ApplyRecoveryState(state);
        }

        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationConditionScheduledFaultRecoveryEvent>())
        {
            Emit(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                operationEvent.CommandId,
                eventTick,
                eventTime);
        }
    }

    private SimulationConditionScheduledFaultRecoveryContext CreateConditionScheduledFaultRecoveryContext(
        bool restartSequence,
        string? commandId) =>
        new(
            ConditionScenarioRuntime.Schedule,
            restartSequence,
            commandId,
            new SimulationConditionScheduledFaultRecoveryState(
                ConditionScenarioRuntime.ScheduledFaultActive,
                ConditionScenarioRuntime.ScheduledFaultInterruptedAutomaticRun,
                _activeSequenceId,
                _controlOwner,
                AutomaticRunRuntime.IsActive,
                AutomaticRunRuntime.WaitingForRepeat,
                AutomaticRunRuntime.RemainingDelayTicks),
            Axes,
            SignalHub,
            MachineLayout,
            SequenceRuntime.SequenceExecutors,
            FaultRuntime,
            CommandBoundaryTick,
            CommandBoundaryTime);

    private bool AdvanceAutomaticRunRepeat(long eventTick, TimeSpan eventTime)
    {
        var outcome = _automaticRunCycleHandler.AdvanceRepeat(CreateAutomaticRunCycleContext());
        ApplyAutomaticRunCycleOutcome(outcome, eventTick, eventTime);
        if (outcome.Events?.Any(operationEvent => operationEvent.Code == "AutomaticRunCycleRestarted") == true)
        {
            if (_activeSequenceId is { } sequenceId && SequenceRuntime.CompiledSequences.GetValueOrDefault(sequenceId)?.UnitId is not null) _runtimeState.BeginUnitRun(continueSampling: true);
            SequenceRuntime.BeginUnitRun(_activeSequenceId);
            if (outcome.FaultDetail is null) return PauseAtInitialBreakpoint(eventTick, eventTime);
        }
        if (outcome.FaultDetail is not null)
        {
            FaultAutomaticRun(eventTick, eventTime, outcome.FaultDetail);
        }
        return false;
    }

    private void CompleteAutomaticRunCycle(long eventTick, TimeSpan eventTime)
    {
        var outcome = _automaticRunCycleHandler.Complete(CreateAutomaticRunCycleContext());
        ApplyAutomaticRunCycleOutcome(outcome, eventTick, eventTime);
    }

    private SimulationAutomaticRunCycleContext CreateAutomaticRunCycleContext() =>
        AutomaticRunRuntime.CreateCycleContext(_activeSequenceId, SequenceRuntime.SequenceExecutors);

    private void ApplyAutomaticRunCycleOutcome(
        SimulationAutomaticRunCycleOutcome outcome,
        long eventTick,
        TimeSpan eventTime)
    {
        if (outcome.State is { } state)
        {
            _activeSequenceId = state.ActiveSequenceId;
            AutomaticRunRuntime.ApplyCycleState(state);
            if (!state.AutomaticRunActive)
            {
                _features.OnRunClosed();
                _runtimeState.ClearAutomaticExternalInspection(clearSources: true);
            }
        }

        foreach (var operationEvent in outcome.Events ?? Array.Empty<SimulationAutomaticRunCycleEvent>())
        {
            Emit(
                operationEvent.Category,
                operationEvent.Code,
                operationEvent.Message,
                tickIndex: eventTick,
                simulationTime: eventTime);
        }
    }

    private void TurnOffStrobeLights(long eventTick, TimeSpan eventTime)
    {
        foreach (var lightId in Cameras.Select(camera => camera.StrobeLightChannelId).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            var write = SignalHub.SetDigitalOutput(lightId, false, SignalWriteOwner.EmbeddedSequence);
            if (write.IsAccepted && write.StateChanged) Emit("I/O", "DigitalOutputChanged", $"{lightId} = OFF.", tickIndex: eventTick, simulationTime: eventTime);
        }
    }

    // The automatic run stops as a whole here, so conveyors it left running would keep carrying products
    // after the alarm. Only Run outputs written by the sequence are turned OFF: a user-forced value still wins,
    // and vacuum, cylinders, always-on lights, positions and time stay as they are. An error branch that keeps
    // the recipe running never reaches this method. The physical step of this tick has already run, so the
    // conveyor state is re-read without moving anything to keep the command and the display in one snapshot.
    private void StopConveyorsForAutomaticRunFault(long eventTick, TimeSpan eventTime)
    {
        if (MachineLayout is not { } layout) return;
        foreach (var runId in layout.ConveyorRunCommandChannelIds)
        {
            var write = SignalHub.SetDigitalOutput(runId, false, SignalWriteOwner.EmbeddedSequence);
            if (write.IsAccepted && write.StateChanged) Emit("I/O", "DigitalOutputChanged", $"{runId} = OFF.", tickIndex: eventTick, simulationTime: eventTime);
        }

        foreach (var transition in layout.SyncConveyorCommands())
        {
            Emit(
                "Conveyor",
                "ConveyorStateChanged",
                $"{transition.ComponentId}: {(transition.PreviousRunning ? "RUNNING" : "STOPPED")} {transition.PreviousDirection} -> "
                + $"{(transition.CurrentRunning ? "RUNNING" : "STOPPED")} {transition.CurrentDirection} "
                + $"at {transition.SpeedUnitsPerSecond:F3} units/s.",
                tickIndex: eventTick,
                simulationTime: eventTime);
        }
    }

    private void FaultAutomaticRun(
        long eventTick,
        TimeSpan eventTime,
        string? detail = null)
    {
        if (!AutomaticRunRuntime.IsActive)
        {
            return;
        }

        ConditionScenarioRuntime.CaptureAutomaticRunInterruption(_activeSequenceId);

        AutomaticRunRuntime.MarkFaulted();
        _features.OnRunClosed();
        StopConveyorsForAutomaticRunFault(eventTick, eventTime);
        _runtimeState.ClearAutomaticExternalInspection(clearSources: true);
        Emit(
            "AutomaticRun",
            "AutomaticRunFaulted",
            detail ?? "The automatic sequence faulted.",
            tickIndex: eventTick,
            simulationTime: eventTime);
    }

    private void ResetRuntime()
    {
        _features.OnRunClosed();
        _runRecorder.Stop();
        if (MachineLayout is { } layout) layout.MaterialPlacement = null;
        _hardwareLineScan?.Cancel(SignalHub, CommandBoundaryTick, CommandBoundaryTime, "runtime reset");
        _runtimeState.Reset();
        _features.OnRuntimeReset();
        if (_cylinderStop is { Record.AfterReset: null } stop && CaptureCylinderSignals(stop.Cylinder) is { } reset)
        {
            _cylinderStop = (stop.Record with { AfterReset = reset }, stop.Cylinder, stop.RunId);
            if (stop.RunId is { } runId)
                _runRecorder.RecordCylinderReset(runId, reset);
        }
    }

    private void CaptureCylinderStop(SequenceExecutionError? error, long tick, TimeSpan time)
    {
        _cylinderStop = null;
        _runRecorder.RecordCylinderStop(null);
        if (error is not { Code: SequenceExecutionErrorCode.StepTimedOut, StepId: { } stepId }
            || !SequenceRuntime.CompiledSequences.TryGetValue(error.SequenceId, out var sequence)
            || !sequence.TryGetStep(stepId, out var step)
            || step is not WaitSignalStep { ExpectedValue: true, Condition: null } wait)
            return;
        var cylinders = _executionConditionConfiguration?.Layout?.Components.OfType<PneumaticCylinderRuntimeConfiguration>()
            .Where(cylinder => cylinder.ExtendedSensorChannelId == wait.SignalId || cylinder.RetractedSensorChannelId == wait.SignalId)
            .Take(2).ToArray();
        if (cylinders is not [var cylinder] || CaptureCylinderSignals(cylinder) is not { } signals) return;
        // The waited-on input must actually be missing at the stop boundary.
        if (wait.SignalId == cylinder.ExtendedSensorChannelId ? signals.ExtendedInput : signals.RetractedInput) return;
        var record = new RunCylinderStopRecord(error.SequenceId, stepId, cylinder.Id, tick, time.TotalSeconds, signals);
        _cylinderStop = (record, cylinder, _runRecorder.ActiveRunId);
        _runRecorder.RecordCylinderStop(record);
    }

    private CylinderStopSignals? CaptureCylinderSignals(PneumaticCylinderRuntimeConfiguration cylinder)
    {
        var signals = SignalHub.CaptureSnapshot().Signals;
        var command = signals.FirstOrDefault(signal => signal.Id == cylinder.ExtendCommandChannelId);
        var advanced = signals.FirstOrDefault(signal => signal.Id == cylinder.ExtendedSensorChannelId);
        var retracted = signals.FirstOrDefault(signal => signal.Id == cylinder.RetractedSensorChannelId);
        return command is not null && advanced is not null && retracted is not null
            ? new(command.Value, advanced.Value, retracted.Value) : null;
    }

    private void SetExecutionConditionBoundary(long tick, TimeSpan time)
    {
        (_executionConditionTick, _executionConditionTime) = (tick, time);
        _executionConditions?.SetBoundary(tick, time);
    }

    // 0-d: 실행 조건 기능의 실행 시작 처리. ApplyAutomaticRunCommand에 있던 코드를 그대로 옮겼다.
    // 거절이면 사유를, 받아들이면 자동 실행이 실제로 시작될 때 부를 활성화 처리를 돌려준다.
    private SimulationRunStart PrepareExecutionConditions(StartAutomaticRunCommand command)
    {
        var conditionFactory = ExecutionConditionProviders.Factory;
        var options = conditionFactory?.DescribeOptions(command.ExecutionOptions);
        if (command.ExecutionOptions is not null && (conditionFactory is null || options is null))
            return SimulationRunStart.Rejected("Execution conditions need the execution-condition module.");
        bool localRequested = options?.RequestsLocalResponder == true;
        if (!localRequested && _executionConditionConfiguration is { } configuration
            && LocalInspectionRoute.RequiresLocalExternalResponder(configuration))
            return SimulationRunStart.Rejected("This recipe requires the local inspection responder.");
        if (command.ExecutionOptions is { } conditions && conditionFactory is not null && options is not null && (options.HasRules || localRequested))
        {
            if (_executionConditionConfiguration is null)
                return SimulationRunStart.Rejected("Execution conditions require a configured recipe runtime.");
            if (localRequested && (string.IsNullOrWhiteSpace(ProjectId) || command.WaitForExternalResult
                || _runtimeState.HasArmedAutomaticExternalInspection(AutomaticRunRuntime.Configuration?.SequenceId ?? string.Empty)
                || !conditionFactory.CanUseLocalResponder(_executionConditionConfiguration, conditions)))
                return SimulationRunStart.Rejected("The local inspection responder needs a supported virtual recipe and a run without an armed external inspection.");
            var errors = conditionFactory.ValidateOptions(_executionConditionConfiguration, conditions);
            if (errors.Count != 0)
                return SimulationRunStart.Rejected(string.Join(" ", errors));
            foreach (var force in options.ForcedInputs)
                if (SignalHub.CaptureSnapshot().TryGetSignal(force.TargetId, out var signal) && signal?.OverrideValue is not null)
                    return SimulationRunStart.Rejected($"Execution condition '{force.Id}' conflicts with an active force on '{force.TargetId}'.");
            return SimulationRunStart.Activating(() =>
            {
                ClearExecutionConditions();
                _runRecorder.ArmExecutionOptions(options.Recording);
                var runtime = conditionFactory.CreatePort(conditions, _settings.FixedStep, new ExecutionConditionPortContext(SignalHub,
                    signalId => FindConditionSignalSteps(conditionFactory, signalId),
                    ApplyExecutionConditionForce, RecordExecutionCondition, _executionConditionConfiguration!.Layout,
                    signalId => MachineLayout?.RobotMoveProduct(signalId), ApplyExecutionConditionEquipmentFault,
                    FaultRuntime.ControlsAnalogInput,
                    signalId => MachineLayout?.PublishPressureReadiness(signalId), NoteDelayedPusherCommand));
                _executionConditions = runtime;
                if (localRequested || options.UsesCamera)
                    _cameraExecutionConditions = conditionFactory.CreateCameraPort(runtime, conditions, _executionConditionConfiguration!);
                if (MachineLayout is { } layout && options.UsesConveyorSlip)
                {
                    var slipSteps = conditionFactory.GetConveyorSlipTargets(_executionConditionConfiguration!)
                        .ToDictionary(target => target.TargetId, target => target.Steps, StringComparer.Ordinal);
                    layout.ConveyorMaterialSlip = travel => runtime.SelectConveyorSlip(travel,
                        targetId => FindConditionConveyorSteps(slipSteps[targetId]));
                    layout.ConveyorMaterialSlipObserved = runtime.ObserveConveyorSlip;
                }
                if (_runtimeState.UnitMaterialFlow is { } material && options.OmitsHandoff)
                    material.OmitHandoffAcknowledgement = OmitExecutionConditionHandoffAcknowledgement;
                SetExecutionConditionBoundary(CommandBoundaryTick, CommandBoundaryTime);
            });
        }
        return SimulationRunStart.None;
    }

    private void ClearExecutionConditions()
    {
        if (_executionConditions is null) return;
        _cameraExecutionConditions?.Clear();
        _cameraExecutionConditions = null;
        _executionConditions.Clear();
        _executionConditions = null;
        FaultRuntime.ReleaseConditionOwnership();
        if (MachineLayout is { } layout)
        {
            layout.ConveyorMaterialSlip = null;
            layout.ConveyorMaterialSlipObserved = null;
        }
        if (_runtimeState.UnitMaterialFlow is { } material) material.OmitHandoffAcknowledgement = null;
    }

    private bool OmitExecutionConditionHandoffAcknowledgement(UnitOperationStep step, string instanceId)
    {
        var owner = SequenceRuntime.CompiledSequences.Values.FirstOrDefault(sequence => sequence.Steps.Any(item => ReferenceEquals(item, step)));
        return _executionConditions?.OmitHandoffAcknowledgement(step.UnitId, instanceId, new(owner?.Id, step.Id)) == true;
    }

    private IReadOnlyList<StepLocation> FindConditionConveyorSteps(IReadOnlySet<StepLocation> supported)
    {
        var steps = new List<StepLocation>();
        foreach (var executor in SequenceRuntime.SequenceExecutors.Values)
        {
            if (!executor.IsRunning) continue;
            var current = executor.CaptureSnapshot();
            string sequenceId = current.ActiveSequenceId ?? current.SequenceId;
            if (current.CurrentStepId is { } stepId && supported.Contains(new(sequenceId, stepId)))
                steps.Add(new(sequenceId, stepId));
        }
        return steps;
    }

    private bool ApplyExecutionConditionForce(string signalId, bool? value) =>
        FaultRuntime.ApplyConditionInputForce(signalId, value, CreateExecutionConditionFaultContext());

    private bool ApplyExecutionConditionEquipmentFault(object kind, string id, bool activate) =>
        FaultRuntime.ApplyConditionEquipmentFault(kind, id, activate, CreateExecutionConditionFaultContext());

    private SimulationFaultCommandContext CreateExecutionConditionFaultContext() =>
        new(Axes, SignalHub, MachineLayout, _executionConditionTick, _executionConditionTime);

    private void NoteDelayedPusherCommand(string signalId, StepLocation location)
    {
        if (location.SequenceId is { } sequenceId && SequenceRuntime.CompiledSequences.TryGetValue(sequenceId, out var sequence)
            && sequence.UnitId is { } unitId) _runtimeState.UnitMaterialFlow?.NotePusherExtend(unitId, signalId);
    }

    private IReadOnlyList<StepLocation> FindConditionSignalSteps(IExecutionConditionFactory conditionFactory, string signalId)
    {
        var readers = new List<StepLocation>();
        foreach (var executor in SequenceRuntime.SequenceExecutors.Values)
        {
            if (!executor.IsRunning) continue;
            var current = executor.CaptureSnapshot();
            string sequenceId = current.ActiveSequenceId ?? current.SequenceId;
            if (current.CurrentStepId is { } stepId
                && SequenceRuntime.CompiledSequences.TryGetValue(sequenceId, out var sequence)
                && sequence.TryGetStep(stepId, out var step) && conditionFactory.ReadsInput(step, signalId))
                readers.Add(new(sequenceId, stepId));
        }
        if (readers.Count == 0 && !AutomaticRunRuntime.IsActive && AutomaticRunRuntime.Configuration is { } automatic
            && SequenceRuntime.CompiledSequences.TryGetValue(automatic.SequenceId, out var root)
            && conditionFactory.ReadsInput(root.Steps[0], signalId))
            readers.Add(new(root.Id, root.EntryStepId));
        return readers;
    }

    private void RecordExecutionCondition(long tick, TimeSpan time, string code, string detail, object extension)
    {
        _eventPublisher.TryPublish(tick, time, "ExecutionCondition", code, detail, _currentCommand?.CommandId, extension);
        _runRecorder.RecordExecutionOptionEvent(extension);
    }

    private SequenceSignalReadResult ReadOperatorInput(string id)
    {
        var read = SignalHub.ReadDigitalSignal(id);
        return read.IsAccepted ? SequenceSignalReadResult.Success(read.Value == true)
            : SequenceSignalReadResult.Failure(SequenceContextErrorCode.Unavailable, "Virtual operator input is unavailable.");
    }

    private bool CanEndFaultRetryForEditing(ResetCommand command, string retryId)
    {
        if (command.ExpectedRuntime is null || _runtimeState.ResetRetrySequenceId != retryId ||
            AutomaticRunRuntime.Configuration?.SequenceId != retryId || AutomaticRunRuntime.IsActive ||
            _controlOwner != SimulationControlOwner.Definition || _runMode != SimulationRunMode.Paused ||
            _runRecorder.ActiveRunId is not null || FaultRuntime.HasActiveFaults ||
            SequenceRuntime.UnitRunActive || _runtimeState.IsAutomaticExternalInspectionWaiting ||
            _runtimeState.IsImageGenerationWaiting) return false;

        var state = CreateSnapshot();
        return state.Sequences.All(sequence => sequence.Status == SequenceExecutionStatus.Ready) &&
            state.Signals.All(signal => signal.OverrideValue is null);
    }

    private SimulationSnapshot CreateSnapshot() => _runtimeState.CreateSnapshot(_features, _executionConditions);

    private void AdvancePickPlaceWorkpiece(long eventTick, TimeSpan eventTime)
    {
        var result = _runtimeState.AdvancePickPlaceWorkpiece();
        if (result is null)
        {
            return;
        }

        var (transition, workpieceId) = result.Value;
        var code = transition.CurrentState == PickPlaceWorkpieceState.Attached
            ? "WorkpieceAttached"
            : "WorkpiecePlaced";
        Emit(
            "Workpiece",
            code,
            FormattableString.Invariant(
                $"{workpieceId}: {transition.PreviousState} -> {transition.CurrentState} at X {transition.X:F3}, Y {transition.Y:F3}."),
            tickIndex: eventTick,
            simulationTime: eventTime);
    }

    private void PublishSnapshot()
    {
        var snapshot = CreateSnapshot();
        if (_cylinderStop is { Record.AfterReset: not null }
            && (snapshot.AutomaticRun.IsActive || snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running)))
            _cylinderStop = null;
        if (_cylinderStop is { Record.AfterReset: null } && (snapshot.AutomaticRun.IsActive
            || snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running)
            || snapshot.Sequences.Count(sequence => sequence.LastError is not null && sequence.Status == SequenceExecutionStatus.Faulted) != 1))
        {
            _cylinderStop = null;
            _runRecorder.RecordCylinderStop(null);
        }
        snapshot.CylinderStop = _cylinderStop?.Record;
        _runRecorder.Observe(snapshot);
        snapshot.ObservedSequenceConnections = _runRecorder.ObservedSequenceConnections;
        // The run recorder opens and closes runs; the timing trace follows the same run id and is published once the run ends.
        var runId = _runRecorder.ActiveRunId;
        if (runId is not null && runId != _timingTraceRunId) { _timingTrace?.Reset(); _timingTraceRunId = runId; }
        if (runId is not null) _timingTrace?.Observe(snapshot);
        else if (_timingTraceRunId is not null) { Volatile.Write(ref _lastTimingTrace, _timingTrace?.ToTrace()); _timingTraceRunId = null; }
        _snapshotStore.Publish(snapshot);
    }

    private void EmitSequenceRuntimeEvent(
        string category,
        string code,
        string message,
        long tickIndex,
        TimeSpan simulationTime) =>
        Emit(category, code, message, tickIndex: tickIndex, simulationTime: simulationTime);

    private void EmitPhysicalRuntimeEvent(
        string category,
        string code,
        string message,
        long tickIndex,
        TimeSpan simulationTime) =>
        Emit(category, code, message, tickIndex: tickIndex, simulationTime: simulationTime);

    private void Emit(
        string category,
        string code,
        string message,
        string? commandId = null,
        long? tickIndex = null,
        TimeSpan? simulationTime = null)
    {
        var previousOperation = _operationContext;
        _operationContext = "EventPublication";
        InjectFault(SimulationEngineFaultPoint.BeforeEventPublication);
        var published = _eventPublisher.TryPublish(
            tickIndex ?? TickIndex,
            simulationTime ?? Clock.Time,
            category,
            code,
            message,
            commandId);
        if (published && _runRecorder.ActiveRunId is not null && IsArchivedSceneAlarm(category, code))
            _runRecorder.RecordAlarmScene(code, message, tickIndex ?? TickIndex, simulationTime ?? Clock.Time, CreateSnapshot());
        _operationContext = previousOperation;
    }

    private static bool IsArchivedSceneAlarm(string category, string code) =>
        category is "Alarm" or "Error" ||
        code is "FaultInjected" or "SequenceFaulted" or "AutomaticRunFaulted" or "AxisDriveAlarmActivated" or
            "AutomaticExternalInspectionTimedOut" or "AutomaticExternalInspectionFailedClosed" or "ImageGenerationTimedOut" or "ImageGenerationFailed";

    private void EmitAtCommandBoundary(
        string category,
        string code,
        string message,
        string commandId)
    {
        Emit(
            category,
            code,
            message,
            commandId,
            CommandBoundaryTick,
            CommandBoundaryTime);
    }

    private SimulationEngineTerminationResult CreateTerminationResult(
        SimulationEngineTerminationOutcome outcome,
        Exception? exception,
        string? currentCommandId,
        string? operation) =>
        new(
            outcome,
            TickIndex,
            Clock.Time,
            exception,
            currentCommandId,
            operation);

    private void InjectFault(SimulationEngineFaultPoint faultPoint) =>
        _faultInjector?.Invoke(faultPoint);

    // 실행 중이든 대기 중이든 받는다. 지연은 FixedStep 틱으로 올림하며 노출 + 전송 최소 2틱이다.
    private SimulationCommandResult ApplyVisionResponseConditions(SetVisionResponseConditionsCommand command)
    {
        var conditions = command.Conditions;
        if (conditions is null
            || !Enum.IsDefined(conditions.Mode)
            || conditions.DelaySeconds is { } invalid && (!double.IsFinite(invalid) || invalid < 0 || invalid > 30))
        {
            return Reject(
                command,
                SimulationCommandErrorCode.FaultParameterInvalid,
                "Vision response conditions require a defined mode and a delay between 0 and 30 seconds.");
        }

        int? delayTicks = conditions.DelaySeconds is { } seconds
            ? Math.Max(2, (int)Math.Ceiling(seconds / FixedStep.TotalSeconds))
            : null;
        _runtimeState.ApplyVisionResponseConditions(conditions, delayTicks);
        return Accept(command, conditions.IsDefault
            ? "Vision response conditions cleared."
            : $"Vision response conditions applied: {conditions.Mode}, delay {conditions.DelaySeconds?.ToString(CultureInfo.InvariantCulture) ?? "recipe"}, reject {conditions.RejectRequest}.");
    }

    private SimulationCommandResult Accept(SimulationCommand command, string detail) =>
        SimulationCommandResult.Accepted(command, CommandBoundaryTick, CommandBoundaryTime, detail);

    private SimulationCommandResult Reject(
        SimulationCommand command,
        SimulationCommandErrorCode errorCode,
        string detail) =>
        SimulationCommandResult.Rejected(
            command,
            CommandBoundaryTick,
            CommandBoundaryTime,
            errorCode,
            detail);

    private static string FormatSignal(bool value) => value ? "ON" : "OFF";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _lifecycle.Dispose();
        _disposed = true;
    }

}
