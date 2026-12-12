using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

[JsonConverter(typeof(JsonStringEnumConverter<HeightMapNotMeasurableReason>))]
public enum HeightMapNotMeasurableReason { AllSamplesInvalid, InvalidRatioExceeded, NoValidProductSamples }

/// <summary>The camera and acquisition whose height measurement failed a sequence read.</summary>
public sealed record HeightAcquisitionFault(string CameraId, string AcquisitionId, string? ProductId,
    HeightMapMeasurement Measurement, bool HasValidityMask);

/// <summary>Measurement evidence associated with one captured Float32LE height map.</summary>
public sealed record HeightMapMeasurement(
    double MillimetersPerPixelX,
    double MillimetersPerPixelY,
    int ValidSampleCount,
    int InvalidSampleCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? PeakMillimeters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeightMapNotMeasurableReason? NotMeasurableReason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MaximumDeviationMillimeters { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DeviationLimitMillimeters { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ReferencePlaneRaw { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MillimetersPerRawUnit { get; init; }

    public static double MaximumDeviation(double minimum, double maximum, double nominal) =>
        Math.Max(Math.Abs(minimum - nominal), Math.Abs(maximum - nominal));
}
