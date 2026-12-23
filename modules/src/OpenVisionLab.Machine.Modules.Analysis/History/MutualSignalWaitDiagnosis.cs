using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Simulation.Snapshots;
/// <summary>Uses a single fixed-step snapshot and the loaded sequence graph. Owns no runtime state or control actions.</summary>
internal static class MutualSignalWaitDiagnosis
{
    internal static IReadOnlyList<MutualSignalWait> Observe(SimulationSnapshot snapshot,
        IReadOnlyDictionary<string, CompiledSequence> sequences, Func<string, bool> hasOtherWriter)
    {
        if (snapshot.ControlOwner != SimulationControlOwner.EmbeddedSequence || snapshot.Recovery is not null) return [];

        var waits = new List<(SequenceExecutionSnapshot Execution, CompiledSequence Sequence, WaitSignalStep Step, DigitalSignalSnapshot Signal)>();
        foreach (var execution in snapshot.Sequences)
        {
            if (execution.Status != SequenceExecutionStatus.Running || execution.ElapsedInStep <= TimeSpan.Zero
                || execution.CurrentStepId is not { } stepId || execution.UnitId is null || execution.WaitingTriggerInputId is not null
                || (execution.ActiveSequenceId ?? execution.SequenceId) != execution.SequenceId
                || !sequences.TryGetValue(execution.SequenceId, out var sequence) || sequence.UnitId != execution.UnitId
                || !sequence.TryGetStep(stepId, out var step) || step is not WaitSignalStep { Condition: null, Signals: null } wait) continue;
            var signal = snapshot.Signals.FirstOrDefault(candidate => candidate.Id == wait.SignalId);
            if (signal is not { Kind: ChannelKind.DigitalOutput, OverrideValue: null } || signal.Value == wait.ExpectedValue
                || signal.NominalValue != signal.Value || hasOtherWriter(wait.SignalId)) continue;
            waits.Add((execution, sequence, wait, signal));
        }
        if (waits.Count < 2) return [];

        var writers = sequences.Values.SelectMany(sequence => sequence.Steps.OfType<SetSignalStep>().Select(step => (Sequence: sequence, Step: step)))
            .ToLookup(writer => writer.Step.SignalId, StringComparer.Ordinal);
        var dependencies = new Dictionary<string, SignalWaitDependency>(StringComparer.Ordinal);
        foreach (var (execution, sequence, wait, signal) in waits)
        {
            var candidates = writers[signal.Id];
            // The same sequence may reset its own output to the opposite value.
            if (candidates.Where(candidate => candidate.Step.Value == wait.ExpectedValue).Take(2).ToArray() is not [var writer]
                || candidates.Any(candidate => candidate.Sequence.Id != writer.Sequence.Id)
                || writer.Sequence.UnitId is not { } writerUnit || writerUnit == execution.UnitId) continue;
            var peerIndex = waits.FindIndex(peer => peer.Sequence.Id == writer.Sequence.Id && peer.Execution.UnitId == writerUnit);
            if (peerIndex < 0 || !HasSuccessPath(writer.Sequence, waits[peerIndex].Step, writer.Step.Id)) continue;
            TimeSpan? stepLimit = wait.Timeout > TimeSpan.Zero ? wait.Timeout - execution.ElapsedInStep : null;
            TimeSpan? watchdogLimit = execution.WatchdogTimeout > TimeSpan.Zero ? execution.WatchdogTimeout - execution.TotalElapsed : null;
            bool stepExpiresFirst = stepLimit is not null && (watchdogLimit is null || stepLimit <= watchdogLimit);
            TimeSpan? limit = stepExpiresFirst ? stepLimit : watchdogLimit;
            dependencies.Add(sequence.Id, new(execution.UnitId!, sequence.Id, wait.Id, signal.Id, signal.Value, wait.ExpectedValue,
                writer.Sequence.Id, writer.Step.Id, limit, stepExpiresFirst ? wait.ErrorStepId : null));
        }

        var cycles = new List<MutualSignalWait>();
        foreach (var start in dependencies.Keys.ToArray())
        {
            if (!dependencies.ContainsKey(start)) continue;
            var path = new List<SignalWaitDependency>();
            string current = start;
            while (dependencies.Remove(current, out var edge))
            {
                path.Add(edge);
                current = edge.WriterSequenceId;
            }
            // A chain may enter a cycle without being part of it.
            int first = path.FindIndex(edge => edge.SequenceId == current);
            if (first < 0) continue;
            var cycle = path.GetRange(first, path.Count - first);
            if (cycle.Count < 2 || cycle.DistinctBy(edge => edge.UnitId).Count() != cycle.Count) continue;
            cycles.Add(new(cycle[0], cycle[1]) { Additional = cycle.Count > 2 ? cycle.Skip(2).ToArray() : null });
        }
        return cycles.AsReadOnly();
    }

    private static bool HasSuccessPath(CompiledSequence sequence, WaitSignalStep wait, string writerId)
    {
        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { wait.Id };
        Add(wait.NextStepId);
        while (pending.TryDequeue(out string? id))
        {
            if (!seen.Add(id) || !sequence.TryGetStep(id, out var step)) continue;
            if (id == writerId) return true;
            Add(step.NextStepId);
            Add(step switch
            {
                IfSignalStep branch => branch.FailureStepId,
                BranchInspectionStep branch => branch.FailureStepId,
                OpenVisionLab.Machine.Sequence.Extensions.ExtensionSequenceStep extension => extension.BranchStepId,
                WaitVisionResultStep branch => branch.FailureStepId,
                LoopStep loop => loop.LoopToStepId,
                _ => null
            });
            Add(step.ErrorStepId);
        }
        return false;

        void Add(string? id)
        {
            if (id is not null) pending.Enqueue(id);
        }
    }
}
