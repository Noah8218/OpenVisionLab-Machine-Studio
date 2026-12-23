using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

public sealed class ConveyorDefinition
{
    private const double DefaultSpeed = 100;
    private double _speedUnitsPerSecond = DefaultSpeed;

    [JsonPropertyName("runCommandChannelId")]
    public string RunCommandChannelId { get; set; } = string.Empty;

    [JsonPropertyName("reverseCommandChannelId")]
    public string ReverseCommandChannelId { get; set; } = string.Empty;

    [JsonIgnore]
    public double SpeedUnitsPerSecond
    {
        get => _speedUnitsPerSecond;
        set
        {
            _speedUnitsPerSecond = value;
            HasAuthoredSpeed = true;
        }
    }

    [JsonIgnore]
    public bool HasAuthoredSpeed { get; private set; }

    [JsonPropertyName("speedUnitsPerSecond")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AuthoredSpeedUnitsPerSecond
    {
        get => HasAuthoredSpeed ? _speedUnitsPerSecond : null;
        set => SpeedUnitsPerSecond = value ?? throw new JsonException("Conveyor speed cannot be null.");
    }

    internal void RestoreSpeed(double? authoredSpeed)
    {
        _speedUnitsPerSecond = authoredSpeed ?? DefaultSpeed;
        HasAuthoredSpeed = authoredSpeed.HasValue;
    }
}
