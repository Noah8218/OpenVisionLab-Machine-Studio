using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Layouts;

public enum MachineProjectLayoutValidationErrorCode
{
    LayoutIdRequired,
    LayoutNameRequired,
    DuplicateLayoutId,
    InvalidGridSize,
    ComponentsRequired,
    ComponentIdRequired,
    ComponentNameRequired,
    DuplicateComponentId,
    UnsupportedComponentKind,
    InvalidTransform,
    InvalidSize,
    InvalidVerticalEnvelope,
    MissingBehaviorBinding,
    UnsupportedBehaviorBinding,
    AxisBindingNotFound,
    AxisBindingMustBeLinear,
    AxisBindingMustBeRotary,
    SensorDeviceBindingInvalid,
    SensorOutputChannelRequired,
    SensorOutputChannelNotFound,
    SensorOutputChannelMustBeDigitalInput,
    SensorTargetComponentRequired,
    SensorTargetComponentNotFound,
    SensorTargetComponentMustBeInSameLayout,
    SensorDelayInvalid,
    CylinderDeviceBindingInvalid,
    CylinderChannelIdRequired,
    CylinderChannelNotFound,
    CylinderCommandMustBeDigitalOutput,
    CylinderFeedbackMustBeDigitalInput,
    CylinderChannelIdsMustBeDistinct,
    CylinderDurationInvalid,
    CylinderSensorDelayInvalid,
    CylinderStrokeInvalid,
    ConveyorDeviceBindingInvalid,
    ConveyorChannelIdRequired,
    ConveyorChannelNotFound,
    ConveyorCommandMustBeDigitalOutput,
    ConveyorChannelIdsMustBeDistinct,
    ConveyorSpeedInvalid,
    WorkpieceDeviceBindingInvalid,
    CameraDeviceBindingInvalid,
    WorkpieceTypeRequired,
    WorkpieceConveyorComponentRequired,
    WorkpieceConveyorComponentNotFound,
    WorkpieceCarrierMustBeConveyor,
    WorkpieceInspectionStateInvalid,
    AmbiguousBehaviorBinding,
    StationsRequired,
    StationIdRequired,
    StationNameRequired,
    DuplicateStationId,
    StationUnitsRequired,
    UnitIdRequired,
    UnitNameRequired,
    DuplicateUnitId,
    InvalidComponentUnitId,
    ComponentUnitNotFound,
    SensorDetectionCenterInvalid,
    MountParentNotFound,
    MountParentKindUnsupported,
    MountChildKindUnsupported,
    MountCycle,
    MountConflictsWithCameraAxis,
    UnitReceiveSourceNotFound,
    UnitReceiveCycle,
    UnitReceiveSourceShared,
    UnitSequenceBaselineStepIdDuplicated,
    ImageSetIdRequired,
    DuplicateImageSetId,
    ImageSetNotFound,
    CameraInputSourceConflict,
    CameraGeneratorTimeoutInvalid,
    CameraImageJudgmentInvalid,
    AxisDriveSignalInvalid,
    CameraLightOrTriggerChannelInvalid,
    LayoutGroupMemberInvalid
}

public sealed record MachineProjectLayoutValidationError(
    MachineProjectLayoutValidationErrorCode Code,
    string? LayoutId,
    string? ComponentId,
    string Message);

public sealed class MachineProjectLayoutValidationResult
{
    public MachineProjectLayoutValidationResult(
        IEnumerable<MachineProjectLayoutValidationError> errors)
    {
        Errors = errors.ToArray();
    }

    public bool IsValid => Errors.Count == 0;

    public IReadOnlyList<MachineProjectLayoutValidationError> Errors { get; }
}

