using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Sequence.Compilation;

namespace OpenVisionLab.Machine.Simulation.Engine;

/// <summary>
/// Adapts deterministic simulation components to the Sequence runtime contract.
/// </summary>
internal sealed class DeterministicSequenceRuntimeContext : ISequenceRuntimeContext
{
    internal const string AxisScanTravelUnavailableMarker = " axis scan cannot fit full length";
    private readonly DeterministicSignalHub _signalHub;
    private readonly IReadOnlyList<ServoAxisComponent> _axes;
    private readonly IReadOnlyList<DeterministicVirtualCamera> _cameras;
    private readonly Action<string, string, string, long, TimeSpan> _emit;
    private readonly long _eventTick;
    private readonly TimeSpan _eventTime;
    private readonly bool _waitForExternalResult;
    private readonly IReadOnlyCollection<string> _numericalCameraIds;
    private readonly IReadOnlyDictionary<string, VirtualCameraExternalSource> _externalSources;
    private readonly Func<string, string?>? _workpieceInstanceIdAccessor;
    private readonly Func<string, SequenceContextOperationResult>? _workpieceFeedHandler;
    private readonly Func<string, SequenceContextOperationResult>? _workpieceEjectHandler;
    private readonly UnitMaterialFlowRuntime? _unitMaterialFlow;
    private readonly string? _unitId;
    private readonly Func<string, VirtualCameraCaptureInput?>? _captureInputProvider;
    private readonly Func<string, string?, string?, string?, bool, (VirtualCameraCaptureInput? Input, CameraCaptureInputError Error)?>? _ownedCaptureInputProvider;
    private readonly Func<string, bool>? _captureWaitProvider;
    private IAcquisitionMotion? _motion;
    private readonly IHardwareLineScanRuntime? _hardwareLineScan;
    private readonly Func<string, bool, string?>? _responseSignalProvider;
    private readonly Action<string, string, string?, string, string, long>? _recordAcceptedCapture;
    private readonly Action<RunAnalogComparison>? _recordAnalogComparison;
    private readonly OpenVisionLab.Machine.Simulation.History.IRunTimingRecorder? _timing;
    private readonly long _cycleOffset;
    private readonly Func<string, string?>? _signalSourceFaultProvider;
    private readonly IExecutionConditionPort? _executionConditions;
    private readonly ICameraExecutionConditionPort? _cameraConditions;
    private readonly StepLocation _location;
    private readonly HashSet<string> _noJudgmentReported = new(StringComparer.Ordinal);

    public DeterministicSequenceRuntimeContext(
        DeterministicSignalHub signalHub,
        IReadOnlyList<ServoAxisComponent> axes,
        IReadOnlyList<DeterministicVirtualCamera> cameras,
        long eventTick,
        TimeSpan eventTime,
        Action<string, string, string, long, TimeSpan> emit,
        bool waitForExternalResult = false,
        IReadOnlyDictionary<string, VirtualCameraExternalSource>? externalSources = null,
        Func<string, string?>? workpieceInstanceIdAccessor = null,
        Func<string, SequenceContextOperationResult>? workpieceFeedHandler = null,
        Func<string, SequenceContextOperationResult>? workpieceEjectHandler = null,
        UnitMaterialFlowRuntime? unitMaterialFlow = null,
        string? unitId = null,
        IReadOnlyCollection<string>? numericalCameraIds = null,
        Func<string, VirtualCameraCaptureInput?>? captureInputProvider = null,
        Func<string, bool>? captureWaitProvider = null,
        Func<string, bool, string?>? responseSignalProvider = null,
        IHardwareLineScanRuntime? hardwareLineScan = null,
        Func<string, string?, string?, string?, bool, (VirtualCameraCaptureInput? Input, CameraCaptureInputError Error)?>? ownedCaptureInputProvider = null,
        Action<string, string, string?, string, string, long>? recordAcceptedCapture = null, long cycleOffset = 0,
        Func<string, string?>? signalSourceFaultProvider = null,
        IExecutionConditionPort? executionConditions = null,
        StepLocation location = default, ICameraExecutionConditionPort? cameraConditions = null,
        OpenVisionLab.Machine.Simulation.History.IRunTimingRecorder? timing = null,
        Action<RunAnalogComparison>? recordAnalogComparison = null)
    {
        _executionConditions = executionConditions;
        _cameraConditions = cameraConditions;
        _location = location;
        _signalSourceFaultProvider = signalSourceFaultProvider;
        _responseSignalProvider = responseSignalProvider;
        _recordAcceptedCapture = recordAcceptedCapture;
        _timing = timing;
        _recordAnalogComparison = recordAnalogComparison;
        _cycleOffset = cycleOffset;
        _hardwareLineScan = hardwareLineScan;
        _captureInputProvider = captureInputProvider;
        _ownedCaptureInputProvider = ownedCaptureInputProvider;
        _captureWaitProvider = captureWaitProvider;
        _signalHub = signalHub;
        _axes = axes;
        _cameras = cameras;
        _eventTick = eventTick;
        _eventTime = eventTime;
        _emit = emit;
        _waitForExternalResult = waitForExternalResult;
        _numericalCameraIds = numericalCameraIds ?? Array.Empty<string>();
        _externalSources = externalSources
            ?? new Dictionary<string, VirtualCameraExternalSource>(StringComparer.Ordinal);
        _workpieceInstanceIdAccessor = workpieceInstanceIdAccessor;
        _workpieceFeedHandler = workpieceFeedHandler;
        _workpieceEjectHandler = workpieceEjectHandler;
        _unitMaterialFlow = unitMaterialFlow;
        _unitId = unitId;
    }

