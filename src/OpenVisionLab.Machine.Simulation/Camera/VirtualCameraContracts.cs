using System.Globalization;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Camera;

public enum VirtualCameraState
{
    Idle,
    Exposing,
    Transferring,
    AwaitingExternalResult,
    FrameReady,
    Faulted
}

public enum VirtualCameraTriggerErrorCode
{
    None,
    RecipeIdRequired,
    CameraBusy,
    CameraFaulted,
    FrameEvidenceInvalid,
    InspectionEvidenceInvalid,
    RecipeVersionUnconfirmed,
    RecipeMismatch,
    CaptureInputInvalid,
    ImageNotJudgeable,
    ResponseConditionRejected
}

public enum VirtualCameraCaptureMode { Configured, Scene, Sample }

public enum VirtualCameraResponseMode { FollowRecipe, AlwaysOk, AlwaysNg, ProcessingError, NoResponse }

/// <summary>내장 카메라 응답 조건(실행 세션 값). DelaySeconds가 null이면 기존 노출 · 전송 시간을 그대로 쓴다.</summary>
public sealed record VirtualCameraResponseConditions(
    VirtualCameraResponseMode Mode = VirtualCameraResponseMode.FollowRecipe,
    double? DelaySeconds = null,
    bool RejectRequest = false)
{
    public bool IsDefault => Mode == VirtualCameraResponseMode.FollowRecipe && DelaySeconds is null && !RejectRequest;
}

