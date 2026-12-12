using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

/// <summary>Pick-and-place robot: a tool centre point (TCP) moves in a straight line to a taught point on that point's move output and carries a product while the grip output is ON.</summary>
public sealed class RobotDefinition
{
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    /// <summary>TCP speed in millimetres per second.</summary>
    [JsonPropertyName("speed")]
    public double Speed { get; set; } = 400;

    /// <summary>Pick tool: "gripper" or "vacuum". A recipe without the field opens as a gripper; only signal and step names differ, the engine treats both alike.</summary>
    [JsonPropertyName("tool")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tool { get; set; }

    [JsonIgnore]
    public bool IsVacuum => string.Equals(Tool, "vacuum", StringComparison.Ordinal);

    /// <summary>Place target (spec5 R5ZB0): null = not chosen (the sequence generator decides), "" = direct coordinates (P2 · P3), otherwise the id of the rotary table whose feed slot the robot loads.</summary>
    [JsonPropertyName("placeTable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaceTable { get; set; }

    [JsonPropertyName("points")]
    public List<RobotPointDefinition> Points { get; set; } = new();

    [JsonPropertyName("gripCommandChannelId")]
    public string GripCommandChannelId { get; set; } = string.Empty;

    [JsonPropertyName("inPositionChannelId")]
    public string InPositionChannelId { get; set; } = string.Empty;

    [JsonPropertyName("grippedChannelId")]
    public string GrippedChannelId { get; set; } = string.Empty;
}

/// <summary>Taught point in world floor millimetres with the output that sends the TCP there.</summary>
public sealed class RobotPointDefinition
{
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("materialPositionId")]
    public string? MaterialPositionId { get; set; }

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("moveCommandChannelId")]
    public string MoveCommandChannelId { get; set; } = string.Empty;
}
