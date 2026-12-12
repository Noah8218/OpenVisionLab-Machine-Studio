using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;

namespace OpenVisionLab.Machine.Simulation.Compilation;

public sealed record SequenceSignalConnection(string UnitId, string SequenceId, string WaitStepId,
    string CommandStepId, string SensorComponentId, string ConveyorComponentId,
    string SensorDeviceId, string ConveyorDeviceId, string InputChannelId, string CommandChannelId,
    bool ExpectedInput, bool CommandValue);

internal static class SequenceSignalConnectionCompiler
{
    public static IReadOnlyList<SequenceSignalConnection> Compile(MachineProjectDocument project, string? activeLayoutId,
        IReadOnlyList<CompiledSequence> sequences, IReadOnlyDictionary<string, ChannelKind> channels)
    {
        if (string.IsNullOrEmpty(activeLayoutId)) return [];
        var layout = Unique(project.Layouts.Where(layout => layout.Id == activeLayoutId));
        if (layout is null) return [];

        var unitIds = project.Stations.Where(station => station is not null)
            .SelectMany(station => station.Units ?? []).Where(unit => unit is not null)
            .ToLookup(unit => unit.Id, StringComparer.Ordinal);
        var connections = new List<SequenceSignalConnection>();
        foreach (var sequence in sequences)
        {
            if (sequence.UnitId is not { Length: > 0 } unitId || unitIds[unitId].Count() != 1) continue;
            var definition = Unique(project.Sequences.Where(candidate => candidate.Id == sequence.Id && candidate.UnitId == unitId));
            if (definition is null) continue;
            foreach (var wait in sequence.Steps.OfType<WaitSignalStep>())
            {
                var waitDefinition = Unique(definition.Steps.Where(step => step.Id == wait.Id));
                if (waitDefinition?.Action != SequenceStepAction.WaitSignal ||
                    waitDefinition.NextStepId is not { Length: > 0 } nextId || nextId != wait.NextStepId ||
                    !sequence.TryGetStep(nextId, out var next) || next is not SetSignalStep command ||
                    Unique(definition.Steps.Where(step => step.Id == nextId))?.Action != SequenceStepAction.SetSignal ||
                    !channels.TryGetValue(wait.SignalId, out var inputKind) || inputKind != ChannelKind.DigitalInput ||
                    !channels.TryGetValue(command.SignalId, out var outputKind) || outputKind != ChannelKind.DigitalOutput) continue;

                var sensor = Unique(project.Devices.Where(device => BindsChannel(device, wait.SignalId)));
                var conveyor = Unique(project.Devices.Where(device => BindsChannel(device, command.SignalId)));
                if (sensor?.Kind != DeviceKind.Sensor || sensor.Sensor?.OutputChannelId != wait.SignalId ||
                    conveyor?.Kind != DeviceKind.Conveyor || conveyor.Conveyor?.RunCommandChannelId != command.SignalId) continue;

                var source = Unique(layout.Components.Where(component => component.BehaviorBindingId == sensor.Id));
                var target = Unique(layout.Components.Where(component => component.BehaviorBindingId == conveyor.Id));
                if (source?.Kind != LayoutComponentKind.DigitalSensor || source.UnitId != unitId ||
                    target?.Kind != LayoutComponentKind.Conveyor || target.UnitId != unitId || source.Id == target.Id) continue;

                connections.Add(new(unitId, sequence.Id, wait.Id, command.Id, source.Id, target.Id, sensor.Id, conveyor.Id,
                    wait.SignalId, command.SignalId, wait.ExpectedValue, command.Value));
            }
        }

        var byEndpoints = connections.ToLookup(link => (link.SensorComponentId, link.ConveyorComponentId));
        var byCommand = connections.ToLookup(link => (link.UnitId, link.SequenceId, link.CommandStepId));
        return connections.Where(link => byEndpoints[(link.SensorComponentId, link.ConveyorComponentId)].Count() == 1 &&
            byCommand[(link.UnitId, link.SequenceId, link.CommandStepId)].Count() == 1).ToArray();
    }

    private static bool BindsChannel(DeviceDefinition device, string id) => device.ChannelIds?.Contains(id) == true ||
        device.Sensor?.OutputChannelId == id || device.Conveyor?.RunCommandChannelId == id ||
        device.Conveyor?.ReverseCommandChannelId == id;

    private static T? Unique<T>(IEnumerable<T> items) where T : class
    {
        using var candidates = items.GetEnumerator();
        if (!candidates.MoveNext()) return null;
        T first = candidates.Current;
        return candidates.MoveNext() ? null : first;
    }
}