/// <summary>Transient product displacement relative to the resolved camera FOV; no scene or material-flow writes.</summary>
public sealed record VirtualCameraCaptureInput(VirtualCameraCaptureMode Mode, double RelativeX, double RelativeY,
    string? WorkpieceComponentId = null, string? WorkpieceInstanceId = null,
    // 제품 크기 · 카메라 자리는 시야 경계 판정용 선택 값이다. null이면 판정하지 않고, null이면 기록 JSON에도 쓰지 않아 옛 기록과 같은 모양을 유지한다.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ProductLength = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ProductWidth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? CameraX = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? CameraY = null);

/// <summary>
/// 시야 경계 판정 불가 오류 메시지의 고정 형식(엔진이 쓰고 RunAlarmItemBuilder가 읽는다). 값은 불변 문화권 "R" 서식이다.
/// scan: None(일반) · Line(컨베이어 라인스캔, range = 스캔 길이) · Axis(축 이송 스캔, range = 시야 가로).
/// </summary>
internal static class FieldOfViewBoundaryMessage
{
    internal const string Marker = " capture product crosses the camera field-of-view boundary — ";

    internal static string Format(string cameraName, VirtualCameraCaptureInput input, double fovWidth, double fovHeight, int resolutionWidth, double range, string scan)
    {
        string N(double? value) => (value ?? 0).ToString("R", CultureInfo.InvariantCulture);
        // workpiece는 알람 띠가 "제품 지금 자리"에 쓸 이름이다. 파서가 ", "와 "="로 쪼개므로 값 안의 두 문자를 바꾸고, 없으면 키를 넣지 않는다(옛 메시지와 호환).
        string? workpiece = input.WorkpieceInstanceId ?? input.WorkpieceComponentId;
        string workpieceKey = string.IsNullOrEmpty(workpiece) ? "" : $", workpiece={workpiece.Replace(", ", " ").Replace('=', '_')}";
        return $"{cameraName}{Marker}productX={N((input.CameraX ?? 0) + input.RelativeX)}, productY={N((input.CameraY ?? 0) + input.RelativeY)}, length={N(input.ProductLength)}, width={N(input.ProductWidth)}, "
            + $"relX={N(input.RelativeX)}, relY={N(input.RelativeY)}, cameraX={N(input.CameraX)}, cameraY={N(input.CameraY)}, fovWidth={N(fovWidth)}, fovHeight={N(fovHeight)}, "
            + $"resolution={resolutionWidth.ToString(CultureInfo.InvariantCulture)}, range={N(range)}, scan={scan}" + workpieceKey;
    }

    internal static bool TryParse(string message, out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        int marker = message.IndexOf(Marker, StringComparison.Ordinal);
        if (marker < 0) return false;
        foreach (string piece in message[(marker + Marker.Length)..].Split(", "))
        {
            int equals = piece.IndexOf('=');
            if (equals > 0) values[piece[..equals]] = piece[(equals + 1)..].Trim();
        }
        return true;
    }
}

/// <summary>
/// Immutable runtime settings expressed only in fixed simulation ticks.
/// Millisecond-to-tick conversion belongs to the composition boundary.
/// </summary>
public sealed record VirtualCameraConfiguration
{
    public VirtualCameraConfiguration(
        string id,
        string name,
        int exposureTicks,
        int transferTicks,
        PlaceholderInspectionDecision placeholderDecision,
        NumericalCameraSettings? numericalInput = null,
        VirtualCameraImageSet? imageSet = null,
        VirtualCameraImageGenerator? imageGenerator = null,
        string? scanConveyorId = null,
        CameraInspectionDefinition? inspection = null,
        string? scanAxisId = null,
        double scanSpeed = 0,
        double scanLength = 0,
        string? triggerInputChannelId = null,
        string? triggerInputName = null,
        string? strobeLightChannelId = null,
        bool autoTriggerInput = true,
        CameraImageJudgmentDefinition? imageJudgment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        if (exposureTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(exposureTicks),
                exposureTicks,
                "Exposure ticks must be positive.");
        }

        if (transferTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(transferTicks),
                transferTicks,
                "Transfer ticks must be positive.");
        }

        if (!Enum.IsDefined(placeholderDecision))
        {
            throw new ArgumentOutOfRangeException(
                nameof(placeholderDecision),
                placeholderDecision,
                "Placeholder inspection decision is not defined.");
        }

        Id = id;
        Name = name ?? string.Empty;
        ExposureTicks = exposureTicks;
        TransferTicks = transferTicks;
        PlaceholderDecision = placeholderDecision;
        if (numericalInput?.Validate() is { } validationError) throw new ArgumentException(validationError, nameof(numericalInput));
        NumericalInput = numericalInput;
        if (imageSet is not null)
        {
            if (numericalInput is not null) throw new ArgumentException("Numerical input and image set cannot both be configured.", nameof(imageSet));
            ArgumentException.ThrowIfNullOrWhiteSpace(imageSet.SetId, nameof(imageSet));
            if (imageSet.Items is null || imageSet.Items.Count == 0 || imageSet.Items.Any(item => item is null || item.Truth is not (null or "OK" or "NG")))
                throw new ArgumentException("Image set needs at least one item, and Truth must be null, \"OK\" or \"NG\".", nameof(imageSet));
            if (imageSet.Items.Any(item => item.Judgment is { } j && (!Enum.IsDefined(j.Outcome) || !double.IsFinite(j.DefectAreaSquareMillimeters) || j.DefectAreaSquareMillimeters < 0
                || !double.IsFinite(j.MaxDefectAreaSquareMillimeters) || j.MaxDefectAreaSquareMillimeters <= 0 || j.DefectPixels < 0 || !j.ProductOffsetIsFinite)))
                throw new ArgumentException("Image set judgment must have a defined outcome, non-negative finite defect area and pixels, and a positive finite maximum area.", nameof(imageSet));
        }
        ImageSet = imageSet;
        if (imageGenerator is not null)
        {
            if (numericalInput is not null || imageSet is not null) throw new ArgumentException("Image generator cannot be combined with numerical input or an image set.", nameof(imageGenerator));
            if (imageGenerator.TimeoutSeconds is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(imageGenerator), imageGenerator.TimeoutSeconds, "Image generator timeout must be 1-600 seconds.");
            if (imageGenerator.MockSettings?.Validate() is { } mockError) throw new ArgumentException(mockError, nameof(imageGenerator));
        }
        ImageGenerator = imageGenerator;
        ScanConveyorId = scanConveyorId;
        Inspection = inspection;
        ScanAxisId = scanAxisId;
        ScanSpeed = scanSpeed;
        ScanLength = scanLength;
        TriggerInputChannelId = triggerInputChannelId;
        TriggerInputName = triggerInputName;
        StrobeLightChannelId = strobeLightChannelId;
        AutoTriggerInput = autoTriggerInput;
        ImageJudgment = imageJudgment;
    }

    public string Id { get; }
    public string Name { get; }
    public int ExposureTicks { get; }
    public int TransferTicks { get; }
    public PlaceholderInspectionDecision PlaceholderDecision { get; }
    /// <summary>Illustrates a sample's placeholder decision without enabling numerical inspection or changing trigger timing.</summary>
    public NumericalCameraSettings? SampleImage { get; init; }
    // Fixed entries are loaded during compilation. Random entries are selected per product.
    internal SampleSurface? IndustrialSurface { get; init; }
    internal IndustrialSampleDraw? IndustrialDraw { get; init; }
    internal IReadOnlyList<string>? IndustrialReplayKeys { get; init; }
    internal IReadOnlyList<Core.History.RunCaptureSequenceLocation>? ReplayLocations { get; init; }
    public NumericalCameraSettings? NumericalInput { get; }
    public VirtualCameraImageSet? ImageSet { get; }
    internal bool RequiresAdvancedInput { get; init; }
    public VirtualCameraImageGenerator? ImageGenerator { get; }
    /// <summary>라인스캔 카메라가 아래에 둔 컨베이어의 실행 명령 채널 ID. null이면 이송 확인 없음.</summary>
    public string? ScanConveyorId { get; }
    /// <summary>축 이송 라인스캔의 스캔 축 ID(카메라를 단 축 또는 지그를 실은 축). null이면 축 이송 스캔이 아니다.</summary>
    public string? ScanAxisId { get; }
    /// <summary>축 이송 스캔 속도(mm/s)는 ScanAxisId가 있을 때만 쓴다. 스캔 길이(mm)는 라인스캔 카메라면 컨베이어 · 축 이송 모두 들어 있고(시야 경계 판정), 축을 움직이는 데는 ScanAxisId가 있을 때만 쓴다.</summary>
    public double ScanSpeed { get; }
    public double ScanLength { get; }
    /// <summary>The generated product-jig scan samples one camera field of view at the owned product pose.</summary>
    public bool SamplesFixedJigFieldOfView { get; init; }
    /// <summary>Per-camera inspection setting; null keeps the run-wide external-result setting in charge.</summary>
    public CameraInspectionDefinition? Inspection { get; internal init; }
    /// <summary>HW 트리거 카메라의 트리거 입력 채널 ID와 표시 이름. SW 카메라나 입력 미지정이면 null(촬영 때 기다리지 않는다).</summary>
    public string? TriggerInputChannelId { get; }
    public string? TriggerInputName { get; }
    /// <summary>스트로브 조명 출력 채널 ID(상시 조명이거나 조명이 없으면 null). 시퀀스 고장 때 엔진이 이 출력을 끈다(spec5 551).</summary>
    public string? StrobeLightChannelId { get; }
    /// <summary>The authored continuous light output, sampled at sequence acquisition.</summary>
    public string? ContinuousLightChannelId { get; init; }
    /// <summary>spec5 R5ZD1: true면 트리거 입력을 기다리는 스텝이 0.5 s 뒤 그 입력을 ON으로 둔다.</summary>
    public bool AutoTriggerInput { get; }
    /// <summary>레시피의 내장 판정 기준. 3D 수치 입력은 기준 높이 · 허용 공차를 여기서 읽는다(null이면 기본 5 ± 1).</summary>
    public CameraImageJudgmentDefinition? ImageJudgment { get; internal init; }

    public CameraPixelInspectionDefinition? PixelInspection { get; init; }
    public bool InspectPartialField { get; init; }
}

