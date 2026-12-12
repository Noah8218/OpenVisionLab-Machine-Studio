using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Scenarios;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class ExecutionConditionProvider : IExecutionConditionProvider, IExecutionConditionFactory
{
    public IExecutionConditionPort CreatePort(object options, TimeSpan fixedStep, ExecutionConditionPortContext context) =>
        new SimulationExecutionConditionRuntime((SimulationExecutionConditions)options, fixedStep, context.Hub, context.SignalSteps, context.Force,
            item => context.Record(item.TickIndex, item.SimulationTime, item.Phase, $"{item.Kind}: {item.RawValue} → {item.AppliedValue}", item),
            context.Layout, context.RobotMoveProduct, (kind, id, activate) => context.SetFault(kind, id, activate), context.HasAnalogFault, context.PublishPressure, context.DeliveredOutput);

    public ICameraExecutionConditionPort CreateCameraPort(IExecutionConditionPort port, object options, SimulationRuntimeConfiguration configuration) =>
        new CameraExecutionConditionsRuntime((SimulationExecutionConditionRuntime)port, (SimulationExecutionConditions)options, configuration);

    public ExecutionOptionDetails? DescribeOptions(object? options)
    {
        if (options is not SimulationExecutionConditions conditions) return null;
        return new(conditions.Conditions.Count > 0, CameraExecutionConditionTargets.RequestsLocalExternalResponder(conditions),
            conditions.Conditions.Any(rule => rule.Kind is SimulationExecutionConditionKind.CameraTriggerDelay or SimulationExecutionConditionKind.CameraTriggerOmission),
            conditions.Conditions.Any(rule => rule.Kind == SimulationExecutionConditionKind.ConveyorMaterialSlip),
            conditions.Conditions.Any(rule => rule.Kind == SimulationExecutionConditionKind.HandoffAcknowledgementOmission),
            conditions.Conditions.Where(rule => rule.Kind == SimulationExecutionConditionKind.ForcedDigitalInput).Select(rule => (rule.Id, rule.TargetId)).ToArray(),
            new(conditions.TestExpectation?.SequenceId, conditions.TestExpectation?.StepId,
                events => RunConditionRecordExtensions.Create(conditions, events?.Cast<SimulationExecutionConditionEvent>().ToArray())));
    }

    public bool CanUseLocalResponder(SimulationRuntimeConfiguration configuration, object options) =>
        CameraExecutionConditionTargets.CanUseLocalExternalResponder(configuration, (SimulationExecutionConditions)options);

    public IReadOnlyList<string> ValidateOptions(SimulationRuntimeConfiguration configuration, object options) =>
        SimulationExecutionConditionCatalog.Instance.Validate(configuration, (SimulationExecutionConditions)options);

    public IEnumerable<(string TargetId, IReadOnlySet<StepLocation> Steps)> GetConveyorSlipTargets(SimulationRuntimeConfiguration configuration) =>
        SimulationMaterialConditionTargets.GetTargets(configuration).Where(target => target.Kind == SimulationExecutionConditionKind.ConveyorMaterialSlip)
            .Select(target => (target.TargetId, (IReadOnlySet<StepLocation>)target.Steps.Select(step => new StepLocation(step.SequenceId, step.StepId)).ToHashSet()));

    public IEnumerable<(string TargetId, StepLocation Step, bool IsSeating)> GetRecordingTargets(SimulationRuntimeConfiguration configuration) =>
        SimulationExecutionConditionCatalog.Instance.GetTargets(configuration)
            .Where(target => target.Kind is not (SimulationExecutionConditionKind.ConveyorMaterialSlip
                or SimulationExecutionConditionKind.AnalogInputExcursion or SimulationExecutionConditionKind.AnalogInputDrift))
            .SelectMany(target => target.Steps.Select(step => (target.TargetId, new StepLocation(step.SequenceId, step.StepId),
                target.Kind == SimulationExecutionConditionKind.WorkpiecePlacement)));

    public object CaptureRunSettings(SimulationSnapshot snapshot) =>
        new { snapshot.TimeScale, ConditionScenario = snapshot.GetConditionScenario(), Faults = snapshot.GetFaults() };

    public (object Scenario, IEnumerable<object> Faults) GetSnapshotEvidence(SimulationSnapshot snapshot) =>
        (snapshot.GetConditionScenario(), snapshot.GetFaults());

    public bool ReadsInput(CompiledSequenceStep step, string signalId) => SimulationExecutionConditionCatalog.ReadsInput(step, signalId);

    public IFaultRuntimePort CreateFaultRuntime() => new SimulationFaultCommandHandler();

    public IConditionScenarioState CreateConditionScenarioState() => new SimulationConditionScenarioRuntime();

    public ConditionScenarioHandlers CreateConditionScenarioHandlers() => new(new SimulationConditionScenarioCommandHandler(),
        new SimulationConditionScenarioStopHandler(), new SimulationConditionScheduledFaultInjectionHandler(), new SimulationConditionScheduledFaultRecoveryHandler());
}
