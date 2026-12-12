using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Simulation.Snapshots;

public sealed record SignalWaitDependency(string UnitId, string SequenceId, string WaitStepId, string SignalId,
    bool Observed, bool Expected, string WriterSequenceId, string WriterStepId, TimeSpan? TimeRemaining, string? TimeoutStepId);

public sealed record MutualSignalWait(SignalWaitDependency First, SignalWaitDependency Second);
