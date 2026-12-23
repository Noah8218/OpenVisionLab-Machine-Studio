using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Devices;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlaceholderInspectionDecision
{
    Pass,
    Fail
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CameraViewDirection
{
    Top,
    Bottom,
    Front,
    Back,
    Left,
    Right
}

/// <summary>
/// Authored virtual-camera settings. Runtime code converts the millisecond
/// delays to fixed-step tick counts before creating a simulation component. It also carries the optional scan length of a scanning capture.
/// </summary>
public sealed class VirtualCameraDefinition
{
    private PlaceholderInspectionDecision _placeholderDecision =
        PlaceholderInspectionDecision.Pass;

    [JsonPropertyName("exposureDelayMilliseconds")]
    public int ExposureDelayMilliseconds { get; set; } = 20;

    [JsonPropertyName("transferDelayMilliseconds")]
    public int TransferDelayMilliseconds { get; set; } = 30;

    [JsonPropertyName("placeholderDecision")]
    public PlaceholderInspectionDecision PlaceholderDecision
    {
        get => _placeholderDecision;
        set => _placeholderDecision = Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                "Placeholder inspection decision is not defined.");
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("geometry")]
    public CameraGeometryDefinition? Geometry { get; set; }

    /// <summary>Optional illustration for a placeholder camera. Keeps the original trigger and verdict contract.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("sampleAppearance")]
    public string? SampleAppearance { get; set; }

    /// <summary>Optional local library override. Clearing it restores the authored fixture.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("industrialSample")]
    public string? IndustrialSample { get; set; }

    /// <summary>Set on explicit sample selection. Older recipes identify only a sample or sector.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("industrialSampleFingerprint")]
    public string? IndustrialSampleFingerprint { get; set; }

    [JsonPropertyName("singleImageSource")]
    public VirtualSingleImageSourceDefinition? SingleImageSource { get; set; }

    [JsonPropertyName("numericalInput")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NumericalCameraSettings? NumericalInput { get; set; }

    /// <summary>Id of the image set that supplies the captured images.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("imageSetId")]
    public string? ImageSetId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("imageSetRunInput")]
    public ImageSetRunInput? ImageSetRunInput { get; set; }

    /// <summary>Optional local inspection limit for an approved generated Float32 height map, in millimeters.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("approvedHeightDeviationLimitMillimeters")]
    public double? ApprovedHeightDeviationLimitMillimeters { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("productSampleViews")]
    public List<ProductSampleCameraView>? ProductSampleViews { get; set; }

    /// <summary>When set, each capture asks an external generator program for the image.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("generator")]
    public CameraImageGeneratorDefinition? Generator { get; set; }

    /// <summary>Limits for the built-in image judgment; null keeps the judge's default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("imageJudgment")]
    public CameraImageJudgmentDefinition? ImageJudgment { get; set; }

    /// <summary>The camera's light output channel (an I/O point block output); null means not connected.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("lightChannelId")]
    public string? LightChannelId { get; set; }

    /// <summary>True when the light must stay on for the whole run (always-on); false is strobe (on only while shooting). Old files without the key read as strobe.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonPropertyName("lightAlwaysOn")]
    public bool LightAlwaysOn { get; set; }

    /// <summary>Trigger mode "SW" or "HW"; null is the default (SW) and is not written. Old files without the key read as HW when a trigger input is set (see <see cref="IsHardwareTrigger"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("trigger")]
    public string? Trigger { get; set; }

    /// <summary>The single reading rule for the trigger mode: an explicit value wins; without one, a trigger input means HW (old behavior).</summary>
    [JsonIgnore]
    public bool IsHardwareTrigger => Trigger is null ? TriggerInputChannelId is not null : Trigger == "HW";

    /// <summary>The camera's hardware trigger input channel (an I/O point block input); null means not connected.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("triggerInputChannelId")]
    public string? TriggerInputChannelId { get; set; }

    /// <summary>Scan length in mm for 2D (image) and 3D (height map) cameras; null captures once (current behavior), a value scans while the product moves (scan time = length / conveyor speed under the view).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("scanLength")]
    public double? ScanLength { get; set; }

    /// <summary>Scan speed in mm/s; null uses the carrier's own speed (conveyor speed).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("scanSpeed")]
    public double? ScanSpeed { get; set; }

    /// <summary>Exposure time in microseconds (1..1,000,000); null keeps <see cref="ExposureDelayMilliseconds"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("exposureUs")]
    public int? ExposureMicroseconds { get; set; }

    /// <summary>Gain in dB (0..48); stored and shown only, it does not change the generated image.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("gainDb")]
    public double? GainDb { get; set; }

    public const int MinExposureUs = 1;
    public const int MaxExposureUs = 1_000_000;
    public const int MinGainDb = 0;
    public const int MaxGainDb = 48;

    // Preserve legacy millisecond values, including those outside the newer editor's range.
    [JsonIgnore]
    public long EffectiveExposureUs => ExposureMicroseconds ?? ExposureDelayMilliseconds * 1000L;

    public static bool IsValidExposure(double microseconds) =>
        microseconds is >= MinExposureUs and <= MaxExposureUs && microseconds == Math.Truncate(microseconds);

    public static bool IsValidGain(double gain) => gain is >= MinGainDb and <= MaxGainDb;

    /// <summary>Per-camera inspection provider, result linkage and response timeout; null keeps the single integration setting in charge (old recipes unchanged).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("inspection")]
    public CameraInspectionDefinition? Inspection { get; set; }

    [JsonPropertyName("pixelInspection")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPixelInspectionDefinition? PixelInspection { get; set; }

    /// <summary>Capture spots per cycle for an axis-mounted camera: 1, 2, 4, 6 or 9 (grid over the product). Old files without the key read as 1 and 1 is not written.</summary>
    [JsonIgnore]
    public int CaptureSpotCount { get; set; } = 1;

    /// <summary>Stored form of <see cref="CaptureSpotCount"/>: absent when 1, so old files and single-spot files stay unchanged.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("captureSpotCount")]
    public int? CaptureSpotCountStored
    {
        get => CaptureSpotCount == 1 ? null : CaptureSpotCount;
        set => CaptureSpotCount = value ?? 1;
    }

    /// <summary>Grid pitch along X in mm (1..2000) around the product center; null splits the product length evenly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("captureSpotPitchX")]
    public double? CaptureSpotPitchX { get; set; }

    /// <summary>Grid pitch along Y in mm (1..2000) around the product center; null splits the product width evenly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("captureSpotPitchY")]
    public double? CaptureSpotPitchY { get; set; }
}

/// <summary>Who judges the capture of one camera. JSON names: builtIn, none, external2d, external3d.</summary>
[JsonConverter(typeof(CameraInspectionProviderJsonConverter))]
public enum CameraInspectionProvider
{
    BuiltIn,
    None,
    External2D,
    External3D
}

/// <summary>Block waits for the external result before branching; Record sends it for reference only and branches on the built-in judgment. JSON names: block, record.</summary>
[JsonConverter(typeof(CameraInspectionResultModeJsonConverter))]
public enum CameraInspectionResultMode
{
    Block,
    Record
}

/// <summary>net8 has no enum member name attribute, so the stored names (lower camel, 2d/3d lower case) come from this policy.</summary>
internal sealed class CameraInspectionNamingPolicy : JsonNamingPolicy
{
    public static readonly CameraInspectionNamingPolicy Instance = new();

    public override string ConvertName(string name) =>
        (char.ToLowerInvariant(name[0]) + name[1..]).Replace("2D", "2d").Replace("3D", "3d");
}

public sealed class CameraInspectionProviderJsonConverter : JsonStringEnumConverter<CameraInspectionProvider>
{
    public CameraInspectionProviderJsonConverter() : base(CameraInspectionNamingPolicy.Instance) { }
}

public sealed class CameraInspectionResultModeJsonConverter : JsonStringEnumConverter<CameraInspectionResultMode>
{
    public CameraInspectionResultModeJsonConverter() : base(CameraInspectionNamingPolicy.Instance) { }
}

/// <summary>Per-camera inspection settings (provider, result linkage, response timeout).</summary>
public sealed class CameraInspectionDefinition
{
    public const int DefaultTimeoutSeconds = 15;
    private int? _timeoutSeconds;

    [JsonPropertyName("provider")]
    public CameraInspectionProvider Provider { get; set; } = CameraInspectionProvider.BuiltIn;

    [JsonPropertyName("mode")]
    public CameraInspectionResultMode Mode { get; set; } = CameraInspectionResultMode.Block;

    /// <summary>Seconds to wait for the external result, 1-120; null means 15.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("timeoutSeconds")]
    public int? TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => _timeoutSeconds = value is null or (>= 1 and <= 120)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Inspection response timeout must be 1-120 seconds.");
    }

    [JsonIgnore]
    public int EffectiveTimeoutSeconds => TimeoutSeconds ?? DefaultTimeoutSeconds;

    /// <summary>연동 마법사에서 확인한 판정 설정 버전. null이면 생략하고 옛 파일은 null(확인 안 함).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("confirmedVersion")]
    public int? ConfirmedVersion { get; set; }

    /// <summary>시뮬레이션 대상(내 프로그램) 설정. null이면 생략하고 옛 파일은 null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("mockTarget")]
    public CameraMockTargetDefinition? MockTarget { get; set; }
}

