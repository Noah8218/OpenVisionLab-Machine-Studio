using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Scenarios;

using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class SimulationConditionScheduledFaultRecoveryHandler : IScheduledFaultRecoveryPort
{
    public SimulationConditionScheduledFaultRecoveryOutcome Apply(
        SimulationConditionScheduledFaultRecoveryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var schedule = context.Schedule as OpenVisionLab.Machine.Simulation.Scenarios.DeterministicFaultRecoverySchedule;
        if (!context.State.ScheduledFaultActive || schedule is null)
        {
            return new();
        }

        var clear = new ClearSimulationFaultCommand(schedule.FaultKind, schedule.TargetId);
        var faultOutcome = context.FaultCommandHandler.Apply(
            clear,
            new SimulationFaultCommandContext(
                context.Axes,
                context.SignalHub,
                context.MachineLayout,
                context.CommandBoundaryTick,
                context.CommandBoundaryTime));
        var events = faultOutcome.Events?.Select(operationEvent =>
                new SimulationConditionScheduledFaultRecoveryEvent(
                    operationEvent.Category,
                    operationEvent.Code,
                    operationEvent.Message,
                    clear.CommandId))
            .ToList()
            ?? new List<SimulationConditionScheduledFaultRecoveryEvent>();
        if (!faultOutcome.Result.IsAccepted)
        {
            events.Add(new SimulationConditionScheduledFaultRecoveryEvent(
                "Condition",
                "ConditionFaultClearRejected",
                $"Scheduled {schedule.FaultKind} clear for '{schedule.TargetId}' was rejected: " +
                $"{faultOutcome.Result.ErrorCode}: {faultOutcome.Result.Detail}",
                context.CommandId ?? clear.CommandId));
            return new(Events: events);
        }

        var state = context.State with
        {
            ScheduledFaultActive = false,
            InterruptedAutomaticRun = false
        };
        if (!context.RestartSequence || schedule.RestartSequenceId is null)
        {
            return new(state, events);
        }

        var executor = context.SequenceExecutors[schedule.RestartSequenceId];
        if (executor.CaptureSnapshot().Status != SequenceExecutionStatus.Faulted)
        {
            return new(state, events);
        }

        executor.Reset();
        var start = executor.Start();
        if (!start.IsSuccess)
        {
            throw new InvalidOperationException(
                $"Prevalidated recovery sequence '{schedule.RestartSequenceId}' could not restart.");
        }

        state = state with
        {
            ActiveSequenceId = schedule.RestartSequenceId,
            ControlOwner = SimulationControlOwner.EmbeddedSequence
        };
        events.Add(new SimulationConditionScheduledFaultRecoveryEvent(
            "Sequence",
            "SequenceStarted",
            $"{schedule.RestartSequenceId} entered {start.CurrentStepId}; restarted by condition scenario recovery.",
            context.CommandId));
        if (context.State.InterruptedAutomaticRun)
        {
            state = state with
            {
                AutomaticRunActive = true,
                AutomaticRunWaitingForRepeat = false,
                AutomaticRunRemainingDelayTicks = 0
            };
            events.Add(new SimulationConditionScheduledFaultRecoveryEvent(
                "AutomaticRun",
                "AutomaticRunRecovered",
                $"Automatic sequence '{schedule.RestartSequenceId}' resumed after scheduled fault recovery.",
                context.CommandId));
        }

        return new(state, events);
    }
}
