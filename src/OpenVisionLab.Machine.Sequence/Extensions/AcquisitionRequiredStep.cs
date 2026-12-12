using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;

namespace OpenVisionLab.Machine.Sequence.Extensions
{
    // Keep legacy recipes loadable for editing. Never follow an error route around a missing module.
    internal sealed record AcquisitionRequiredStep(string Id, string Name, SequenceStepAction Action,
        string? NextStepId, string? FailureStepId)
        : ExtensionSequenceStep(Id, Name, NextStepId, null, TimeSpan.Zero)
    {
        internal static bool Handles(SequenceStepAction action) =>
            action is SequenceStepAction.MarkWorkpiece or SequenceStepAction.CorrectPose or SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange;

        public override Compilation.CompiledSequenceStepKind Kind => Action switch
        {
            SequenceStepAction.MarkWorkpiece => Compilation.CompiledSequenceStepKind.MarkWorkpiece,
            SequenceStepAction.CorrectPose => Compilation.CompiledSequenceStepKind.CorrectPose,
            _ => Compilation.CompiledSequenceStepKind.AnalogRange
        };

        [System.Text.Json.Serialization.JsonIgnore]
        public override string? BranchStepId => FailureStepId;

        public override SequenceExecutionResult Tick(ISequenceStepExecution execution, ISequenceRuntimeContext context) =>
            execution.RouteOrFault(this, SequenceExecutionErrorCode.FeatureInterrupted, "This step requires the acquisition module.");
    }
}
