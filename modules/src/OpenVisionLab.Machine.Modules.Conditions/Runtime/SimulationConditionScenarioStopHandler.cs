using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Scenarios;

using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class SimulationConditionScenarioStopHandler : IConditionScenarioStopPort
{
    public bool Handles(SimulationCommand command) => command is StopConditionScenarioCommand;

    public SimulationConditionScenarioStopOutcome Apply(
        SimulationCommand command,
        SimulationConditionScenarioStopContext context)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);

        return command switch
        {
            StopConditionScenarioCommand => ApplyStop(command, context),
            _ => Reject(
                command,
                context,
                SimulationCommandErrorCode.UnsupportedCommand,
                $"Command '{command.GetType().Name}' is not supported.")
        };
    }

    private static SimulationConditionScenarioStopOutcome ApplyStop(
        SimulationCommand command,
        SimulationConditionScenarioStopContext context)
    {
        if (!context.ScenarioActive || context.Profile is not OpenVisionLab.Machine.Simulation.Scenarios.DeterministicConditionScenarioProfile profile)
        {
            return Reject(
                command,
                context,
                SimulationCommandErrorCode.ConditionScenarioNotActive,
                "No condition scenario is active.");
        }

        var recoveryOutcome = context.RecoveryHandler.Apply(
            context.RecoveryContext with
            {
                Schedule = profile.FaultRecovery,
                RestartSequence = false,
                CommandId = command.CommandId
            });
        var events = recoveryOutcome.Events?.Select(operationEvent =>
                new SimulationConditionScenarioStopEvent(
                    operationEvent.Category,
                    operationEvent.Code,
                    operationEvent.Message,
                    operationEvent.CommandId))
            .ToList()
            ?? new List<SimulationConditionScenarioStopEvent>();
        var recoveryState = recoveryOutcome.State ?? context.RecoveryContext.State;
        events.Add(new SimulationConditionScenarioStopEvent(
            "Condition",
            "ConditionScenarioStopped",
            $"Condition scenario '{profile.ScenarioId}' stopped after " +
            $"{context.ExecutedTicks} ticks.",
            command.CommandId));

        return new(
            SimulationCommandResult.Accepted(
                command,
                context.RecoveryContext.CommandBoundaryTick,
                context.RecoveryContext.CommandBoundaryTime,
                $"Condition scenario '{profile.ScenarioId}' stopped."),
            new SimulationConditionScenarioStopState(
                false,
                null,
                recoveryState),
            events);
    }

    private static SimulationConditionScenarioStopOutcome Reject(
        SimulationCommand command,
        SimulationConditionScenarioStopContext context,
        SimulationCommandErrorCode errorCode,
        string detail) =>
        new(
            SimulationCommandResult.Rejected(
                command,
                context.RecoveryContext.CommandBoundaryTick,
                context.RecoveryContext.CommandBoundaryTime,
                errorCode,
                detail));
}
