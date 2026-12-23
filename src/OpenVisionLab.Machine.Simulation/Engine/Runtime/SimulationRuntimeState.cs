using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Scenarios;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Engine;

/// <summary>
/// Owns the mutable deterministic simulation state used by the engine.
///
/// The engine still decides command and tick order. This owner keeps the
/// runtime aggregate together so configuration, reset, snapshot, identity,
/// and clock transitions cannot accidentally update only part of that state.
/// </summary>
internal sealed class SimulationRuntimeState
{
    private readonly SimulationClock _clock;
    private readonly SimulationRuntimeConfigurationBuilder _configurationBuilder;
    private readonly List<ServoAxisComponent> _axes = new();
    private readonly List<DeterministicVirtualCamera> _cameras = new();
    private readonly SimulationSequenceRuntime _sequenceRuntime = new();
    // 조건 실행 진행 상태(C5a): 실행 조건 모듈이 만든다. 없으면(공개판) 늘 비활성인 대리.
    private readonly IConditionScenarioState _conditionScenarioRuntime = ExecutionConditionProviders.Factory?.CreateConditionScenarioState() ?? new InactiveConditionScenarioState();
    private readonly SimulationAutomaticRunRuntime _automaticRunRuntime = new();
    private readonly IFaultRuntimePort _faultRuntime = ExecutionConditionProviders.Factory?.CreateFaultRuntime() ?? UnavailableFaultCommands.Instance;
    private double _timeScale;
    private DeterministicSignalHub _signalHub;
    private DeterministicMachineLayout? _machineLayout;
    private IPickPlaceRuntime? _pickPlaceWorkpiece;
    private UnitMaterialFlowRuntime? _unitMaterialFlow;
    private long _unitRunOrdinal;
    private SimulationRunMode _runMode = SimulationRunMode.Paused;
    private SimulationControlOwner _controlOwner = SimulationControlOwner.Definition;
    private string? _activeSequenceId;
    private int _pendingSteps;
    private long _tickIndex;
    private long _commandBoundaryTick;
    private TimeSpan _commandBoundaryTime;
    private string? _projectId;
    private long _runtimeGeneration;
    private long _workpieceRunOrdinal;
    private int _workpieceInstanceOrdinal;
    private string? _activeWorkpieceRunId;
    private string? _resetRetrySequenceId;
    private bool _automaticExternalInspectionRearmRequired;
    private readonly HashSet<string> _automaticNumericalCameraIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VirtualCameraExternalSource> _automaticExternalSources =
        new(StringComparer.Ordinal);
    private string? _automaticExternalSequenceId;
    internal IReadOnlyDictionary<string, OwnedHeightInspectionArm> OwnedHeightBindings { get; set; }
        = new Dictionary<string, OwnedHeightInspectionArm>(StringComparer.Ordinal);
    internal Dictionary<string, PendingOwnedHeightInspection> PendingOwnedHeightInspections { get; } = new(StringComparer.Ordinal);
    internal AutomaticImageInspectionRoute[] AutomaticImageRoutes { get; set; } = [];
    internal Dictionary<string, (AutomaticImageInspectionRoute Route, string AcquisitionId)> ImageInspectionCaptures { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, PendingImageInspection> PendingImageInspections { get; } = new(StringComparer.Ordinal);
    private bool _automaticExternalInspectionEnabled;
    private bool _automaticExternalRequestPublished;
    private bool _automaticExternalResumeRealTime;
    private TimeSpan _automaticExternalInspectionWaitElapsed;
    internal TimeSpan? SingleStaticSourceInspectionTimeout { get; private set; }
    private TimeSpan? _automaticExternalInspectionSimulationTimeout;
    private AutomaticExternalInspectionClosure? _automaticExternalInspectionClosure;
    private string? _imageGenerationCameraId;
    private string? _imageGenerationAcquisitionId;
    private int _imageGenerationTimeoutSeconds;
    private bool _imageGenerationResumeRealTime;
    private readonly HashSet<string> _imageGenerationClosures = new(StringComparer.Ordinal);

    internal SimulationRuntimeState(TimeSpan fixedStep, double timeScale)
    {
        _clock = new SimulationClock(fixedStep);
        _configurationBuilder = new SimulationRuntimeConfigurationBuilder(fixedStep);
        _timeScale = timeScale;
        MissingModuleReason = null;
        _unitMaterialFlow = null;
        _signalHub = DeterministicSignalHub.Create(Array.Empty<ChannelDefinition>()).Hub!;
    }

    internal SimulationClock Clock => _clock;
    internal TimeSpan FixedStep => _clock.FixedStep;
    internal TimeSpan SimulationTime => _clock.Time;
    internal double TimeScale
    {
        get => _timeScale;
        set => _timeScale = value;
    }

    internal List<ServoAxisComponent> Axes => _axes;
    internal List<DeterministicVirtualCamera> Cameras => _cameras;
    internal SimulationSequenceRuntime SequenceRuntime => _sequenceRuntime;
    internal IConditionScenarioState ConditionScenarioRuntime => _conditionScenarioRuntime;
    internal SimulationAutomaticRunRuntime AutomaticRunRuntime => _automaticRunRuntime;
    internal IFaultRuntimePort FaultRuntime => _faultRuntime;
    internal DeterministicSignalHub SignalHub => _signalHub;
    internal DeterministicMachineLayout? MachineLayout => _machineLayout;
    internal IPickPlaceRuntime? PickPlaceWorkpiece => _pickPlaceWorkpiece;

    internal SimulationRunMode RunMode
    {
        get => _runMode;
        set => _runMode = value;
    }

    internal SimulationControlOwner ControlOwner
    {
        get => _controlOwner;
        set => _controlOwner = value;
    }

    internal string? ActiveSequenceId
    {
        get => _activeSequenceId;
        set => _activeSequenceId = value;
    }

    internal int PendingSteps
    {
        get => _pendingSteps;
        set => _pendingSteps = value;
    }

    internal long TickIndex => _tickIndex;
    internal long CommandBoundaryTick => _commandBoundaryTick;
    internal TimeSpan CommandBoundaryTime => _commandBoundaryTime;
    internal string? ProjectId => _projectId;
    internal long RuntimeGeneration => _runtimeGeneration;
    internal string? ActiveWorkpieceRunId => _activeWorkpieceRunId;
    internal string? ResetRetrySequenceId => _resetRetrySequenceId;
    internal bool AutomaticExternalInspectionRearmRequired =>
        _automaticExternalInspectionRearmRequired;
    internal bool AutomaticExternalInspectionEnabled => _automaticExternalInspectionEnabled;
    internal bool AutomaticExternalRequestPublished => _automaticExternalRequestPublished;
    internal bool AutomaticExternalResumeRealTime => _automaticExternalResumeRealTime;
    internal bool IsAutomaticExternalInspectionWaiting =>
        _automaticExternalInspectionEnabled && _automaticExternalRequestPublished;
    internal TimeSpan AutomaticExternalInspectionWaitElapsed => _automaticExternalInspectionWaitElapsed;
    internal TimeSpan? AutomaticExternalInspectionSimulationTimeout =>
        _automaticExternalInspectionSimulationTimeout;
    internal IReadOnlyCollection<string> AutomaticNumericalCameraIds => _automaticNumericalCameraIds;

    internal IReadOnlyDictionary<string, VirtualCameraExternalSource> AutomaticExternalSources =>
        _automaticExternalSources;

    internal long NextTickIndex => _tickIndex + 1;
    internal UnitMaterialFlowRuntime? UnitMaterialFlow => _unitMaterialFlow;
    internal string? MissingModuleReason { get; private set; }

    /// <param name="continueSampling">자동 반복 실행의 다음 사이클이면 true(NG 샘플 순번을 이어 센다).</param>
    internal void BeginUnitRun(bool continueSampling = false)
    {
        if (_unitMaterialFlow is null) return;
        _unitMaterialFlow.ResetCycle($"{_projectId ?? "project"}/unit-run{++_unitRunOrdinal:0000}", continueSampling);
        foreach (var camera in _cameras) camera.ResetCycle();
    }

    internal void ApplyVisionResponseConditions(VirtualCameraResponseConditions conditions, int? delayTicks)
    {
        foreach (var camera in _cameras) camera.SetResponseConditions(conditions, delayTicks);
    }
    internal TimeSpan NextSimulationTime => _clock.Time + _clock.FixedStep;

    internal void AddAxis(ServoAxisComponent axis)
    {
        ArgumentNullException.ThrowIfNull(axis);
        if (_axes.Any(existing => string.Equals(existing.Id, axis.Id, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"Axis id '{axis.Id}' is duplicated.", nameof(axis));
        }

        _axes.Add(axis);
    }

    internal bool TryApplyRuntimeConfiguration(
        SimulationRuntimeConfiguration configuration,
        string? projectId,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!_configurationBuilder.TryBuild(
                configuration,
                out var candidate,
                out error))
        {
            return false;
        }

        SimulationRuntimeConfigurationBuildResult runtime = candidate!;
        var materialFlowRuntime = configuration.UnitMaterialFlow is { } materialConfiguration
            ? MaterialFlowRuntimeProviders.Create(materialConfiguration) : null;
        MissingModuleReason = SequenceStepHandlers.RequiresWaitExtension(configuration.Sequences)
            ? "Operator inputs require the Safety module."
            : AcquisitionRuntime.RequiresModule(configuration)
                ? "The configured acquisition steps require the Acquisition module."
                : DeviceRuntimes.RequiresTransferModule(configuration)
                    ? "The configured devices require the Semiconductor module."
                    : MaterialFlowRuntimeProviders.GetRequirement(configuration)?.Detail;
        _runMode = SimulationRunMode.Paused;
        _pendingSteps = 0;
        _sequenceRuntime.DebugState.ClearPendingSemanticStep();
        _sequenceRuntime.DebugState.SetPause(SequenceDebugPauseReason.None, null);
        _clock.Reset();
        _tickIndex = 0;
        _axes.Clear();
        _axes.AddRange(runtime.Axes);
        _cameras.Clear();
        _cameras.AddRange(runtime.Cameras);
        _signalHub = runtime.SignalHub;
        _machineLayout = runtime.MachineLayout;
        _unitMaterialFlow = materialFlowRuntime;
        if (_unitMaterialFlow is { } materialFlow && _machineLayout is { } poseLayout)
        {
            materialFlow.PiecePose = (unitId, instanceId) => poseLayout.TryGetUnitCarrierPose(unitId, instanceId, out double poseX, out double poseY) ? (poseX, poseY) : null;
            materialFlow.HasPusherContact = poseLayout.HasPusherContact;
            materialFlow.PlaceNamedInlet = poseLayout.PlaceNamedInlet;
            materialFlow.OnNamedFeedBelt = poseLayout.IsOnNamedFeedBelt;
            materialFlow.ClearRetainedFeedBodies = poseLayout.ResetNamedFeedBodies;
            poseLayout.MaterialCaptureCondition = () => materialFlow.CaptureCondition;
            materialFlow.ReadMaterialInput = id => runtime.SignalHub.ReadDigitalSignal(id).Value == true;
            materialFlow.ReadMaterialAxis = id => runtime.Axes.FirstOrDefault(axis => axis.Id == id)?.CreateSnapshot() is { State: AxisState.Idle or AxisState.Stopped } snapshot
                ? snapshot.Position : null;
            materialFlow.StoreBufferBody = poseLayout.StoreBufferBody;
            materialFlow.ReceiveBufferBody = poseLayout.ReceiveBufferBody;
            materialFlow.PlaceMaterialBody = poseLayout.PlaceMaterialBody;
            materialFlow.IsReleasedProduct = poseLayout.IsReleasedProduct;
            materialFlow.ResetMaterialBodies = poseLayout.ResetMaterialBodies;
            poseLayout.ResolveMaterialPosition = materialFlow.ResolveRobotMaterialPosition;
            poseLayout.CanReleaseMaterial = materialFlow.CanReleaseAt;
            poseLayout.CanPickBufferHead = materialFlow.CanPickBufferHead;
            poseLayout.MaterialPicked = materialFlow.NoteMaterialPickup;
            materialFlow.MaterialSimulationTime = () => NextSimulationTime;
            materialFlow.MaterialRobot = poseLayout.MaterialRobot;
            materialFlow.IsDroppedProduct = poseLayout.IsDroppedProduct;
            poseLayout.MaterialPositions = materialFlow.CaptureMaterialPositions;
        }
        if (_unitMaterialFlow is { } flow)
        {
            var localCameras = runtime.Cameras.Where(camera => camera.InspectionProvider is null or CameraInspectionProvider.BuiltIn)
                .ToDictionary(camera => camera.Id, StringComparer.Ordinal);
            foreach (var (sequenceId, executor) in runtime.SequenceExecutors)
            {
                if (runtime.CompiledSequences[sequenceId].UnitId is not { } unitId) continue;
                executor.GeneratedVisionReadScope = step => flow.SetGeneratedVisionReadScope(unitId,
                    step is not null && localCameras.TryGetValue(step.CameraId, out var camera)
                        && (camera.SkipsExternalInspection || !_automaticExternalInspectionEnabled) ? step : null);
                executor.VisionFailureBranched = step => flow.ConsumeVisionFailureBranch(unitId, step.CameraId);
            }
        }
        _activeWorkpieceRunId = null;
        _workpieceInstanceOrdinal = 0;
        _pickPlaceWorkpiece = runtime.PickPlaceWorkpiece;
        if (configuration.TimeScale.HasValue)
        {
            _timeScale = configuration.TimeScale.Value;
        }
        _faultRuntime.Clear();
        _conditionScenarioRuntime.Clear();
        ClearAutomaticExternalInspection(clearSources: true);
        _automaticExternalInspectionClosure = null;
        ClearImageGeneration();
        _resetRetrySequenceId = null;
        _automaticExternalInspectionRearmRequired = false;
        _sequenceRuntime.Configure(runtime.CompiledSequences, runtime.SequenceExecutors);
        _automaticRunRuntime.Configure(
            configuration.AutomaticRun,
            runtime.AutomaticRunRepeatDelayTicks);
        _activeSequenceId = null;
        _controlOwner = SimulationControlOwner.Definition;
        _projectId = projectId;
        _runtimeGeneration++;
        error = string.Empty;
        return true;
    }

    internal bool TryApplyAxisConfiguration(
        IReadOnlyList<AxisConfiguration> configurations,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        if (!_configurationBuilder.TryCreateAxes(configurations, out var axes, out error))
        {
            return false;
        }

        _runMode = SimulationRunMode.Paused;
        _pendingSteps = 0;
        _sequenceRuntime.DebugState.ClearPendingSemanticStep();
        _sequenceRuntime.DebugState.SetPause(SequenceDebugPauseReason.None, null);
        _clock.Reset();
        _tickIndex = 0;
        _axes.Clear();
        _axes.AddRange(axes);
        _cameras.Clear();
        MissingModuleReason = null;
        _unitMaterialFlow = null;
        _signalHub = DeterministicSignalHub.Create(Array.Empty<ChannelDefinition>()).Hub!;
        _machineLayout = null;
        _activeWorkpieceRunId = null;
        _workpieceInstanceOrdinal = 0;
        _pickPlaceWorkpiece = null;
        _faultRuntime.Clear();
        _conditionScenarioRuntime.Clear();
        ClearAutomaticExternalInspection(clearSources: true);
        _automaticExternalInspectionClosure = null;
        ClearImageGeneration();
        _resetRetrySequenceId = null;
        _automaticExternalInspectionRearmRequired = false;
        _sequenceRuntime.ClearConfiguration();
        _automaticRunRuntime.Configure(null, repeatDelayTicks: 0);
        _activeSequenceId = null;
        _controlOwner = SimulationControlOwner.Definition;
        _projectId = null;
        _runtimeGeneration++;
        return true;
    }

    internal void Reset()
    {
        var resetRetrySequenceId = _resetRetrySequenceId;
        if (resetRetrySequenceId is null
            && _activeSequenceId is { } activeSequenceId
            && _sequenceRuntime.SequenceExecutors.TryGetValue(activeSequenceId, out var activeExecutor)
            && activeExecutor.CaptureSnapshot().Status == SequenceExecutionStatus.Faulted)
        {
            resetRetrySequenceId = activeSequenceId;
        }

        _runMode = SimulationRunMode.Paused;
        _pendingSteps = 0;
        _sequenceRuntime.DebugState.ClearPendingSemanticStep();
        _sequenceRuntime.DebugState.SetPause(SequenceDebugPauseReason.None, null);
        _clock.Reset();
        _tickIndex = 0;
        foreach (var axis in _axes)
        {
            axis.Reset();
        }
        foreach (var camera in _cameras)
        {
            camera.Reset();
            camera.ClearResponseConditions();
        }
        _faultRuntime.Clear();
        _signalHub.Reset();
        _machineLayout?.Reset();
        _unitMaterialFlow?.Reset($"{_projectId ?? "project"}/reset{_runtimeGeneration}");
        _unitMaterialFlow?.SetFeedCountOverride(null);
        _unitMaterialFlow?.SetNgSampleOverride(force: false, cameraId: null);
        _unitMaterialFlow?.SetCaptureCondition(null);
        _activeWorkpieceRunId = null;
        _workpieceInstanceOrdinal = 0;
        _pickPlaceWorkpiece?.Reset();
        _sequenceRuntime.ResetExecutors();
        _automaticRunRuntime.Reset();
        _conditionScenarioRuntime.Reset();
        ClearAutomaticExternalInspection(clearSources: true);
        _automaticExternalInspectionClosure = null;
        ClearImageGeneration();
        _resetRetrySequenceId = resetRetrySequenceId;
        _automaticExternalInspectionRearmRequired = false;
        _activeSequenceId = null;
        _controlOwner = SimulationControlOwner.Definition;
        _runtimeGeneration++;
    }

    internal void EnsureWorkpieceRunStarted()
    {
        if (_activeWorkpieceRunId is not null || _machineLayout is null)
        {
            return;
        }

        long nextOrdinal = _workpieceRunOrdinal + 1;
        string runId = $"run-{nextOrdinal.ToString("D4", CultureInfo.InvariantCulture)}";
        if (!_machineLayout.StartWorkpieceRun(runId, out int assignedWorkpieceCount))
        {
            return;
        }

        _workpieceRunOrdinal = nextOrdinal;
        _activeWorkpieceRunId = runId;
        _workpieceInstanceOrdinal = assignedWorkpieceCount;
    }

    internal SequenceContextOperationResult FeedWorkpiece(string componentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        if (_activeWorkpieceRunId is null || _machineLayout is null)
        {
            return SequenceContextOperationResult.Failure(
                SequenceContextErrorCode.Unavailable,
                "A running Workpiece sequence is required before feeding.");
        }

        int nextOrdinal = _workpieceInstanceOrdinal + 1;
        string instanceId = $"{_activeWorkpieceRunId}/WP-{nextOrdinal.ToString("D3", CultureInfo.InvariantCulture)}";
        if (!_machineLayout.TryFeedWorkpiece(componentId, instanceId))
        {
            return SequenceContextOperationResult.Failure(
                SequenceContextErrorCode.Rejected,
                $"Workpiece position '{componentId}' is missing, occupied, or has a transfer owner.");
        }

        _workpieceInstanceOrdinal = nextOrdinal;
        return SequenceContextOperationResult.Success();
    }

    internal SequenceContextOperationResult EjectWorkpiece(string componentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        if (_activeWorkpieceRunId is null || _machineLayout is null)
        {
            return SequenceContextOperationResult.Failure(
                SequenceContextErrorCode.Unavailable,
                "A running Workpiece sequence is required before ejecting.");
        }

        return _machineLayout.TryEjectWorkpiece(componentId)
            ? SequenceContextOperationResult.Success()
            : SequenceContextOperationResult.Failure(
                SequenceContextErrorCode.Rejected,
                $"Workpiece position '{componentId}' is missing, empty, or has a transfer owner.");
    }

    internal void SetCommandBoundary()
    {
        _commandBoundaryTick = _tickIndex;
        _commandBoundaryTime = _clock.Time;
    }

    internal void SetCommandBoundary(long tickIndex, TimeSpan simulationTime)
    {
        _commandBoundaryTick = tickIndex;
        _commandBoundaryTime = simulationTime;
    }

    internal bool Matches(SimulationRuntimeIdentity expected) =>
        expected.RuntimeGeneration == _runtimeGeneration
        && string.Equals(expected.ProjectId, _projectId, StringComparison.Ordinal);

    internal bool TryArmAutomaticExternalInspection(
        string sequenceId,
        IReadOnlyDictionary<string, VirtualCameraExternalSource> sources,
        IReadOnlyCollection<string> numericalCameraIds,
        TimeSpan? singleStaticSourceTimeout,
        out string error)
    {
        if (string.IsNullOrWhiteSpace(sequenceId))
        {
            error = "Automatic external inspection requires a sequence id.";
            return false;
        }

        if (sources.Count == 0 && numericalCameraIds.Count == 0)
        {
            error = "Automatic external inspection requires at least one camera source.";
            return false;
        }

        foreach (var cameraId in sources.Keys)
        {
            if (!_cameras.Any(camera => string.Equals(camera.Id, cameraId, StringComparison.Ordinal)))
            {
                error = $"Virtual camera '{cameraId}' was not found.";
                return false;
            }
        }

        foreach (var cameraId in numericalCameraIds)
        {
            if (!_cameras.Any(camera => camera.Id == cameraId && (camera.HasNumericalInput || camera.HasImageSet || camera.HasImageGenerator)) || sources.ContainsKey(cameraId))
            {
                error = $"Numerical camera '{cameraId}' was not found or conflicts with a static source.";
                return false;
            }
        }

        _automaticNumericalCameraIds.Clear();
        _automaticNumericalCameraIds.UnionWith(numericalCameraIds);
        SingleStaticSourceInspectionTimeout = singleStaticSourceTimeout;
        _automaticExternalSources.Clear();
        foreach (var (cameraId, source) in sources)
        {
            _automaticExternalSources.Add(cameraId, source);
        }

        _automaticExternalSequenceId = sequenceId;
        _automaticExternalInspectionEnabled = false;
        _automaticExternalRequestPublished = false;
        _automaticExternalResumeRealTime = false;
        _automaticExternalInspectionWaitElapsed = TimeSpan.Zero;
        _automaticExternalInspectionSimulationTimeout = null;
        _automaticExternalInspectionClosure = null;
        _automaticExternalInspectionRearmRequired = false;
        error = string.Empty;
        return true;
    }

    internal void MarkExternalInspectionFailureForRetry(string sequenceId)
    {
        if (!string.IsNullOrWhiteSpace(sequenceId))
        {
            _resetRetrySequenceId = sequenceId;
        }
    }

    internal void ClearResetRetrySequence() => _resetRetrySequenceId = null;

    internal void MarkAutomaticExternalInspectionRearmRequired() =>
        _automaticExternalInspectionRearmRequired = true;

    internal bool HasArmedAutomaticExternalInspection(string sequenceId) =>
        string.Equals(_automaticExternalSequenceId, sequenceId, StringComparison.Ordinal)
        && (_automaticExternalSources.Count > 0 || _automaticNumericalCameraIds.Count > 0);

    internal void BeginAutomaticExternalInspection(string sequenceId, bool resumeRealTime)
    {
        if (!HasArmedAutomaticExternalInspection(sequenceId))
        {
            throw new InvalidOperationException(
                $"Automatic external inspection for sequence '{sequenceId}' was not armed.");
        }

        _automaticExternalInspectionEnabled = true;
        _unitMaterialFlow?.SetProductImageInspectionRoutes(AutomaticImageRoutes);
        _automaticExternalRequestPublished = false;
        _automaticExternalResumeRealTime = resumeRealTime;
        _automaticExternalInspectionWaitElapsed = TimeSpan.Zero;
        _automaticExternalInspectionSimulationTimeout = null;
    }

    internal void MarkAutomaticExternalRequestPublished(TimeSpan simulationTimeout)
    {
        if (simulationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(simulationTimeout));
        }

        _automaticExternalInspectionWaitElapsed = TimeSpan.Zero;
        _automaticExternalInspectionSimulationTimeout = simulationTimeout;
        _automaticExternalRequestPublished = true;
    }

