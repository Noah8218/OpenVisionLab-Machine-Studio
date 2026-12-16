using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Compilation;

internal sealed class MachineProjectRuntimeLayoutCompiler
{
    private readonly MachineLayoutDeviceRuntimeCompiler _layoutDeviceRuntimeCompiler;
    private readonly MachineProjectRuntimeComponentCompiler _componentCompiler;

    internal MachineProjectRuntimeLayoutCompiler(FixedStepDelayConverter delayConverter)
    {
        ArgumentNullException.ThrowIfNull(delayConverter);
        _layoutDeviceRuntimeCompiler = new MachineLayoutDeviceRuntimeCompiler(delayConverter);
        _componentCompiler = new MachineProjectRuntimeComponentCompiler(delayConverter);
    }

    internal MachineLayoutRuntimeConfiguration? Compile(
        MachineProjectDocument project,
        IReadOnlyList<MachineLayoutDefinition> layouts,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        MachineProjectLayoutValidationResult validation =
            new MachineProjectLayoutValidator().Validate(project);
        foreach (MachineProjectLayoutValidationError error in validation.Errors)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.LayoutValidationFailed,
                error.ComponentId ?? error.LayoutId,
                $"{error.Code}: {error.Message}"));
        }

        if (!validation.IsValid)
        {
            return null;
        }

        string? activeLayoutId = project.Simulation.ActiveLayoutId;
        if (layouts.Count == 0)
        {
            if (activeLayoutId is not null && !string.IsNullOrWhiteSpace(activeLayoutId))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.ActiveLayoutNotFound,
                    "simulation.activeLayoutId",
                    $"Active layout '{activeLayoutId}' was not found because the project has no layouts."));
            }
            else if (activeLayoutId is not null)
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.ActiveLayoutIdInvalid,
                    "simulation.activeLayoutId",
                    "Active layout id cannot be blank."));
            }

            return null;
        }

        MachineLayoutDefinition? activeLayout;
        if (activeLayoutId is null)
        {
            if (layouts.Count != 1)
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.ActiveLayoutRequired,
                    "simulation.activeLayoutId",
                    "simulation.activeLayoutId is required when a project contains more than one layout."));
                return null;
            }

            activeLayout = layouts[0];
        }
        else if (string.IsNullOrWhiteSpace(activeLayoutId) ||
                 !string.Equals(activeLayoutId, activeLayoutId.Trim(), StringComparison.Ordinal))
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.ActiveLayoutIdInvalid,
                "simulation.activeLayoutId",
                "Active layout id cannot be blank or contain leading/trailing whitespace."));
            return null;
        }
        else
        {
            activeLayout = layouts.FirstOrDefault(layout =>
                string.Equals(layout.Id, activeLayoutId, StringComparison.Ordinal));
            if (activeLayout is null)
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.ActiveLayoutNotFound,
                    "simulation.activeLayoutId",
                    $"Active layout '{activeLayoutId}' was not found."));
                return null;
            }
        }

        var axesById = project.Axes
            .GroupBy(axis => axis.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var devicesById = project.Devices
            .GroupBy(device => device.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        IReadOnlyList<LayoutComponentRuntimeConfiguration> runtimeComponents = _componentCompiler.Compile(
            activeLayout,
            axesById,
            devicesById,
            errors);

        if (errors.Any(error => error.Code is
                MachineProjectRuntimeCompilationErrorCode.LayoutTargetOutsideActiveLayout or
                MachineProjectRuntimeCompilationErrorCode.SensorDelayInvalid or
                MachineProjectRuntimeCompilationErrorCode.CylinderTimingInvalid))
        {
            return null;
        }

        MachineLayoutRuntimeConfiguration? compiled = _layoutDeviceRuntimeCompiler.Compile(
            layoutId: activeLayout.Id,
            layoutName: activeLayout.Name,
            devices: project.Devices,
            runtimeComponents,
            axesById,
            channelKinds,
            errors);
        if (compiled is null)
        {
            return null;
        }

        List<UnitCarrierAnchorRuntimeConfiguration> anchors = BuildUnitCarrierAnchors(project, activeLayout, runtimeComponents, compiled.IndexTables);
        foreach (var unit in project.Stations.SelectMany(station => station.Units))
        {
            if (!project.MaterialFlow.Enabled || anchors.Any(anchor => anchor.UnitId == unit.Id)
                || project.Stations.SelectMany(station => station.Units).Any(other => other.ReceiveFromUnitId == unit.Id)) continue;
            var jig = activeLayout.Components.Where(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.Camera)
                .Select(part => project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera is { } camera
                    ? MachineProjectRuntimeCameraCompiler.ResolveGeneratedScanJig(project, activeLayout, part)
                        ?? (camera.CaptureSpotCount is 2 or 4 or 6 or 9 ? UnitSequenceGenerator.MovingJigStage(activeLayout.Components, unit, part, camera) : null)
                    : null)
                .OfType<LayoutComponentDefinition>().FirstOrDefault();
            if (jig is not null) anchors.Add(new(unit.Id, jig.Id, jig.Transform.X + (unit.FixedProductX ?? 0),
                jig.Transform.Y + (unit.FixedProductY ?? 0)) { IsMovingJig = true });
            else if (UnitSequenceGenerator.FindGeneratedFixedJigRobot(project, unit.Id) is { } robot)
                anchors.Add(new(unit.Id, robot.Robot.Id, robot.ProductX, robot.ProductY) { IsStationaryJig = true });
        }
        foreach (var device in project.Devices.Where(device => device.Properties is { } properties
                     && (properties.ContainsKey("materialProductLengthMm") || properties.ContainsKey("materialProductWidthMm"))))
        {
            var conveyor = activeLayout.Components.SingleOrDefault(component => component.Kind == LayoutComponentKind.Conveyor
                && component.BehaviorBindingId == device.Id);
            int index = anchors.FindIndex(anchor => anchor.ConveyorComponentId == conveyor?.Id);
            if (index < 0 || !activeLayout.Components.Any(component => component.Kind == LayoutComponentKind.FeedPosition
                    && component.UnitId == anchors[index].UnitId && component.MaterialConveyorId == conveyor!.Id)
                || !TryReadSize(device, "materialProductLengthMm", out double length)
                || !TryReadSize(device, "materialProductWidthMm", out double width))
            {
                errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, device.Id,
                    "Declare both positive product dimensions on the conveyor of an explicit material feed position."));
                return null;
            }
            anchors[index] = anchors[index] with { Footprint = new LayoutRuntimeSize(length, width) };
        }
        var indexTables = compiled.IndexTables.Select(table => table with
        {
            FeedUnitIds = activeLayout.Components
                .Where(component => component.Kind == LayoutComponentKind.FeedPosition && component.UnitId is not null &&
                    string.Equals(component.MaterialConveyorId, table.RotaryStageComponentId, StringComparison.Ordinal))
                .Select(component => component.UnitId!).Distinct(StringComparer.Ordinal).ToArray()
        }).ToArray();
        var robots = compiled.Robots.Select(robot => robot with
        {
            ComponentId = activeLayout.Components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Robot && component.BehaviorBindingId == robot.DeviceId)?.Id,
            UnitId = activeLayout.Components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Robot && component.BehaviorBindingId == robot.DeviceId)?.UnitId
        }).ToArray();
        var materialPushers = CompileMaterialPushers(project, activeLayout, anchors, compiled, errors);
        var pressure = PressureReadiness.Compile(project, activeLayout, channelKinds, errors);
        var fixedProducts = project.Stations.SelectMany(station => station.Units)
            .Where(unit => unit.FixedJigEnabled == true && string.IsNullOrEmpty(unit.FixedJigAxisId)
                && !activeLayout.Components.Any(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.Conveyor))
            .ToDictionary(unit => unit.Id, unit =>
            {
                var frame = activeLayout.Components.FirstOrDefault(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.MachineFrame);
                return (X: unit.FixedProductX ?? frame?.Transform.X ?? unit.BaseOrigin?.X ?? 0,
                    Y: unit.FixedProductY ?? frame?.Transform.Y ?? unit.BaseOrigin?.Y ?? 0);
            }, StringComparer.Ordinal);
        foreach (var feed in activeLayout.Components.Where(part => part.Kind == LayoutComponentKind.FeedPosition && part.MaterialSlots is not null && part.UnitId is not null))
        {
            if (anchors.All(anchor => anchor.UnitId != feed.UnitId)) fixedProducts.TryAdd(feed.UnitId!, (feed.Transform.X, feed.Transform.Y));
            if (feed.MaterialSlots?.ReceivingUnitId is { } receiver && anchors.All(anchor => anchor.UnitId != receiver))
                fixedProducts.TryAdd(receiver, (feed.Transform.X, feed.Transform.Y));
        }
        if (pressure.Count == 0 && anchors.Count == 0 && robots.Length == 0 && materialPushers.Count == 0 && fixedProducts.Count == 0 && indexTables.All(table => table.FeedUnitIds!.Count == 0))
        {
            return compiled;
        }

        try
        {
            return new MachineLayoutRuntimeConfiguration(
                compiled.Id,
                compiled.Name,
                compiled.Components,
                compiled.LoadLocks,
                compiled.WaferHandlers,
                compiled.InspectionSortRouters,
                compiled.InspectionHandoffs,
                compiled.OhtHandoffs,
                compiled.Prealigners,
                anchors,
                indexTables,
                robots) { MaterialPushers = materialPushers, PressureInputs = pressure, FixedUnitProductPositions = fixedProducts };
        }
        catch (ArgumentException exception)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.LayoutRuntimeInvalid,
                activeLayout.Id,
                $"Active layout runtime configuration is invalid: {exception.Message}"));
            return null;
        }
    }

    internal static bool HasMaterialPositionCarrier(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition feed)
    {
        if (!project.MaterialFlow.Enabled || feed.Kind != LayoutComponentKind.FeedPosition || feed.UnitId is not { } unitId
            || feed.MaterialSlots is not { } slots || slots.Validate() is not null) return false;
        var sequence = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId);
        if (sequence is null) return false;
        var robotLinks = layout.Components.Where(part => part.Kind == LayoutComponentKind.Robot && part.UnitId == unitId)
            .Select(part => (Part: part, Device: project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)))
            .Where(pair => pair.Device?.Robot?.Points.Any(point => point.MaterialPositionId == feed.Id) == true).ToArray();
        bool Writes(SequenceDefinition plan, string channel, bool value) => plan.Steps.Any(step => step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
            && step.TargetId == channel && string.Equals(step.Parameter, value ? "true" : "false", StringComparison.OrdinalIgnoreCase));
        bool Moves(SequenceDefinition plan, RobotDefinition robot) => robot.Points.Any(point => point.MaterialPositionId == feed.Id && Writes(plan, point.MoveCommandChannelId, true));
        if (slots.Kind == MaterialSlotKind.Buffer)
        {
            if (!sequence.Steps.Any(step => step.Action == SequenceStepAction.TransferUnitWorkpiece && step.MaterialPositionId == feed.Id && step.DestinationUnitId == slots.ReceivingUnitId)) return false;
            var receiver = project.Sequences.FirstOrDefault(plan => plan.UnitId == slots.ReceivingUnitId);
            if (receiver?.Steps.Any(step => step.Action == SequenceStepAction.ReceiveUnitWorkpiece && step.MaterialPositionId == feed.Id) != true) return false;
            var receivingRobots = layout.Components.Where(part => part.Kind == LayoutComponentKind.Robot && part.UnitId == slots.ReceivingUnitId)
                .Select(part => project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId))
                .Where(device => device?.Robot?.Points.Any(point => point.MaterialPositionId == feed.Id) == true).ToArray();
            return robotLinks.Any(pair => Moves(sequence, pair.Device!.Robot!) && Writes(sequence, pair.Device.Robot!.GripCommandChannelId, false)
                && receivingRobots.Any(device => device!.Id != pair.Device.Id && (device.Id == slots.ReceivingRobotId
                    || Moves(receiver!, device.Robot!) && Writes(receiver!, device.Robot!.GripCommandChannelId, true))));
        }
        if (!sequence.Steps.Any(step => step.Action == SequenceStepAction.FeedUnitWorkpiece && (step.TargetId == feed.Id || step.TargetId == unitId))) return false;
        if (slots.Kind == MaterialSlotKind.Shuttle)
            return layout.Components.Any(part => part.Id == feed.MaterialConveyorId && part.UnitId == unitId && part.Kind == LayoutComponentKind.LinearStage
                && part.BehaviorBindingId == slots.AxisId && project.Axes.Any(axis => axis.Id == slots.AxisId));
        if (slots.Kind is not (MaterialSlotKind.Tray or MaterialSlotKind.Magazine)
            || !robotLinks.Any(pair => Moves(sequence, pair.Device!.Robot!) && Writes(sequence, pair.Device.Robot!.GripCommandChannelId, true))) return false;
        if (slots.Kind == MaterialSlotKind.Tray) return true;
        var magazineAxis = project.Axes.FirstOrDefault(axis => axis.Id == slots.AxisId);
        double last = slots.FirstHeight + Math.Max(0, slots.InitialCount - 1) * slots.SlotPitch;
        if (magazineAxis is null || !double.IsFinite(last)
            || magazineAxis.SoftLimitMin is { } min && Math.Min(last, slots.FirstHeight) < min
            || magazineAxis.SoftLimitMax is { } max && Math.Max(last, slots.FirstHeight) > max) return false;
        return sequence.Steps.Any(step => step.Action == SequenceStepAction.MoveAxis && step.TargetId == slots.AxisId && step.MaterialPositionId == feed.Id)
            && project.Devices.Any(device => device.Cylinder is { } cylinder && cylinder.ExtendedSensorChannelId == slots.TransferInputId
                && cylinder.RetractedSensorChannelId == slots.RetractedInputId && Writes(sequence, cylinder.ExtendCommandChannelId, true)
                && layout.Components.Any(part => part.UnitId == unitId && part.BehaviorBindingId == device.Id && part.Kind == LayoutComponentKind.PneumaticCylinder));
    }

    private static List<MaterialPushRuntimeConfiguration> CompileMaterialPushers(
        MachineProjectDocument project, MachineLayoutDefinition layout, IReadOnlyList<UnitCarrierAnchorRuntimeConfiguration> anchors,
        MachineLayoutRuntimeConfiguration compiled, ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var connections = new List<MaterialPushRuntimeConfiguration>();
        foreach (var device in project.Devices)
        {
            if (device.Properties?.TryGetValue("materialPushExitId", out var exitId) != true) continue;
            var cylinders = layout.Components.Where(part => part.BehaviorBindingId == device.Id).ToArray();
            var cylinder = cylinders.Length == 1 ? cylinders[0] : null;
            var exit = layout.Components.FirstOrDefault(part => part.Id == exitId);
            var anchor = anchors.FirstOrDefault(item => item.UnitId == cylinder?.UnitId);
            var belt = compiled.Components.OfType<ConveyorRuntimeConfiguration>().FirstOrDefault(item => item.Id == anchor?.ConveyorComponentId);
            var shuttle = compiled.Components.OfType<LinearStageRuntimeConfiguration>().FirstOrDefault(item => item.Id == anchor?.ConveyorComponentId);
            LayoutComponentRuntimeConfiguration? carrier = belt ?? (LayoutComponentRuntimeConfiguration?)shuttle;
            var physical = compiled.Components.OfType<PneumaticCylinderRuntimeConfiguration>().FirstOrDefault(item => item.Id == cylinder?.Id);
            double angle = Math.IEEERemainder(cylinder?.Transform.RotationDegrees ?? 0, 360);
            if (!project.MaterialFlow.Enabled || cylinder is not { Kind: LayoutComponentKind.PneumaticCylinder, UnitId: { } unit,
                    MountedOnComponentId: null, Preset: null or "" or "pusher" }
                || physical is null || anchor is null || carrier is null || carrier.BaseTransform.RotationDegrees != 0
                || angle is not (90 or -90)
                || exit is not { Kind: LayoutComponentKind.ExitPosition, MaterialRoute: "NG" }
                || exit.UnitId != unit || exit.MaterialConveyorId != carrier.Id || exit.Transform.RotationDegrees != 0
                || exit.Size.Width <= 0 || exit.Size.Height <= 0 || connections.Any(item => item.UnitId == unit))
            {
                errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.LayoutRuntimeInvalid, device.Id,
                    "materialPushExitId requires a unique transverse pusher and a named NG exit on its unit's straight conveyor or shuttle."));
                continue;
            }

            double direction = Math.Sign(angle);
            double rear = direction * (anchor.Y - physical.BaseTransform.Y) - UnitCarrierAnchorRuntimeConfiguration.PieceWidth / 2;
            double retractedFace = physical.Size.Width / 2;
            double finalY = physical.BaseTransform.Y + direction * (retractedFace + physical.Stroke + UnitCarrierAnchorRuntimeConfiguration.PieceWidth / 2);
            double plateA = physical.BaseTransform.X - direction * physical.Size.Height * MaterialPushPlate.MinSideFraction;
            double plateB = physical.BaseTransform.X - direction * physical.Size.Height * MaterialPushPlate.MaxSideFraction;
            double halfLength = UnitCarrierAnchorRuntimeConfiguration.PieceLength / 2;
            double reachableLeft = Math.Max(belt is null ? double.NegativeInfinity : belt.BaseTransform.X - belt.Size.Width / 2 + halfLength, Math.Min(plateA, plateB) - halfLength);
            double reachableRight = Math.Min(belt is null ? double.PositiveInfinity : belt.BaseTransform.X + belt.Size.Width / 2 - halfLength, Math.Max(plateA, plateB) + halfLength);
            if (rear < retractedFace || rear >= retractedFace + physical.Stroke
                || Math.Abs(finalY - exit.Transform.Y) > exit.Size.Height / 2
                || Math.Max(reachableLeft, exit.Transform.X - exit.Size.Width / 2) > Math.Min(reachableRight, exit.Transform.X + exit.Size.Width / 2))
            {
                errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.LayoutRuntimeInvalid, device.Id,
                    "The configured pusher stroke and plate cannot reach the named NG exit from the conveyor."));
                continue;
            }
            connections.Add(new(unit, cylinder.Id, device.Id, carrier.Id, exit.Id, direction));
        }

        return connections;
    }

    internal static bool TryReadSize(DeviceDefinition device, string property, out double value) =>
        double.TryParse(device.Properties?.GetValueOrDefault(property), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value > 0;

    private static string? FindGeneratedTrayPickupRobot(MachineProjectDocument project, MachineLayoutDefinition layout,
        LayoutComponentDefinition feed, LayoutComponentDefinition stage, double radius)
    {
        double Distance(double x, double y) => Math.Sqrt(Math.Pow(x - stage.Transform.X, 2) + Math.Pow(y - stage.Transform.Y, 2));
        double discRadius = radius + IndexTableDefinition.DiscMarginMm;
        if (!project.MaterialFlow.Enabled || stage.UnitId != feed.UnitId || Distance(feed.Transform.X, feed.Transform.Y) <= discRadius) return null;
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == feed.UnitId);
        var steps = project.Sequences.FirstOrDefault(item => item.UnitId == feed.UnitId)?.Steps;
        const int release = 9;
        if (unit?.SequenceGeneration?.Baseline is not { Count: > release } baseline || steps is not { Count: > release + 1 }
            || steps[0].Action != SequenceStepAction.FeedUnitWorkpiece || steps[0].TargetId != unit.Id
            || !baseline.Skip(release + 1).Any(step => step.Id == $"auto.{stage.Id}.index-1.on")) return null;
        for (int i = 0; i <= release; i++)
        {
            var prior = baseline[i];
            var current = steps[i];
            if (current.Id != prior.Id || current.Action != prior.Action || current.TargetId != prior.TargetId
                || current.Parameter != prior.Parameter || current.NextStepId != steps[i + 1].Id) return null;
        }

        foreach (var part in layout.Components.Where(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.Robot))
        {
            var robot = project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Robot;
            if (robot is not { Points.Count: >= 2 } || robot.PlaceTable is { } placeTable && placeTable != stage.Id) continue;
            var pick = robot.Points[0];
            var drop = robot.Points[1];
            if (Math.Abs(pick.X - feed.Transform.X) > 0.5 || Math.Abs(pick.Y - feed.Transform.Y) > 0.5
                || Distance(drop.X, drop.Y) > discRadius) continue;
            if (baseline[1].Id == $"auto.{part.Id}.p1.on" && baseline[1].TargetId == pick.MoveCommandChannelId
                && baseline[4].Id == $"auto.{part.Id}.grip" && baseline[4].TargetId == robot.GripCommandChannelId
                && baseline[6].Id == $"auto.{part.Id}.p2.on" && baseline[6].TargetId == drop.MoveCommandChannelId
                && baseline[9].Id == $"auto.{part.Id}.release" && baseline[9].TargetId == robot.GripCommandChannelId)
                return part.Id;
        }

        return null;
    }


    private static List<UnitCarrierAnchorRuntimeConfiguration> BuildUnitCarrierAnchors(
        MachineProjectDocument project, MachineLayoutDefinition activeLayout,
        IReadOnlyList<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyCollection<IndexTableRuntimeConfiguration> tables)
    {
        var tablesByStage = tables.ToDictionary(table => table.RotaryStageComponentId, StringComparer.Ordinal);
        var conveyorsById = runtimeComponents
            .OfType<ConveyorRuntimeConfiguration>()
            .ToDictionary(conveyor => conveyor.Id, StringComparer.Ordinal);
        var anchors = new List<UnitCarrierAnchorRuntimeConfiguration>();
        foreach (string unitId in activeLayout.Components
                     .Where(component => component.UnitId is not null)
                     .Select(component => component.UnitId!)
                     .Distinct(StringComparer.Ordinal))
        {
            var unitConveyorIds = activeLayout.Components
                .Where(component => component.Kind == LayoutComponentKind.Conveyor &&
                    string.Equals(component.UnitId, unitId, StringComparison.Ordinal) &&
                    conveyorsById.ContainsKey(component.Id))
                .Select(component => component.Id)
                .ToList();
            if (unitConveyorIds.Count == 0)
            {
                var shuttleFeed = activeLayout.Components.FirstOrDefault(component => component.Kind == LayoutComponentKind.FeedPosition && component.UnitId == unitId
                    && runtimeComponents.OfType<LinearStageRuntimeConfiguration>().Any(stage => stage.Id == component.MaterialConveyorId));
                if (shuttleFeed is not null)
                {
                    anchors.Add(new(unitId, shuttleFeed.MaterialConveyorId!, shuttleFeed.Transform.X, shuttleFeed.Transform.Y) { IsMovingJig = true });
                    continue;
                }
                // Index table unit: the product body is bound to the rotary stage and starts at the feed position (its angle around the table is the feed angle).
                LayoutComponentDefinition? tableFeed = activeLayout.Components.FirstOrDefault(component =>
                    component.Kind == LayoutComponentKind.FeedPosition &&
                    string.Equals(component.UnitId, unitId, StringComparison.Ordinal) &&
                    component.MaterialConveyorId is { } stageId && tablesByStage.ContainsKey(stageId));
                if (tableFeed is not null)
                {
                    var table = tablesByStage[tableFeed.MaterialConveyorId!];
                    var stage = activeLayout.Components.Single(part => part.Id == table.RotaryStageComponentId);
                    anchors.Add(new UnitCarrierAnchorRuntimeConfiguration(unitId, stage.Id, tableFeed.Transform.X, tableFeed.Transform.Y)
                    {
                        TrayPickupRobotId = FindGeneratedTrayPickupRobot(project, activeLayout, tableFeed, stage, table.Radius)
                    });
                }

                continue;
            }

            LayoutComponentDefinition? feed = activeLayout.Components.FirstOrDefault(component =>
                component.Kind == LayoutComponentKind.FeedPosition &&
                string.Equals(component.UnitId, unitId, StringComparison.Ordinal) &&
                component.MaterialConveyorId is { } conveyorId &&
                unitConveyorIds.Contains(conveyorId, StringComparer.Ordinal));
            string carrierConveyorId = feed?.MaterialConveyorId ?? unitConveyorIds[0];
            if (feed is not null)
            {
                anchors.Add(new UnitCarrierAnchorRuntimeConfiguration(unitId, carrierConveyorId, feed.Transform.X, feed.Transform.Y) { UnitConveyorIds = unitConveyorIds });
                continue;
            }

            ConveyorRuntimeConfiguration conveyor = conveyorsById[carrierConveyorId];
            double localX = -(conveyor.Size.Width - UnitCarrierAnchorRuntimeConfiguration.PieceLength) / 2;
            double radians = conveyor.BaseTransform.RotationDegrees * Math.PI / 180;
            anchors.Add(new UnitCarrierAnchorRuntimeConfiguration(
                unitId,
                carrierConveyorId,
                conveyor.BaseTransform.X + localX * Math.Cos(radians),
                conveyor.BaseTransform.Y + localX * Math.Sin(radians)) { UnitConveyorIds = unitConveyorIds });
        }

        return anchors;
    }

    private static MachineProjectRuntimeCompilationError Error(
        MachineProjectRuntimeCompilationErrorCode code,
        string? targetId,
        string message) =>
        new(code, targetId, message);
}
