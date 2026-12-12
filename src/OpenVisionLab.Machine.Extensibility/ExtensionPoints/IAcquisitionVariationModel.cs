namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 변동 → 취득 모델의 자리(아직 계산 없음). 축 흔들림 · 위치 오차 · 놓임 기울기 같은 변동 값을 받아 기준 프레임을 바꾼 프레임을 돌려준다.
/// 1차에서는 자리만 두고 호출하는 곳이 없다. 호출 자리(CameraCaptureInputResolver · DeterministicVirtualCamera)와 기록 형식은
/// 계산을 만들 때 함께 설계한다. 같은 입력과 같은 Seed면 같은 바이트를 돌려줘야 한다(결정적).
/// </summary>
public interface IAcquisitionVariationModel
{
    /// <summary>모델 이름 문구의 카탈로그 키.</summary>
    string DisplayNameKey { get; }

    /// <summary>바꾼 프레임. 이 입력을 다루지 않으면 null(기준 프레임을 그대로 쓴다).</summary>
    AcquisitionVariationFrame? Apply(AcquisitionVariationInput input, CancellationToken cancellationToken = default);
}

public enum AcquisitionFrameKind { Gray8, HeightMapFloat32 }

/// <summary>Variations: 변동 이름 → 값(mm · 도). 이름 목록은 모델을 만들 때 정한다. AxisPositions: 축 ID → 위치(mm).</summary>
public sealed record AcquisitionVariationInput(
    string CameraDeviceId,
    AcquisitionFrameKind Kind,
    int Width,
    int Height,
    double PixelPitchMm,
    ReadOnlyMemory<byte> Frame,
    IReadOnlyDictionary<string, double> AxisPositions,
    IReadOnlyDictionary<string, double> Variations,
    int Seed);

/// <summary>Diagnostics는 실행 기록에 남길 짧은 설명(로그용 원문).</summary>
public sealed record AcquisitionVariationFrame(ReadOnlyMemory<byte> Frame, string? Diagnostics = null);