/// <summary>촬영마다 외부 생성 프로그램에서 이미지를 받는 카메라 입력. 제한 시간(초)은 1~600. MockSettings가 있으면 외부 응답 없이 엔진이 내장 합성으로 영상을 즉시 만든다(가상 생성기).</summary>
public sealed record VirtualCameraImageGenerator(int TimeoutSeconds, NumericalCameraSettings? MockSettings = null);

public enum VirtualCameraGeneratedImageAdmissionErrorCode { None, NotAwaitingGeneratedImage, FrameMismatch }

/// <summary>Result of applying a generated image to a camera that waits for one.</summary>
public sealed record VirtualCameraGeneratedImageAdmission(bool IsApplied, VirtualCameraGeneratedImageAdmissionErrorCode ErrorCode)
{
    internal static VirtualCameraGeneratedImageAdmission Applied() => new(true, VirtualCameraGeneratedImageAdmissionErrorCode.None);

    internal static VirtualCameraGeneratedImageAdmission Rejected(VirtualCameraGeneratedImageAdmissionErrorCode errorCode) => new(false, errorCode);
}

internal sealed record RegisteredHeightDiagnostics(int[]? Box, int FiniteCount, int SeedCount, int RoiCount, int RoiNaN,
    int SelectedCount, double? Mean, double? Peak, double? MaxDeviation, double Nominal, double Tolerance, double MaxInvalid,
    string? Reason, string FiniteSha256, string SeedsSha256, string RoiSha256, string TopSha256);

