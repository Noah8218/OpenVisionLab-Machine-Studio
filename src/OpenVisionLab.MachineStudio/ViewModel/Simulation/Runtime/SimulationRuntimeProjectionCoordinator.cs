using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.ViewModel.Simulation;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns the mutable presentation side of the simulation snapshot boundary.
/// Pure projection remains in <see cref="SimulationRuntimeSnapshotProjection"/>;
/// this coordinator applies that projection to the child ViewModels and keeps
/// the current projection available to the shell.
/// </summary>
internal sealed class SimulationRuntimeProjectionCoordinator
{
    private readonly Action<SimulationSnapshot> _applyParticipantSnapshot;
    private readonly SimulationWorkspaceViewModel _simulationWorkspace;
    private readonly DigitalIoCommissioningViewModel _digitalIo;
    private readonly IFaultManager _faultManager;
    private readonly RuntimeDebuggerViewModel _runtimeDebugger;
    private readonly VisionExecutionEvidenceViewModel _visionExecutionEvidence;
    private readonly Action<bool> _setRunning;
    private readonly Action<SimulationSnapshot> _refreshManualProjection;
    private readonly Action _refreshCameraProjection;
    // A nested or concurrent refresh must not release another refresh’s edit guard.
    private int _projectionDepth;

    internal SimulationRuntimeProjectionCoordinator(
        Action<SimulationSnapshot> applyParticipantSnapshot,
        SimulationWorkspaceViewModel simulationWorkspace,
        DigitalIoCommissioningViewModel digitalIo,
        IFaultManager faultManager,
        RuntimeDebuggerViewModel runtimeDebugger,
        VisionExecutionEvidenceViewModel visionExecutionEvidence,
        Action<bool> setRunning,
        Action<SimulationSnapshot> refreshManualProjection,
        Action refreshCameraProjection)
    {
        _applyParticipantSnapshot = applyParticipantSnapshot
            ?? throw new ArgumentNullException(nameof(applyParticipantSnapshot));
        _simulationWorkspace = simulationWorkspace
            ?? throw new ArgumentNullException(nameof(simulationWorkspace));
        _digitalIo = digitalIo ?? throw new ArgumentNullException(nameof(digitalIo));
        _faultManager = faultManager ?? throw new ArgumentNullException(nameof(faultManager));
        _runtimeDebugger = runtimeDebugger
            ?? throw new ArgumentNullException(nameof(runtimeDebugger));
        _visionExecutionEvidence = visionExecutionEvidence
            ?? throw new ArgumentNullException(nameof(visionExecutionEvidence));
        _setRunning = setRunning ?? throw new ArgumentNullException(nameof(setRunning));
        _refreshManualProjection = refreshManualProjection
            ?? throw new ArgumentNullException(nameof(refreshManualProjection));
        _refreshCameraProjection = refreshCameraProjection
            ?? throw new ArgumentNullException(nameof(refreshCameraProjection));
    }

    internal SimulationRuntimeSnapshotProjection CurrentProjection { get; private set; } =
        SimulationRuntimeSnapshotProjection.Empty;

    internal bool IsApplyingProjection => Volatile.Read(ref _projectionDepth) > 0;

    internal void Apply(
        SimulationSnapshot snapshot,
        SimulationRuntimeProjectionSelection selection)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selection);

        var projection = SimulationRuntimeSnapshotProjection.Create(snapshot, selection);
        CurrentProjection = projection;
        _setRunning(projection.IsRunning);
        _applyParticipantSnapshot(snapshot);
        Interlocked.Increment(ref _projectionDepth);
        try
        {
            _simulationWorkspace.EnsureScenarioTarget(projection.ScenarioTargetIds);
            _simulationWorkspace.UpdateFinalEquipmentTargets(
                projection.FinalEquipmentTargetIds);
            if (MachineModules.Current.Get<IConditionsShellModule>() is { } conditions)
                _simulationWorkspace.EnsureScheduledFaultTarget(conditions.GetScheduledFaultTargets(snapshot, _simulationWorkspace).Select(target => target.Id).ToArray());
            _simulationWorkspace.EnsureRecoverySequence(projection.RecoverySequenceIds);
        }
        finally
        {
            Interlocked.Decrement(ref _projectionDepth);
        }

        _digitalIo.ApplySnapshot(snapshot);
        _faultManager.ApplySnapshot(snapshot);
        _refreshManualProjection(snapshot);
        _refreshCameraProjection();
        _runtimeDebugger.ApplySnapshot(snapshot);
        if (_visionExecutionEvidence.IsCapturing)
        {
            _visionExecutionEvidence.TryComplete(snapshot);
        }
    }

    internal void UpdateSelectedAxis(
        SimulationSnapshot snapshot,
        SimulationRuntimeProjectionSelection selection)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selection);

        CurrentProjection = CurrentProjection with
        {
            CurrentAxis = SimulationRuntimeSnapshotProjection.SelectAxis(snapshot, selection)
        };
    }
}
