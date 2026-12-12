namespace OpenVisionLab.Machine.Simulation.Layout;

internal sealed class ConveyorRuntimeState : LayoutComponentRuntimeState
{
    public ConveyorRuntimeState(ConveyorRuntimeConfiguration configuration)
        : base(configuration)
    {
        ConveyorConfiguration = configuration;
        Reset();
    }

    public ConveyorRuntimeConfiguration ConveyorConfiguration { get; }
    public bool IsRunning { get; private set; }
    public ConveyorDirection Direction { get; private set; }
    public double EncoderPositionMillimeters { get; private set; }
    public double TravelThisTick => IsRunning ? ConveyorConfiguration.TravelPerTick * (Direction == ConveyorDirection.Forward ? 1 : -1) : 0;

    public void AdvanceEncoder() => EncoderPositionMillimeters += TravelThisTick;

    public void Tick(bool runCommand, bool reverseCommand)
    {
        IsRunning = runCommand;
        Direction = reverseCommand ? ConveyorDirection.Reverse : ConveyorDirection.Forward;
    }

    public override void Reset()
    {
        base.Reset();
        IsRunning = false;
        Direction = ConveyorDirection.Forward;
        EncoderPositionMillimeters = 0;
    }

    public override LayoutComponentSnapshot CaptureSnapshot() =>
        new(
            Configuration.Id,
            Configuration.Name,
            Configuration.Kind,
            X,
            Y,
            RotationDegrees,
            Configuration.Size.Width,
            Configuration.Size.Height,
            null,
            null,
            ConveyorRunning: IsRunning,
            ConveyorDirection: Direction,
            ConveyorSpeedUnitsPerSecond: ConveyorConfiguration.SpeedUnitsPerSecond)
        { ConveyorEncoderPositionMillimeters = EncoderPositionMillimeters };
}
