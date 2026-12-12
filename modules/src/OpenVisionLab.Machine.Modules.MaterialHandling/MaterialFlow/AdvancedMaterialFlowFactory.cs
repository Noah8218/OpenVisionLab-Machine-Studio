using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Modules.MaterialHandling.MaterialFlow;

internal sealed class AdvancedMaterialFlowFactory : IMaterialFlowRuntimeProvider, IAdvancedMaterialFlowFactory
{
    public UnitMaterialFlowRuntime Create(UnitMaterialFlowConfiguration configuration) => new AdvancedMaterialFlowRuntime(configuration);

    public int? MinFeedForEachCamera(NgSampleRule rule, int cameraCount) => NgSamplePlan.MinFeedForEachCamera(rule, cameraCount);

    public (double X, double Y) GetBufferCellOffset(MaterialSlotDefinition definition, int index, double rotationDegrees) =>
        definition.BufferCellOffset(index, rotationDegrees);

    public bool ValidateIndependentFeed(MachineProjectDocument project, string? layoutId,
        IReadOnlyList<VirtualCameraConfiguration> cameras, IReadOnlyList<CompiledSequence> sequences,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        const string marker = MaterialFlowRuntimeProviders.IndependentFeedKey;
        var marked = project.Devices.Where(device => device.Properties?.ContainsKey(marker) == true).ToArray();
        var sampleMarkers = project.Devices.Where(device => device.Properties?.ContainsKey(MaterialFlowRuntimeProviders.SampleOrderKey) == true).ToArray();
        if (sampleMarkers.Length != 0 && (marked.Length == 0 || sampleMarkers.Length != marked.Length
            || sampleMarkers.Any(device => !marked.Contains(device) || device.Properties[MaterialFlowRuntimeProviders.SampleOrderKey] != MaterialFlowRuntimeProviders.WholeRunOrdinal)))
            return Reject(MaterialFlowRuntimeProviders.SampleOrderKey, "Whole-run sampling requires the same explicit sample-order marker on every independent conveyor.");
        if (marked.Length == 0) return false;

        var active = project.Layouts.FirstOrDefault(layout => layout.Id == layoutId);
        var units = project.Stations.SelectMany(station => station.Units).Select(unit => unit.Id).ToArray();
        if (!project.MaterialFlow.Enabled || project.MaterialFlow.TotalFeedCount is null
            || units.Length < 2 || units.Length > int.MaxValue / 100
            || units.Distinct(StringComparer.Ordinal).Count() != units.Length
            || project.Sequences.Select(sequence => sequence.Id).Distinct(StringComparer.Ordinal).Count() != units.Length
            || project.Sequences.Count != units.Length || active is null
            || marked.Length != units.Length || marked.Any(device => device.Conveyor is null || device.Properties[marker] != "true"))
            return Reject(marker, "Independent feed requires enabled, finite supply and one explicitly marked conveyor per distinct owned lane.");

        var automatic = project.Sequences.FirstOrDefault(sequence => sequence.Id == project.Simulation.AutomaticRun?.SequenceId);
        var externalTwoD = units.Length == 2 && cameras.Count == 1 && cameras[0] is
        {
            Inspection: { Provider: CameraInspectionProvider.External2D, Mode: CameraInspectionResultMode.Block },
            NumericalInput.InputKind: NumericalCameraInputKind.Image2D
        } candidate && automatic is not null
            && automatic.Steps.Count(step => step.Action == SequenceStepAction.TriggerCamera) == 1
            && automatic.Steps.Any(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == candidate.Id)
            ? candidate.Id : null;

        var externalHeightRoutes = OwnedHeightInspectionRoute.Resolve(project);
        bool localTwoDLanes = LocalInspectionRoute.UsesLocalNumericalTwoDLanes(cameras, sequences, units);
        var linkedConveyors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            var owned = project.Sequences.Where(sequence => sequence.UnitId == unit).ToArray();
            var conveyors = active.Components.Where(part => part.UnitId == unit && part.Kind == LayoutComponentKind.Conveyor).ToArray();
            if (owned.Length != 1 || conveyors.Length != 1 || conveyors[0].BehaviorBindingId is not { } conveyorDevice
                || !marked.Any(device => device.Id == conveyorDevice) || !linkedConveyors.Add(conveyorDevice))
                return Reject(unit, "Independent feed requires one owned sequence and a distinct marked conveyor per unit.");

            var positions = active.Components.Where(part => part.UnitId == unit &&
                part.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition).ToArray();
            var exits = positions.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToArray();
            if (positions.Count(part => part.Kind == LayoutComponentKind.FeedPosition) != 1 || exits.Length == 0
                || positions.Any(part => part.MaterialConveyorId != conveyors[0].Id))
                return Reject(unit, "Independent feed requires one feed position and named exits on its own conveyor.");

            var steps = owned[0].Steps;
            var ejects = steps.Where(step => step.Action == SequenceStepAction.EjectUnitWorkpiece).ToArray();
            if (steps.Count(step => step.Action == SequenceStepAction.FeedUnitWorkpiece) != 1
                || steps.Any(step => step.Action is SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece
                    or SequenceStepAction.CallSubsequence or SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece)
                || ejects.Length == 0 || ejects.Any(step => !exits.Any(exit => exit.Id == step.TargetId)))
                return Reject(unit, "Independent feed requires one local feed and explicit local exits, with no transfers or subsequences.");

            var captures = steps.Where(step => step.Action == SequenceStepAction.TriggerCamera).Select(step => step.TargetId).ToHashSet(StringComparer.Ordinal);
            var inspections = steps.Where(step => step.Action is SequenceStepAction.WaitVisionResult or SequenceStepAction.CorrectPose).Select(step => step.TargetId).ToHashSet(StringComparer.Ordinal);
            if (!captures.SetEquals(inspections) || captures.Any(id =>
                active.Components.Count(part => part.Kind == LayoutComponentKind.Camera && part.UnitId == unit && part.BehaviorBindingId == id) != 1
                || active.Components.Any(part => part.Kind == LayoutComponentKind.Camera && part.UnitId != unit && part.BehaviorBindingId == id)
                || id != externalTwoD && !cameras.Any(camera => camera.Id == id
                    && (camera.Inspection?.Provider == CameraInspectionProvider.BuiltIn && camera.NumericalInput is not null
                        || localTwoDLanes && LocalInspectionRoute.IsLocalNumericalTwoD(camera)
                        || camera.Inspection?.Provider == CameraInspectionProvider.BuiltIn
                            && camera.ImageSet?.Items is { Count: > 0 } approved && approved.All(item => item.ApprovedHeightInspection is not null)
                        || (camera.Inspection?.Provider == CameraInspectionProvider.BuiltIn
                            || externalHeightRoutes.Any(route => route.UnitId == unit && route.CameraId == id))
                        && camera.ImageSet?.Items is { Count: > 0 } items && items.All(item => item.RegisteredHeight is not null)))))
                return Reject(unit, "Independent feed requires a supported inspection on each paired lane camera.");

            if (captures.Count == 0 && (exits.Length != 1 || exits[0].MaterialRoute != "COMMON"
                || ejects.Any(step => step.Parameter != "auto")))
                return Reject(unit, "An uninspected independent unit requires one explicit COMMON exit and automatic disposition.");
        }