internal interface IRegisteredHeightReference
{
    NumericalCameraInput Acquire(string cameraId, string acquisitionId, string recipeId, string setId, int itemIndex, string? truth, bool external);
}

internal interface ICameraProductSamples
{
    (int Index, ProductSampleObservation? Observation) ForProduct(int ordinal);
}

internal sealed record ApprovedHeightInspection(HeightMapMeasurement Measurement, bool WithinLimit);

/// <summary>One preflighted image-set frame. Truth is "OK", "NG" or null (no ground truth). Judgment = built-in judgment the app made before the run, null if none.</summary>
public sealed record VirtualCameraImageSetItem(VirtualCameraExternalSource Source, string? Truth, VirtualCameraImageJudgment? Judgment = null)
{
    internal IRegisteredHeightReference? RegisteredHeight { get; init; }
    internal NumericalCameraInput? RawRasterInput { get; init; }
    internal ApprovedHeightInspection? ApprovedHeightInspection { get; init; }
}

/// <summary>Immutable, preflighted image set used as the camera's own per-product input.</summary>
public sealed record VirtualCameraImageSet(string SetId, IReadOnlyList<VirtualCameraImageSetItem> Items)
{
    public bool UseOnlyApprovedInputs { get; init; }
    internal ICameraProductSamples? ProductSamples { get; init; }
    internal int? TrialItemIndex { get; init; }
}

public enum VirtualCameraImageJudgmentOutcome { Pass, Fail, NotMeasurable }

/// <summary>
/// Built-in judgment of one image-set image, computed by the app before the run; pixels are never read in a tick.
/// NotMeasurable is not NG: the camera rejects the trigger. NotMeasurableReason is a short code such as "ProductNotFound".
/// </summary>
public sealed record VirtualCameraImageJudgment(VirtualCameraImageJudgmentOutcome Outcome, double DefectAreaSquareMillimeters,
    double MaxDefectAreaSquareMillimeters, int DefectPixels, string? NotMeasurableReason = null)
{
    /// <summary>제품 중심의 영상 중심 대비 어긋남(mm). 판정이 값을 재지 못했으면 null이고 결과 값에서 빠진다.</summary>
    public double? ProductOffsetXMillimeters { get; init; }
    public double? ProductOffsetYMillimeters { get; init; }

    /// <summary>결과 값은 유한해야 하므로 어긋남이 있으면 둘 다 유한한지 본다.</summary>
    public bool ProductOffsetIsFinite => (ProductOffsetXMillimeters is not { } x || double.IsFinite(x)) && (ProductOffsetYMillimeters is not { } y || double.IsFinite(y));

    /// <summary>Gray8 면적 판정의 제품 중심 어긋남을 옮겨 붙인다.</summary>
    public VirtualCameraImageJudgment WithProductOffset(double? x, double? y) => this with { ProductOffsetXMillimeters = x, ProductOffsetYMillimeters = y };
}

/// <summary>Compile input for one image of a camera's image set, matched to the set item by File (ordinal) and Sha256 (ignoring case).</summary>
public sealed record VirtualCameraImageSetJudgment(string CameraId, string File, string Sha256, VirtualCameraImageJudgment Judgment)
{
    [JsonIgnore]
    public int? TrialItemIndex { get; init; }
}

