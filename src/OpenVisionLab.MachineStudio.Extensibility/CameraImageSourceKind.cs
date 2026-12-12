using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>5장 이미지 소스 종류. 저장 필드가 아니라 카메라 정의의 채워진 필드에서 도출한다(저장 형식 변경 없음).</summary>
public enum CameraImageSourceKind
{
    Synthetic,
    FileExample,
    Replay,
    ImageSet,
    PerCaptureGeneration
}

public static class CameraImageSourceKindResolver
{
    /// <summary>촬영마다 생성(Generator)은 세트 · 수치와 함께 쓸 수 없어 먼저 본다. 나머지는 세트 → 파일 순이고 모두 비면 합성(수치 입력 포함)이다. 재생은 저장 필드가 없어 도출되지 않는다.</summary>
    public static CameraImageSourceKind From(VirtualCameraDefinition? camera) =>
        camera is null ? CameraImageSourceKind.Synthetic
        : camera.Generator is not null ? CameraImageSourceKind.PerCaptureGeneration
        : !string.IsNullOrEmpty(camera.ImageSetId) ? CameraImageSourceKind.ImageSet
        : camera.SingleImageSource is not null ? CameraImageSourceKind.FileExample
        : CameraImageSourceKind.Synthetic;
}

public enum CameraImageSourceApplicationOutcome
{
    Applied,
    Rejected
}

public sealed record CameraImageSourceApplicationResult(
    CameraImageSourceApplicationOutcome Outcome,
    string? CameraId,
    string Detail,
    bool DefinitionChangeRecorded = false)
{
    public bool IsApplied => Outcome == CameraImageSourceApplicationOutcome.Applied;
}
