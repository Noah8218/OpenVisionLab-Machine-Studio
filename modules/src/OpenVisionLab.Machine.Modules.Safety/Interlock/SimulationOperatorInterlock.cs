using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Modules.Safety.Interlock;

internal sealed record OperatorInterlockSnapshot(IReadOnlyList<string> RecoverySignalIds) : ISimulationRecovery
{
    internal const string Key = "openvisionlab.safety.interlock";
}

/// <summary>Run-scoped virtual operator guard. The engine checks it before advancing physical simulation.</summary>
internal sealed class SimulationOperatorInterlock
{
    private OperatorInputCondition[] _guards = [];
    private bool[] _previousReset = [];
    private OperatorInterlockSnapshot? _latchedSnapshot;
    public bool IsLatched { get; private set; }
    public bool IsArmed => _guards.Length != 0;

    internal void Arm(string rootId, IReadOnlyDictionary<string, CompiledSequence> catalog, Func<string, SequenceSignalReadResult> read)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(rootId);
        if (catalog.TryGetValue(rootId, out var root) && root.UnitId is not null)
            foreach (var sequence in catalog.Values)
                if (sequence.UnitId is not null) pending.Enqueue(sequence.Id);
        var guards = new List<OperatorInputCondition>();
        while (pending.TryDequeue(out var id))
        {
            if (!visited.Add(id) || !catalog.TryGetValue(id, out var sequence)) continue;
            foreach (var step in sequence.Steps)
            {
                if (step is WaitSignalStep { Condition: OperatorInputCondition { InterlockSignalId: not null } guard }) guards.Add(guard);
                if (step is CallSubsequenceStep call) pending.Enqueue(call.SequenceId);
            }
        }
        _guards = guards.ToArray();
        _latchedSnapshot = _guards.Length == 0 ? null
            : new OperatorInterlockSnapshot(Array.AsReadOnly(_guards.SelectMany(guard => new[] { guard.InterlockSignalId!, guard.ResetSignalId! })
                .Distinct(StringComparer.Ordinal).ToArray()));
        _previousReset = new bool[_guards.Length];
        for (int i = 0; i < _guards.Length; i++) _previousReset[i] = IsOn(read(_guards[i].ResetSignalId!));
    }

    internal string? Check(Func<string, SequenceSignalReadResult> read)
    {
        if (IsLatched) return null;
        foreach (var guard in _guards)
        {
            if (IsOn(read(guard.InterlockSignalId!))) continue;
            IsLatched = true;
            for (int i = 0; i < _guards.Length; i++) _previousReset[i] = IsOn(read(_guards[i].ResetSignalId!));
            return guard.InterlockSignalId;
        }
        return null;
    }

    internal bool CanReset(Func<string, SequenceSignalReadResult> read)
    {
        foreach (var guard in _guards)
            if (!IsOn(read(guard.InterlockSignalId!))) return false;
        return true;
    }

    internal bool ObserveReset(Func<string, SequenceSignalReadResult> read)
    {
        if (!IsLatched) return false;
        bool rising = false;
        for (int i = 0; i < _guards.Length; i++)
        {
            bool on = IsOn(read(_guards[i].ResetSignalId!));
            rising |= on && !_previousReset[i];
            _previousReset[i] = on;
        }
        return rising && CanReset(read);
    }

    internal void Reset()
    {
        _guards = [];
        _previousReset = [];
        IsLatched = false;
        _latchedSnapshot = null;
    }

    internal OperatorInterlockSnapshot? CaptureSnapshot() => IsLatched ? _latchedSnapshot : null;

    private static bool IsOn(SequenceSignalReadResult result) => result.IsSuccess && result.Value;
}
