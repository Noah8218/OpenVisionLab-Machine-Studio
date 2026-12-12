using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal static class CameraExecutionConditionTargets
{
    internal static bool RequestsLocalExternalResponder(SimulationExecutionConditions? conditions) =>
        conditions is not null && (conditions.UseLocalExternalResponder || conditions.Conditions.Any(item => item.Kind is
            SimulationExecutionConditionKind.ExternalInspectionResponseDelay or SimulationExecutionConditionKind.ExternalInspectionResponseOmission
            or SimulationExecutionConditionKind.ExternalInspectionResponseRejection or SimulationExecutionConditionKind.ExternalInspectionResponseDuplicate));

    public static bool CanUseLocalExternalResponder(SimulationRuntimeConfiguration configuration, SimulationExecutionConditions? conditions) =>
        RequestsLocalExternalResponder(conditions) && SupportsLocalExternalResponder(configuration);

    internal static IEnumerable<SimulationExecutionConditionTarget> GetTargets(SimulationRuntimeConfiguration configuration)
    {
        var authored = configuration.ExecutionConditionProject?.Layouts.FirstOrDefault(layout => layout.Id == configuration.Layout?.Id);
        bool supportsLocal = SupportsLocalExternalResponder(configuration);
        foreach (var camera in configuration.Cameras)
        {
            var entries = TriggerSteps(configuration, camera.Id).ToArray();
            if (entries.Length == 0) continue;
            var component = authored?.Components.FirstOrDefault(part => part.BehaviorBindingId == camera.Id);
            var unitId = component?.UnitId ?? entries.First().Sequence.UnitId;
            yield return Target(SimulationExecutionConditionKind.CameraTriggerOmission, entries);
            yield return Target(SimulationExecutionConditionKind.CameraTriggerDelay, entries);

            if (!supportsLocal || !LocalInspectionRoute.UsesExternalVerdict(camera)) continue;
            yield return Target(SimulationExecutionConditionKind.ExternalInspectionResponseDelay, entries);
            yield return Target(SimulationExecutionConditionKind.ExternalInspectionResponseOmission, entries);
            yield return Target(SimulationExecutionConditionKind.ExternalInspectionResponseRejection, entries);
            yield return Target(SimulationExecutionConditionKind.ExternalInspectionResponseDuplicate, entries);

            SimulationExecutionConditionTarget Target(SimulationExecutionConditionKind kind,
                (CompiledSequence Sequence, TriggerCameraStep Trigger)[] scoped)
            {
                var locations = scoped.Select(entry => new SimulationExecutionConditionStep(entry.Sequence.Id, entry.Trigger.Id)).ToArray();
                return new(kind, camera.Id, camera.Name, component?.Id, unitId, locations.Select(item => item.StepId).Distinct().ToArray())
                { Steps = locations };
            }
        }
    }

    private static bool SupportsLocalExternalResponder(SimulationRuntimeConfiguration configuration)
    {
        if (configuration.ExecutionConditionProject is null) return false;
        var participating = configuration.Cameras.Where(LocalInspectionRoute.UsesExternalVerdict)
            .Select(camera => (Camera: camera, Steps: TriggerSteps(configuration, camera.Id).ToArray())).Where(entry => entry.Steps.Length != 0).ToArray();
        return participating.Length != 0 && participating.All(entry => entry.Camera.NumericalInput is not null
            && entry.Camera.PixelInspection is null && entry.Steps.All(scope => LocalInspectionRoute.LocalWait(scope.Sequence, scope.Trigger) is not null));
    }

    private static IEnumerable<(CompiledSequence Sequence, TriggerCameraStep Trigger)> TriggerSteps(SimulationRuntimeConfiguration configuration, string cameraId) =>
        configuration.Sequences.SelectMany(sequence => sequence.Steps.OfType<TriggerCameraStep>()
            .Where(step => step.CameraId == cameraId).Select(step => (sequence, step)));
}
