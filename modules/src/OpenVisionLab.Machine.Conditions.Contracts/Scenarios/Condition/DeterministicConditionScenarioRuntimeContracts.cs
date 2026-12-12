using System.Globalization;

namespace OpenVisionLab.Machine.Simulation.Scenarios;

public sealed record DeterministicConditionSample(
    long TickIndex,
    string TargetId,
    DeterministicConditionState State,
    int HealthScore);

public sealed record DeterministicConditionTransition(
    long TickIndex,
    string TargetId,
    DeterministicConditionState From,
    DeterministicConditionState To,
    string Reason);

public sealed record DeterministicConditionScenarioSnapshot(
    bool IsConfigured,
    bool IsActive,
    string? ScenarioId,
    string? TargetId,
    int Seed,
    long DurationTicks,
    long ExecutedTicks,
    DeterministicConditionState InitialState,
    DeterministicConditionState State,
    int HealthScore,
    DeterministicConditionTransition? LastTransition)
{
    public static readonly DeterministicConditionScenarioSnapshot NotConfigured = new(
        false,
        false,
        null,
        null,
        0,
        0,
        0,
        DeterministicConditionState.Normal,
        DeterministicConditionState.Normal,
        100,
        null);
}

