using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.MultiAxis;

internal enum MultiAxisCommissioningExecutionOutcome
{
    Accepted,
    PauseRejected,
    ManualControlRejected,
    MoveRejected,
    Interrupted
}

internal sealed record MultiAxisCommissioningExecutionResult(
    MultiAxisCommissioningExecutionOutcome Outcome,
    SimulationCommandResult? RejectedCommand,
    bool PausedBeforeExecution)
{
    internal bool IsAccepted => Outcome == MultiAxisCommissioningExecutionOutcome.Accepted;
}

/// <summary>
/// Executes the ordered multi-axis commissioning transaction.
/// Recipe validation and command availability remain in the owning view models.
/// </summary>
internal sealed class MultiAxisCommissioningExecutionWorkflow : IDisposable
{
    private readonly Func<SimulationSnapshot> _currentSnapshot;
    private readonly Func<SimulationCommand, Task<SimulationCommandResult>> _enqueue;
    private readonly Func<SimulationCommand, string, Func<bool>?, Task<SimulationCommandResult>> _sendAxis;
    private long _executionVersion;
    private int _disposed;

    internal MultiAxisCommissioningExecutionWorkflow(
        Func<SimulationSnapshot> currentSnapshot,
        Func<SimulationCommand, Task<SimulationCommandResult>> enqueue,
        Func<SimulationCommand, string, Func<bool>?, Task<SimulationCommandResult>> sendAxis)
    {
        _currentSnapshot = currentSnapshot ?? throw new ArgumentNullException(nameof(currentSnapshot));
        _enqueue = enqueue ?? throw new ArgumentNullException(nameof(enqueue));
        _sendAxis = sendAxis ?? throw new ArgumentNullException(nameof(sendAxis));
    }

    internal long ExecutionVersion => Volatile.Read(ref _executionVersion);

    // PL-0110's transaction stays here. Invalidation fixes delayed replies without
    // another owner or gate; AsyncRelayCommand still prevents duplicate Run input.
    internal void InvalidatePendingExecution() => Interlocked.Increment(ref _executionVersion);

    internal Task<MultiAxisCommissioningExecutionResult> ExecuteAsync(IEnumerable<AxisMoveTarget> targets) =>
        ExecuteAsync(targets, () => true);

    internal async Task<MultiAxisCommissioningExecutionResult> ExecuteAsync(
        IEnumerable<AxisMoveTarget> targets,
        Func<bool> isContextCurrent)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(isContextCurrent);
        var executionVersion = ExecutionVersion;
        var runtime = _currentSnapshot();
        var expectedRuntime = new SimulationRuntimeIdentity(runtime.ProjectId, runtime.RuntimeGeneration);
        var pausedBeforeExecution = false;

        bool IsCurrent()
        {
            if (Volatile.Read(ref _disposed) != 0 || ExecutionVersion != executionVersion || !isContextCurrent())
            {
                return false;
            }
            var current = _currentSnapshot();
            return current.RuntimeGeneration == runtime.RuntimeGeneration
                && string.Equals(current.ProjectId, runtime.ProjectId, StringComparison.Ordinal);
        }

        MultiAxisCommissioningExecutionResult Interrupted() =>
            new(MultiAxisCommissioningExecutionOutcome.Interrupted, null, pausedBeforeExecution);

        if (!IsCurrent())
        {
            return Interrupted();
        }

        var moveTargets = targets.ToArray();
        try
        {
            if (runtime.RunMode != SimulationRunMode.Paused)
            {
                var pauseResult = await _enqueue(new PauseCommand { ExpectedRuntime = expectedRuntime });
                pausedBeforeExecution = pauseResult.IsAccepted;
                if (!IsCurrent())
                {
                    return Interrupted();
                }
                if (!pauseResult.IsAccepted)
                {
                    return new(MultiAxisCommissioningExecutionOutcome.PauseRejected, pauseResult, false);
                }
            }

            var manualControlResult = await _sendAxis(
                new StartManualControlCommand { ExpectedRuntime = expectedRuntime }, "Axis.ActionStartManual", IsCurrent);
            if (!IsCurrent())
            {
                return Interrupted();
            }
            if (!manualControlResult.IsAccepted)
            {
                return new(MultiAxisCommissioningExecutionOutcome.ManualControlRejected, manualControlResult, pausedBeforeExecution);
            }

            var moveResult = await _sendAxis(
                new MoveAxesAbsoluteCommand(moveTargets) { ExpectedRuntime = expectedRuntime }, "Axis.ActionRunRecipe", IsCurrent);
            if (!IsCurrent())
            {
                return Interrupted();
            }
            return moveResult.IsAccepted
                ? new(MultiAxisCommissioningExecutionOutcome.Accepted, null, pausedBeforeExecution)
                : new(MultiAxisCommissioningExecutionOutcome.MoveRejected, moveResult, pausedBeforeExecution);
        }
        catch (Exception) when (!IsCurrent())
        {
            // A late engine failure belongs to the interrupted request. Current
            // failures still propagate through the existing command error path.
            return Interrupted();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            InvalidatePendingExecution();
        }
    }
}
