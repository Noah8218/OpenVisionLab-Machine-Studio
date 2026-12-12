namespace OpenVisionLab.Machine.Core.History;

public sealed record CylinderStopSignals(bool ExtendOutput, bool ExtendedInput, bool RetractedInput)
{
    public bool IsRetracted => !ExtendOutput && !ExtendedInput && RetractedInput;
}

public sealed record RunCylinderStopRecord(string SequenceId, string StepId, string CylinderId, long Tick,
    double SimulationSeconds, CylinderStopSignals AtStop, CylinderStopSignals? AfterReset = null);
