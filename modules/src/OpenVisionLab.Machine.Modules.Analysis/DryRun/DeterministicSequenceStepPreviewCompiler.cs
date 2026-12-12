using System.Globalization;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;

using OpenVisionLab.Machine.Simulation.Sequences;

namespace OpenVisionLab.Machine.Modules.Analysis.DryRun;

internal static class DeterministicSequenceStepPreviewCompiler
{
    internal const string PreviewSequenceId = "__connection-step-preview";
    internal const string PreviewStepId = "__preview-step";
    internal const string CompleteStepId = "__preview-complete";

    internal static SequenceCompilationResult CompilePreview(
        SequenceStepDefinition source,
        SimulationRuntimeConfiguration runtime,
        string componentId,
        double? precedingAxisTarget = null,
        string? precedingCaptureRecipe = null)
    {
        var steps = new List<SequenceStepDefinition>();
        LoadLockRuntimeConfiguration? loadLock = runtime.Layout?.LoadLocks.FirstOrDefault(candidate =>
            string.Equals(candidate.InnerDoorComponentId, componentId, StringComparison.Ordinal));
        if (loadLock is not null && RequiresVacuumPrerequisite(source, runtime, componentId))
        {
            steps.Add(new SequenceStepDefinition
            {
                Id = "__preview-evacuate",
                Name = "Preview load-lock pump down",
                Action = SequenceStepAction.SetSignal,
                TargetId = loadLock.EvacuateCommandChannelId,
                Parameter = "true",
                NextStepId = "__preview-wait-vacuum"
            });
            steps.Add(new SequenceStepDefinition
            {
                Id = "__preview-wait-vacuum",
                Name = "Preview wait for vacuum",
                Action = SequenceStepAction.WaitSignal,
                TargetId = loadLock.VacuumReadySensorChannelId,
                Parameter = "true",
                TimeoutMs = 10000,
                NextStepId = PreviewStepId
            });
        }

        if (precedingAxisTarget is { } target)
        {
            steps.Add(new SequenceStepDefinition
            {
                Id = "__preview-prior-move",
                Name = "Apply preceding axis target",
                Action = SequenceStepAction.MoveAxis,
                TargetId = source.TargetId,
                Parameter = target.ToString("R", CultureInfo.InvariantCulture),
                NextStepId = PreviewStepId
            });
        }

        if (precedingCaptureRecipe is not null)
        {
            steps.Add(new SequenceStepDefinition
            {
                Id = "__preview-capture",
                Name = "Acquire input for inspection",
                Action = SequenceStepAction.TriggerCamera,
                TargetId = source.TargetId,
                Parameter = precedingCaptureRecipe,
                NextStepId = PreviewStepId
            });
        }

        steps.Add(new SequenceStepDefinition
        {
            Id = PreviewStepId,
            Name = source.Name,
            Action = source.Action,
            TargetId = source.TargetId,
            Parameter = source.Parameter,
            TimeoutMs = source.TimeoutMs,
            NextStepId = CompleteStepId,
            FailureStepId = source.Action == SequenceStepAction.WaitVisionResult ? CompleteStepId : null
        });
        steps.Add(new SequenceStepDefinition
        {
            Id = CompleteStepId,
            Name = "Preview complete",
            Action = SequenceStepAction.Complete
        });

        var definition = new SequenceDefinition
        {
            Id = PreviewSequenceId,
            Name = "Connection step preview",
            Steps = steps
        };
        var targets = new SequenceCompilationTargets(
            runtime.Channels.ToDictionary(channel => channel.Id, channel => channel.Kind, StringComparer.Ordinal),
            runtime.Axes.Select(axis => axis.Id),
            runtime.Cameras.Select(camera => camera.Id));
        return new SequenceCompiler().Compile(definition, targets);
    }

    /// <summary>A trial can issue a prior command only when all incoming authored paths agree on its target.</summary>
    internal static double? FindAxisWaitTarget(CompiledSequence sequence, string waitId, string axisId) =>
        FindPredecessorValue<MoveAxisStep, double>(sequence, waitId, step => step.AxisId == axisId, step => step.TargetPosition)
            is [var target] ? target : null;

    internal static string? FindInspectionCaptureRecipe(CompiledSequence sequence, string stepId, string cameraId) =>
        FindPredecessorValue<TriggerCameraStep, string>(sequence, stepId, step => step.CameraId == cameraId, step => step.RecipeId)
            is [var recipe] ? recipe : null;

    private static TValue[] FindPredecessorValue<TStep, TValue>(
        CompiledSequence sequence,
        string stepId,
        Predicate<TStep> matches,
        Func<TStep, TValue> select) where TStep : CompiledSequenceStep
    {
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(sequence.EntryStepId);
        while (pending.TryPop(out var id))
        {
            if (!reachable.Add(id) || !sequence.TryGetStep(id, out var step)) continue;
            foreach (var next in Successors(step))
                if (next is not null) pending.Push(next);
        }
        if (!reachable.Contains(stepId)) return [];

        var incoming = sequence.Steps.Where(step => reachable.Contains(step.Id))
            .SelectMany(step => Successors(step).Where(next => next is not null).Distinct().Select(next => (Next: next!, Step: step)))
            .ToLookup(edge => edge.Next, edge => edge.Step, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<TValue>();
        pending.Push(stepId);
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id)) continue;
            if (id == sequence.EntryStepId) return [];
            foreach (var previous in incoming[id])
            {
                if (previous is TStep matched && matches(matched))
                {
                    if (matched.ErrorStepId == id) return [];
                    targets.Add(select(matched));
                }
                else pending.Push(previous.Id);
            }
        }
        return targets.ToArray();
    }

    private static IEnumerable<string?> Successors(CompiledSequenceStep step)
    {
        yield return step.NextStepId;
        yield return step.ErrorStepId;
        yield return step switch
        {
            WaitVisionResultStep verdict => verdict.FailureStepId,
            BranchInspectionStep branch => branch.FailureStepId,
            IfSignalStep condition => condition.FailureStepId,
            LoopStep loop => loop.LoopToStepId,
            _ => null
        };
    }

    private static bool RequiresVacuumPrerequisite(
        SequenceStepDefinition source,
        SimulationRuntimeConfiguration runtime,
        string componentId)
    {
        var cylinder = runtime.Layout?.Components
            .OfType<PneumaticCylinderRuntimeConfiguration>()
            .SingleOrDefault(candidate => string.Equals(candidate.Id, componentId, StringComparison.Ordinal));
        if (cylinder is null)
        {
            return false;
        }

        return source.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
            && string.Equals(source.TargetId, cylinder.ExtendCommandChannelId, StringComparison.Ordinal)
            && bool.TryParse(source.Parameter, out bool requested)
            && requested;
    }
}
