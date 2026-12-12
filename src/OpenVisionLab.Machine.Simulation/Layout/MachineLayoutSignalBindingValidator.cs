using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.IO.Channels;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>
/// Validates the digital signal channels required by each runtime layout device.
/// </summary>
internal sealed class MachineLayoutSignalBindingValidator
{
    private readonly DeterministicSignalHub _signalHub;

    public MachineLayoutSignalBindingValidator(DeterministicSignalHub signalHub)
    {
        _signalHub = signalHub ?? throw new ArgumentNullException(nameof(signalHub));
    }

    public void Validate(
        IReadOnlyList<DigitalSensorRuntimeState> sensors,
        IReadOnlyList<PneumaticCylinderRuntimeState> cylinders,
        IReadOnlyList<ConveyorRuntimeState> conveyors,
        IReadOnlyList<IDeviceRuntime> devices)
    {
        foreach (var sensor in sensors)
        {
            SignalReadResult read = _signalHub.ReadDigitalSignal(
                sensor.SensorConfiguration.OutputChannelId);
            if (!read.IsAccepted || read.Kind != ChannelKind.DigitalInput)
            {
                throw new ArgumentException(
                    $"Sensor '{sensor.Configuration.Id}' output '{sensor.SensorConfiguration.OutputChannelId}' " +
                    "must identify a configured DigitalInput channel.",
                    nameof(_signalHub));
            }
        }

        foreach (var cylinder in cylinders)
        {
            ValidateCylinderSignal(
                cylinder,
                cylinder.CylinderConfiguration.ExtendCommandChannelId,
                ChannelKind.DigitalOutput,
                "extend command");
            ValidateCylinderSignal(
                cylinder,
                cylinder.CylinderConfiguration.ExtendedSensorChannelId,
                ChannelKind.DigitalInput,
                "extended sensor");
            ValidateCylinderSignal(
                cylinder,
                cylinder.CylinderConfiguration.RetractedSensorChannelId,
                ChannelKind.DigitalInput,
                "retracted sensor");
        }

        foreach (var conveyor in conveyors)
        {
            ValidateConveyorSignal(
                conveyor,
                conveyor.ConveyorConfiguration.RunCommandChannelId,
                "run command");
            ValidateConveyorSignal(
                conveyor,
                conveyor.ConveyorConfiguration.ReverseCommandChannelId,
                "reverse command");
        }

        // 특수 장비(모듈)는 자기 신호를 스스로 확인한다. 장치 순서(순서 값 → 장치 ID)대로 부른다.
        foreach (var device in devices)
        {
            if (device is IDeviceSignalCheck check) check.ValidateSignals(_signalHub);
        }
    }

    private void ValidateCylinderSignal(
        PneumaticCylinderRuntimeState cylinder,
        string channelId,
        ChannelKind expectedKind,
        string role)
    {
        SignalReadResult read = _signalHub.ReadDigitalSignal(channelId);
        if (!read.IsAccepted || read.Kind != expectedKind)
        {
            throw new ArgumentException(
                $"Cylinder '{cylinder.Configuration.Id}' {role} '{channelId}' " +
                $"must identify a configured {expectedKind} channel.",
                nameof(_signalHub));
        }
    }

    private void ValidateConveyorSignal(
        ConveyorRuntimeState conveyor,
        string channelId,
        string role)
    {
        SignalReadResult read = _signalHub.ReadDigitalSignal(channelId);
        if (!read.IsAccepted || read.Kind != ChannelKind.DigitalOutput)
        {
            throw new ArgumentException(
                $"Conveyor '{conveyor.Configuration.Id}' {role} '{channelId}' " +
                "must identify a configured DigitalOutput channel.",
                nameof(_signalHub));
        }
    }

}
