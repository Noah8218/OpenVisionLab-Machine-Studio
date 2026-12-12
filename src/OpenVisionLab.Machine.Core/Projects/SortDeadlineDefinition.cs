using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Projects;

/// <summary>The selected camera's current acquisition must have applied its verdict by this exact step.</summary>
public sealed record SortDeadlineDefinition(string CameraId, string SequenceId, string StepId, string? SignalId = null)
{
    public static bool Supports(SequenceStepDefinition step) => step.Action is SequenceStepAction.BranchInspection
        or SequenceStepAction.IfSignal or SequenceStepAction.SetSignal or SequenceStepAction.EjectUnitWorkpiece
        || step.Action == SequenceStepAction.WaitVisionResult && step.FailureStepId is { Length: > 0 }
            && step.FailureStepId != step.NextStepId;

    public bool HasTarget(MachineProjectDocument project) => project.Devices.Any(device => device.Id == CameraId && device.Camera is not null)
        && project.Sequences.Any(sequence => sequence.Id == SequenceId && sequence.Steps.Any(step => step.Id == StepId
            && Supports(step) && SignalId == Signal(step) &&
            (step.Action != SequenceStepAction.WaitVisionResult || step.TargetId == CameraId)));

    public static string? Signal(SequenceStepDefinition step) =>
        step.Action is SequenceStepAction.IfSignal or SequenceStepAction.SetSignal ? step.TargetId : null;
}
