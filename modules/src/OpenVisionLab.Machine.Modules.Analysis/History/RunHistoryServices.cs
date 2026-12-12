using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.Analysis.History;
using OpenVisionLab.Machine.Persistence.History;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Analysis;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Modules.Analysis;

internal sealed class RunHistoryProvider : IRunHistoryProvider
{
    public ISimulationTimingTraceRecorder CreateTrace() => new SimulationTimingTraceRecorder();

    public IRunDetailRecorder Begin(RunRecordingContext context, SimulationRuntimeConfiguration? configuration,
        IReadOnlyDictionary<string, string?> sequenceUnitIds, SimulationSnapshot snapshot, SimulationSnapshot? previous, bool sequenceRunning) =>
        new RunDetailRecorder(context, configuration, sequenceUnitIds, snapshot, previous, sequenceRunning);

    public IReadOnlyList<MutualSignalWait> ObserveWaits(SimulationSnapshot snapshot,
        IReadOnlyDictionary<string, CompiledSequence> sequences, Func<string, bool> hasOtherWriter) =>
        MutualSignalWaitDiagnosis.Observe(snapshot, sequences, hasOtherWriter);
}

internal sealed class RunPairReportService : IRunPairReportService
{
    public RunPairReport Create(MachineRunRecord comparedRun, RunCaptureRecord comparedCapture, MachineRunRecord selectedRun, RunCaptureRecord selectedCapture) =>
        RunPairReportFile.Create(comparedRun, comparedCapture, selectedRun, selectedCapture);

    public void Write(string path, RunPairReport report, CancellationToken cancellationToken = default) =>
        RunPairReportFile.Write(path, report, cancellationToken);

    public RunPairReport Read(string path, CancellationToken cancellationToken = default) =>
        RunPairReportFile.Read(path, cancellationToken);
}

internal sealed class RunRecordStoreFactory : IRunRecordStoreFactory
{
    public IRunRecordStore Open(string root) => new MachineRunRecordFileStore(root);
}