    public int? RootRepeatCountOverride => _unitId is null ? null : _unitMaterialFlow?.IndependentFeedBudget
        ?? _unitMaterialFlow?.FixedJigCycleBudget(_unitId) ?? _unitMaterialFlow?.SingleUnitCycleBudget(_unitId);

    public SequenceSignalReadResult ReadSignal(string signalId)
    {
        var read = _signalHub.ReadDigitalSignal(signalId);
        if (_executionConditions is { } conditions && read is { IsAccepted: true, Value: { } delivered })
            conditions.ObserveRead(signalId, delivered, _location, _unitId is { } unitId ? _unitMaterialFlow?.InstanceId(unitId) : null);
        return read.IsAccepted && read.Value.HasValue
            ? SequenceSignalReadResult.Success(read.Value.Value)
            : SequenceSignalReadResult.Failure(
                read.ErrorCode == SignalHubErrorCode.ChannelNotFound
                    ? SequenceContextErrorCode.TargetNotFound
                    : SequenceContextErrorCode.InvalidTargetKind,
                $"Signal '{signalId}' read failed: {read.ErrorCode}.");
    }

    public SequenceContextError? ReadSignalSourceFault(string signalId) =>
        _signalSourceFaultProvider?.Invoke(signalId) is { } message ? new SequenceContextError(SequenceContextErrorCode.Faulted, message) : null;

    public double? ReadAnalogInput(string signalId)
    {
        var read = _signalHub.ReadAnalogSignal(signalId);
        return read is { IsAccepted: true, Kind: ChannelKind.AnalogInput } ? read.Value : null;
    }

    public void RecordAnalogComparison(string signalId, string stepName, double? observed, double minimum, double maximum, bool? inRange)
    {
        var (name, unit) = _signalHub.DescribeAnalogInput(signalId);
        var code = inRange switch { true => "AnalogInRange", false => "AnalogOutsideRange", null => "AnalogUnobserved" };
        var label = string.IsNullOrWhiteSpace(name) || name == signalId ? "AI" : name;
        var value = observed.HasValue ? FormattableString.Invariant($"{observed.Value:R}") : "—";
        _emit("I/O", code, FormattableString.Invariant($"{label} · {value} ({minimum:R}–{maximum:R}) {unit}").TrimEnd(), _eventTick, _eventTime);
        _recordAnalogComparison?.Invoke(new RunAnalogComparison(_eventTick, _eventTime.TotalSeconds, _location.SequenceId, _location.StepId,
            stepName == _location.StepId ? string.Empty : stepName, signalId, label, unit, observed, minimum, maximum, inRange));
        _executionConditions?.ObserveAnalogComparison(signalId, observed, minimum, maximum, inRange, _location, CurrentProduct());
    }

    public SequenceContextOperationResult SetSignal(string signalId, bool value)
    {
        var write = _executionConditions?.WriteOutput(signalId, value, _location, CurrentProduct())
            ?? _signalHub.SetDigitalOutput(signalId, value, SignalWriteOwner.EmbeddedSequence);
        if (!write.IsAccepted)
        {
            return SequenceContextOperationResult.Failure(
                write.ErrorCode == SignalHubErrorCode.ChannelNotFound
                    ? SequenceContextErrorCode.TargetNotFound
                    : SequenceContextErrorCode.Rejected,
                $"Signal '{signalId}' write failed: {write.ErrorCode}.");
        }

        if (value && write.CurrentValue == true && _unitId is not null) _unitMaterialFlow?.NotePusherExtend(_unitId, signalId);

        if (write.StateChanged)
        {
            _executionConditions?.OnEquipmentOutputDelivered(signalId, write.CurrentValue == true, _location, CurrentProduct());
            _emit(
                "I/O",
                "DigitalOutputChanged",
                $"{signalId} = {FormatSignal(value)}.",
                _eventTick,
                _eventTime);
        }
        return SequenceContextOperationResult.Success();
    }

    public string? ResponseSignalFor(string signalId, bool value) => _responseSignalProvider?.Invoke(signalId, value);

    private string? CurrentProduct() => _unitId is { } unitId ? _unitMaterialFlow?.InstanceId(unitId) : null;

    public SequenceContextOperationResult RequestAxisMove(string axisId, double targetPosition) =>
        RequestAxisMove(axisId, targetPosition, null);

