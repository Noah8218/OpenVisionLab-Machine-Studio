namespace OpenVisionLab.Machine.Simulation.Commands;

/// <summary>축 .pos를 지정한 값(mm)으로 강제한다. null이면 강제를 해제한다.</summary>
public sealed class SetAxisPositionForceCommand : SimulationCommand
{
    public SetAxisPositionForceCommand(string axisId, double? forcedPositionMm)
    {
        AxisId = axisId;
        ForcedPositionMm = forcedPositionMm;
    }

    public string AxisId { get; }
    public double? ForcedPositionMm { get; }
}