/// <summary>
/// Immutable, preflighted source metadata for an automatic external
/// inspection. File access and hashing happen before a run starts; the
/// fixed-step runtime only uses this value to attach deterministic evidence.
/// </summary>
public sealed record VirtualCameraExternalSource
{
    public VirtualCameraExternalSource(
        string sourceRelativePath,
        string contentSha256,
        long contentLength,
        int width,
        int height,
        string pixelFormat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRelativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pixelFormat);
        if (Path.IsPathRooted(sourceRelativePath)
            || sourceRelativePath.Split(['/', '\\']).Any(segment => segment == ".."))
        {
            throw new ArgumentException(
                "The external source must be a project-relative path without parent traversal.",
                nameof(sourceRelativePath));
        }
        if (string.IsNullOrWhiteSpace(contentSha256)
            || contentSha256.Length != 64
            || contentSha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException(
                "Content SHA-256 must contain exactly 64 hexadecimal characters.",
                nameof(contentSha256));
        }
        if (contentLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contentLength));
        }
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }
        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        SourceRelativePath = sourceRelativePath;
        ContentSha256 = contentSha256.ToUpperInvariant();
        ContentLength = contentLength;
        Width = width;
        Height = height;
        PixelFormat = pixelFormat;
    }

    public string SourceRelativePath { get; }
    public string ContentSha256 { get; }
    public long ContentLength { get; }
    public int Width { get; }
    public int Height { get; }
    public string PixelFormat { get; }

    public VirtualCameraFrameEvidence CreateEvidence(string frameId) =>
        new(
            frameId,
            SourceRelativePath,
            ContentSha256,
            ContentLength,
            Width,
            Height,
            PixelFormat);
}

