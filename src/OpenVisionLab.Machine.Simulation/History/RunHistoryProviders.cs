using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Analysis;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.History;

public static class RunHistoryProviders
{
    public static IRunHistoryProvider? Current { get; private set; }
    public static void Use(IRunHistoryProvider? provider) => Current = provider;
}

public interface IRunHistoryProvider
{
    ISimulationTimingTraceRecorder CreateTrace();
    IRunDetailRecorder Begin(RunRecordingContext context, SimulationRuntimeConfiguration? configuration,
        IReadOnlyDictionary<string, string?> sequenceUnitIds, SimulationSnapshot snapshot, SimulationSnapshot? previous, bool sequenceRunning);
    IReadOnlyList<MutualSignalWait> ObserveWaits(SimulationSnapshot snapshot,
        IReadOnlyDictionary<string, CompiledSequence> sequences, Func<string, bool> hasOtherWriter);
}

public interface ISimulationTimingTraceRecorder
{
    void Reset();
    void Observe(SimulationSnapshot snapshot);
    void RecordForce(long tickIndex, TimeSpan simulationTime, string channelId, bool value);
    SimulationTimingTrace ToTrace();
}

public interface IRunTimingRecorder
{
    void Step(CompiledSequenceStep step, string sequenceId, string? unitId, string? productBefore, string? productAfter,
        SequenceExecutionResult result, long tick, TimeSpan time);
    void Capture(string camera, string acquisition, string? unit, string sequence, string step, string? product, long tick, TimeSpan time);
    void Apply(string camera, string acquisition, string? product, string? request, long tick, TimeSpan time);
    void AcceptResponse(string camera, string acquisition, string? product, string request, long tick, TimeSpan time);
}

public interface IRunDetailRecorder
{
    IRunTimingRecorder? Timing { get; }
    void Observe(SimulationSnapshot snapshot, IReadOnlySet<string> sequenceIds);
    void RecordAlarmScene(string code, string message, long tick, TimeSpan time, SimulationSnapshot snapshot);
    void RecordCaptureScene(string code, VirtualCameraSnapshot camera, long tick, TimeSpan time, SimulationSnapshot snapshot);
    void RecordAnalogComparison(RunAnalogComparison comparison);
    void RecordConditionStep(SequenceExecutionSnapshot before, SequenceExecutionResult result, string? productBefore,
        string? productAfter, TimeSpan time, TimeSpan fixedStep, bool stoppedOnFault, IReadOnlyList<ServoAxisComponent> axes,
        string? expectedSequenceId, string? expectedStepId);
    MachineRunRecord Finish(MachineRunRecord record, SimulationSnapshot? last);
}
