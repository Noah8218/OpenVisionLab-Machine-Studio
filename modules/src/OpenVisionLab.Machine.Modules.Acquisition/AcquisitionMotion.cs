using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Modules.Acquisition;

internal sealed class AcquisitionMotion(
    IReadOnlyList<ServoAxisComponent> _axes, IReadOnlyList<DeterministicVirtualCamera> _cameras,
    UnitMaterialFlowRuntime? _unitMaterialFlow, string? _unitId, long _eventTick, TimeSpan _eventTime,
    Action<string, string, string, long, TimeSpan> _emit) : IAcquisitionMotion
{
    public SequenceCameraScanStartResult BeginCameraScan(string cameraId, int scanSign)
    {
        var configuration = _cameras.FirstOrDefault(candidate => string.Equals(candidate.Id, cameraId, StringComparison.Ordinal))?.Configuration;
        if (configuration?.ScanAxisId is not { } axisId) return SequenceCameraScanStartResult.NotAxisScan();
        var axis = _axes.FirstOrDefault(candidate => string.Equals(candidate.Id, axisId, StringComparison.Ordinal));
        if (axis is null)
            return SequenceCameraScanStartResult.Failure(SequenceContextErrorCode.TargetNotFound, $"Axis '{axisId}' was not found.");

        double start = axis.Position, length = configuration.ScanLength;
        bool plusFits = start + length <= axis.MaximumPosition, minusFits = start - length >= axis.MinimumPosition;
        if (!plusFits && !minusFits)
            return SequenceCameraScanStartResult.Failure(SequenceContextErrorCode.Rejected,
                FormattableString.Invariant($"{axisId}{DeterministicSequenceRuntimeContext.AxisScanTravelUnavailableMarker} — length={length}, start={start}, min={axis.MinimumPosition}, max={axis.MaximumPosition}"));
        // scanSign이 축 범위 안이면 따르고, 벗어나면 예전 규칙(+ 가능 → +, 아니면 − 가능 → −, 아니면 여유가 큰 쪽).
        int sign = scanSign == 1 && plusFits || scanSign == -1 && minusFits ? scanSign
            : plusFits ? 1 : minusFits ? -1 : axis.MaximumPosition - start >= start - axis.MinimumPosition ? 1 : -1;
        double target = Math.Clamp(start + sign * length, axis.MinimumPosition, axis.MaximumPosition);
        var move = axis.MoveMachineAbsolute(target, configuration.ScanSpeed);
        if (!move.IsAccepted)
            return SequenceCameraScanStartResult.Failure(SequenceContextErrorCode.Rejected, $"Axis '{axisId}' scan move failed: {move.ErrorCode}.");

        _emit("Motion", "SequenceAxisScanStarted", $"{axisId} scan target = {target:F3}, speed = {configuration.ScanSpeed:F3} mm/s.", _eventTick, _eventTime);
        return SequenceCameraScanStartResult.Started(axisId);
    }

    public SequencePoseCorrectionReadResult ReadPoseCorrection(string cameraId, string acquisitionId)
    {
        SequencePoseCorrectionReadResult RejectPose(string reason) => new(false, false, null, new(SequenceContextErrorCode.Rejected, reason));
        var camera = _cameras.FirstOrDefault(candidate => candidate.Id == cameraId);
        var product = _unitId is null ? null : _unitMaterialFlow?.InstanceId(_unitId);
        if (camera?.Configuration.PixelInspection is not { Kind: CameraPixelInspectionKind.Pose } recipe || string.IsNullOrWhiteSpace(product))
            return RejectPose("Pose correction requires the current unit product and a pose camera recipe.");
        var snapshot = camera.CaptureSnapshot();
        if (snapshot.CurrentAcquisitionId == acquisitionId && snapshot.State is VirtualCameraState.Exposing or VirtualCameraState.Transferring or VirtualCameraState.AwaitingExternalResult)
            return new(true, true, null, null);
        if (!camera.TryReadPose(acquisitionId, product, recipe.CoordinateFrame, recipe.XAxisId, recipe.ThetaAxisId,
            _eventTime.TotalSeconds, out var measurement, out var reason) || measurement is null)
            return RejectPose(reason ?? "Pose measurement is unavailable.");
        if (measurement.LinearUnit != "mm" || measurement.AngularUnit != "deg" || measurement.XDirection is not (1 or -1)
            || measurement.ThetaDirection is not (1 or -1) || measurement.XMillimeters is not { } x || !double.IsFinite(x)
            || measurement.ThetaDegrees is not { } theta || !double.IsFinite(theta)) return RejectPose("Pose units, directions or values are invalid.");
        var xAxis = _axes.FirstOrDefault(axis => axis.Id == recipe.XAxisId);
        var thetaAxis = _axes.FirstOrDefault(axis => axis.Id == recipe.ThetaAxisId);
        if (xAxis is null || thetaAxis is null || xAxis.State != AxisState.Idle || thetaAxis.State != AxisState.Idle)
            return RejectPose("Pose correction axes must be configured and at rest.");
        double targetX = xAxis.Position - x;
        double targetTheta = thetaAxis.Position - theta;
        bool within = Math.Abs(x) <= recipe.XToleranceMillimeters && Math.Abs(theta) <= recipe.ThetaToleranceDegrees;
        if (!within && (!xAxis.ValidateMachineAbsoluteMove(targetX).IsAccepted || !thetaAxis.ValidateMachineAbsoluteMove(targetTheta).IsAccepted))
            return RejectPose("Pose correction target is outside axis travel or the axis cannot accept motion.");
        return new(true, false, new(cameraId, acquisitionId, product, xAxis.Id, thetaAxis.Id, x, theta, targetX, targetTheta, within), null);
    }

    public SequenceContextOperationResult RequestPoseCorrection(SequencePoseCorrection correction)
    {
        var fresh = ReadPoseCorrection(correction.CameraId, correction.AcquisitionId);
        if (!fresh.IsSuccess || fresh.IsWaiting || fresh.Correction != correction || correction.WithinTolerance)
            return SequenceContextOperationResult.Failure(SequenceContextErrorCode.Rejected, fresh.Error?.Message ?? "Pose correction source changed before motion.");
        var x = _axes.First(axis => axis.Id == correction.XAxisId);
        var theta = _axes.First(axis => axis.Id == correction.ThetaAxisId);
        // Both axes have been validated before either command; this context executes on the single engine thread.
        if (!x.MoveMachineAbsolute(correction.TargetX).IsAccepted || !theta.MoveMachineAbsolute(correction.TargetTheta).IsAccepted)
        {
            x.Stop();
            theta.Stop();
            return SequenceContextOperationResult.Failure(SequenceContextErrorCode.Rejected, "Pose correction motion was rejected.");
        }
        _emit("Motion", "PoseCorrectionAccepted", FormattableString.Invariant($"{correction.CameraId}: X {correction.XMillimeters} mm -> {correction.TargetX}; theta {correction.ThetaDegrees} deg -> {correction.TargetTheta}; acquisition {correction.AcquisitionId}."), _eventTick, _eventTime);
        return SequenceContextOperationResult.Success();
    }

    public void RecordPoseCorrectionResult(string cameraId, string acquisitionId, bool passed, bool consumeFailureBranch = false)
    {
        var read = ReadPoseCorrection(cameraId, acquisitionId);
        if (!read.IsSuccess || read.Correction is not { } correction || _unitId is null) return;
        _unitMaterialFlow?.RecordInspection(_unitId, cameraId, correction.ProductId,
            passed ? SequenceVisionResultState.Passed : SequenceVisionResultState.Failed);
        if (!passed && consumeFailureBranch) _unitMaterialFlow?.ConsumeVisionFailureBranch(_unitId, cameraId);
        _emit("Vision", passed ? "PoseCorrectionPassed" : "PoseCorrectionExhausted", $"{cameraId}: {acquisitionId}", _eventTick, _eventTime);
    }
}
