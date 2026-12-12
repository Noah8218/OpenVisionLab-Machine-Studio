using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.History;

/// <summary>Read-only scene inputs. The run's applied recipe owns authored geometry.</summary>
public sealed record RunScenePose(IReadOnlyList<RunAxisPose> Axes, IReadOnlyList<LayoutComponentSnapshot> Parts,
    IReadOnlyList<UnitMaterialSlotSnapshot> Slots, IReadOnlyList<RobotSnapshot> Robots,
    IReadOnlyList<PickPlaceWorkpieceSnapshot> Workpieces, IReadOnlyList<RunDigitalSignalPose> Signals)
{
    internal static RunScenePose FromSnapshot(SimulationSnapshot snapshot) =>
        new(snapshot.Axes.Select(axis => new RunAxisPose(axis.Id, axis.Name, axis.State, axis.Position)).ToArray(),
            snapshot.LayoutComponents, snapshot.UnitMaterialSlots.Where(slot => slot.InstanceId is not null)
                .Select(slot => slot with { QueuedInstanceIds = [] }).ToArray(),
            snapshot.Robots, snapshot.Workpieces, snapshot.Signals.Select(signal => new RunDigitalSignalPose(signal.Id, signal.Kind, signal.Value)).ToArray());

    public SimulationSnapshot ToSnapshot(long tick, double seconds) =>
        new(TimeSpan.FromSeconds(seconds), tick, SimulationRunMode.Paused, SimulationControlOwner.Definition,
            1, Axes.Select(axis => new AxisSnapshot(axis.Id, axis.Name, axis.State, axis.Position, 0)),
            0, Signals.Select(signal => new DigitalSignalSnapshot(signal.Id, signal.Id, signal.Kind, signal.Value)),
            [], [], AutomaticRunSnapshot.NotConfigured, Parts,
            workpieces: Workpieces, unitMaterialSlots: Slots, robots: Robots);
}

public sealed record RunAxisPose(string Id, string Name, AxisState State, double Position);

public sealed record RunDigitalSignalPose(string Id, ChannelKind Kind, bool Value);
