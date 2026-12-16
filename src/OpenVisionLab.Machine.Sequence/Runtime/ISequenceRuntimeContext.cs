namespace OpenVisionLab.Machine.Sequence.Runtime;

public enum SequenceContextErrorCode
{
    TargetNotFound,
    InvalidTargetKind,
    Rejected,
    Unavailable,
    Faulted,
    FieldOfViewBoundary
}

public sealed record SequenceContextError(SequenceContextErrorCode Code, string Message)
{
    public SequenceExitZoneObservation? ExitZone { get; init; }
    public OpenVisionLab.Machine.Core.Devices.HeightAcquisitionFault? HeightAcquisitionFault { get; init; }
    public bool CameraTriggerOmitted { get; init; }
    public string? CameraTriggerCameraId { get; init; }
    public string? CameraTriggerProductId { get; init; }

    /// <summary>카메라가 촬영 요청을 거절했을 때 그 거절 코드 이름(VirtualCameraTriggerErrorCode)이다. 촬영 거절이 아니면 null.
    /// 화면은 Message 원문을 읽지 않고 이 값과 CaptureRejectionReason으로 원인을 고른다.</summary>
    public string? CaptureRejectionCode { get; init; }

    /// <summary>카메라가 거절과 함께 남긴 원인 코드(VirtualCameraTriggerResult.NotMeasurableReason). 없으면 null.</summary>
    public string? CaptureRejectionReason { get; init; }
}

public sealed record SequenceExitZoneObservation(string ProductId, string? ExitId, string ExitName,
    double ProductX, double ProductY, double ExitX, double ExitY, double Width, double Height);

public readonly record struct SequenceContextOperationResult(bool IsSuccess, SequenceContextError? Error)
{
    public static SequenceContextOperationResult Success() => new(true, null);

    public static SequenceContextOperationResult Failure(SequenceContextErrorCode code, string message) =>
        new(false, new SequenceContextError(code, message));
}

public readonly record struct SequenceSignalReadResult(bool IsSuccess, bool Value, SequenceContextError? Error)
{
    public static SequenceSignalReadResult Success(bool value) => new(true, value, null);

    public static SequenceSignalReadResult Failure(SequenceContextErrorCode code, string message) =>
        new(false, false, new SequenceContextError(code, message));
}

/// <summary>촬영 스텝의 스캔 시작 요청 결과. AxisId가 null이면 축 이송 스캔이 아니다(일반 촬영 경로).</summary>
public readonly record struct SequenceCameraScanStartResult(bool IsSuccess, string? AxisId, SequenceContextError? Error)
{
    public static SequenceCameraScanStartResult NotAxisScan() => new(true, null, null);

    public static SequenceCameraScanStartResult Started(string axisId) => new(true, axisId, null);

    public static SequenceCameraScanStartResult Failure(SequenceContextErrorCode code, string message) =>
        new(false, null, new SequenceContextError(code, message));
}

public enum SequenceAxisMotionState
{
    Moving,
    Completed,
    Faulted
}

public readonly record struct SequenceAxisMotionReadResult(
    bool IsSuccess,
    SequenceAxisMotionState State,
    SequenceContextError? Error)
{
    public static SequenceAxisMotionReadResult Success(SequenceAxisMotionState state) => new(true, state, null);

    public static SequenceAxisMotionReadResult Failure(SequenceContextErrorCode code, string message) =>
        new(false, SequenceAxisMotionState.Faulted, new SequenceContextError(code, message));
}

public enum SequenceVisionResultState
{
    NotTriggered,
    Pending,
    Passed,
    Failed,
    Faulted
}

public readonly record struct SequenceVisionResultReadResult(
    bool IsSuccess,
    SequenceVisionResultState State,
    SequenceContextError? Error)
{
    public static SequenceVisionResultReadResult Success(SequenceVisionResultState state) =>
        new(true, state, null);

    public static SequenceVisionResultReadResult Failure(SequenceContextErrorCode code, string message) =>
        new(false, SequenceVisionResultState.Faulted, new SequenceContextError(code, message));
}

