using System.Collections.Immutable;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Scenarios;

namespace OpenVisionLab.Machine.Simulation.Snapshots;

public static class ConditionsSnapshotExtensions
{
    public const string FaultsKey = "openvisionlab.conditions.faults";
    public const string ScenarioKey = "openvisionlab.conditions.scenario";

    public static IReadOnlyList<SimulationFaultSnapshot> GetFaults(this SimulationSnapshot snapshot) => GetFaults(snapshot.Extensions);

    public static IReadOnlyList<SimulationFaultSnapshot> GetFaults(this SimulationRunTerminal terminal) => GetFaults(terminal.Extensions);

    public static DeterministicConditionScenarioSnapshot GetConditionScenario(this SimulationSnapshot snapshot) =>
        snapshot.Extensions.GetValueOrDefault(ScenarioKey) as DeterministicConditionScenarioSnapshot ?? DeterministicConditionScenarioSnapshot.NotConfigured;

    public static IReadOnlyDictionary<string, object> Create(IEnumerable<SimulationFaultSnapshot>? faults = null,
        DeterministicConditionScenarioSnapshot? conditionScenario = null)
    {
        var values = ImmutableDictionary.CreateBuilder<string, object>(StringComparer.Ordinal);
        if (faults is not null)
            values.Add(FaultsKey, faults.OrderBy(fault => fault.Kind).ThenBy(fault => fault.TargetId, StringComparer.Ordinal).ToImmutableList());
        if (conditionScenario is not null) values.Add(ScenarioKey, conditionScenario);
        return values.ToImmutable();
    }

    internal static string? ResolveEquipmentState(
        this SimulationSnapshot? snapshot,
        string targetId)
    {
        if (snapshot is null)
        {
            return null;
        }

        var axis = snapshot.Axes.SingleOrDefault(item => item.Id == targetId);
        if (axis is not null)
        {
            return axis.State.ToString();
        }

        var component = snapshot.LayoutComponents.SingleOrDefault(item => item.Id == targetId);
        if (component is not null)
        {
            if (component.CylinderState.HasValue)
            {
                return component.CylinderState.Value.ToString();
            }
            if (component.ConveyorRunning.HasValue)
            {
                return component.ConveyorRunning.Value
                    ? $"{component.ConveyorDirection}Running"
                    : "Stopped";
            }
            if (component.IsDetected.HasValue)
            {
                return component.IsDetected.Value ? "Detected" : "Clear";
            }
            if (component.InspectionState.HasValue)
            {
                return component.InspectionState.Value.ToString();
            }
        }

        var loadLock = snapshot.LoadLocks.SingleOrDefault(item => item.Id == targetId);
        if (loadLock is not null)
        {
            return loadLock.State.ToString();
        }

        return snapshot.Workpieces.SingleOrDefault(item => item.Id == targetId)?.State.ToString();
    }

    private static IReadOnlyList<SimulationFaultSnapshot> GetFaults(IReadOnlyDictionary<string, object> extensions) =>
        extensions.GetValueOrDefault(FaultsKey) as IReadOnlyList<SimulationFaultSnapshot> ?? [];
}
