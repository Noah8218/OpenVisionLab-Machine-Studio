using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Models;

namespace OpenVisionLab.Machine.Core.Axes;

public sealed class VirtualAxisDefinition
{
    public const double DefaultMaxVelocity = 100.0;
    public const double DefaultMaxAcceleration = 1000.0;
    public const double DefaultFollowingErrorLimit = 0.05;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public AxisKind Kind { get; set; } = AxisKind.Linear;

    [JsonPropertyName("unit")]
    public string Unit { get; set; } = "mm";

    [JsonPropertyName("softLimitMin")]
    public double? SoftLimitMin { get; set; }

    [JsonPropertyName("softLimitMax")]
    public double? SoftLimitMax { get; set; }

    [JsonPropertyName("homePosition")]
    public double HomePosition { get; set; }

    [JsonPropertyName("maxVelocity")]
    public double MaxVelocity { get; set; } = DefaultMaxVelocity;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("teachingPositions")]
    public Dictionary<string, double>? TeachingPositions { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("teachingProfiles")]
    public Dictionary<string, TeachingMotionProfile>? TeachingProfiles { get; set; }

    [JsonPropertyName("position")]
    public Coordinate3D Position { get; set; }

    [JsonPropertyName("maxAcceleration")]
    public double MaxAcceleration { get; set; } = DefaultMaxAcceleration;

    [JsonPropertyName("maxDeceleration")]
    public double? MaxDeceleration { get; set; }

    [JsonPropertyName("followingErrorLimit")]
    public double? FollowingErrorLimit { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("driveSignals")]
    public AxisDriveSignalsDefinition? DriveSignals { get; set; }

    public string ResolveUnit() => !string.IsNullOrWhiteSpace(Unit) ? Unit.Trim() : Kind == AxisKind.Rotary ? "deg" : "mm";
}

public sealed record TeachingMotionProfile(
    [property: JsonPropertyName("velocity")] double Velocity,
    [property: JsonPropertyName("acceleration")] double Acceleration,
    [property: JsonPropertyName("tolerance")] double Tolerance)
{
    public bool IsValidFor(double maximumVelocity, double maximumAcceleration) =>
        double.IsFinite(Velocity) && Velocity > 0 && Velocity <= maximumVelocity &&
        double.IsFinite(Acceleration) && Acceleration > 0 && Acceleration <= maximumAcceleration &&
        double.IsFinite(Tolerance) && Tolerance >= 0;
}

public sealed class AxisDriveSignalsDefinition
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("servoOnChannelId")]
    public string? ServoOnChannelId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("inPositionChannelId")]
    public string? InPositionChannelId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("alarmChannelId")]
    public string? AlarmChannelId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("homedChannelId")]
    public string? HomedChannelId { get; set; }
}
