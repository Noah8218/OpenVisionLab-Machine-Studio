using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

public readonly record struct CameraFrameScope(string? ProjectId, string? CameraId, string? SessionId, long Revision, long Generation, string? ProjectPath);

public sealed record CameraFrameOption(string Label, CameraCaptureFrameKey? Key = null, RunCaptureRecord? Capture = null,
    string? ProjectPath = null, bool IsArchived = false, NumericalCameraInput? NumericalInput = null)
{
    public bool IsFrozenOriginal { get; init; }
    /// <summary>"원래 ID: 실행 ID · 촬영 ID". 화면 글(Label)에는 넣지 않고 선택 상자 도움말에만 쓴다.</summary>
    public string? IdTip { get; init; }
    /// <summary>선택 상자 도움말: 잘린 글 전체와 그 아래 원래 ID 줄.</summary>
    public string ToolTipText => IdTip is null ? Label : Label + "\n" + IdTip;
    // 선택 상자 값의 접근성 이름은 항목의 ToString이다. record 기본값 대신 화면 글을 돌려준다(역할 검증 2회차).
    public override string ToString() => Label;
}