    public SequenceContextOperationResult RequestAxisMove(string axisId, double targetPosition, string? teachingPositionName)
    {
        var axis = _axes.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, axisId, StringComparison.Ordinal));
        if (axis is null)
        {
            return SequenceContextOperationResult.Failure(
                SequenceContextErrorCode.TargetNotFound,
                $"Axis '{axisId}' was not found.");
        }

        _executionConditions?.ApplyOriginOffset(axis, targetPosition, _location, CurrentProduct());
        var move = axis.MoveToTeachingPosition(targetPosition, teachingPositionName);
        if (!move.IsAccepted)
        {
            return SequenceContextOperationResult.Failure(
                SequenceContextErrorCode.Rejected,
                $"Axis '{axisId}' move failed: {move.ErrorCode}.");
        }

        if (_executionConditions is { } conditions && axis.State == AxisState.Moving)
        {
            conditions.DelayMotion(axis, targetPosition, _location);
            conditions.ApplyMotionFaults(axis, targetPosition, _location, CurrentProduct());
        }

        _emit(
            "Motion",
            "SequenceAxisMoveAccepted",
            $"{axisId} target = {targetPosition:F3}.",
            _eventTick,
            _eventTime);
        return SequenceContextOperationResult.Success();
    }

    private IAcquisitionMotion? CameraMotion => _motion ??= AcquisitionRuntime.Provider?.CreateMotion(
        _axes, _cameras, _unitMaterialFlow, _unitId, _eventTick, _eventTime, _emit);

    public SequenceCameraScanStartResult BeginCameraScan(string cameraId, int scanSign)
    {
        if (!_cameras.Any(camera => camera.Id == cameraId && camera.Configuration.ScanAxisId is not null))
            return SequenceCameraScanStartResult.NotAxisScan();
        return CameraMotion?.BeginCameraScan(cameraId, scanSign)
            ?? SequenceCameraScanStartResult.Failure(SequenceContextErrorCode.Unavailable, "Line scan requires the acquisition module.");
    }

    public SequenceAxisMotionReadResult ReadAxisMotionState(string axisId)
    {
        var axis = _axes.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, axisId, StringComparison.Ordinal));
        if (axis is null)
        {
            return SequenceAxisMotionReadResult.Failure(
                SequenceContextErrorCode.TargetNotFound,
                $"Axis '{axisId}' was not found.");
        }

        return axis.State switch
        {
            AxisState.Moving => SequenceAxisMotionReadResult.Success(SequenceAxisMotionState.Moving),
            AxisState.Idle when axis.IsWithinTargetTolerance => SequenceAxisMotionReadResult.Success(SequenceAxisMotionState.Completed),
            _ => SequenceAxisMotionReadResult.Success(SequenceAxisMotionState.Faulted)
        };
    }

    public SequenceCameraTriggerInput? ReadCameraTriggerInput(string cameraId)
    {
        var camera = _cameras.FirstOrDefault(candidate => string.Equals(candidate.Id, cameraId, StringComparison.Ordinal));
        return camera is null ? null : ReadTriggerInput(camera, requirePhysicalSensor: true);
    }

    public SequenceCameraTriggerInput? ReadSignalTriggerInput(string signalId)
    {
        var hardwareScan = _cameras.FirstOrDefault(camera => camera.TriggerInputChannelId == signalId
            && _hardwareLineScan?.UsesCandidate(camera) == true);
        if (hardwareScan is not null) return ReadTriggerInput(hardwareScan, requirePhysicalSensor: true);
        var camera = _cameras.FirstOrDefault(candidate => string.Equals(candidate.TriggerInputChannelId, signalId, StringComparison.Ordinal));
        return camera is null ? null : ReadTriggerInput(camera);
    }

    private SequenceCameraTriggerInput? ReadTriggerInput(DeterministicVirtualCamera camera, bool requirePhysicalSensor = false)
    {
        if (camera.TriggerInputChannelId is not { } channelId) return null;
        if (requirePhysicalSensor && _hardwareLineScan?.UsesCandidate(camera) == true)
        {
            var on = _signalHub.ReadDigitalSignal(channelId) is { IsAccepted: true, Value: true }
                && _hardwareLineScan.PhysicalSensorOn(camera);
            return new SequenceCameraTriggerInput(camera.Name, camera.TriggerInputName ?? channelId, on, channelId)
            {
                RequiresPhysicalSensor = true,
            };
        }
        // 읽을 수 없는 입력은 기다리지 않고 촬영한다(채널 없음은 준비 검사가 잡는다).
        if (_signalHub.ReadDigitalSignal(channelId) is not { IsAccepted: true } read) return null;
        return new SequenceCameraTriggerInput(string.IsNullOrWhiteSpace(camera.Name) ? camera.Id : camera.Name, string.IsNullOrWhiteSpace(camera.TriggerInputName) ? channelId : camera.TriggerInputName, read.Value == true, channelId, camera.AutoTriggerInput);
    }

    public void SendTriggerInput(string signalId, string signalName, bool value)
    {
        if (!_signalHub.SetDigitalInput(signalId, value, SignalWriteOwner.Manual).IsAccepted || !value) return;
        _emit("I/O", "ExternalTriggerAutoSent", $"외부 트리거 {signalName} 자동 입력 (시뮬레이션)", _eventTick, _eventTime);
    }

    public SequenceCameraTriggerResult TriggerCamera(string cameraId, string recipeId)
        => TriggerCamera(cameraId, recipeId, workpieceComponentId: null, sequenceId: null, sequenceStepId: null);

    public SequenceCameraTriggerResult TriggerCamera(
        string cameraId,
        string recipeId,
        string? workpieceComponentId)
        => TriggerCamera(cameraId, recipeId, workpieceComponentId, sequenceId: null, sequenceStepId: null);

    public SequenceCameraTriggerResult TriggerCamera(
        string cameraId,
        string recipeId,
        string? workpieceComponentId,
        string? sequenceId,
        string? sequenceStepId) => TriggerCamera(cameraId, recipeId, workpieceComponentId, sequenceId, sequenceStepId, cycle: 0);

    public SequenceCameraTriggerResult TriggerCamera(string cameraId, string recipeId, string? workpieceComponentId,
        string? sequenceId, string? sequenceStepId, long cycle) =>
        TriggerCamera(cameraId, recipeId, workpieceComponentId, sequenceId, sequenceStepId, cycle, default);

    public SequenceCameraTriggerResult TriggerCamera(string cameraId, string recipeId, string? workpieceComponentId,
        string? sequenceId, string? sequenceStepId, long cycle, TimeSpan stepEntry)
    {
        var camera = _cameras.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, cameraId, StringComparison.Ordinal));
        if (camera is null)
        {
            return SequenceCameraTriggerResult.Failure(
                SequenceContextErrorCode.TargetNotFound,
                $"Virtual camera '{cameraId}' was not found.");
        }

        // shortcut: 스캔 도중(노출 틱 안) 이송이 꺼지는 경우는 확인하지 않는다, 카메라 계약에 스캔 상태를 두면 틱마다 확인. 신호로 읽으므로 인계 설비(AllowForwardMotion)가 막은 정지는 놓친다, 컨베이어 실행 상태를 컨텍스트에 넘기면 바꾼다.
        if (AcquisitionRuntime.RequiresModule(camera.Configuration))
            return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.Unavailable, "This camera requires the acquisition module.");

        if (camera.ScanConveyorId == "")
        {
            return SequenceCameraTriggerResult.Failure(
                SequenceContextErrorCode.Rejected,
                $"{(string.IsNullOrWhiteSpace(camera.Name) ? camera.Id : camera.Name)} line scan has no conveyor under its field of view");
        }

        if (camera.ScanConveyorId is { } scanConveyorId && !(_signalHub.ReadDigitalSignal(scanConveyorId) is { IsAccepted: true, Value: true }))
        {
            return SequenceCameraTriggerResult.Failure(
                SequenceContextErrorCode.Rejected,
                $"{(string.IsNullOrWhiteSpace(camera.Name) ? camera.Id : camera.Name)} line scan captures only while the conveyor runs — {scanConveyorId} run output OFF");
        }

        HardwareScanPlan? hardwarePlan = null;
        if (_hardwareLineScan?.UsesCandidate(camera) == true)
        {
            var prepared = _hardwareLineScan.Prepare(camera, _unitId, _signalHub);
            if (prepared.Plan is null)
                return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.Rejected, prepared.Error!);
            hardwarePlan = prepared.Plan;
        }
        // 제품 예약(BeginCapture) 전에 돌려보낸다: 시야 가운데 앞에서 촬영하면 스캔 범위 경계에 걸려 판정 불가가 나므로 가운데에 닿을 때까지 기다린다.
        if (hardwarePlan is null && camera.ScanConveyorId is { Length: > 0 } && camera.Configuration.ScanAxisId is null && _captureWaitProvider?.Invoke(cameraId) == true)
            return SequenceCameraTriggerResult.Waiting();

        var location = new StepLocation(sequenceId, sequenceStepId);
        Guid? triggerIdentity = null;
        string triggerBasis = "basis=sequence";
        if (_cameraConditions is { } cameraConditions)
        {
            string? currentProduct = string.IsNullOrWhiteSpace(workpieceComponentId)
                ? _unitId is null ? null : _unitMaterialFlow?.InstanceId(_unitId)
                : _workpieceInstanceIdAccessor?.Invoke(workpieceComponentId);
            triggerBasis = hardwarePlan is not null
                ? FormattableString.Invariant($"basis=sensor;materialX={hardwarePlan.StartX:R};encoder={hardwarePlan.EncoderStart:R}")
                : _axes.FirstOrDefault(axis => axis.Id == camera.Configuration.ScanAxisId) is { } scanAxis
                    ? FormattableString.Invariant($"basis=encoder;axisPosition={scanAxis.Position:R}")
                    : camera.TriggerInputChannelId is null ? "basis=sequence" : "basis=input";
            var gate = cameraConditions.BeforeTrigger(camera, location, stepEntry, _eventTime, currentProduct, triggerBasis);
            if (gate.Blocked is { } blocked) return blocked;
            triggerIdentity = gate.TriggerId;
        }

        string? workpieceInstanceId = null;
        bool useUnitSlot = false;
        var ngSample = false;
        if (_unitId is not null && _unitMaterialFlow is not null && string.IsNullOrWhiteSpace(workpieceComponentId))
        {
            if (!_unitMaterialFlow.BeginCapture(_unitId, cameraId, out workpieceInstanceId, out ngSample))
                return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.Rejected, "The unit slot has no active workpiece to inspect.");
            if (_unitMaterialFlow.Enabled)
            {
                workpieceComponentId = _unitId;
                useUnitSlot = true;
            }
        }
        else if (!string.IsNullOrWhiteSpace(workpieceComponentId))
        {
            workpieceInstanceId = _workpieceInstanceIdAccessor?.Invoke(workpieceComponentId);
            if (string.IsNullOrWhiteSpace(workpieceInstanceId))
            {
                return SequenceCameraTriggerResult.Failure(
                    SequenceContextErrorCode.Rejected,
                    $"Workpiece position '{workpieceComponentId}' has no active instance to inspect.");
            }
        }

        VirtualCameraFrameEvidence? frameEvidence = null;
        bool localExternalResult = _cameraConditions?.UsesLocalCamera(camera) == true;
        var waitForExternalResult = localExternalResult || _waitForExternalResult && !camera.SkipsExternalInspection;
        (int Width, int Height)? ngSynthResolution = null;
        if (waitForExternalResult && !localExternalResult && !_numericalCameraIds.Contains(cameraId, StringComparer.Ordinal))
        {
            if (!_externalSources.TryGetValue(cameraId, out var source))
            {
                return SequenceCameraTriggerResult.Failure(
                    SequenceContextErrorCode.Unavailable,
                    $"No preflighted external source is armed for virtual camera '{cameraId}'.");
            }

            if (ngSample && !camera.HasImageSet)
            {
                // NG 샘플 차례의 고정 파일 카메라는 파일 대신 합성 결함 영상으로 촬영하고 외부 검사 결과를 기다리지 않는다.
                waitForExternalResult = false;
                ngSynthResolution = (source.Width, source.Height);
            }
            else frameEvidence = source.CreateEvidence(camera.CreateNextAcquisitionId());
        }

        var referenceAxis = camera.ReferenceAxisId is { } axisId ? _axes.FirstOrDefault(axis => axis.Id == axisId) : null;
        if (camera.ReferenceAxisId is not null && referenceAxis is null)
            return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.TargetNotFound, "촬영 기준 축을 찾을 수 없습니다.");
        var owned = hardwarePlan is null
            ? _ownedCaptureInputProvider?.Invoke(cameraId, _unitId, workpieceComponentId, workpieceInstanceId, useUnitSlot) : null;
        if (owned is { } strict && (strict.Error != CameraCaptureInputError.None || strict.Input is null))
            return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.Rejected,
                $"Camera '{cameraId}' ownedScene: {strict.Error} (unit '{_unitId}', expected instance '{workpieceInstanceId}').");
        var sceneInput = hardwarePlan is not null ? hardwarePlan.Input
            : owned.HasValue ? owned.Value.Input : _captureInputProvider?.Invoke(cameraId);
        // 축 위치 오차는 축 장착 카메라의 시야 중심만 옮기므로 제품의 상대 위치가 그만큼 줄어든다. 고정 카메라는 무시한다.
        double axisErr = referenceAxis is not null ? _unitMaterialFlow?.CaptureCondition?.AxisErr ?? 0 : 0;
        if (axisErr != 0 && sceneInput is not null) sceneInput = sceneInput with { RelativeX = sceneInput.RelativeX - axisErr };
        if (hardwarePlan is null && sceneInput is not null && FieldOfViewBoundaryFailure(camera, sceneInput) is { } boundaryMessage)
            return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.FieldOfViewBoundary, boundaryMessage);
        var captureCondition = _unitMaterialFlow?.CaptureCondition;
        var generatedKind = camera.Configuration.NumericalInput?.InputKind ?? camera.Configuration.ImageGenerator?.MockSettings?.InputKind;
        var placement = _unitId is not null ? _unitMaterialFlow?.Placement(_unitId, workpieceInstanceId) ?? default : default;
        var exposureDecisions = _executionConditions?.PrepareExposure(cameraId, new(sequenceId, sequenceStepId));
        var exposure = exposureDecisions?.FirstOrDefault(decision => decision.Applied);
        double authoredShake = (camera.Configuration.NumericalInput ?? camera.Configuration.ImageGenerator?.MockSettings)?.Shake ?? 0;
        double originalShake = authoredShake + (captureCondition?.Shake ?? 0);
        double appliedShake = exposure is { Applied: true } ? Math.Min(50, originalShake + exposure.ExposureOffset) : originalShake;
        var continuousLightId = camera.Configuration.ContinuousLightChannelId;
        var continuousLightOff = generatedKind == NumericalCameraInputKind.Image2D
            && continuousLightId is not null
            && _signalHub.ReadDigitalSignal(continuousLightId) is { IsAccepted: true, Value: false };
        if (continuousLightOff || placement.Rotation != 0 || appliedShake != originalShake)
        {
            captureCondition = new CaptureConditionValues
            {
                Gain = (captureCondition?.Gain ?? 1) * (continuousLightOff ? 0.15 : 1),
                Noise = captureCondition?.Noise ?? 2,
                Blur = captureCondition?.Blur ?? 0,
                Shake = appliedShake - authoredShake,
                Yaw = (captureCondition?.Yaw ?? 0) + placement.Rotation,
                Tilt = captureCondition?.Tilt ?? 0,
            };
        }
        var trigger = camera.Trigger(
            recipeId,
            frameEvidence,
            inspectionEvidence: null,
            waitForExternalResult: waitForExternalResult,
            workpieceComponentId: workpieceComponentId,
            workpieceInstanceId: workpieceInstanceId,
            axisOffset: (camera.Configuration.PixelInspection is { Kind: CameraPixelInspectionKind.Pose } poseRecipe
                ? _axes.FirstOrDefault(axis => axis.Id == poseRecipe.XAxisId)?.Position ?? 0 : referenceAxis?.Position ?? 0) + axisErr,
            // 기존 장면 탐색의 ID는 승계하지 않는다. 검증한 ownedScene은 같은 제품의 위치와 신원을 함께 보존한다.
            captureInput: owned.HasValue || sceneInput is null ? sceneInput : sceneInput with { WorkpieceComponentId = null, WorkpieceInstanceId = null },
            ngSample: ngSample,
            captureCondition: captureCondition,
            ngSynthResolution: ngSynthResolution,
            captureSimulationSeconds: _eventTime.TotalSeconds,
            thetaAxisPosition: _axes.FirstOrDefault(axis => axis.Id == camera.Configuration.PixelInspection?.ThetaAxisId)?.Position ?? 0,
            placementX: sceneInput is null ? placement.X : 0,
            placementY: sceneInput is null ? placement.Y : 0,
            productFeedOrdinal: _unitId is { } unit && workpieceInstanceId is { } instance
                ? _unitMaterialFlow?.ProductFeedOrdinal(unit, instance) : null);
        if (!trigger.IsAccepted || string.IsNullOrWhiteSpace(trigger.AcquisitionId))
        {
            var contextCode = trigger.ErrorCode switch
            {
                VirtualCameraTriggerErrorCode.CameraFaulted => SequenceContextErrorCode.Faulted,
                _ => SequenceContextErrorCode.Rejected
            };
            // 원문 메시지는 로그 · 알람 상세용이다. 거절 코드와 원인은 따로 실어 화면이 문장을 읽지 않고 원인을 고르게 한다.
            return new SequenceCameraTriggerResult(false, null, new SequenceContextError(
                contextCode,
                $"Virtual camera '{cameraId}' trigger failed: {trigger.ErrorCode}{(trigger.NotMeasurableReason is { } reason ? $" ({reason})" : "")}.")
            {
                CaptureRejectionCode = trigger.ErrorCode.ToString(),
                CaptureRejectionReason = trigger.NotMeasurableReason
            });
        }

        if (hardwarePlan is not null && !_hardwareLineScan!.Start(camera, hardwarePlan, trigger.AcquisitionId, _signalHub, _eventTick, _eventTime))
        {
            camera.Fault();
            return SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.Rejected, "Accepted hardware scan could not claim its strobe.");
        }

        _cameraConditions?.CameraTriggered(camera, location, _eventTime, triggerIdentity, trigger.AcquisitionId,
            camera.CurrentWorkpieceInstanceId, triggerBasis);

        if (cycle > 0 && sequenceId is { Length: > 0 } && sequenceStepId is { Length: > 0 })
        {
            _recordAcceptedCapture?.Invoke(cameraId, trigger.AcquisitionId, _unitId, sequenceId, sequenceStepId, _cycleOffset + cycle);
            _timing?.Capture(cameraId, trigger.AcquisitionId, _unitId, sequenceId, sequenceStepId,
                camera.CurrentWorkpieceInstanceId, _eventTick, _eventTime);
        }
        if (exposureDecisions is not null)
            foreach (var decision in exposureDecisions)
                _executionConditions!.CommitExposure(decision, trigger.AcquisitionId, originalShake, decision.Applied ? appliedShake : originalShake);

        string sequenceContext = string.IsNullOrWhiteSpace(sequenceId)
            || string.IsNullOrWhiteSpace(sequenceStepId)
                ? string.Empty
                : $" in sequence '{sequenceId}' at step '{sequenceStepId}'";
        string workpieceContext = string.IsNullOrWhiteSpace(workpieceComponentId)
            ? string.Empty
            : $" for workpiece component '{workpieceComponentId}'";
        string workpieceInstanceContext = string.IsNullOrWhiteSpace(workpieceInstanceId)
            ? string.Empty
            : $" instance '{workpieceInstanceId}'";
        _emit(
            "Camera",
            "CameraTriggered",
            $"{cameraId} started {trigger.AcquisitionId} for recipe '{recipeId}'{sequenceContext}" +
            $"{workpieceContext}{workpieceInstanceContext}.",
            _eventTick,
            _eventTime);
        if (continuousLightOff)
            _emit("Warning", "CameraContinuousLightOff",
                $"{camera.Name}: light '{continuousLightId}' is OFF for acquisition '{trigger.AcquisitionId}' (dark image).",
                _eventTick, _eventTime);
        // 참고용(Record) 외부 카메라: 기다림 없이 내보내는 외부 요청 경로가 엔진에 없어 이벤트만 남긴다. 요청 id는 촬영 id.
        if (_waitForExternalResult && camera.IsExternalRecord)
        {
            _emit(
                "Vision",
                "CameraInspectionReferenceRequest",
                $"{(camera.InspectionProvider == CameraInspectionProvider.External3D ? "3D Studio" : "2D Studio")} reference inspection request {trigger.AcquisitionId} — branching uses the built-in judgment",
                _eventTick,
                _eventTime);
        }
        return SequenceCameraTriggerResult.Success(trigger.AcquisitionId);
    }

    // 실행 전 촬영 자리 점검(ICaptureFitCheck)과 같은 식: X는 (가로 범위 − 길이) / 2 − 여유, Y는 (시야 세로 − 폭) / 2 이내여야 한다(경계 포함).
    // 가로 범위는 컨베이어 라인스캔이면 스캔 길이, 그 밖(일반 · 축 이송 스캔)에는 시야 가로다. 제품 크기나 기하 시야를 모르면 판정하지 않는다(null).
    private static string? FieldOfViewBoundaryFailure(DeterministicVirtualCamera camera, VirtualCameraCaptureInput input)
    {
        var configuration = camera.Configuration;
        if (configuration.NumericalInput is not { FieldOfViewHeight: { } height, ResolutionWidth: { } resolution } numerical
            || input.ProductLength is not { } length || input.ProductWidth is not { } width) return null;
        double fovWidth = numerical.FieldOfView;
        if (configuration.InspectPartialField && input.Mode == VirtualCameraCaptureMode.Scene
            && Math.Abs(input.RelativeX) < (fovWidth + length) / 2 && Math.Abs(input.RelativeY) < (height + width) / 2) return null;
        string scan = configuration.ScanAxisId is not null ? "Axis" : configuration.ScanConveyorId is { Length: > 0 } && configuration.ScanLength > 0 ? "Line" : "None";
        double range = scan == "Line" ? configuration.ScanLength : fovWidth;
        double half = (range - length) / 2 - Readiness.CaptureFitCalculator.Margin(fovWidth, resolution);
        if (Math.Abs(input.RelativeX) <= half && Math.Abs(input.RelativeY) <= (height - width) / 2) return null;
        return FieldOfViewBoundaryMessage.Format(string.IsNullOrWhiteSpace(camera.Name) ? camera.Id : camera.Name, input, fovWidth, height, resolution, range, scan);
    }

    public SequenceContextOperationResult FeedWorkpiece(string workpieceComponentId) =>
        _workpieceFeedHandler?.Invoke(workpieceComponentId)
        ?? SequenceContextOperationResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Workpiece feeding is not available in this runtime context.");

    public SequenceContextOperationResult EjectWorkpiece(string workpieceComponentId) =>
        _workpieceEjectHandler?.Invoke(workpieceComponentId)
        ?? SequenceContextOperationResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Workpiece ejection is not available in this runtime context.");

    public SequenceContextOperationResult MarkWorkpiece(string cameraId, string text)
    {
        var camera = _cameras.FirstOrDefault(candidate => candidate.Id == cameraId);
        var product = _unitId is null ? null : _unitMaterialFlow?.InstanceId(_unitId);
        if (camera is null || string.IsNullOrWhiteSpace(product))
            return SequenceContextOperationResult.Failure(SequenceContextErrorCode.Unavailable, "Virtual marking requires the current unit product and camera.");
        if (!camera.MarkWorkpiece(product, text, out var reason))
            return SequenceContextOperationResult.Failure(SequenceContextErrorCode.Rejected, reason ?? "Virtual marking failed.");
        _emit("Vision", "VirtualMarkCompleted", $"{cameraId}: {text}", _eventTick, _eventTime);
        return SequenceContextOperationResult.Success();
    }

    public SequencePoseCorrectionReadResult ReadPoseCorrection(string cameraId, string acquisitionId) =>
        CameraMotion?.ReadPoseCorrection(cameraId, acquisitionId)
        ?? new(false, false, null, new SequenceContextError(SequenceContextErrorCode.Unavailable, "Measured pose correction is unavailable."));

    public SequenceContextOperationResult RequestPoseCorrection(SequencePoseCorrection correction) =>
        CameraMotion?.RequestPoseCorrection(correction)
        ?? SequenceContextOperationResult.Failure(SequenceContextErrorCode.Unavailable, "Measured pose correction is unavailable.");

    public void RecordPoseCorrectionResult(string cameraId, string acquisitionId, bool passed, bool consumeFailureBranch = false) =>
        CameraMotion?.RecordPoseCorrectionResult(cameraId, acquisitionId, passed, consumeFailureBranch);

    public SequenceVisionResultReadResult ReadVisionResult(
        string cameraId,
        string acquisitionId)
    {
        var camera = _cameras.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, cameraId, StringComparison.Ordinal));
        if (camera is null)
        {
            return SequenceVisionResultReadResult.Failure(
                SequenceContextErrorCode.TargetNotFound,
                $"Virtual camera '{cameraId}' was not found.");
        }

        var snapshot = camera.CaptureSnapshot();
        if (snapshot.CurrentAcquisitionId is null)
        {
            return SequenceVisionResultReadResult.Success(SequenceVisionResultState.NotTriggered);
        }

        if (!string.Equals(snapshot.CurrentAcquisitionId, acquisitionId, StringComparison.Ordinal))
        {
            return SequenceVisionResultReadResult.Failure(
                SequenceContextErrorCode.Unavailable,
                $"Virtual camera '{cameraId}' no longer owns acquisition '{acquisitionId}'.");
        }

        if (snapshot.State == VirtualCameraState.FrameReady && camera.Configuration.PixelInspection is { Kind: CameraPixelInspectionKind.Text } textRecipe)
        {
            var expectedProduct = _unitId is null ? null : _unitMaterialFlow?.InstanceId(_unitId);
            var reading = snapshot.Result?.TextReading;
            if (string.IsNullOrWhiteSpace(expectedProduct) || reading is null || reading.Identity.ProductId != expectedProduct
                || snapshot.Result?.WorkpieceInstanceId != expectedProduct || reading.Identity.AcquisitionId != acquisitionId
                || reading.Identity.CameraId != cameraId || reading.Identity.FrameId != snapshot.Result?.FrameEvidence?.FrameId
                || reading.Identity.InputSha256 != snapshot.Result?.FrameEvidence?.ContentSha256)
                return SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.Rejected, "Text reading does not belong to the current product and acquisition.");
            double age = _eventTime.TotalSeconds - reading.Identity.CaptureSimulationSeconds;
            if (!double.IsFinite(age) || age < 0 || age > textRecipe.MaxAgeSeconds)
                return SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.Rejected, "Text reading has expired.");
        }

        var read = snapshot.State switch
        {
            VirtualCameraState.Idle =>
                SequenceVisionResultReadResult.Success(SequenceVisionResultState.NotTriggered),
            VirtualCameraState.Exposing or VirtualCameraState.Transferring =>
                SequenceVisionResultReadResult.Success(SequenceVisionResultState.Pending),
            VirtualCameraState.AwaitingExternalResult =>
                SequenceVisionResultReadResult.Success(SequenceVisionResultState.Pending),
            VirtualCameraState.Faulted when snapshot.MeasurementFault && snapshot.NumericalInput is { } heightInput
                && heightInput.Frame.FrameId == acquisitionId && heightInput.HeightMapMeasurement is { NotMeasurableReason: { } reason } measurement =>
                new SequenceVisionResultReadResult(false, SequenceVisionResultState.Faulted, new SequenceContextError(SequenceContextErrorCode.Faulted,
                    $"Virtual camera '{cameraId}' acquisition '{acquisitionId}' is not measurable ({reason}).")
                {
                    HeightAcquisitionFault = new(cameraId, acquisitionId, snapshot.WorkpieceId, measurement, heightInput.Frame.RawRaster?.ValidityMask is not null)
                }),
            VirtualCameraState.Faulted when snapshot.MeasurementFault && snapshot.NumericalInput?.ImageNotMeasurableReason is { } imageReason =>
                SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.Faulted,
                    $"Virtual camera '{cameraId}' acquisition '{acquisitionId}' is not measurable ({imageReason}, measurable {snapshot.NumericalInput.MeasurablePixels} px, required {snapshot.NumericalInput.RequiredPixels} px)."),
            VirtualCameraState.Faulted =>
                SequenceVisionResultReadResult.Success(SequenceVisionResultState.Faulted),
            VirtualCameraState.FrameReady => ReadCompletedVisionResult(snapshot, acquisitionId),
            _ => SequenceVisionResultReadResult.Failure(
                SequenceContextErrorCode.Unavailable,
                $"Virtual camera '{cameraId}' returned an unsupported state '{snapshot.State}'.")
        };
        if (camera.InspectionProvider == CameraInspectionProvider.None && snapshot.State == VirtualCameraState.FrameReady && read.IsSuccess)
        {
            // 판정 없음(촬영만): 스텝은 성공 경로로 끝내되 제품에 OK/NG를 기록하지 않는다. 이벤트는 촬영 id당 한 번.
            if (_noJudgmentReported.Add(acquisitionId))
                _emit("Vision", "CameraInspectionNoJudgment", "No judgment (capture only) — excluded from branching", _eventTick, _eventTime);
            return read;
        }
        if (_unitId is not null && read.IsSuccess && read.State is SequenceVisionResultState.Passed or SequenceVisionResultState.Failed
            && _unitMaterialFlow?.ImageInspectionPath(_unitId) is { } imagePath && imagePath.Manages(cameraId)
            && !imagePath.Consume(_location.SequenceId, _location.StepId, cameraId, acquisitionId, snapshot.Result?.WorkpieceInstanceId,
                read.State, snapshot.Result?.ExternalResultEvidence))
            return SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.Rejected,
                "The external image result does not match the required product inspection step.");
        if (_unitId is not null && _unitMaterialFlow is not null && read.IsSuccess
            && _unitMaterialFlow.TryRecordInspection(_unitId, cameraId, snapshot.Result?.WorkpieceInstanceId, read.State)
            && snapshot.Result is { WorkpieceInstanceId: { } product } result)
            _timing?.Apply(cameraId, acquisitionId, product, result.ExternalResultEvidence?.HandoffMessageId.ToString("N"),
                _eventTick, _eventTime);
        return read;
    }

    public SequenceUnitOperationResult ExecuteUnitOperation(UnitOperationStep step, TimeSpan elapsed)
    {
        if (_unitMaterialFlow is null) return SequenceUnitOperationResult.Failure("Unit material flow is not configured.");
        var result = _unitMaterialFlow.Execute(step, elapsed);
        if ((_executionConditions is not null || _unitMaterialFlow.HasPlacement) && result.IsComplete
            && step.Action is (OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.FeedUnitWorkpiece
                or OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.ReceiveUnitWorkpiece)
            && _unitMaterialFlow.InstanceId(step.UnitId) is { } id)
            _unitMaterialFlow.SetPlacement(step.UnitId, id, _executionConditions?.Seat(step.UnitId, id, _location with { StepId = step.Id }) ?? default);
        return result;
    }

    public SequenceUnitOperationResult ResolveMaterialPosition(string materialPositionId, out double x, out double y, out double axisPosition)
    {
        x = y = axisPosition = 0;
        return _unitMaterialFlow?.ResolveMaterialPosition(materialPositionId, out x, out y, out axisPosition)
            ?? SequenceUnitOperationResult.Failure("Material positions are unavailable.");
    }

    public SequenceVisionResultReadResult ReadUnitInspection(string unitId) => _unitMaterialFlow?.ReadBranchInspection(unitId)
        ?? SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.Unavailable, "Unit inspection is not configured.");

    private static SequenceVisionResultReadResult ReadCompletedVisionResult(
        VirtualCameraSnapshot snapshot,
        string acquisitionId)
    {
        if (snapshot.Result is null
            || !string.Equals(snapshot.Result.AcquisitionId, acquisitionId, StringComparison.Ordinal))
        {
            return SequenceVisionResultReadResult.Failure(
                SequenceContextErrorCode.Unavailable,
                $"Virtual camera '{snapshot.Id}' has no result for acquisition '{acquisitionId}'.");
        }

        return SequenceVisionResultReadResult.Success(
            snapshot.Result.Decision == PlaceholderInspectionDecision.Pass
                ? SequenceVisionResultState.Passed
                : SequenceVisionResultState.Failed);
    }

    private static string FormatSignal(bool value) => value ? "ON" : "OFF";
}