public readonly record struct SequenceCameraTriggerResult(
    bool IsSuccess,
    string? AcquisitionId,
    SequenceContextError? Error,
    bool IsWaiting = false)
{
    /// <summary>촬영할 제품이 아직 시야 가운데에 오지 않아 이번 틱은 촬영하지 않고 같은 스텝에서 기다린다.</summary>
    public static SequenceCameraTriggerResult Waiting() => new(false, null, null, true);

    public static SequenceCameraTriggerResult Success(string acquisitionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(acquisitionId);
        return new SequenceCameraTriggerResult(true, acquisitionId, null);
    }

    public static SequenceCameraTriggerResult Failure(SequenceContextErrorCode code, string message) =>
        new(false, null, new SequenceContextError(code, message));
}

public readonly record struct SequenceUnitOperationResult(bool IsSuccess, bool IsComplete, SequenceContextError? Error, bool EndSequence = false)
{
    public static SequenceUnitOperationResult SupplyFinished() => new(true, false, null, true);
    public static SequenceUnitOperationResult Complete() => new(true, true, null);
    public static SequenceUnitOperationResult Waiting() => new(true, false, null);
    public static SequenceUnitOperationResult Failure(string message) => new(false, false, new SequenceContextError(SequenceContextErrorCode.Rejected, message));
}

/// <summary>HW 트리거 카메라의 트리거 입력 현재 값. 카메라 · 신호 이름은 고장 문구에 쓴다.</summary>
public sealed record SequenceCameraTriggerInput(string CameraName, string SignalName, bool IsOn, string? SignalId = null, bool AutoSend = false)
{
    public bool RequiresPhysicalSensor { get; init; }
}

public interface ISequenceRuntimeContext
{
    SequenceContextOperationResult MarkWorkpiece(string cameraId, string text) =>
        SequenceContextOperationResult.Failure(SequenceContextErrorCode.Unavailable, "Virtual marking is unavailable.");

    SequencePoseCorrectionReadResult ReadPoseCorrection(string cameraId, string acquisitionId) =>
        new(false, false, null, new SequenceContextError(SequenceContextErrorCode.Unavailable, "Measured pose correction is unavailable."));

    SequenceContextOperationResult RequestPoseCorrection(SequencePoseCorrection correction) =>
        SequenceContextOperationResult.Failure(SequenceContextErrorCode.Unavailable, "Measured pose correction is unavailable.");

    void RecordPoseCorrectionResult(string cameraId, string acquisitionId, bool passed, bool consumeFailureBranch = false) { }
    /// <summary>Repeat count for this run, or null to use the authored count.</summary>
    int? RootRepeatCountOverride => null;

    /// <summary>HW 트리거 입력이 지정된 카메라면 그 입력을 돌려주고, 아니면 null(기다리지 않는다).</summary>
    SequenceCameraTriggerInput? ReadCameraTriggerInput(string cameraId) => null;

    /// <summary>신호가 어떤 카메라의 HW 트리거 입력이면 그 입력을(입력 대기 스텝용), 아니면 null.</summary>
    SequenceCameraTriggerInput? ReadSignalTriggerInput(string signalId) => null;

    /// <summary>자동 전송: 트리거 입력을 value로 둔다. 켤 때(value = true)만 실행 기록 한 줄을 남긴다.</summary>
    void SendTriggerInput(string signalId, string signalName, bool value) { }

    SequenceSignalReadResult ReadSignal(string signalId);

    double? ReadAnalogInput(string signalId) => null;

    void RecordAnalogComparison(string signalId, string stepName, double? observed, double minimum, double maximum, bool? inRange) { }

    /// <summary>신호를 내는 장치가 그 신호를 바꿀 수 없는 상태(인덱스 테이블 회전축 알람 · 인덱스 거부 등)면 원인을, 아니면 null.
    /// 신호 대기 스텝은 이 값이 있으면 시간 초과를 기다리지 않고 그 장치를 원인으로 멈춘다.</summary>
    SequenceContextError? ReadSignalSourceFault(string signalId) => null;

    SequenceContextOperationResult SetSignal(string signalId, bool value);

