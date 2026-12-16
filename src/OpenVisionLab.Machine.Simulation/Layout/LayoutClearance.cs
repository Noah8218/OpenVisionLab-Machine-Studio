using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>Checks authored rectangular envelopes and independent travel ranges. No timing or mesh contact is inferred.</summary>
public sealed record LayoutClearance(LayoutClearance.Body Selected, IReadOnlyList<LayoutClearance.Comparison> Comparisons)
{
    public enum Limit { None, Axis, Stroke, Mount, Articulated }
    public enum Plane { Separate, Edge, Overlap }

    public sealed record Travel(LayoutComponentDefinition? Stage, double Home, double Min, double Max, double Rotation);

    public sealed record Body(LayoutComponentDefinition Part, double X, double Y, Travel? Motion = null, Limit Unknown = Limit.None)
    {
        internal string? ParentId { get; init; } = Part.MountedOnComponentId;
        public double Bottom => Part.VerticalEnvelope?.BaseElevation ?? 0;
        public double Top => Bottom + (Part.VerticalEnvelope?.Height ?? LayoutVerticalEnvelope.GetSchematicHeight(Part.Size.Width, Part.Size.Height));
    }

    public sealed record Comparison(Body Other, Plane Contact, bool DuringTravel, double VerticalOverlap, bool CheckPurpose);

    public static bool IsDevice(LayoutComponentDefinition part) =>
        part.Kind is not (LayoutComponentKind.MachineFrame or LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition or LayoutComponentKind.Workpiece);

    private static Body At(Body body, SimulationSnapshot snapshot, out bool moving)
    {
        moving = false;
        if (body.Motion is not { } motion) return body;
        double displacement;
        if (motion.Stage is { } stage)
        {
            var axis = snapshot.Axes.FirstOrDefault(item => item.Id == stage.BehaviorBindingId);
            if (axis is null || !double.IsFinite(axis.Position)) return body with { Unknown = Limit.Axis };
            moving = axis.State == AxisState.Moving;
            displacement = axis.Position - motion.Home;
        }
        else
        {
            var cylinder = snapshot.LayoutComponents.FirstOrDefault(item => item.Id == body.Part.Id);
            if (cylinder?.MotionProgress is not (>= 0 and <= 1)) return body with { Unknown = Limit.Stroke };
            moving = cylinder.CylinderState is PneumaticCylinderState.Extending or PneumaticCylinderState.Retracting;
            displacement = cylinder.MotionProgress.Value * motion.Max;
        }
        var direction = Direction.At(motion.Rotation);
        return body with { X = body.X + direction.X * displacement, Y = body.Y + direction.Y * displacement };
    }

    /// <summary>Overlap at a sampled position. Travel envelopes are only candidates, not contact evidence.</summary>
    public IEnumerable<Body> MovingOverlaps(SimulationSnapshot snapshot)
    {
        if (Selected.Unknown != Limit.None || Selected.Motion is null) yield break;
        var here = At(Selected, snapshot, out bool moving);
        if (!moving) yield break;
        foreach (var comparison in Comparisons)
        {
            var other = comparison.Other;
            if (other.Unknown != Limit.None || comparison.VerticalOverlap <= 0 || comparison.CheckPurpose
                || other.Motion?.Stage is { } stage && stage == Selected.Motion.Stage) continue;
            var there = At(other, snapshot, out _);
            if (there.Unknown == Limit.None && Intersect(here, there, false) == Plane.Overlap) yield return there;
        }
    }