/// <summary>첫 2D 연동 체험의 시뮬레이션 대상. Method는 file(폴더 방식) 또는 message, Execution은 수신기 설정 이름.</summary>
public sealed class CameraMockTargetDefinition
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("target")]
    public string Target { get; set; } = "customer";

    [JsonPropertyName("method")]
    public string Method { get; set; } = "file";

    [JsonPropertyName("execution")]
    public string Execution { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>Settings for requesting a camera image from an external generator program at each capture.</summary>
public sealed class CameraImageGeneratorDefinition
{
    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>Built-in image judgment limits of one camera. Stateless data; read by the image judgment of the simulation.</summary>
public sealed class CameraImageJudgmentDefinition
{
    public const double DefaultMaxInvalidRatio = 0.4;

    /// <summary>HeightNominalMillimeters가 null일 때 3D 높이맵 내장 판정(NumericalCameraInput)이 쓰는 기준 높이(mm). 결과 화면 NG 이유도 이 값을 읽는다.</summary>
    public const double DefaultHeightNominalMillimeters = 5;

    /// <summary>HeightToleranceMillimeters가 null일 때 3D 높이맵 내장 판정이 쓰는 허용 공차(mm).</summary>
    public const double DefaultHeightToleranceMillimeters = 1;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("roi2D")]
    public CameraImageRoi? Roi2D { get; set; }

    /// <summary>Largest defect area in mm² that is still judged OK; null keeps the judge's default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("maxDefectAreaSquareMillimeters")]
    public double? MaxDefectAreaSquareMillimeters { get; set; }

    /// <summary>3D 높이맵 내장 판정의 기준 높이(mm). null이면 엔진 기본 5.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("heightNominalMillimeters")]
    public double? HeightNominalMillimeters { get; set; }

    /// <summary>3D 높이맵 내장 판정의 허용 공차(mm, &gt; 0). null이면 엔진 기본 1.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("heightToleranceMillimeters")]
    public double? HeightToleranceMillimeters { get; set; }

    /// <summary>3D 높이맵 최대 무효 비율(0~1). null이면 기본 0.4.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("maxInvalidRatio")]
    public double? MaxInvalidRatio { get; set; }
}

/// <summary>Whole-pixel rectangle tied to the original 2D frame format and size.</summary>
public sealed record CameraImageRoi(int X, int Y, int Width, int Height, int FrameWidth, int FrameHeight, string PixelFormat)
{
    public bool IsValid() => PixelFormat == "Gray8" && FrameWidth is >= 2 and <= 4096 && FrameHeight is >= 2 and <= 4096
        && X >= 0 && Y >= 0 && Width >= 2 && Height >= 2
        && (long)X + Width <= FrameWidth && (long)Y + Height <= FrameHeight;
}

/// <summary>
/// One project-relative image used as deterministic virtual-camera evidence.
/// The runtime validates and hashes the asset only when acquisition is requested.
/// </summary>
public sealed class VirtualSingleImageSourceDefinition
{
    [JsonPropertyName("sourceRelativePath")]
    public string SourceRelativePath { get; set; } = string.Empty;

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("pixelFormat")]
    public string PixelFormat { get; set; } = string.Empty;
}