        if (!project.Sequences.Any(sequence => sequence.Id == project.Simulation.AutomaticRun?.SequenceId && units.Contains(sequence.UnitId)))
            return Reject(marker, "The automatic root must be one of the independent unit sequences.");
        return true;

        bool Reject(string target, string reason)
        {
            errors.Add(new(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, target, reason));
            return false;
        }
    }

    public bool CanDeclareHandoffAcknowledgement(UnitMaterialFlowConfiguration? material,
        IReadOnlyList<CompiledSequence> sequences, UnitOperationStep sender)
    {
        if (material is not { Enabled: true, IndependentFeed: false } || sender.Action != SequenceStepAction.TransferUnitWorkpiece
            || sender.DestinationUnitId is not { } destination || destination == sender.UnitId || !material.UnitIds.Contains(destination))
            return false;

        bool supportedRoute = sender.MaterialPositionId is { } positionId
            ? material.Positions?.Any(position => position.Id == positionId && position.UnitId == sender.UnitId
                && position.Slots is { Kind: MaterialSlotKind.Buffer } slots && slots.ReceivingUnitId == destination) == true
            : sender.ConveyorId is { } conveyorId && material.ConveyorUnitIds.GetValueOrDefault(conveyorId) == sender.UnitId;

        return supportedRoute && sequences.SelectMany(sequence => sequence.Steps).OfType<UnitOperationStep>()
            .Any(receiver => receiver.Action == SequenceStepAction.ReceiveUnitWorkpiece && receiver.UnitId == destination
                && receiver.MaterialPositionId == sender.MaterialPositionId);
    }
}