public sealed record VirtualCameraFrameEvidence
{
    public VirtualCameraFrameEvidence(
        string frameId,
        string sourceRelativePath,
        string contentSha256,
        long contentLength,
        int width,
        int height,
        string pixelFormat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRelativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pixelFormat);
        if (Path.IsPathRooted(sourceRelativePath)
            || sourceRelativePath.Split(['/', '\\']).Any(segment => segment == ".."))
        {
            throw new ArgumentException(
                "Frame source must be a project-relative path without parent traversal.",
                nameof(sourceRelativePath));
        }
        if (string.IsNullOrWhiteSpace(contentSha256)
            || contentSha256.Length != 64
            || contentSha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException(
                "Content SHA-256 must contain exactly 64 hexadecimal characters.",
                nameof(contentSha256));
        }
        if (contentLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contentLength));
        }
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }
        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        FrameId = frameId;
        SourceRelativePath = sourceRelativePath;
        ContentSha256 = contentSha256.ToUpperInvariant();
        ContentLength = contentLength;
        Width = width;
        Height = height;
        PixelFormat = pixelFormat;
    }

    public string FrameId { get; }
    public string SourceRelativePath { get; }
    public string ContentSha256 { get; }
    public long ContentLength { get; }
    public int Width { get; }
    public int Height { get; }
    public string PixelFormat { get; }

    // Set only when the frame came from a camera image set.
    public string? ImageSetId { get; init; }
    public int? ImageSetItemIndex { get; init; }
    public string? Truth { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraRasterEvidence? RawRaster { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProductSampleObservation? ProductSample { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IndustrialSampleKey { get; init; }
    // 가상 생성기가 만든 프레임만 "mock-gen-0.1:{cameraId}:{acquisitionId}"를 가진다.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GenerationId { get; init; }
}

public sealed class VirtualCameraInspectionEvidence : IEquatable<VirtualCameraInspectionEvidence>
{
    public VirtualCameraInspectionEvidence(
        string inspectionId,
        string acquisitionId,
        string cameraId,
        string recipeId,
        string frameId,
        PlaceholderInspectionDecision decision,
        string message,
        IReadOnlyDictionary<string, double>? metrics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inspectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(acquisitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(frameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (!Enum.IsDefined(decision))
        {
            throw new ArgumentOutOfRangeException(nameof(decision));
        }

        var copiedMetrics = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (metrics is not null)
        {
            foreach (var (name, value) in metrics)
            {
                if (string.IsNullOrWhiteSpace(name)
                    || !string.Equals(name, name.Trim(), StringComparison.Ordinal))
                {
                    throw new ArgumentException(
                        "Metric names are required and cannot contain leading or trailing whitespace.",
                        nameof(metrics));
                }
                if (!double.IsFinite(value))
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(metrics),
                        value,
                        $"Metric '{name}' must be finite.");
                }
                copiedMetrics.Add(name, value);
            }
        }

        InspectionId = inspectionId;
        AcquisitionId = acquisitionId;
        CameraId = cameraId;
        RecipeId = recipeId;
        FrameId = frameId;
        Decision = decision;
        Message = message;
        Metrics = new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(copiedMetrics);
    }

    public string InspectionId { get; }
    public string AcquisitionId { get; }
    public string CameraId { get; }
    public string RecipeId { get; }
    public string FrameId { get; }
    public PlaceholderInspectionDecision Decision { get; }
    public string Message { get; }
    public IReadOnlyDictionary<string, double> Metrics { get; }

    public bool Equals(VirtualCameraInspectionEvidence? other) => other is not null
        && InspectionId == other.InspectionId
        && AcquisitionId == other.AcquisitionId
        && CameraId == other.CameraId
        && RecipeId == other.RecipeId
        && FrameId == other.FrameId
        && Decision == other.Decision
        && Message == other.Message
        && Metrics.SequenceEqual(other.Metrics);

    public override bool Equals(object? obj) => Equals(obj as VirtualCameraInspectionEvidence);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(InspectionId, StringComparer.Ordinal);
        hash.Add(AcquisitionId, StringComparer.Ordinal);
        hash.Add(CameraId, StringComparer.Ordinal);
        hash.Add(RecipeId, StringComparer.Ordinal);
        hash.Add(FrameId, StringComparer.Ordinal);
        hash.Add(Decision);
        hash.Add(Message, StringComparer.Ordinal);
        foreach (var metric in Metrics)
        {
            hash.Add(metric.Key, StringComparer.Ordinal);
            hash.Add(metric.Value);
        }
        return hash.ToHashCode();
    }
}

public sealed record VirtualCameraAcquisitionResult(
    string AcquisitionId,
    string CameraId,
    string RecipeId,
    long AcquisitionOrdinal,
    PlaceholderInspectionDecision Decision,
    VirtualCameraFrameEvidence? FrameEvidence = null,
    VirtualCameraInspectionEvidence? InspectionEvidence = null,
    VirtualCameraExternalResultEvidence? ExternalResultEvidence = null,
    string? WorkpieceComponentId = null,
    string? WorkpieceInstanceId = null,
    NumericalCameraInput? NumericalInput = null,
    VirtualCameraCaptureInput? CaptureInput = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForcedDecision { get; init; }
    public CameraPoseMeasurement? PoseMeasurement { get; init; }
    public CameraTextReading? TextReading { get; init; }
}

public sealed record VirtualCameraSnapshot(
    string Id,
    string Name,
    VirtualCameraState State,
    long AcquisitionOrdinal,
    string? CurrentAcquisitionId,
    string? CurrentRecipeId,
    int ExposureTicksRemaining,
    int TransferTicksRemaining,
    VirtualCameraAcquisitionResult? Result,
    VirtualCameraFrameEvidence? FrameEvidence = null,
    VirtualCameraExternalResultEvidence? ExternalResultEvidence = null,
    NumericalCameraInput? NumericalInput = null,
    VirtualCameraCaptureInput? CaptureInput = null)
{
    public bool MeasurementFault { get; init; }

    /// <summary>True while a generator camera sits in Exposing and waits for its generated image.</summary>
    public bool AwaitingGeneratedImage { get; init; }

    /// <summary>True while the current acquisition ends in an external inspection result instead of the built-in judgment.</summary>
    public bool WaitingForExternalResult { get; init; }

    public string? WorkpieceId { get; init; }
    public CameraPixelInspectionDefinition? PixelInspection { get; init; }
}

public sealed record VirtualCameraTriggerResult(
    bool IsAccepted,
    VirtualCameraTriggerErrorCode ErrorCode,
    string? AcquisitionId,
    long AcquisitionOrdinal)
{
    public string? NotMeasurableReason { get; init; }

    internal static VirtualCameraTriggerResult Accepted(
        string acquisitionId,
        long acquisitionOrdinal) =>
        new(
            true,
            VirtualCameraTriggerErrorCode.None,
            acquisitionId,
            acquisitionOrdinal);

    internal static VirtualCameraTriggerResult Rejected(
        VirtualCameraTriggerErrorCode errorCode,
        long acquisitionOrdinal) =>
        new(false, errorCode, null, acquisitionOrdinal);
}

public enum VirtualCameraTickTransition
{
    None,
    ExposureCompleted,
    ExternalResultPending,
    FrameReady,
    ImageNotMeasurable
}

public sealed record VirtualCameraTickResult(
    VirtualCameraSnapshot Snapshot,
    VirtualCameraTickTransition Transition,
    VirtualCameraAcquisitionResult? CompletedAcquisition);