/// <summary>Authored virtual-camera geometry, independent of the selected image source.</summary>
public sealed record CameraGeometryDefinition(double FieldOfViewWidth, double FieldOfViewHeight, int ResolutionWidth, int ResolutionHeight, string? AxisId, double OffsetX, double CenterY)
{
    /// <summary>Viewing direction of the camera; null is read as <see cref="CameraViewDirection.Top"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("view")]
    public CameraViewDirection? View { get; init; }

    /// <summary>Lens focal length f in mm; null or 0 = manual FOV.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("lensF")]
    public double? LensF { get; init; }

    /// <summary>Lens-to-product distance (WD) in mm; null when not authored.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("wd")]
    public double? Wd { get; init; }

    /// <summary>FOV from the lens: width = max(20, round(WD*7.2/f)), height = max(15, round(WD*5.4/f)) (sensor constants 7.2 x 5.4 mm).</summary>
    public static (double Width, double Height) ComputeFieldOfView(double lensF, double wd) =>
        (Math.Max(20, Math.Round(wd * 7.2 / lensF, MidpointRounding.AwayFromZero)), Math.Max(15, Math.Round(wd * 5.4 / lensF, MidpointRounding.AwayFromZero)));

    /// <summary>Exposure delay in ms: clamp(us, 1 ms, 1 s) when exposureUs is set, otherwise the legacy delay.</summary>
    public static int ExposureDelayFromMicroseconds(int microseconds) => (int)Math.Round(Math.Clamp(microseconds / 1000.0, 1, 1000));
}