    /// <summary>Use the scene's exact product envelope, but never its display-only fallback dimensions or coordinates.</summary>
    public static IEnumerable<(LayoutComponentDefinition Device, UnitMaterialSlotSnapshot Product)> ProductOverlaps(
        MachineProjectDocument project, MachineLayoutDefinition layout, SimulationSnapshot current, SimulationSnapshot? previous)
    {
        if (current.ProjectId != project.Id || !current.UnitMaterialSlots.Any(slot => slot.InstanceId is not null)) yield break;
        if (previous?.ProjectId != current.ProjectId || previous.RuntimeGeneration != current.RuntimeGeneration ||
            previous.TickIndex >= current.TickIndex) previous = null;

        var geometry = UnitWorkpieceScenePoseResolver.CreateGeometry(layout.Components, current.LayoutComponents);
        foreach (var slot in current.UnitMaterialSlots)
        {
            if (string.IsNullOrWhiteSpace(slot.InstanceId) || !double.IsFinite(slot.Yaw) ||
                !double.IsFinite(slot.PlacementX) || !double.IsFinite(slot.PlacementY)) continue;
            var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(candidate => candidate.Id == slot.UnitId);
            var parts = layout.Components.Where(part => part.UnitId == slot.UnitId).ToArray();
            var footprint = slot.Footprint;
            if (footprint is null)
            {
                if (parts.Where(part => part.Kind == LayoutComponentKind.Conveyor).ToArray() is not [var belt] ||
                    !parts.Any(part => part.Kind == LayoutComponentKind.FeedPosition && part.MaterialConveyorId == belt.Id) ||
                    project.Devices.FirstOrDefault(device => device.Id == belt.BehaviorBindingId) is not { Conveyor: not null } motor ||
                    !MachineProjectRuntimeLayoutCompiler.TryReadSize(motor, "materialProductLengthMm", out var length) ||
                    !MachineProjectRuntimeLayoutCompiler.TryReadSize(motor, "materialProductWidthMm", out var width)) continue;
                footprint = new LayoutRuntimeSize(length, width);
            }
            var prior = previous?.UnitMaterialSlots.FirstOrDefault(item => item.InstanceId == slot.InstanceId && item.UnitId == slot.UnitId);
            bool moving;
            if (slot.State == "Moving")
            {
                if (slot.TransferStartX is not double startX || !double.IsFinite(startX) ||
                    slot.TransferStartY is not double startY || !double.IsFinite(startY) ||
                    slot.TransferProgress is not (>= 0 and <= 1) || string.IsNullOrEmpty(slot.DestinationUnitId) ||
                    layout.Components.Count(part => part.UnitId == slot.DestinationUnitId && part.Kind == LayoutComponentKind.Conveyor) != 1) continue;
                moving = true;
            }
            else
            {
                if (slot.X is not double x || !double.IsFinite(x) || slot.Y is not double y || !double.IsFinite(y)) continue;
                moving = prior is { X: double oldX, Y: double oldY } && double.IsFinite(oldX) && double.IsFinite(oldY) &&
                    (oldX != x || oldY != y || prior.Yaw != slot.Yaw);
            }
            var product = UnitWorkpieceScenePoseResolver.Resolve(geometry, [slot with { Footprint = footprint }]).FirstOrDefault().Component;
            if (product is null || !double.IsFinite(product.Transform.X) || !double.IsFinite(product.Transform.Y)) continue;
            var piece = new Body(product, product.Transform.X, product.Transform.Y);
            foreach (var part in layout.Components)
            {
                if (part.Kind is not (LayoutComponentKind.LinearStage or LayoutComponentKind.Camera or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.DigitalIo)) continue;
                if (part.UnitId == slot.UnitId && (parts.Any(feed => feed.Kind == LayoutComponentKind.FeedPosition && feed.MaterialConveyorId == part.Id)
                    || unit?.FixedJigAxisId is { Length: > 0 } jig && part.BehaviorBindingId == jig
                    || part.Kind == LayoutComponentKind.PneumaticCylinder && project.Devices.Any(device =>
                        device.Id == part.BehaviorBindingId && device.Properties?.ContainsKey("materialPushExitId") == true))) continue;
                var device = At(Describe(project, layout, part), current, out bool deviceMoving);
                if ((!moving && !deviceMoving) || device.Unknown != Limit.None || device.Top <= piece.Bottom || piece.Top <= device.Bottom) continue;
                if (Intersect(piece, device, false) == Plane.Overlap) yield return (part, slot);
            }
        }
    }

    public static LayoutClearance Check(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition selected)
    {
        var target = Describe(project, layout, selected);
        var results = new List<Comparison>();
        foreach (var part in layout.Components)
        {
            if (part == selected || !IsDevice(part)) continue;
            var other = Describe(project, layout, part);
            if (MountedOn(target, part) || MountedOn(other, selected)) continue;

            var contact = Intersect(target, other, false);
            bool travel = false;
            if (contact != Plane.Overlap && (target.Motion is not null || other.Motion is not null) &&
                (target.Motion?.Stage is null || target.Motion.Stage != other.Motion?.Stage))
            {
                var swept = Intersect(target, other, true);
                if (swept > contact)
                {
                    contact = swept;
                    travel = true;
                }
            }
            if (contact == Plane.Separate && other.Unknown == Limit.None) continue;
            double vertical = Math.Min(target.Top, other.Top) - Math.Max(target.Bottom, other.Bottom);
            bool checkPurpose = IsBeltPair(part, selected) || IsBeltPair(selected, part);
            results.Add(new(other, contact, travel, vertical, checkPurpose));
        }
        return new(target, results);

        bool MountedOn(Body child, LayoutComponentDefinition parent)
        {
            var id = child.ParentId;
            for (int depth = 0; id is not null && depth < layout.Components.Count; depth++)
            {
                if (id == parent.Id) return true;
                id = layout.Components.FirstOrDefault(item => item.Id == id)?.MountedOnComponentId;
            }
            return false;
        }

        static bool IsBeltPair(LayoutComponentDefinition belt, LayoutComponentDefinition device) =>
            belt.Kind == LayoutComponentKind.Conveyor &&
            device.Kind is LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor;
    }

