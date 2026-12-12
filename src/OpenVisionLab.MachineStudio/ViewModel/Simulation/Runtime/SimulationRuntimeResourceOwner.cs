using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.MachineStudio.ViewModel.Simulation;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns the concrete resources that share the Machine Studio runtime lifetime.
/// The SimulationSessionCoordinator owns shutdown ordering and diagnostics.
/// </summary>
internal sealed class SimulationRuntimeResourceOwner
{
    private readonly object _gate = new();
    private readonly ISimulationEngine _engine;
    private readonly SimulationRuntimeLoop _runtimeLoop;
    private readonly SimulationWorkspaceViewModel _workspace;
    private readonly IRunEvidence? _runEvidence;
    private readonly StudioSessionParticipants _participants;
    private bool _disposed;

    internal SimulationRuntimeResourceOwner(
        ISimulationEngine engine,
        SimulationRuntimeLoop runtimeLoop,
        SimulationWorkspaceViewModel workspace,
        IRunEvidence? runEvidence = null,
        StudioSessionParticipants? participants = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _runtimeLoop = runtimeLoop ?? throw new ArgumentNullException(nameof(runtimeLoop));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _runEvidence = runEvidence;
        _participants = participants ?? StudioSessionParticipants.Empty;
    }

    internal bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _disposed;
            }
        }
    }

    internal Task? ScenarioBatchTask => _runEvidence?.BatchTask;

    internal Task? ParticipantTask => _participants.CurrentTask;

    internal void RequestCancellation()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _runtimeLoop.Cancel();
            _runEvidence?.CancelBatch();
            _participants.Cancel();
        }
    }

    internal bool TryDisposeIfSafe()
    {
        lock (_gate)
        {
            if (_disposed || !CanDisposeResources())
            {
                return false;
            }

            _disposed = true;
            _engine.Dispose();
            _workspace.Dispose();
            _runtimeLoop.Dispose();
            _participants.Dispose();
            _runEvidence?.Dispose();
            return true;
        }
    }

    private bool CanDisposeResources() =>
        _engine.Termination.IsCompleted
        && _runtimeLoop.IsCompleted
        && (_runEvidence?.BatchTask is not { IsCompleted: false })
        && (_participants.CurrentTask is not { IsCompleted: false });
}