    internal void CompleteOwnedHeightInspection(string cameraId)
    {
        PendingOwnedHeightInspections.Remove(cameraId);
        if (PendingOwnedHeightInspections.Count == 0)
            ClearAutomaticExternalRequestPublished();
        else
            _automaticExternalInspectionSimulationTimeout = PendingOwnedHeightInspections.Values.Min(pending => pending.Timeout);
    }

    internal void CompleteImageInspectionResponse(string cameraId)
    {
        PendingImageInspections.Remove(cameraId);
        if (PendingImageInspections.Count == 0)
            ClearAutomaticExternalRequestPublished();
        else
            _automaticExternalInspectionSimulationTimeout = PendingImageInspections.Values.Min(item => item.Timeout);
    }

    internal void ClearAutomaticExternalRequestPublished()
    {
        _automaticExternalRequestPublished = false;
        _automaticExternalInspectionWaitElapsed = TimeSpan.Zero;
        _automaticExternalInspectionSimulationTimeout = null;
    }

    internal void ClearAutomaticExternalInspection(bool clearSources = false)
    {
        PendingOwnedHeightInspections.Clear();
        PendingImageInspections.Clear();
        ImageInspectionCaptures.Clear();
        _unitMaterialFlow?.SetProductImageInspectionRoutes([]);
        _automaticExternalInspectionEnabled = false;
        _automaticExternalRequestPublished = false;
        _automaticExternalResumeRealTime = false;
        _automaticExternalInspectionWaitElapsed = TimeSpan.Zero;
        _automaticExternalInspectionSimulationTimeout = null;
        _automaticExternalInspectionRearmRequired = false;
        if (clearSources)
        {
            AutomaticImageRoutes = [];
            OwnedHeightBindings = new Dictionary<string, OwnedHeightInspectionArm>(StringComparer.Ordinal);
            _automaticExternalSequenceId = null;
            SingleStaticSourceInspectionTimeout = null;
            _automaticExternalSources.Clear();
            _automaticNumericalCameraIds.Clear();
        }
    }

