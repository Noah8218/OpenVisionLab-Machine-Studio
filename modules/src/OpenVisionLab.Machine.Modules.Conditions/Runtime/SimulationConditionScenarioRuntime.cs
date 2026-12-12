using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Scenarios;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

/// <summary>
/// Owns the mutable condition-scenario state that connects scenario commands,
/// deterministic progress, snapshots, and runtime reset behavior.
/// </summary>
internal sealed class SimulationConditionScenarioRuntime : IConditionScenarioState
{
    private readonly SimulationConditionScenarioProgressHandler _progressHandler = new();
    private DeterministicConditionScenarioProfile? _profile;
    private DeterministicConditionStateMachine? _stateMachine;
    private bool _isActive;
    private bool _scheduledFaultActive;
    private bool _scheduledFaultInterruptedAutomaticRun;
    private long _executedTicks;
    private DeterministicConditionTransition? _lastTransition;

    public DeterministicConditionScenarioProfile? Profile => _profile;
    object? IConditionScenarioState.Profile => _profile;
    public object? Schedule => _profile?.FaultRecovery;
    public long? ScheduledInjectionTick => _profile?.FaultRecovery?.InjectTick;
    public long? ScheduledRecoveryTick => _profile?.FaultRecovery is { } schedule ? schedule.InjectTick + schedule.HoldTicks : null;
    public string? ResetMessage => _profile is { } profile
        ? $"Condition scenario '{profile.ScenarioId}' reset to {profile.InitialState} and stopped." : null;

    public void AppendSnapshotExtensions(IDictionary<string, object> extensions) =>
        extensions.Add(OpenVisionLab.Machine.Simulation.Snapshots.ConditionsSnapshotExtensions.ScenarioKey, CreateSnapshot());
    public bool IsActive => _isActive;
    public bool ScheduledFaultActive => _scheduledFaultActive;
    public bool ScheduledFaultInterruptedAutomaticRun => _scheduledFaultInterruptedAutomaticRun;
    public long ExecutedTicks => _executedTicks;

    public void ApplyStartState(SimulationConditionScenarioStartState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _profile = (DeterministicConditionScenarioProfile)state.Profile;
        _stateMachine = (DeterministicConditionStateMachine)state.StateMachine;
        _isActive = state.IsActive;
        _scheduledFaultActive = false;
        _scheduledFaultInterruptedAutomaticRun = false;
        _executedTicks = 0;
        _lastTransition = null;
    }

    public void ApplyStopState(SimulationConditionScenarioStopState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _isActive = state.ScenarioActive;
        ApplyScheduledFaultRecoveryState(
            state.RecoveryState.ScheduledFaultActive,
            state.RecoveryState.InterruptedAutomaticRun);
        _lastTransition = (DeterministicConditionTransition?)state.LastTransition;
    }

    public void SetActive(bool isActive) => _isActive = isActive;

    public void ApplyScheduledFaultInjectionOutcome(
        SimulationConditionScheduledFaultInjectionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.ScheduledFaultActive is { } scheduledFaultActive)
        {
            _scheduledFaultActive = scheduledFaultActive;
        }
        if (outcome.ConditionScenarioActive is { } conditionScenarioActive)
        {
            _isActive = conditionScenarioActive;
        }
    }

    public void ApplyScheduledFaultRecoveryState(
        bool scheduledFaultActive,
        bool interruptedAutomaticRun)
    {
        _scheduledFaultActive = scheduledFaultActive;
        _scheduledFaultInterruptedAutomaticRun = interruptedAutomaticRun;
    }

    public void CaptureAutomaticRunInterruption(string? activeSequenceId)
    {
        var recovery = _profile?.FaultRecovery;
        _scheduledFaultInterruptedAutomaticRun =
            _scheduledFaultActive
            && recovery?.RestartSequenceId is not null
            && string.Equals(
                activeSequenceId,
                recovery.RestartSequenceId,
                StringComparison.Ordinal);
    }

    public void SetAutomaticRunInterruption(bool interruptedAutomaticRun) =>
        _scheduledFaultInterruptedAutomaticRun = interruptedAutomaticRun;

    public IReadOnlyList<SimulationConditionScenarioProgressEvent> Advance()
    {
        if (_profile is null || _stateMachine is null)
        {
            return Array.Empty<SimulationConditionScenarioProgressEvent>();
        }

        var outcome = _progressHandler.Apply(
            new SimulationConditionScenarioProgressContext(
                _profile,
                _stateMachine,
                _isActive,
                _executedTicks));
        _executedTicks = outcome.State.ExecutedTicks;
        _lastTransition = outcome.State.LastTransition;
        _isActive = outcome.State.IsActive;
        return outcome.Events ?? Array.Empty<SimulationConditionScenarioProgressEvent>();
    }

    public DeterministicConditionScenarioSnapshot CreateSnapshot()
    {
        if (_profile is null || _stateMachine is null)
        {
            return DeterministicConditionScenarioSnapshot.NotConfigured;
        }

        return new DeterministicConditionScenarioSnapshot(
            true,
            _isActive,
            _profile.ScenarioId,
            _profile.TargetId,
            _profile.Seed,
            _profile.DurationTicks,
            _executedTicks,
            _profile.InitialState,
            _stateMachine.State,
            _stateMachine.HealthScore,
            _lastTransition);
    }

    public void Reset()
    {
        _isActive = false;
        _scheduledFaultActive = false;
        _scheduledFaultInterruptedAutomaticRun = false;
        _executedTicks = 0;
        _lastTransition = null;
        _stateMachine = _profile is null
            ? null
            : new DeterministicConditionStateMachine(_profile);
    }

    public void Clear()
    {
        _profile = null;
        _stateMachine = null;
        _isActive = false;
        _scheduledFaultActive = false;
        _scheduledFaultInterruptedAutomaticRun = false;
        _executedTicks = 0;
        _lastTransition = null;
    }
}
