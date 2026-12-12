namespace OpenVisionLab.Machine.Simulation.Commands;

public sealed class ResetCommand : SimulationCommand
{
    /// <summary>End this post-reset retry while returning to editing, without starting a sequence.</summary>
    public string? EndFaultRetryForEditingSequenceId { get; init; }
}