    /// <summary>출력을 value로 바꾼 뒤 장치가 응답했는지 알리는 입력 신호(실린더 전진 · 후진 감지). 없으면 null(기다리지 않는다).</summary>
    string? ResponseSignalFor(string signalId, bool value) => null;

    SequenceContextOperationResult RequestAxisMove(string axisId, double targetPosition);

    SequenceContextOperationResult RequestAxisMove(string axisId, double targetPosition, string? teachingPositionName) =>
        RequestAxisMove(axisId, targetPosition);

    SequenceUnitOperationResult ResolveMaterialPosition(string materialPositionId, out double x, out double y, out double axisPosition)
    {
        x = y = axisPosition = 0;
        return SequenceUnitOperationResult.Failure("Material positions are unavailable.");
    }

    SequenceAxisMotionReadResult ReadAxisMotionState(string axisId);

    SequenceCameraTriggerResult TriggerCamera(string cameraId, string recipeId) =>
        SequenceCameraTriggerResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Camera triggering is not available in this runtime context.");

    SequenceCameraTriggerResult TriggerCamera(
        string cameraId,
        string recipeId,
        string? workpieceComponentId) => string.IsNullOrWhiteSpace(workpieceComponentId)
        ? TriggerCamera(cameraId, recipeId)
        : SequenceCameraTriggerResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Workpiece-associated camera triggering is not available in this runtime context.");

    SequenceCameraTriggerResult TriggerCamera(
        string cameraId,
        string recipeId,
        string? workpieceComponentId,
        string? sequenceId,
        string? sequenceStepId) => TriggerCamera(cameraId, recipeId, workpieceComponentId);

    SequenceCameraTriggerResult TriggerCamera(string cameraId, string recipeId, string? workpieceComponentId,
        string sequenceId, string sequenceStepId, long cycle) =>
        TriggerCamera(cameraId, recipeId, workpieceComponentId, sequenceId, sequenceStepId);

    SequenceCameraTriggerResult TriggerCamera(string cameraId, string recipeId, string? workpieceComponentId,
        string sequenceId, string sequenceStepId, long cycle, TimeSpan stepEntry) =>
        TriggerCamera(cameraId, recipeId, workpieceComponentId, sequenceId, sequenceStepId, cycle);

    /// <summary>축 이송 라인스캔 카메라면 스캔 축을 스캔 길이만큼 스캔 속도로 움직이기 시작한다(scanSign 0 = 지정 없음). 이동 완료는 ReadAxisMotionState로 확인한다.</summary>
    SequenceCameraScanStartResult BeginCameraScan(string cameraId, int scanSign) => SequenceCameraScanStartResult.NotAxisScan();

    SequenceContextOperationResult FeedWorkpiece(string workpieceComponentId) =>
        SequenceContextOperationResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Workpiece feeding is not available in this runtime context.");

    SequenceContextOperationResult EjectWorkpiece(string workpieceComponentId) =>
        SequenceContextOperationResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Workpiece ejection is not available in this runtime context.");

    SequenceUnitOperationResult ExecuteUnitOperation(Compilation.UnitOperationStep step, TimeSpan elapsed) =>
        SequenceUnitOperationResult.Failure("Unit material flow is not available in this runtime context.");

    SequenceVisionResultReadResult ReadUnitInspection(string unitId) =>
        SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.Unavailable, "Unit inspection is not available in this runtime context.");

    SequenceVisionResultReadResult ReadVisionResult(string cameraId, string acquisitionId) =>
        SequenceVisionResultReadResult.Failure(
            SequenceContextErrorCode.Unavailable,
            "Vision results are not available in this runtime context.");
}

public sealed record SequencePoseCorrection(string CameraId, string AcquisitionId, string ProductId, string XAxisId, string ThetaAxisId,
    double XMillimeters, double ThetaDegrees, double TargetX, double TargetTheta, bool WithinTolerance);

public readonly record struct SequencePoseCorrectionReadResult(bool IsSuccess, bool IsWaiting, SequencePoseCorrection? Correction, SequenceContextError? Error);
