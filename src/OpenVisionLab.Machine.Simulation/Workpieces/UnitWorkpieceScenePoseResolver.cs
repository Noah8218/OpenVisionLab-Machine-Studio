using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Workpieces;

/// <summary>Projects unit-slot products onto the existing schematic layout without changing material flow.</summary>
public static class UnitWorkpieceScenePoseResolver
{
    public static IReadOnlyList<(LayoutComponentDefinition? Definition, LayoutComponentSnapshot Pose, double BaseElevation, double VerticalHeight)> CreateGeometry(
        IEnumerable<LayoutComponentDefinition> components, IReadOnlyList<LayoutComponentSnapshot> runtimeComponents)
    {
        var runtimeById = runtimeComponents.ToDictionary(component => component.Id, StringComparer.Ordinal);
        return components.Select(component =>
        {
            var pose = runtimeById.GetValueOrDefault(component.Id) ?? new LayoutComponentSnapshot(component.Id, component.Name, component.Kind,
                component.Transform.X, component.Transform.Y, component.Transform.RotationDegrees, component.Size.Width, component.Size.Height, null, null);
            var envelope = component.VerticalEnvelope;
            bool explicitEnvelope = envelope is not null && double.IsFinite(envelope.BaseElevation) && double.IsFinite(envelope.Height) && envelope.Height > 0;
            return ((LayoutComponentDefinition?)component, pose, explicitEnvelope ? envelope!.BaseElevation : 0,
                explicitEnvelope ? envelope!.Height : LayoutVerticalEnvelope.GetSchematicHeight(pose.Width, pose.Height));
        }).ToArray();
    }

    public static IEnumerable<LayoutComponentDefinition> CreateReferenceFrames(IEnumerable<MachineUnitDefinition> units,
        IReadOnlyList<(LayoutComponentDefinition? Definition, LayoutComponentSnapshot Pose, double BaseElevation, double VerticalHeight)> authoredGeometry) =>
        units.Where(unit => !authoredGeometry.Any(part => part.Definition?.UnitId == unit.Id && part.Pose.Kind == LayoutComponentKind.MachineFrame))
            .Select((unit, index) =>
            {
                var conveyor = authoredGeometry.FirstOrDefault(part => part.Definition?.UnitId == unit.Id && part.Pose.Kind == LayoutComponentKind.Conveyor);
                double x = unit.BaseOrigin?.X ?? (conveyor.Pose?.X - 2.5 ?? index * 480);
                double depth = unit.BaseOrigin?.Y ?? (conveyor.Pose?.Y - 2.5 ?? 0);
                return new LayoutComponentDefinition
                {
                    Id = "__unit-base-" + unit.Id, Name = unit.Name + " 받침대", UnitId = unit.Id,
                    Kind = LayoutComponentKind.MachineFrame, Transform = new Transform2D { X = x + 10, Y = depth + 12.5 },
                    Size = new Size2D { Width = 340, Height = 155 },
                    VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = -105, Height = 92 }, ZIndex = -1000
                };
            });

    public static IEnumerable<(UnitMaterialSlotSnapshot Slot, LayoutComponentDefinition Component)> Resolve(
        IReadOnlyList<(LayoutComponentDefinition? Definition, LayoutComponentSnapshot Pose, double BaseElevation, double VerticalHeight)> geometry,
        IReadOnlyList<UnitMaterialSlotSnapshot> slots)
    {
        foreach (var slot in slots.Where(slot => slot.InstanceId is not null))
        {
            var source = geometry.FirstOrDefault(part => part.Definition?.UnitId == slot.UnitId && part.Pose.Kind == LayoutComponentKind.Conveyor);
            if (source.Pose is null)
                source = geometry.FirstOrDefault(part => part.Definition?.UnitId == slot.UnitId && part.Pose.Kind == LayoutComponentKind.MachineFrame);
            if (source.Pose is null) continue;
            var destination = geometry.FirstOrDefault(part => part.Definition?.UnitId == slot.DestinationUnitId && part.Pose.Kind == LayoutComponentKind.Conveyor);
            double x = source.Pose.X, y = source.Pose.Y;
            if (slot.State != "Moving" && slot.X is double carrierX && slot.Y is double carrierY)
            {
                x = carrierX;
                y = carrierY;
            }
            if (slot.State == "Moving")
            {
                var targetX = destination.Pose?.X ?? x + source.Pose.Width / 2;
                var targetY = destination.Pose?.Y ?? y;
                if (slot.TransferStartX is double startX && double.IsFinite(startX)
                    && slot.TransferStartY is double startY && double.IsFinite(startY))
                {
                    x = startX;
                    y = startY;
                }
                x += (targetX - x) * slot.TransferProgress;
                y += (targetY - y) * slot.TransferProgress;
            }
            var component = new LayoutComponentDefinition
            {
                Id = "__unit-piece-" + slot.UnitId, Name = slot.WorkpieceName + " · " + slot.InstanceId, UnitId = slot.UnitId,
                Kind = LayoutComponentKind.Workpiece, Transform = new Transform2D { X = x + slot.PlacementX, Y = y + slot.PlacementY, RotationDegrees = slot.Yaw },
                Size = new Size2D { Width = slot.Footprint?.Width ?? UnitCarrierAnchorRuntimeConfiguration.PieceLength, Height = slot.Footprint?.Height ?? UnitCarrierAnchorRuntimeConfiguration.PieceWidth },
                VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = Math.Max(20, source.BaseElevation + source.VerticalHeight + 2), Height = 8 }
            };
            yield return (slot, component);
        }
    }
}