    private static Body Describe(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition part)
    {
        var transform = part.Transform;
        var body = new Body(part, transform.X, transform.Y);
        if (part.Kind is LayoutComponentKind.Robot or LayoutComponentKind.RotaryStage)
            return body with { Unknown = Limit.Articulated };
        if (part.MountedOnComponentId is not null && part.Kind != LayoutComponentKind.Camera)
            return body with { Unknown = Limit.Mount };
        if (part.Kind == LayoutComponentKind.PneumaticCylinder)
        {
            var cylinder = project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Cylinder;
            return cylinder?.Stroke is double stroke && double.IsFinite(stroke) && stroke > 0
                ? body with { Motion = new(null, 0, 0, stroke, transform.RotationDegrees) }
                : body with { Unknown = Limit.Stroke };
        }
        if (part.Kind is not (LayoutComponentKind.LinearStage or LayoutComponentKind.Camera)) return body;

        var stage = part;
        var components = layout.Components;
        var camera = part.Kind == LayoutComponentKind.Camera
            ? project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera : null;
        if (part.Kind == LayoutComponentKind.Camera)
        {
            if (camera is null) return body with { Unknown = Limit.Mount };
            var axisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
            if (part.MountedOnComponentId is null && axisId is null) return body;
            stage = components.FirstOrDefault(candidate => candidate.Kind == LayoutComponentKind.LinearStage &&
                (part.MountedOnComponentId is { } id ? candidate.Id == id : candidate.BehaviorBindingId == axisId));
            if (stage is null) return body with { Unknown = Limit.Mount };
            body = body with { ParentId = stage.Id };
            if (stage.MountedOnComponentId is not null) return body with { Unknown = Limit.Mount };
        }
        var axis = project.Axes.FirstOrDefault(item => item.Id == stage.BehaviorBindingId);
        if (axis is not { Kind: AxisKind.Linear, Unit: "mm" } || !double.IsFinite(axis.HomePosition))
            return body with { Unknown = Limit.Axis };

        var home = LayoutMountResolver.AxisPositions(project.Axes, []);
        var world = LayoutMountResolver.ResolveWorldPosition(components, home, stage.Id);
        // Match the camera head in Scene3DModel.GetCameraPlacement. The field's center Y is not the head's Y.
        body = camera is null ? body with { X = world.X, Y = world.Y }
            : body with
            {
                X = LayoutMountResolver.ResolveCameraPosition(components, home, part, camera, transform.X).X,
                Y = transform.Y + (world.Y - stage.Transform.Y)
            };
        if (axis.SoftLimitMin is not double min || axis.SoftLimitMax is not double max ||
            !double.IsFinite(min) || !double.IsFinite(max) || min >= max || axis.HomePosition < min || axis.HomePosition > max)
            return body with { Unknown = Limit.Axis };
        return body with { Motion = new(stage, axis.HomePosition, min, max, stage.Transform.RotationDegrees) };
    }

    private readonly record struct Direction(double X, double Y)
    {
        public static Direction At(double degrees)
        {
            var vector = LayoutMountResolver.StageDirection(degrees);
            return new(vector.X, vector.Y);
        }

        public Direction Normal => new(-Y, X);
        public double Dot(Direction vector) => X * vector.X + Y * vector.Y;
    }

    // A rectangle swept along a segment has one extra pair of parallel edges. Test all edge normals
    // of both convex outlines, including the travel directions when a camera turns independently of its axis.
    private static Plane Intersect(Body a, Body b, bool travel)
    {
        var u = Direction.At(a.Part.Transform.RotationDegrees);
        var v = Direction.At(b.Part.Transform.RotationDegrees);
        var s = travel && a.Motion is { } first ? Direction.At(first.Rotation) : default;
        var t = travel && b.Motion is { } second ? Direction.At(second.Rotation) : default;
        Plane result = Plane.Overlap;
        ReadOnlySpan<Direction> axes = [u, u.Normal, v, v.Normal, s.Normal, t.Normal];
        foreach (var axis in axes)
        {
            if (axis == default) continue;
            var left = Project(a, u, s, axis);
            var right = Project(b, v, t, axis);
            double depth = Math.Min(left.Max, right.Max) - Math.Max(left.Min, right.Min);
            if (depth < -1e-9) return Plane.Separate;
            if (depth <= 1e-9) result = Plane.Edge;
        }
        return result;
    }

    private static (double Min, double Max) Project(Body body, Direction along, Direction move, Direction axis)
    {
        double center = body.X * axis.X + body.Y * axis.Y;
        double radius = (Math.Abs(axis.Dot(along)) * body.Part.Size.Width + Math.Abs(axis.Dot(along.Normal)) * body.Part.Size.Height) / 2;
        if (body.Motion is not { } motion || move == default) return (center - radius, center + radius);
        double low = (motion.Min - motion.Home) * move.Dot(axis);
        double high = (motion.Max - motion.Home) * move.Dot(axis);
        return (center - radius + Math.Min(low, high), center + radius + Math.Max(low, high));
    }
}
