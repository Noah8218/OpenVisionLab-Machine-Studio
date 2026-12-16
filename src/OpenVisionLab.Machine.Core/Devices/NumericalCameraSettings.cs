using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NumericalCameraInputKind { Image2D, HeightMap3D }

/// <summary>Recipe-scoped numerical mock input; never represents an external AI or calibrated camera.</summary>
public sealed record NumericalCameraSettings
{
    /// <summary>Optional built-in workpiece surface. Absent for older recipes and user-created cameras.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("sampleAppearance")]
    public string? SampleAppearance { get; init; }

    public NumericalCameraInputKind InputKind { get; init; }
    public double FieldOfView { get; init; } = 120;
    public double? FieldOfViewHeight { get; init; }
    public int? ResolutionWidth { get; init; }
    public int? ResolutionHeight { get; init; }
    public double CameraOffsetX { get; init; }
    public double CameraCenterY { get; init; }
    public double OffsetX { get; init; }
    public double OffsetY { get; init; }
    public double Yaw { get; init; }
    public double Tilt { get; init; }
    public double Shake { get; init; }
    public double Light { get; init; } = 1;
    /// <summary>새로 추가하는 카메라에만 넣는 잡음 σ 기본값. 저장된 레시피의 null은 불러올 때 그대로 두어 옛 결과가 바뀌지 않는다.</summary>
    public const double DefaultNoiseSigma = 4;
    // 새 카메라와 편집기 "기본값 불러오기"만 시안 값(생성 0.7 s · 응답 0.8 s)을 쓴다. 아래 속성 기본값(2000 · 600)은 필드가 빈 기존 저장 파일의 동작이라 그대로 둔다.
    public const int DefaultGenerationDelayMilliseconds = 700;
    public const int DefaultResponseDelayMilliseconds = 800;
    public double? NoiseSigma { get; init; }
    public int BlurRadius { get; init; }
    public int Seed { get; init; } = 42;
    public string? AxisId { get; init; }
    public string RecipeName { get; init; } = "외관검사";
    public int Version { get; init; } = 1;
    public int ConfirmedVersion { get; init; } = 1;
    public bool Defect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("specimens")]
    public CameraSpecimenPlan? Specimens { get; init; }
    /// <summary>Requested percentage of missing Float32 samples for the built-in height sensor.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double InvalidSamplePercent { get; init; }
    public int GenerationDelayMilliseconds { get; init; } = 2000;
    public int ResponseDelayMilliseconds { get; init; } = 600;

    /// <summary>Apply authored geometry at capture. Specimen trials use a relative, linear exposure model.</summary>
    public NumericalCameraSettings ForCapture(CameraGeometryDefinition? geometry, int? exposureUs)
    {
        var input = geometry is null ? this : this with
        {
            FieldOfView = geometry.FieldOfViewWidth, FieldOfViewHeight = geometry.FieldOfViewHeight,
            ResolutionWidth = geometry.ResolutionWidth, ResolutionHeight = geometry.ResolutionHeight,
            AxisId = geometry.AxisId, CameraOffsetX = geometry.OffsetX, CameraCenterY = geometry.CenterY
        };
        return Specimens is { ReferenceExposureUs: > 0 } plan && exposureUs is { } exposure
            ? input with { Light = Math.Clamp(Light * exposure / plan.ReferenceExposureUs, 0, 4) } : input;
    }

    public string? Validate()
    {
        if (Specimens is not null && !Specimens.IsValid()) return "Invalid camera specimen mix or reference.";
        if (!Enum.IsDefined(InputKind)) return "2D 또는 3D 입력 종류를 선택하세요.";
        if (!double.IsFinite(InvalidSamplePercent) || InvalidSamplePercent is < 0 or > 100 || (InputKind != NumericalCameraInputKind.HeightMap3D && InvalidSamplePercent != 0))
            return "3D 높이맵 무효 표본 생성률은 0–100% 범위의 유한한 값이어야 합니다.";
        if (string.IsNullOrWhiteSpace(RecipeName) || RecipeName.Length > 80 || Version is < 1 or > 100000 || ConfirmedVersion < 0 || ConfirmedVersion > Version) return "레시피 이름과 버전을 확인하세요.";
        if (!double.IsFinite(FieldOfView) || FieldOfView is < 10 or > 10000) return "시야는 10–10000 범위의 유한한 값이어야 합니다.";
        if (FieldOfViewHeight is { } height && (!double.IsFinite(height) || height is < 10 or > 10000) || ResolutionWidth is < 1 or > 4096 || ResolutionHeight is < 1 or > 4096 || !double.IsFinite(CameraOffsetX) || !double.IsFinite(CameraCenterY)) return "카메라 FOV·해상도·장착 좌표를 확인하세요.";
        if (new[] { OffsetX, OffsetY, Yaw }.Any(value => !double.IsFinite(value) || Math.Abs(value) > 10000)) return "위치와 회전 편차를 확인하세요.";
        if (!double.IsFinite(Tilt) || Math.Abs(Tilt) > 80 || !double.IsFinite(Shake) || Shake is < 0 or > 50) return "기울기와 흔들림 범위를 확인하세요.";
        if (!double.IsFinite(Light) || Light is < 0 or > 4 || Seed < 0) return "조명은 0–4, 시드는 0 이상의 정수여야 합니다.";
        if (NoiseSigma is { } sigma && (!double.IsFinite(sigma) || sigma is < 0 or > 30) || BlurRadius is < 0 or > 4) return "노이즈 σ는 0–30, Blur 반경은 0–4 범위여야 합니다.";
        if (GenerationDelayMilliseconds is < 0 or > 60000 || ResponseDelayMilliseconds is < 0 or > 60000) return "생성·응답 지연은 0–60000ms 범위여야 합니다.";
        return null;
    }
}
