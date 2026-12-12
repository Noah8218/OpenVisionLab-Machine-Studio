using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

public enum SimulationExecutionConditionKind
{
    DigitalInputPulseOmission,
    DigitalInputDelay,
    AxisMotionDelay,
    WorkpiecePlacement,
    ExposureVibration,
    ForcedDigitalInput,
    RobotPickupFailure,
    RobotCarryDrop,
    HandoffAcknowledgementOmission,
    ConveyorMaterialSlip,
    DigitalOutputPulseOmission,
    DigitalOutputDelay,
    AxisMotionBlocked,
    AxisFollowingError,
    AxisServoAlarm,
    CylinderTravelBlocked,
    CylinderExtendedSensorLost,
    AnalogInputExcursion,
    AnalogInputDrift,
    CameraTriggerOmission,
    CameraTriggerDelay,
    ExternalInspectionResponseDelay,
    ExternalInspectionResponseOmission,
    ExternalInspectionResponseRejection,
    ExternalInspectionResponseDuplicate,
    AxisOriginOffset
}

public enum SimulationExecutionConditionOccurrence
{
    Every,
    EventNumber,
    Probability
}

public readonly record struct SimulationExecutionConditionRange(double Minimum, double Maximum);

public sealed record SimulationExecutionCondition(
    string Id,
    SimulationExecutionConditionKind Kind,
    string TargetId,
    int DelayMilliseconds = 0,
    SimulationExecutionConditionOccurrence Occurrence = SimulationExecutionConditionOccurrence.Every,
    int EventNumber = 1,
    double Probability = 1,
    string? StepId = null,
    double X = 0,
    double Y = 0,
    double Rotation = 0,
    bool? ForcedValue = null,
    SimulationExecutionConditionRange? XRange = null,
    SimulationExecutionConditionRange? YRange = null,
    SimulationExecutionConditionRange? RotationRange = null,
    int DurationMilliseconds = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SequenceId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double SlipStartMillimeters { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double SlipEndMillimeters { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double SlipPercent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationExecutionConditionRange? DelayRangeMilliseconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double AnalogValue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double AnalogDelta { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double AxisOriginOffsetMillimeters { get; init; }
}

public sealed class SimulationExecutionConditions
{
    public SimulationExecutionConditions(int seed, IReadOnlyList<SimulationExecutionCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        Seed = seed;
        Conditions = Array.AsReadOnly(conditions.ToArray());
    }

    public int Seed { get; }
    public IReadOnlyList<SimulationExecutionCondition> Conditions { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseLocalExternalResponder { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationExecutionTestExpectation? TestExpectation { get; init; }
}
