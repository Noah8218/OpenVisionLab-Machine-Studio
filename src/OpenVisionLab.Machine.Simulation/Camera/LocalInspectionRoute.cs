using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Shared routing and run-entry requirements for recipes that use a local inspection responder.</summary>
internal static class LocalInspectionRoute
{
    internal static bool RequiresLocalExternalResponder(SimulationRuntimeConfiguration configuration) =>
        configuration.UnitMaterialFlow is { Enabled: true, IndependentFeed: true } material
        && UsesLocalNumericalTwoDLanes(configuration.Cameras, configuration.Sequences, material.UnitIds);

    internal static WaitVisionResultStep? LocalWait(CompiledSequence sequence, TriggerCameraStep trigger) =>
        trigger.NextStepId is { } id && sequence.TryGetStep(id, out var step)
        && step is WaitVisionResultStep wait && wait.CameraId == trigger.CameraId && wait.Timeout > TimeSpan.Zero ? wait : null;

    internal static bool UsesExternalVerdict(VirtualCameraConfiguration camera) => camera.Inspection is
        { Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D, Mode: not CameraInspectionResultMode.Record };

    internal static bool IsLocalNumericalTwoD(VirtualCameraConfiguration camera) => camera is
    {
        Inspection: { Provider: CameraInspectionProvider.External2D, Mode: CameraInspectionResultMode.Block },
        NumericalInput.InputKind: NumericalCameraInputKind.Image2D, PixelInspection: null
    };

    internal static bool UsesLocalNumericalTwoDLanes(IReadOnlyList<VirtualCameraConfiguration> cameras,
        IReadOnlyList<CompiledSequence> sequences, IReadOnlyCollection<string> unitIds)
    {
        var triggers = sequences.Where(sequence => sequence.UnitId is { } unitId && unitIds.Contains(unitId))
            .SelectMany(sequence => sequence.Steps.OfType<TriggerCameraStep>().Select(trigger => (Sequence: sequence, Trigger: trigger)))
            .ToLookup(entry => entry.Trigger.CameraId, StringComparer.Ordinal);
        var external = cameras.Where(camera => UsesExternalVerdict(camera) && triggers.Contains(camera.Id)).ToArray();
        return external.Length > 1 && external.All(camera => IsLocalNumericalTwoD(camera)
            && triggers[camera.Id].All(entry => LocalWait(entry.Sequence, entry.Trigger) is not null));
    }
}
