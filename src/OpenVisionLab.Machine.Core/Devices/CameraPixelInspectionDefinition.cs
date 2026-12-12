using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

[JsonConverter(typeof(JsonStringEnumConverter<CameraPixelInspectionKind>))]
public enum CameraPixelInspectionKind { Pose, Text }

/// <summary>Optional local-reader recipe. Directions map image-right / clockwise into declared axis-positive directions.</summary>
public sealed record CameraPixelInspectionDefinition
{
    [JsonPropertyName("kind")]
    public CameraPixelInspectionKind Kind { get; init; }
    [JsonPropertyName("coordinateFrame")]
    public string CoordinateFrame { get; init; } = "";
    [JsonPropertyName("xAxisId")]
    public string XAxisId { get; init; } = "";
    [JsonPropertyName("thetaAxisId")]
    public string ThetaAxisId { get; init; } = "";
    [JsonPropertyName("xDirection")]
    public int XDirection { get; init; } = 1;
    [JsonPropertyName("thetaDirection")]
    public int ThetaDirection { get; init; } = 1;
    [JsonPropertyName("maxAgeSeconds")]
    public double MaxAgeSeconds { get; init; } = 5;
    [JsonPropertyName("maxAbsXMillimeters")]
    public double MaxAbsXMillimeters { get; init; } = 10;
    [JsonPropertyName("maxAbsThetaDegrees")]
    public double MaxAbsThetaDegrees { get; init; } = 15;
    [JsonPropertyName("xToleranceMillimeters")]
    public double XToleranceMillimeters { get; init; } = .05;
    [JsonPropertyName("thetaToleranceDegrees")]
    public double ThetaToleranceDegrees { get; init; } = .1;
    [JsonPropertyName("expectedText")]
    public string ExpectedText { get; init; } = "";

    public string? Validate()
    {
        if (!Enum.IsDefined(Kind)) return "PixelInspectionKindInvalid";
        if (!double.IsFinite(MaxAgeSeconds) || MaxAgeSeconds <= 0) return "PixelInspectionAgeInvalid";
        if (Kind == CameraPixelInspectionKind.Text)
            return string.IsNullOrWhiteSpace(ExpectedText) || ExpectedText.Length > 24
                || ExpectedText.Any(character => character is not (>= 'A' and <= 'Z' or >= '0' and <= '9' or '-')) ? "PixelInspectionExpectedTextRequired" : null;
        if (string.IsNullOrWhiteSpace(CoordinateFrame) || string.IsNullOrWhiteSpace(XAxisId)
            || string.IsNullOrWhiteSpace(ThetaAxisId) || XAxisId == ThetaAxisId) return "PixelInspectionFrameAxesRequired";
        if (XDirection is not (1 or -1) || ThetaDirection is not (1 or -1)) return "PixelInspectionDirectionInvalid";
        if (!double.IsFinite(MaxAbsXMillimeters) || MaxAbsXMillimeters <= 0
            || !double.IsFinite(MaxAbsThetaDegrees) || MaxAbsThetaDegrees <= 0 || MaxAbsThetaDegrees >= 90
            || !double.IsFinite(XToleranceMillimeters) || XToleranceMillimeters < 0 || XToleranceMillimeters > MaxAbsXMillimeters
            || !double.IsFinite(ThetaToleranceDegrees) || ThetaToleranceDegrees < 0 || ThetaToleranceDegrees > MaxAbsThetaDegrees)
            return "PixelInspectionRangeInvalid";
        return null;
    }
}

public sealed record CameraMeasurementIdentity(string CameraId, string AcquisitionId, string FrameId,
    string ProductId, string InputSha256, double CaptureSimulationSeconds);

public sealed record CameraPoseMeasurement(CameraMeasurementIdentity Identity, double? XMillimeters, double? ThetaDegrees,
    string CoordinateFrame, string XAxisId, string ThetaAxisId, int XDirection, int ThetaDirection,
    string LinearUnit = "mm", string AngularUnit = "deg", string? NotMeasurableReason = null)
{
    public string? InvalidReason(CameraPixelInspectionDefinition recipe)
    {
        if (NotMeasurableReason is not null) return NotMeasurableReason;
        if (LinearUnit != "mm" || AngularUnit != "deg") return "PoseUnitMismatch";
        if (CoordinateFrame != recipe.CoordinateFrame || XAxisId != recipe.XAxisId || ThetaAxisId != recipe.ThetaAxisId
            || XDirection != recipe.XDirection || ThetaDirection != recipe.ThetaDirection) return "PoseCoordinateMismatch";
        if (XMillimeters is not { } x || ThetaDegrees is not { } theta || !double.IsFinite(x) || !double.IsFinite(theta)) return "PoseMissingOrNonFinite";
        if (Math.Abs(x) > recipe.MaxAbsXMillimeters || Math.Abs(theta) > recipe.MaxAbsThetaDegrees) return "PoseOutsideRange";
        return null;
    }
}

public enum CameraTextReadingOutcome { Match, Mismatch, Unreadable }
public enum CameraPixelInspectionCompletion { Pending, Completed, TimedOut, Interrupted }

/// <summary>ExpectedText is comparison input only; ReadText comes exclusively from source pixels.</summary>
public sealed record CameraTextReading(CameraMeasurementIdentity Identity, string ExpectedText, string? ReadText,
    CameraTextReadingOutcome Outcome, string SupportedAlphabet, string? Reason = null);