    internal bool IsImageGenerationWaiting => _imageGenerationAcquisitionId is not null;
    internal string? ImageGenerationCameraId => _imageGenerationCameraId;
    internal string? ImageGenerationAcquisitionId => _imageGenerationAcquisitionId;
    internal int ImageGenerationTimeoutSeconds => _imageGenerationTimeoutSeconds;
    internal bool ImageGenerationResumeRealTime => _imageGenerationResumeRealTime;

    internal void BeginImageGenerationWait(string cameraId, string acquisitionId, int timeoutSeconds, bool resumeRealTime)
    {
        _imageGenerationCameraId = cameraId;
        _imageGenerationAcquisitionId = acquisitionId;
        _imageGenerationTimeoutSeconds = timeoutSeconds;
        _imageGenerationResumeRealTime = resumeRealTime;
    }

    internal void EndImageGenerationWait()
    {
        _imageGenerationCameraId = null;
        _imageGenerationAcquisitionId = null;
        _imageGenerationTimeoutSeconds = 0;
        _imageGenerationResumeRealTime = false;
    }

    internal void RecordImageGenerationClosure(string cameraId, string acquisitionId) =>
        _imageGenerationClosures.Add(cameraId + "|" + acquisitionId);

    internal bool IsImageGenerationClosed(string cameraId, string acquisitionId) =>
        _imageGenerationClosures.Contains(cameraId + "|" + acquisitionId);

