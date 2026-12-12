using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

/// <summary>Rotary index table: one rising edge on the index output turns the bound rotary stage by one division.</summary>
public sealed class IndexTableDefinition
{
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    [JsonPropertyName("rotaryStageComponentId")]
    public string RotaryStageComponentId { get; set; } = string.Empty;

    [JsonPropertyName("stationCount")]
    public int StationCount { get; set; } = 4;

    /// <summary>Table radius in millimetres.</summary>
    [JsonPropertyName("radius")]
    public double Radius { get; set; } = 160;

    /// <summary>Disc edge margin beyond the table radius in millimetres (design value: disc radius = radius + 40).</summary>
    public const double DiscMarginMm = 40;

    /// <summary>Drawn and bound disc radius: table radius + <see cref="DiscMarginMm"/>.</summary>
    [JsonIgnore]
    public double DiscRadius => Radius + DiscMarginMm;

    [JsonPropertyName("indexCommandChannelId")]
    public string IndexCommandChannelId { get; set; } = string.Empty;

    [JsonPropertyName("inPositionChannelId")]
    public string InPositionChannelId { get; set; } = string.Empty;

    [JsonPropertyName("homeChannelId")]
    public string HomeChannelId { get; set; } = string.Empty;

    /// <summary>Feed position distance from the table center: on the disc side up to radius / 2 inside the edge, outside the edge up to radius / 2 or the R5ZG4 tray slot (edge + 120 mm, 1 mm rounding margin), whichever is farther.</summary>
    public bool IsFeedDistanceAllowed(double distance) => distance >= Radius / 2 && distance <= Radius + Math.Max(Radius / 2, 121);
}
