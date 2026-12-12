using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class EquipmentSinglePartObservation : ViewModelBase
{
    private static readonly TimeSpan ObservationLimit = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan SignalObservation = TimeSpan.FromSeconds(1.5);
    private CancellationTokenSource? _observation;
    private bool _isVisible;
    private string _text = string.Empty;
    private SceneSnapshotStore? _snapshots;

    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }
    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public SceneSnapshotStore? Snapshots { get => _snapshots; private set => SetProperty(ref _snapshots, value); }

    internal void Close()
    {
        _observation?.Cancel();
        _observation = null;
        IsVisible = false;
        Text = string.Empty;
        Snapshots = null;
    }

    internal async Task RunAsync(MachineProjectDocument project, LayoutComponentDefinition part, TimeSpan fixedStep,
        Func<SimulationRuntimeConfiguration> compile, Func<bool> isCurrent, IReadOnlyList<SimulationCommand> faults)
    {
        Close();
        using var cancellation = new CancellationTokenSource();
        _observation = cancellation;
        IsVisible = true;
        Text = Caption(part.Name, string.Empty, TimeSpan.Zero, "Equipment.Observation.Watching");
        try
        {
            string binding = part.BehaviorBindingId ?? string.Empty;
            var axis = project.Axes.FirstOrDefault(value => value.Id == binding);
            var device = project.Devices.FirstOrDefault(value => value.Id == binding);
            string? output = project.Channels.FirstOrDefault(channel => channel.Id == binding && channel.Kind == ChannelKind.DigitalOutput)?.Id;
            if (part.Kind is not (LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
                or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.Conveyor or LayoutComponentKind.DigitalSensor)
                && (part.Kind != LayoutComponentKind.DigitalIo || output is null))
            {
                Text = Caption(part.Name, string.Empty, TimeSpan.Zero, "Equipment.Observation.Unsupported");
                return;
            }

            var runtime = compile();
            var isolated = new SimulationRuntimeConfiguration(runtime.Axes, runtime.Channels, [], runtime.Cameras,
                automaticRun: null, runtime.Layout, null);
            using var engine = new FixedStepSimulationEngine(new SimulationSettings { FixedStep = fixedStep, TimeScale = 1 });
            await engine.StartAsync(cancellation.Token);
            string reading;
            string status;
            TimeSpan elapsed;
            try
            {
                await DispatchAsync(engine, new ConfigureRuntimeCommand(isolated), cancellation.Token);
                foreach (var fault in faults)
                    await DispatchAsync(engine, fault, cancellation.Token);
                await DispatchAsync(engine, new StartManualControlCommand(), cancellation.Token);
                VerifyCurrent();
                var snapshots = new SceneSnapshotStore();
                snapshots.Publish(engine.CurrentSnapshot);
                Snapshots = snapshots;
                var initial = Read(engine.CurrentSnapshot);
                double? target = null;
                SimulationCommand driver;
                switch (part.Kind)
                {
                    case LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
                        when runtime.Axes.FirstOrDefault(value => value.Id == binding) is { } configuredAxis:
                        target = initial.Position is double currentPosition && Math.Abs(currentPosition - configuredAxis.MaximumPosition) < 0.1
                            ? configuredAxis.MinimumPosition : configuredAxis.MaximumPosition;
                        driver = new MoveAbsoluteCommand(binding, target.Value);
                        break;
                    case LayoutComponentKind.PneumaticCylinder when device?.Cylinder is { } cylinder:
                        bool extend = initial.Position <= cylinder.Stroke / 2;
                        target = extend ? cylinder.Stroke : 0;
                        driver = new SetCylinderCommand(part.Id, extend);
                        break;
                    case LayoutComponentKind.Conveyor:
                        driver = new SetConveyorCommand(part.Id, true, ConveyorDirection.Forward);
                        break;
                    case LayoutComponentKind.DigitalSensor:
                        driver = new SetManualSampleCommand(part.Transform.X, device?.Sensor?.DetectionCenterY ?? part.Transform.Y);
                        break;
                    case LayoutComponentKind.DigitalIo when output is not null:
                        driver = new SetManualOutputCommand(output, initial.On != true);
                        break;
                    default:
                        throw new InvalidOperationException(OpenVisionLanguageService.T("Equipment.Observation.Unsupported"));
                }

                var applied = await DispatchAsync(engine, driver, cancellation.Token);
                while (true)
                {
                    VerifyCurrent();
                    var snapshot = engine.CurrentSnapshot;
                    snapshots.Publish(snapshot);
                    var current = Read(snapshot);
                    elapsed = snapshot.SimulationTime - applied.SimulationTime;
                    reading = current.Position is double position
                        ? $"{position:0.0} {axis?.Unit ?? "mm"}"
                        : current.On is bool on ? OpenVisionLanguageService.T(on ? "Shell.SignalOn" : "Shell.SignalOff") : string.Empty;
                    bool complete = target is double expected
                        ? current.Settled && current.Position is double actual && Math.Abs(actual - expected) <= 0.01
                        : elapsed >= SignalObservation;
                    status = complete ? "Equipment.Observation.Complete"
                        : elapsed >= ObservationLimit ? "Equipment.Observation.Timeout" : "Equipment.Observation.Watching";
                    if (status != "Equipment.Observation.Watching") break;
                    Text = Caption(part.Name, reading, elapsed, status);
                    await Task.Delay(30, cancellation.Token);
                }
            }
            finally
            {
                await engine.StopAsync(CancellationToken.None);
            }
            if (isCurrent() && ReferenceEquals(_observation, cancellation))
                Text = Caption(part.Name, reading, elapsed > ObservationLimit ? ObservationLimit : elapsed, status);

            (double? Position, bool? On, bool Settled) Read(SimulationSnapshot snapshot)
            {
                if (axis is not null && snapshot.Axes.FirstOrDefault(value => value.Id == binding) is { } axisState)
                    return (axisState.Position, null, axisState.State == AxisState.Idle);
                var state = snapshot.LayoutComponents.FirstOrDefault(value => value.Id == part.Id);
                if (part.Kind == LayoutComponentKind.PneumaticCylinder && device?.Cylinder is { } air)
                    return (state?.MotionProgress * air.Stroke, null,
                        state?.CylinderState is PneumaticCylinderState.Retracted or PneumaticCylinderState.Extended);
                var on = part.Kind switch
                {
                    LayoutComponentKind.DigitalSensor => state?.IsDetected,
                    LayoutComponentKind.Conveyor => state?.ConveyorRunning,
                    _ => snapshot.Signals.FirstOrDefault(signal => signal.Id == output)?.Value
                };
                return (null, on, true);
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_observation, cancellation)) Close();
        }
        catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException or ArgumentException)
        {
            if (isCurrent() && ReferenceEquals(_observation, cancellation))
                Text = Caption(part.Name, error.Message, TimeSpan.Zero, "Equipment.Observation.Failed");
        }
        finally
        {
            if (ReferenceEquals(_observation, cancellation)) _observation = null;
        }

        void VerifyCurrent()
        {
            cancellation.Token.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException();
        }
    }

    private static async Task<SimulationCommandResult> DispatchAsync(FixedStepSimulationEngine engine,
        SimulationCommand command, CancellationToken cancellationToken)
    {
        var result = await engine.EnqueueCommandAsync(command, cancellationToken);
        if (!result.IsAccepted) throw new InvalidOperationException(result.Detail);
        return result;
    }

    private static string Caption(string name, string reading, TimeSpan elapsed, string statusKey) =>
        string.Format(OpenVisionLanguageService.T("Equipment.Observation.Status"),
            name, reading, elapsed.TotalSeconds, OpenVisionLanguageService.T(statusKey));
}