/// <summary>
/// Validates authored layout geometry and its explicit links to runtime-neutral
/// project definitions. It never mutates the project or creates inferred links.
/// </summary>
public sealed class MachineProjectLayoutValidator
{
    public MachineProjectLayoutValidationResult Validate(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var errors = new List<MachineProjectLayoutValidationError>();
        if (project.MaterialFlow is null || string.IsNullOrWhiteSpace(project.MaterialFlow.WorkpieceName)
            || string.IsNullOrWhiteSpace(project.MaterialFlow.OkRoute) || string.IsNullOrWhiteSpace(project.MaterialFlow.NgRoute))
            errors.Add(Error(MachineProjectLayoutValidationErrorCode.ComponentNameRequired, null, null, "Material flow requires a workpiece name and OK/NG route names."));
        var layouts = project.Layouts ?? new List<MachineLayoutDefinition>();
        var unitIds = ValidateStations(project.Stations, errors);
        var layoutIds = new HashSet<string>(StringComparer.Ordinal);
        var componentIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var layout in layouts)
        {
            if (layout is null)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.LayoutIdRequired,
                    null,
                    null,
                    "Layout entries cannot be null."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(layout.Id))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.LayoutIdRequired,
                    layout.Id,
                    null,
                    "Every layout requires a stable id."));
            }
            else if (!layoutIds.Add(layout.Id))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.DuplicateLayoutId,
                    layout.Id,
                    null,
                    $"Layout id '{layout.Id}' is duplicated."));
            }

            if (string.IsNullOrWhiteSpace(layout.Name))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.LayoutNameRequired,
                    layout.Id,
                    null,
                    "Every layout requires a name."));
            }

            if (!double.IsFinite(layout.GridSize) || layout.GridSize <= 0)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.InvalidGridSize,
                    layout.Id,
                    null,
                    "Layout grid size must be finite and positive."));
            }

            if (layout.Components is null)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.ComponentsRequired,
                    layout.Id,
                    null,
                    "Layout components cannot be null."));
                continue;
            }

            foreach (var component in layout.Components)
            {
                if (component is null)
                {
                    errors.Add(Error(
                        MachineProjectLayoutValidationErrorCode.ComponentIdRequired,
                        layout.Id,
                        null,
                        "Layout component entries cannot be null."));
                    continue;
                }

                ValidateComponentDefinition(layout, component, componentIds, unitIds, errors);
            }

            ValidateMounts(project, layout, errors);
            ValidateGroupMembers(layout, errors);
        }

        ValidateUnitLinks(project.Stations, errors);
        ValidateImageSources(project, errors);
        ValidateAxisDriveSignals(project, errors);
        errors.AddRange(new MachineProjectLayoutBehaviorBindingValidator().Validate(project).Errors);
        return new MachineProjectLayoutValidationResult(errors);
    }

    private static void ValidateComponentDefinition(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ISet<string> componentIds,
        ISet<string> unitIds,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(component.Id))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ComponentIdRequired,
                layout.Id,
                component.Id,
                "Every layout component requires a stable id."));
        }
        else if (!componentIds.Add(component.Id))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.DuplicateComponentId,
                layout.Id,
                component.Id,
                $"Layout component id '{component.Id}' is duplicated."));
        }

        if (string.IsNullOrWhiteSpace(component.Name))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ComponentNameRequired,
                layout.Id,
                component.Id,
                "Every layout component requires a name."));
        }

        if (component.UnitId is not null)
        {
            if (string.IsNullOrWhiteSpace(component.UnitId))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.InvalidComponentUnitId,
                    layout.Id,
                    component.Id,
                    "A component unit id must be null or name an existing unit."));
            }
            else if (!unitIds.Contains(component.UnitId))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.ComponentUnitNotFound,
                    layout.Id,
                    component.Id,
                    $"Component unit '{component.UnitId}' was not found."));
            }
        }

        if (!Enum.IsDefined(component.Kind))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.UnsupportedComponentKind,
                layout.Id,
                component.Id,
                $"Layout component kind '{component.Kind}' is unsupported."));
        }

        if (component.Transform is null ||
            !double.IsFinite(component.Transform.X) ||
            !double.IsFinite(component.Transform.Y) ||
            !double.IsFinite(component.Transform.RotationDegrees))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.InvalidTransform,
                layout.Id,
                component.Id,
                "Component transform values must be finite."));
        }

        if (component.Size is null ||
            !double.IsFinite(component.Size.Width) ||
            !double.IsFinite(component.Size.Height) ||
            component.Size.Width <= 0 ||
            component.Size.Height <= 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.InvalidSize,
                layout.Id,
                component.Id,
                "Component width and height must be finite and positive."));
        }

        if (component.VerticalEnvelope is { } verticalEnvelope &&
            (!double.IsFinite(verticalEnvelope.BaseElevation) ||
             !double.IsFinite(verticalEnvelope.Height) ||
             verticalEnvelope.Height <= 0))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.InvalidVerticalEnvelope,
                layout.Id,
                component.Id,
                "Component vertical envelope must have a finite base elevation and positive finite height."));
        }
    }

    private static void ValidateMounts(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        var byId = new Dictionary<string, LayoutComponentDefinition>(StringComparer.Ordinal);
        foreach (var component in layout.Components)
        {
            if (component is not null && !string.IsNullOrWhiteSpace(component.Id)) byId.TryAdd(component.Id, component);
        }

        foreach (var child in layout.Components)
        {
            if (child?.MountedOnComponentId is not { } parentId) continue;

            var visited = new HashSet<string>(StringComparer.Ordinal);
            var cursor = parentId;
            var returnsToChild = false;
            while (byId.TryGetValue(cursor, out var step) && visited.Add(cursor))
            {
                if (cursor == child.Id) { returnsToChild = true; break; }
                if (step.MountedOnComponentId is not { } next) break;
                cursor = next;
            }

            if (returnsToChild || parentId == child.Id)
            {
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.MountCycle, layout.Id, child.Id, $"Component '{child.Id}' is mounted on itself through its mount chain."));
                continue;
            }

            if (!byId.TryGetValue(parentId, out var parent))
            {
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.MountParentNotFound, layout.Id, child.Id, $"Component '{child.Id}' is mounted on '{parentId}', which is not in the same layout."));
                continue;
            }

            var parentOk = parent.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage;
            if (!parentOk)
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.MountParentKindUnsupported, layout.Id, child.Id, $"Mount parent '{parentId}' must be a linear or rotary stage."));

            if (child.Kind is not (LayoutComponentKind.Camera or LayoutComponentKind.Workpiece or LayoutComponentKind.LinearStage))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.MountChildKindUnsupported, layout.Id, child.Id, $"Component '{child.Id}' of kind {child.Kind} cannot be mounted."));

            if (parentOk && child.Kind == LayoutComponentKind.Camera && HasCameraAxisConflict(project, child, parent))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.MountConflictsWithCameraAxis, layout.Id, child.Id, $"Camera '{child.Id}' is driven by an axis other than the axis of mount parent '{parentId}'."));
        }
    }

    private static void ValidateGroupMembers(
        MachineLayoutDefinition layout,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (layout.Groups is null) return;

        var ids = layout.Components.Where(item => item is not null).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in layout.Groups)
        {
            foreach (var member in group?.Members ?? new List<string>())
            {
                if (member is null || !ids.Contains(member))
                    errors.Add(Error(MachineProjectLayoutValidationErrorCode.LayoutGroupMemberInvalid, layout.Id, member, $"Layout group '{group!.Id}' member '{member}' is not a component of the layout."));
                else if (!owners.Add(member))
                    errors.Add(Error(MachineProjectLayoutValidationErrorCode.LayoutGroupMemberInvalid, layout.Id, member, $"Component '{member}' belongs to more than one layout group."));
            }
        }
    }

    private static bool HasCameraAxisConflict(MachineProjectDocument project, LayoutComponentDefinition child, LayoutComponentDefinition parent)
    {
        var camera = project.Devices?.FirstOrDefault(device => device is not null && device.Id == child.BehaviorBindingId)?.Camera;
        if (camera is null) return false;

        foreach (var axisId in new[] { camera.Geometry?.AxisId, camera.NumericalInput?.AxisId })
        {
            if (!string.IsNullOrWhiteSpace(axisId) && axisId != parent.BehaviorBindingId) return true;
        }

        return false;
    }

    private static void ValidateImageSources(MachineProjectDocument project, ICollection<MachineProjectLayoutValidationError> errors)
    {
        var imageSetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var imageSet in project.ImageSets ?? new List<ImageSetDefinition>())
        {
            if (imageSet is null) continue;

            if (string.IsNullOrWhiteSpace(imageSet.Id))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.ImageSetIdRequired, null, null, "Every image set requires an id."));
            else if (!imageSetIds.Add(imageSet.Id))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.DuplicateImageSetId, null, null, $"Image set id '{imageSet.Id}' is duplicated."));
        }

        foreach (var device in project.Devices ?? new List<Devices.DeviceDefinition>())
        {
            var camera = device?.Camera;
            if (camera is null) continue;

            int sourceCount = (camera.NumericalInput != null ? 1 : 0) + (camera.SingleImageSource != null ? 1 : 0) + (camera.ImageSetId != null ? 1 : 0) + (camera.Generator != null ? 1 : 0);
            if (sourceCount >= 2)
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraInputSourceConflict, null, null, $"Camera device '{device!.Id}' must have only one input source (numericalInput, singleImageSource, imageSetId or generator)."));

            if (camera.ImageSetId != null && !imageSetIds.Contains(camera.ImageSetId))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.ImageSetNotFound, null, null, $"Camera device '{device!.Id}' refers to image set '{camera.ImageSetId}', which does not exist."));

            if (camera.Generator is { TimeoutSeconds: < 1 or > 600 })
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraGeneratorTimeoutInvalid, null, null, $"Camera device '{device!.Id}' generator timeout must be 1 to 600 seconds."));

            if (camera.ImageJudgment?.Roi2D is { } roi && !roi.IsValid())
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraImageJudgmentInvalid, null, null, $"Camera device '{device!.Id}' requires a valid Gray8 ROI within its reference frame."));

            if (camera.ImageJudgment?.MaxDefectAreaSquareMillimeters is { } maxDefectArea && !(maxDefectArea >= 0.1 && maxDefectArea <= 500))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraImageJudgmentInvalid, null, null, $"Camera device '{device!.Id}' maximum defect area must be 0.1 to 500 mm²."));

            if (camera.ImageJudgment?.HeightNominalMillimeters is { } heightNominal && !double.IsFinite(heightNominal))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraImageJudgmentInvalid, null, null, $"Camera device '{device!.Id}' height nominal must be a finite number."));

            if (camera.ImageJudgment?.HeightToleranceMillimeters is { } heightTolerance && !(double.IsFinite(heightTolerance) && heightTolerance > 0))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraImageJudgmentInvalid, null, null, $"Camera device '{device!.Id}' height tolerance must be a finite number greater than 0."));

            if (camera.ImageJudgment?.MaxInvalidRatio is { } maxInvalidRatio && !(maxInvalidRatio >= 0 && maxInvalidRatio <= 1))
                errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraImageJudgmentInvalid, null, null, $"Camera device '{device!.Id}' maximum invalid ratio must be 0 to 1."));

            CheckCameraIoChannel(project, device!.Id, camera.LightChannelId, Channels.ChannelKind.DigitalOutput, errors);
            CheckCameraIoChannel(project, device.Id, camera.TriggerInputChannelId, Channels.ChannelKind.DigitalInput, errors);
        }
    }

    private static void CheckCameraIoChannel(MachineProjectDocument project, string cameraId, string? channelId, Channels.ChannelKind expected, ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (channelId is null) return;

        bool output = expected == Channels.ChannelKind.DigitalOutput;
        var channel = (project.Channels ?? new List<Channels.ChannelDefinition>()).FirstOrDefault(item => item?.Id == channelId);
        var ioBlock = project.Devices?.FirstOrDefault(item => item is not null && (!output || item.Kind == Devices.DeviceKind.IoBlock) && item.ChannelIds.Contains(channelId));
        bool valid = channel is not null && channel.Kind == expected && ioBlock is not null;
        if (valid)
        {
            // Light must be an I/O block output; any device's input signal may trigger (spec5 777). Same unit is checked only when both layout components declare a unit.
            string? cameraUnit = FindComponentUnitId(project, cameraId);
            string? ioUnit = FindComponentUnitId(project, ioBlock!.Id);
            valid = cameraUnit is null || ioUnit is null || cameraUnit == ioUnit;
        }

        if (!valid)
            errors.Add(Error(MachineProjectLayoutValidationErrorCode.CameraLightOrTriggerChannelInvalid, null, null, output
                ? $"Camera device '{cameraId}' light channel '{channelId}' must be an output point of an I/O point block in the same unit."
                : $"Camera device '{cameraId}' trigger input channel '{channelId}' must be an input point of a device in the same unit."));
    }

    private static string? FindComponentUnitId(MachineProjectDocument project, string deviceId)
        => project.Layouts?.Where(layout => layout?.Components is not null).SelectMany(layout => layout.Components)
            .FirstOrDefault(component => component is not null && component.BehaviorBindingId == deviceId)?.UnitId;

    private static void ValidateAxisDriveSignals(MachineProjectDocument project, ICollection<MachineProjectLayoutValidationError> errors)
    {
        foreach (var axis in project.Axes ?? new List<Axes.VirtualAxisDefinition>())
        {
            if (axis?.DriveSignals is not { } signals) continue;

            CheckDriveSignal(project, axis.Id, signals.ServoOnChannelId, Channels.ChannelKind.DigitalOutput, errors);
            CheckDriveSignal(project, axis.Id, signals.InPositionChannelId, Channels.ChannelKind.DigitalInput, errors);
            CheckDriveSignal(project, axis.Id, signals.AlarmChannelId, Channels.ChannelKind.DigitalInput, errors);
            CheckDriveSignal(project, axis.Id, signals.HomedChannelId, Channels.ChannelKind.DigitalInput, errors);
        }
    }

    private static void CheckDriveSignal(MachineProjectDocument project, string axisId, string? channelId, Channels.ChannelKind expected, ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (channelId is null) return;

        var channel = (project.Channels ?? new List<Channels.ChannelDefinition>()).FirstOrDefault(item => item?.Id == channelId);
        if (channel is null || channel.Kind != expected)
        {
            string direction = expected == Channels.ChannelKind.DigitalOutput ? "output" : "input";
            errors.Add(Error(MachineProjectLayoutValidationErrorCode.AxisDriveSignalInvalid, null, null, $"Axis '{axisId}' drive signal '{channelId}' must be an existing digital {direction}."));
        }
    }

    private static void ValidateUnitLinks(
        IReadOnlyCollection<MachineStationDefinition>? stations,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        var units = new List<MachineUnitDefinition>();
        var byId = new Dictionary<string, MachineUnitDefinition>(StringComparer.Ordinal);
        foreach (var unit in stations?.Where(station => station?.Units is not null).SelectMany(station => station!.Units) ?? [])
        {
            if (unit is null) continue;
            units.Add(unit);
            if (!string.IsNullOrWhiteSpace(unit.Id)) byId.TryAdd(unit.Id, unit);
        }

        var receivers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            if (unit.ReceiveFromUnitId is { } sourceId)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                var cursor = sourceId;
                var returnsToUnit = false;
                while (byId.TryGetValue(cursor, out var step) && visited.Add(cursor))
                {
                    if (cursor == unit.Id) { returnsToUnit = true; break; }
                    if (step.ReceiveFromUnitId is not { } next) break;
                    cursor = next;
                }

                if (returnsToUnit || sourceId == unit.Id)
                    errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnitReceiveCycle, null, null, $"Unit '{unit.Id}' receives from itself through its receive chain."));
                else if (!byId.ContainsKey(sourceId))
                    errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnitReceiveSourceNotFound, null, null, $"Unit '{unit.Id}' receives from '{sourceId}', which is not a unit."));

                if (byId.ContainsKey(sourceId) && !receivers.Add(sourceId))
                    errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnitReceiveSourceShared, null, null, $"Unit '{unit.Id}' receives from '{sourceId}', which already feeds another unit."));
            }

            if (unit.SequenceGeneration?.Baseline is { } baseline)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var reported = new HashSet<string>(StringComparer.Ordinal);
                foreach (var step in baseline)
                {
                    if (step is not null && !string.IsNullOrWhiteSpace(step.Id) && !seen.Add(step.Id) && reported.Add(step.Id))
                        errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnitSequenceBaselineStepIdDuplicated, null, null, $"Unit '{unit.Id}' baseline step id '{step.Id}' is duplicated."));
                }
            }
        }
    }

    private static HashSet<string> ValidateStations(
        IReadOnlyCollection<MachineStationDefinition>? stations,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        var stationIds = new HashSet<string>(StringComparer.Ordinal);
        var unitIds = new HashSet<string>(StringComparer.Ordinal);
        if (stations is null)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.StationsRequired,
                null,
                null,
                "Station definitions cannot be null."));
            return unitIds;
        }

        foreach (MachineStationDefinition? station in stations)
        {
            if (station is null)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.StationIdRequired,
                    null,
                    null,
                    "Station entries cannot be null."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(station.Id))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.StationIdRequired,
                    null,
                    null,
                    "Every station requires a stable id."));
            }
            else if (!stationIds.Add(station.Id))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.DuplicateStationId,
                    null,
                    null,
                    $"Station id '{station.Id}' is duplicated."));
            }

            if (string.IsNullOrWhiteSpace(station.Name))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.StationNameRequired,
                    null,
                    null,
                    $"Station '{station.Id}' requires a name."));
            }

            if (station.Units is null)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.StationUnitsRequired,
                    null,
                    null,
                    $"Station '{station.Id}' unit list cannot be null."));
                continue;
            }

            foreach (MachineUnitDefinition? unit in station.Units)
            {
                if (unit is null)
                {
                    errors.Add(Error(
                        MachineProjectLayoutValidationErrorCode.UnitIdRequired,
                        null,
                        null,
                        $"Station '{station.Id}' contains a null unit."));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(unit.Id))
                {
                    errors.Add(Error(
                        MachineProjectLayoutValidationErrorCode.UnitIdRequired,
                        null,
                        null,
                        $"Every unit in station '{station.Id}' requires a stable id."));
                }
                else if (!unitIds.Add(unit.Id))
                {
                    errors.Add(Error(
                        MachineProjectLayoutValidationErrorCode.DuplicateUnitId,
                        null,
                        null,
                        $"Unit id '{unit.Id}' is duplicated."));
                }

                if (unit.RepeatCount is < 1 or > 100 || unit.SlotName is null || unit.SlotName.Length > 60
                    || unit.BaseOrigin is { } origin && (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z)))
                    errors.Add(Error(MachineProjectLayoutValidationErrorCode.InvalidTransform, null, null, $"Unit '{unit.Id}' has invalid repeat, slot name or base origin."));

                if (string.IsNullOrWhiteSpace(unit.Name))
                {
                    errors.Add(Error(
                        MachineProjectLayoutValidationErrorCode.UnitNameRequired,
                        null,
                        null,
                        $"Unit '{unit.Id}' requires a name."));
                }
            }
        }

        return unitIds;
    }

    private static MachineProjectLayoutValidationError Error(
        MachineProjectLayoutValidationErrorCode code,
        string? layoutId,
        string? componentId,
        string message) =>
        new(code, layoutId, componentId, message);
}
