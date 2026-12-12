using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal static class SimulationMaterialConditionTargets
{
    internal static IEnumerable<SimulationExecutionConditionTarget> GetTargets(SimulationRuntimeConfiguration configuration)
    {
        var project = configuration.ExecutionConditionProject;
        var steps = configuration.Sequences.SelectMany(sequence => sequence.Steps.Select(step => (Sequence: sequence, Step: step))).ToArray();
        var senders = steps.Where(entry => entry.Step is UnitOperationStep { WaitForHandoffAcknowledgement: true } sender
            && UnitMaterialFlowConfiguration.CanDeclareHandoffAcknowledgement(configuration.UnitMaterialFlow, configuration.Sequences, sender));
        foreach (var group in senders.GroupBy(entry => ((UnitOperationStep)entry.Step).UnitId, StringComparer.Ordinal))
        {
            var sender = (UnitOperationStep)group.First().Step;
            var name = project?.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == group.Key)?.Name
                ?? group.First().Sequence.Name;
            yield return Target(SimulationExecutionConditionKind.HandoffAcknowledgementOmission, group.Key, name,
                sender.ConveyorId ?? sender.MaterialPositionId, group.Key, group);
        }

        if (configuration.Layout is not { } layout) yield break;
        var authored = project?.Layouts.FirstOrDefault(candidate => candidate.Id == layout.Id)?.Components;
        foreach (var conveyor in layout.Components.OfType<ConveyorRuntimeConfiguration>().Where(belt => belt.TravelPerTick > 0))
        {
            var anchor = layout.UnitCarrierAnchors.FirstOrDefault(anchor => !anchor.IsStationaryJig
                && (anchor.ConveyorComponentId == conveyor.Id || anchor.UnitConveyorIds?.Contains(conveyor.Id) == true));
            if (anchor is null && !layout.Components.OfType<WorkpieceRuntimeConfiguration>().Any(piece => piece.ConveyorComponentId == conveyor.Id)) continue;
            string? unitId = anchor?.UnitId ?? authored?.FirstOrDefault(part => part.Id == conveyor.Id)?.UnitId;
            yield return Target(SimulationExecutionConditionKind.ConveyorMaterialSlip, conveyor.Id, conveyor.Name, conveyor.Id, unitId,
                steps.Where(entry => entry.Sequence.UnitId == unitId));
        }
    }

    private static SimulationExecutionConditionTarget Target(SimulationExecutionConditionKind kind, string id, string name, string? componentId,
        string? unitId, IEnumerable<(CompiledSequence Sequence, CompiledSequenceStep Step)> entries)
    {
        var locations = entries.Select(entry => new SimulationExecutionConditionStep(entry.Sequence.Id, entry.Step.Id)).ToArray();
        return new(kind, id, name, componentId, unitId, Array.AsReadOnly(locations.Select(location => location.StepId).Distinct(StringComparer.Ordinal).ToArray()))
        { Steps = Array.AsReadOnly(locations) };
    }
}
