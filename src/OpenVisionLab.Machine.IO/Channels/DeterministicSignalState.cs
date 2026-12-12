using OpenVisionLab.Machine.Core.Channels;

namespace OpenVisionLab.Machine.IO.Channels;

/// <summary>
/// Owns the mutable value state for one deterministic signal.
/// </summary>
/// <remarks>
/// The hub owns synchronization, revisions, and cross-channel interlocks.
/// This type only applies one signal's nominal/effective value transitions and
/// creates its immutable snapshots.
/// </remarks>
internal sealed class DeterministicSignalState
{
    internal DeterministicSignalState(string id, string name, ChannelKind kind, double value, string? engineeringUnit = null)
    {
        Id = id;
        Name = name;
        Kind = kind;
        EngineeringUnit = engineeringUnit;
        InitialValue = value;
        NominalValue = value;
        Value = value;
    }

    public string Id { get; }
    public string Name { get; }
    public ChannelKind Kind { get; }
    public string? EngineeringUnit { get; }
    public double InitialValue { get; }
    public double NominalValue { get; private set; }
    public bool? OverrideValue { get; private set; }
    private bool? TransmissionValue { get; set; }
    private double? AnalogTransmissionValue { get; set; }
    public double Value { get; private set; }
    public bool IsOn => Value == 1d;
    public IReadOnlyList<string> InterlockIds { get; private set; } = Array.Empty<string>();

    public void SetInterlockIds(IEnumerable<string> interlockIds) =>
        InterlockIds = Array.AsReadOnly(interlockIds.ToArray());

    public void SetNominalValue(bool value) => SetNominalValue(value ? 1d : 0d);

    public void SetNominalValue(double value)
    {
        NominalValue = value;
        RefreshValue();
    }

    public void SetOverride(bool? forcedValue)
    {
        OverrideValue = forcedValue;
        RefreshValue();
    }

    public void SetTransmissionValue(bool? value)
    {
        TransmissionValue = value;
        RefreshValue();
    }

    public void SetAnalogTransmissionValue(double? value)
    {
        AnalogTransmissionValue = value;
        RefreshValue();
    }

    private void RefreshValue() => Value = (OverrideValue ?? TransmissionValue) is bool effective
        ? effective ? 1d : 0d
        : AnalogTransmissionValue ?? NominalValue;

    public bool Reset()
    {
        bool stateChanged = NominalValue != InitialValue
            || OverrideValue.HasValue
            || TransmissionValue.HasValue
            || AnalogTransmissionValue.HasValue
            || Value != InitialValue;
        NominalValue = InitialValue;
        OverrideValue = null;
        TransmissionValue = null;
        AnalogTransmissionValue = null;
        Value = InitialValue;
        return stateChanged;
    }

    public DigitalSignalSnapshot CaptureDigital() =>
        new(Id, Name, Kind, IsOn, NominalValue == 1d, OverrideValue);

    public AnalogSignalSnapshot CaptureAnalog() =>
        new(Id, Name, Kind, Value, NominalValue);
}
