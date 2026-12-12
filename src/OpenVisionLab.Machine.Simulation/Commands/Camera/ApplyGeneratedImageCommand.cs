using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Simulation.Commands;

/// <summary>
/// 역할: 촬영마다 생성 카메라가 기다리는 이미지(또는 생성 실패)를 엔진에 전달한다.
/// 흐름: 앱이 생성 프로그램 응답을 읽고 이 명령을 보내면 엔진이 카메라에 이미지를 적용하거나 실행을 닫는다.
/// 상태: 값만 가진다. frame과 failureMessage 중 정확히 하나만 지정한다.
/// 연관 클래스: DeterministicVirtualCamera.ApplyGeneratedImage가 이미지를 받고, FixedStepSimulationEngine이 대기 · 닫힘을 처리한다.
/// </summary>
public sealed class ApplyGeneratedImageCommand : SimulationCommand
{
    public ApplyGeneratedImageCommand(
        SimulationRuntimeIdentity identity,
        string cameraId,
        string acquisitionId,
        VirtualCameraFrameEvidence? frame,
        string? failureMessage,
        VirtualCameraImageJudgment? judgment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        ArgumentException.ThrowIfNullOrWhiteSpace(acquisitionId);
        if ((frame is null) == string.IsNullOrWhiteSpace(failureMessage))
        {
            throw new ArgumentException("Exactly one of frame or failureMessage is required.", nameof(frame));
        }

        // 판정 불가는 failureMessage로 보내므로 여기서는 Pass/Fail만 받는다.
        if (judgment is not null && (frame is null || judgment.Outcome is not (VirtualCameraImageJudgmentOutcome.Pass or VirtualCameraImageJudgmentOutcome.Fail)
            || !double.IsFinite(judgment.DefectAreaSquareMillimeters) || judgment.DefectAreaSquareMillimeters < 0
            || !double.IsFinite(judgment.MaxDefectAreaSquareMillimeters) || judgment.MaxDefectAreaSquareMillimeters <= 0 || judgment.DefectPixels < 0
            || !judgment.ProductOffsetIsFinite))
        {
            throw new ArgumentException("Judgment needs a frame, a Pass or Fail outcome, non-negative finite defect area and pixels, and a positive finite maximum area.", nameof(judgment));
        }

        ExpectedRuntime = identity;
        CameraId = cameraId;
        AcquisitionId = acquisitionId;
        Frame = frame;
        FailureMessage = string.IsNullOrWhiteSpace(failureMessage) ? null : failureMessage;
        Judgment = judgment;
    }

    public string CameraId { get; }
    public string AcquisitionId { get; }
    public VirtualCameraFrameEvidence? Frame { get; }
    public string? FailureMessage { get; }
    public VirtualCameraImageJudgment? Judgment { get; }
}