    internal void ClearImageGeneration()
    {
        EndImageGenerationWait();
        _imageGenerationClosures.Clear();
    }

    internal bool AdvanceAutomaticExternalInspectionWait(TimeSpan elapsed)
    {
        if (!IsAutomaticExternalInspectionWaiting || elapsed <= TimeSpan.Zero)
        {
            return false;
        }

        _automaticExternalInspectionWaitElapsed += elapsed;
        return _automaticExternalInspectionSimulationTimeout is { } timeout
            && _automaticExternalInspectionWaitElapsed >= timeout;
    }

    internal void RecordAutomaticExternalInspectionClosure(
        AutomaticExternalInspectionClosure closure)
    {
        ArgumentNullException.ThrowIfNull(closure);
        _automaticExternalInspectionClosure = closure;
    }

    internal bool TryGetAutomaticExternalInspectionClosure(
        string sequenceId,
        string cameraId,
        string acquisitionId,
        string frameId,
        out AutomaticExternalInspectionClosure closure)
    {
        if (_automaticExternalInspectionClosure is { } candidate
            // The automatic runner can use a generated sequence alias while
            // the published integration context keeps the authored sequence.
            // Camera + acquisition + frame are the stable identity of the
            // closed request, so do not discard a late Result solely because
            // those descriptive sequence ids differ.
            && string.Equals(candidate.CameraId, cameraId, StringComparison.Ordinal)
            && string.Equals(candidate.AcquisitionId, acquisitionId, StringComparison.Ordinal)
            && string.Equals(candidate.FrameId, frameId, StringComparison.Ordinal))
        {
            closure = candidate;
            return true;
        }

        closure = null!;
        return false;
    }

