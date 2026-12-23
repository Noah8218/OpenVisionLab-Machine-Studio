using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Simulation.Workpieces;

public enum MaterialHandlingFeature { Transfer, SlottedPosition, IndependentFeed, LinkedPusher, MultipleInlets, NgSampling, Equipment }

public sealed record MaterialHandlingRequirement(MaterialHandlingFeature Feature, string TargetId, string Detail);

/// <summary>Registration marker for the optional material processing engine.</summary>
public interface IMaterialFlowRuntimeProvider
{
}

internal interface IAdvancedMaterialFlowFactory
{
    UnitMaterialFlowRuntime Create(UnitMaterialFlowConfiguration configuration);
    bool ValidateIndependentFeed(MachineProjectDocument project, string? layoutId, IReadOnlyList<VirtualCameraConfiguration> cameras,
        IReadOnlyList<CompiledSequence> sequences, ICollection<MachineProjectRuntimeCompilationError> errors);
    bool CanDeclareHandoffAcknowledgement(UnitMaterialFlowConfiguration? material, IReadOnlyList<CompiledSequence> sequences, UnitOperationStep sender);
    int? MinFeedForEachCamera(NgSampleRule rule, int cameraCount);
    (double X, double Y) GetBufferCellOffset(MaterialSlotDefinition definition, int index, double rotationDegrees);
}

public static class MaterialFlowRuntimeProviders
{
    internal const string IndependentFeedKey = "materialIndependentFeed";
    internal const string SampleOrderKey = "materialIndependentFeedSampleOrder";
    internal const string WholeRunOrdinal = "wholeRunOrdinal";
    internal const string PusherExitKey = "materialPushExitId";

    private static IAdvancedMaterialFlowFactory? _factory;

    internal static IAdvancedMaterialFlowFactory? Factory => Volatile.Read(ref _factory);
    public static bool IsAvailable => Factory is not null;

    // The setting is per lane only for explicit independent feeds. Linked units share a supply.
    public static int FeedLaneCount(MachineProjectDocument project)
    {
        if (!project.MaterialFlow.Enabled || project.MaterialFlow.TotalFeedCount is null) return 1;
        int marked = project.Devices.Count(device => device.Conveyor is not null &&
            device.Properties?.TryGetValue(IndependentFeedKey, out var value) == true && value == "true");
        return marked > 1 && marked == project.Stations.Sum(station => station.Units.Count) ? marked : 1;
    }

    public static void Use(IMaterialFlowRuntimeProvider? provider) =>
        Volatile.Write(ref _factory, provider as IAdvancedMaterialFlowFactory);

    public static int? MinFeedForEachCamera(NgSampleRule rule, int cameraCount) =>
        Factory?.MinFeedForEachCamera(rule, cameraCount);

    public static (double X, double Y)? GetBufferCellOffset(MaterialSlotDefinition definition, int index, double rotationDegrees) =>
        Factory?.GetBufferCellOffset(definition, index, rotationDegrees);

    internal static UnitMaterialFlowRuntime Create(UnitMaterialFlowConfiguration configuration) =>
        Factory?.Create(configuration) ?? new UnitMaterialFlowRuntime(configuration);

    public static MaterialHandlingRequirement? GetRequirement(MachineProjectDocument project, string? activeLayoutId = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var layoutId = activeLayoutId ?? project.Simulation.ActiveLayoutId;
        var layout = project.Layouts.FirstOrDefault(item => item.Id == layoutId) ?? (project.Layouts.Count == 1 ? project.Layouts[0] : null);
        if (!DeviceRuntimes.HasEquipment)
        {
            var device = project.Devices.FirstOrDefault(device => device.Kind is DeviceKind.Robot or DeviceKind.IndexTable or DeviceKind.Inspection or DeviceKind.Sorter
                || device.Robot is not null || device.IndexTable is not null || device.InspectionSortRouter is not null || device.InspectionHandoff is not null);
            var part = layout?.Components.FirstOrDefault(part => part.Kind is LayoutComponentKind.Robot or LayoutComponentKind.RotaryStage);
            if ((device?.Id ?? part?.Id ?? project.Simulation.PickPlaceWorkpiece?.Id) is { } target)
                return Required(MaterialHandlingFeature.Equipment, target);
        }
        if (IsAvailable) return null;
        var positions = (layout?.Components ?? []).Where(item => item.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition).ToArray();
        var steps = project.Sequences.OfType<SequenceDefinition>().SelectMany(sequence =>
            sequence.Steps.OfType<SequenceStepDefinition>().Select(step => (sequence.UnitId, Step: step))).ToArray();
        var transfer = steps.FirstOrDefault(item => item.Step.Action is SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece
            || item.Step.WaitForHandoffAcknowledgement);
        if (transfer.Step is { } transferStep) return Required(MaterialHandlingFeature.Transfer, transferStep.Id);

        foreach (var (unitId, step) in steps)
        {
            if (positions.Any(item => item.MaterialSlots is not null && (item.Id == step.MaterialPositionId
                || item.UnitId == unitId && step.Action == SequenceStepAction.FeedUnitWorkpiece
                    && project.MaterialFlow.Enabled && item.Kind == LayoutComponentKind.FeedPosition
                    && (step.TargetId == item.Id || step.TargetId == unitId && item.MaterialSlots.Kind is not MaterialSlotKind.Buffer)
                || item.UnitId == unitId && step.Action == SequenceStepAction.EjectUnitWorkpiece
                    && item.Kind == LayoutComponentKind.ExitPosition && (step.TargetId == item.Id || step.TargetId == unitId))))
                return Required(MaterialHandlingFeature.SlottedPosition, step.Id);

            if (project.MaterialFlow.Enabled && step.Action == SequenceStepAction.FeedUnitWorkpiece
                && positions.Any(item => item.Kind == LayoutComponentKind.FeedPosition && item.UnitId == unitId && item.Id == step.TargetId)
                && positions.Count(item => item.Kind == LayoutComponentKind.FeedPosition && item.UnitId == unitId) > 1)
                return Required(MaterialHandlingFeature.MultipleInlets, step.Id);
        }

        var parallel = layout?.Components.FirstOrDefault(part => part.BehaviorBindingId is { } id && project.Devices.Any(device => device.Id == id
            && (device.Properties?.ContainsKey(IndependentFeedKey) == true || device.Properties?.ContainsKey(SampleOrderKey) == true)));
        if (parallel is not null) return Required(MaterialHandlingFeature.IndependentFeed, parallel.Id);

        var pusher = layout?.Components.FirstOrDefault(part => part.BehaviorBindingId is { } id && project.Devices.Any(device => device.Id == id
            && device.Properties?.ContainsKey(PusherExitKey) == true) && steps.Any(item =>
                item.UnitId == part.UnitId && item.Step.Action == SequenceStepAction.EjectUnitWorkpiece));
        if (pusher is not null) return Required(MaterialHandlingFeature.LinkedPusher, pusher.Id);

        return project.MaterialFlow.Enabled && HasSamplePlan(project.MaterialFlow.NgSampleRule)
            ? Required(MaterialHandlingFeature.NgSampling, "materialFlow") : null;
    }

