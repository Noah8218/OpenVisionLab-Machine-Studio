namespace OpenVisionLab.Machine.Core.History;

/// <summary>Both dependency edges observed in the same fixed-step snapshot.</summary>
public sealed record RunSignalWaitRecord(long Tick, double SecondsSinceRunStart,
    RunSignalWaitDependency First, RunSignalWaitDependency Second);

public sealed record RunSignalWaitDependency(string UnitId, string SequenceId, string WaitStepId, string SignalId,
    bool ObservedValue, bool ExpectedValue, string WriterSequenceId, string WriterStepId,
    double? RemainingSeconds, string? TimeoutStepId);