    internal void AdvanceTick()
    {
        _clock.Advance();
        _tickIndex++;
    }

    private IReadOnlyDictionary<string, object> CaptureExtensions(Features.SimulationFeaturePipeline? features)
    {
        var extensions = new Dictionary<string, object>(StringComparer.Ordinal);
        _faultRuntime.AppendSnapshotExtensions(extensions);
        _conditionScenarioRuntime.AppendSnapshotExtensions(extensions);
        features?.AppendSnapshotExtensions(extensions);
        return extensions;
    }

    internal SimulationSnapshot CreateSnapshot(Features.SimulationFeaturePipeline? features = null,
        IExecutionConditionPort? executionConditions = null)
    {
        var snapshot = SimulationSnapshotFactory.Create(
            new SimulationSnapshotFactoryContext(
                _clock.Time,
                _tickIndex,
                _runMode,
                _controlOwner,
                _timeScale,
                _axes,
                _signalHub,
                _sequenceRuntime.SequenceExecutors,
                _cameras,
                new AutomaticRunSnapshot(
                    _automaticRunRuntime.Configuration is not null,
                    _automaticRunRuntime.IsActive,
                    _automaticRunRuntime.WaitingForRepeat,
                    _automaticRunRuntime.CompletedCycleCount,
                    _automaticRunRuntime.RemainingDelayTicks),
                _machineLayout,
                CaptureExtensions(features),
                _pickPlaceWorkpiece,
                _sequenceRuntime.DebugState.CreateSnapshot(),
                _projectId,
                _runtimeGeneration,
                _resetRetrySequenceId,
                _unitMaterialFlow,
                _sequenceRuntime.CompiledSequences,
                executionConditions));
        snapshot.PendingImageInspections = [.. PendingImageInspections.Values.Select(item => item.Acquisition)];
        return snapshot;
    }