    internal static MaterialHandlingRequirement? GetRequirement(SimulationRuntimeConfiguration configuration)
    {
        if (configuration.MaterialHandlingRequirement is { } declared) return declared;
        if (!DeviceRuntimes.HasEquipment)
        {
            var layout = configuration.Layout;
            if (configuration.PickPlaceWorkpiece is not null || layout is not null && (layout.Robots.Count != 0 || layout.IndexTables.Count != 0
                || layout.InspectionSortRouters.Count != 0 || layout.InspectionHandoffs.Count != 0 || layout.Components.OfType<RotaryStageRuntimeConfiguration>().Any()))
                return Required(MaterialHandlingFeature.Equipment, configuration.PickPlaceWorkpiece?.Id ?? layout!.Id);
        }
        if (IsAvailable) return null;
        var program = configuration.Sequences.SelectMany(sequence => sequence.Steps).ToArray();
        var operations = program.OfType<UnitOperationStep>().ToArray();
        var transfer = operations.FirstOrDefault(item => item.Action is SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece
            || item.WaitForHandoffAcknowledgement);
        if (transfer is not null) return Required(MaterialHandlingFeature.Transfer, transfer.Id);

        if (configuration.UnitMaterialFlow is not { } material) return null;
        var positions = material.Positions ?? [];
        foreach (var move in program.OfType<MoveAxisStep>())
            if (move.MaterialPositionId is not null)
                return Required(MaterialHandlingFeature.SlottedPosition, move.Id);
        foreach (var step in operations)
        {
            if (positions.Any(item => item.Slots is not null && (item.Id == step.MaterialPositionId && step.MaterialPositionId is not null
                || item.UnitId == step.UnitId && step.Action == SequenceStepAction.FeedUnitWorkpiece
                    && material.Enabled && !item.IsExit
                    && (step.FeedPositionId == item.Id || step.FeedPositionId is null && item.Slots.Kind is not MaterialSlotKind.Buffer)
                || item.UnitId == step.UnitId && step.Action == SequenceStepAction.EjectUnitWorkpiece
                    && item.IsExit && (step.ExitId == item.Id || step.ExitId is null))))
                return Required(MaterialHandlingFeature.SlottedPosition, step.Id);

            if (material.Enabled && step.Action == SequenceStepAction.FeedUnitWorkpiece && step.FeedPositionId is not null
                && positions.Count(item => !item.IsExit && item.UnitId == step.UnitId) > 1)
                return Required(MaterialHandlingFeature.MultipleInlets, step.Id);
        }

        if (material.IndependentFeed || material.SampleByWholeRunOrdinal) return Required(MaterialHandlingFeature.IndependentFeed, "materialFlow");
        var pusher = material.Pushers?.FirstOrDefault(item => item.ContactExitId is not null
            && operations.Any(step => step.UnitId == item.UnitId && step.Action == SequenceStepAction.EjectUnitWorkpiece));
        if (pusher is not null) return Required(MaterialHandlingFeature.LinkedPusher, pusher.ContactExitId!);
        return material.Enabled && HasSamplePlan(material.NgSampleRule) ? Required(MaterialHandlingFeature.NgSampling, "materialFlow") : null;
    }

    private static bool HasSamplePlan(NgSampleRule? rule) => rule is not (null or NgSampleRule.None);

    private static MaterialHandlingRequirement Required(MaterialHandlingFeature feature, string targetId)
    {
        string name = feature switch
        {
            MaterialHandlingFeature.Equipment => "Robot or rotary equipment",
            MaterialHandlingFeature.Transfer => "Material transfer or receipt",
            MaterialHandlingFeature.SlottedPosition => "Slotted material position",
            MaterialHandlingFeature.IndependentFeed => "Independent material feed",
            MaterialHandlingFeature.LinkedPusher => "Linked material pusher",
            MaterialHandlingFeature.MultipleInlets => "Multiple material inlets",
            _ => "NG sampling"
        };
        return new(feature, targetId, $"{name} requires the Material Handling module ({targetId}).");
    }
}
