using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Workpieces;

public enum ConveyorTransferOutcome { Transferred, NoFeed, Ejected, NotTransferred, SensorWait, Limit, External, Invalid }

public sealed record BeltReading(double Speed, ConveyorDirection? LastDrive, TimeSpan? ProductSeen);

public sealed record ConveyorTransferResult(ConveyorTransferOutcome Outcome, BeltReading? Source = null,
    BeltReading? Destination = null, string? SensorName = null);

public static class ConveyorTransferTrial
{
    public static async Task<ConveyorTransferResult> RunAsync(string projectJson, string unit, string source, string destination,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var project = new ProjectDocumentStore().Load(projectJson);
        if (project.Devices.Any(device => device.Camera is { } camera &&
            (camera.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D ||
             camera.Generator is not null || camera.SingleImageSource is not null || camera.ImageSetId is not null)))
            return new(ConveyorTransferOutcome.External);

        if (!project.MaterialFlow.Enabled || source == destination ||
            project.Sequences.Where(sequence => sequence.UnitId == unit).ToArray() is not [var sequence])
            return new(ConveyorTransferOutcome.Invalid);

        var step = TimeSpan.FromMilliseconds(project.Simulation.FixedStepMilliseconds);
        bool automatic = project.Simulation.AutomaticRun?.SequenceId == sequence.Id;
        if (!automatic) project.MaterialFlow.TotalFeedCount = 1;
        var compilation = new MachineProjectRuntimeCompiler(step).Compile(project);
        if (!compilation.IsSuccess || compilation.Configuration is not { } configuration)
            return new(ConveyorTransferOutcome.Invalid);

        using var engine = new FixedStepSimulationEngine(new SimulationSettings { FixedStep = step });
        await engine.StartAsync(cancellation);
        try
        {
            SimulationCommand start = automatic
                ? new StartAutomaticRunCommand(beginRealTime: false, feedCountOverride: 1, repeatOverride: false)
                : new StartSequenceCommand(sequence.Id);
            if (!(await engine.EnqueueCommandAsync(new ConfigureRuntimeCommand(configuration), cancellation)).IsAccepted ||
                !(await engine.EnqueueCommandAsync(start, cancellation)).IsAccepted)
                return new(ConveyorTransferOutcome.Invalid);

            string? instance = null;
            BeltReading? from = null, to = null;
            for (int tick = 0; ; tick++)
            {
                cancellation.ThrowIfCancellationRequested();
                var snapshot = engine.CurrentSnapshot;
                var active = snapshot.Sequences.FirstOrDefault(item => item.SequenceId == sequence.Id);
                if (active is null || snapshot.MaterialSupply?.FedCount > 1) return new(ConveyorTransferOutcome.Invalid);
                instance ??= snapshot.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == unit)?.InstanceId;
                from = Observe(source, from);
                to = Observe(destination, to);
                if (from?.ProductSeen is { } departure && to?.ProductSeen is { } arrival && arrival > departure)
                    return new(ConveyorTransferOutcome.Transferred, from, to);
                if (instance is not null && snapshot.UnitMaterialExits.Any(exit => exit.InstanceId == instance))
                    return new(ConveyorTransferOutcome.Ejected, from, to);

                if (active.Status != SequenceExecutionStatus.Running || tick >= 20000 || snapshot.SimulationTime.TotalSeconds >= 60)
                {
                    string? stepId = active.LastError?.StepId ?? active.CurrentStepId;
                    var waiting = sequence.Steps.FirstOrDefault(item => item.Id == stepId && item.Action == SequenceStepAction.WaitSignal);
                    if (waiting is not null && project.Devices.FirstOrDefault(device => device.Sensor?.OutputChannelId == waiting.TargetId) is { } sensor)
                        return new(ConveyorTransferOutcome.SensorWait, from, to, sensor.Name);
                    if (active.Status == SequenceExecutionStatus.Running) return new(ConveyorTransferOutcome.Limit, from, to);
                    return new(from?.ProductSeen is null ? ConveyorTransferOutcome.NoFeed : ConveyorTransferOutcome.NotTransferred, from, to);
                }
                if (!(await engine.EnqueueCommandAsync(new StepCommand(), cancellation)).IsAccepted)
                    return new(ConveyorTransferOutcome.Invalid);

                BeltReading? Observe(string belt, BeltReading? previous)
                {
                    var state = snapshot.LayoutComponents.FirstOrDefault(component => component.Id == belt);
                    if (state?.ConveyorSpeedUnitsPerSecond is not { } speed) return null;
                    var direction = state.ConveyorRunning == true ? state.ConveyorDirection : previous?.LastDrive;
                    var time = previous?.ProductSeen;
                    if (time is null && instance is not null && engine.IsOnPausedBelt(unit, instance, belt))
                        time = snapshot.SimulationTime;
                    return previous is not null && previous.LastDrive == direction && previous.ProductSeen == time
                        ? previous : new(speed, direction, time);
                }
            }
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
        }
    }
}