    internal (PickPlaceWorkpieceTransition Transition, string WorkpieceId)?
        AdvancePickPlaceWorkpiece()
    {
        if (_pickPlaceWorkpiece is null)
        {
            return null;
        }

        var x = _axes.Single(axis => string.Equals(
            axis.Id,
            _pickPlaceWorkpiece.XAxisId,
            StringComparison.Ordinal)).Position;
        var y = _axes.Single(axis => string.Equals(
            axis.Id,
            _pickPlaceWorkpiece.YAxisId,
            StringComparison.Ordinal)).Position;
        var gripper = _signalHub.ReadDigitalSignal(_pickPlaceWorkpiece.GripperSignalId);
        var transition = _pickPlaceWorkpiece.Tick(x, y, gripper.Value == true);
        return transition is null
            ? null
            : (transition, _pickPlaceWorkpiece.CaptureSnapshot().Id);
    }
}

internal sealed record PendingOwnedHeightInspection(OwnedHeightInspectionArm Binding,
    OwnedHeightInspectionAcquisition Acquisition, TimeSpan Timeout, long StartedAt);

internal sealed record PendingImageInspection(AutomaticImageInspectionAcquisition Acquisition, TimeSpan Timeout, long StartedAt);

internal enum AutomaticExternalInspectionClosureReason
{
    WallTimeout,
    SimulationTimeout,
    Aborted
}

internal sealed record AutomaticExternalInspectionClosure(
    string SequenceId,
    string StepId,
    string CameraId,
    string AcquisitionId,
    string FrameId,
    AutomaticExternalInspectionClosureReason Reason,
    TimeSpan WaitElapsed,
    TimeSpan? Timeout);
