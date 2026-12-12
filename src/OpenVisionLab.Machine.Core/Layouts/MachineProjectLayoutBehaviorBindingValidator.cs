using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>
/// Validates explicit layout-component links to axes, devices, channels, and
/// other layout components. It does not validate layout geometry or mutate the
/// project.
/// </summary>
public sealed class MachineProjectLayoutBehaviorBindingValidator
{
    public MachineProjectLayoutValidationResult Validate(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var errors = new List<MachineProjectLayoutValidationError>();
        var components = (project.Layouts ?? new List<MachineLayoutDefinition>())
            .Where(layout => layout is not null && layout.Components is not null)
            .SelectMany(layout => layout.Components!
                .Where(component => component is not null)
                .Select(component => (Layout: layout, Component: component!)))
            .ToArray();
        var axesById = (project.Axes ?? new List<Axes.VirtualAxisDefinition>())
            .ToLookup(axis => axis.Id ?? string.Empty, StringComparer.Ordinal);
        var devicesById = (project.Devices ?? new List<DeviceDefinition>())
            .ToLookup(device => device.Id ?? string.Empty, StringComparer.Ordinal);
        var channelsById = (project.Channels ?? new List<ChannelDefinition>())
            .ToLookup(channel => channel.Id ?? string.Empty, StringComparer.Ordinal);
        var componentsById = components.ToLookup(
            item => item.Component.Id ?? string.Empty,
            StringComparer.Ordinal);

        foreach (var (layout, component) in components)
        {
            if (component.MaterialSlots is { } slots)
            {
                string? problem = slots.Validate();
                if (component.Kind is not (LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition)) problem = "재료 자리는 투입·배출 위치에 설정하세요";
                if (slots.Kind is MaterialSlotKind.Magazine or MaterialSlotKind.Shuttle && !axesById.Contains(slots.AxisId!)) problem = "매거진·셔틀 축을 찾을 수 없습니다";
                if (slots.Kind == MaterialSlotKind.Shuttle && !layout.Components.Any(part => part.Id == component.MaterialConveyorId
                    && part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == slots.AxisId && part.UnitId == component.UnitId))
                    problem = "셔틀 투입 위치의 운반 축과 원점 확인 축을 맞추세요";
                if (new[] { slots.PresentInputId, slots.TransferInputId, slots.RetractedInputId, slots.ConfirmationInputId }
                    .Any(id => id is not null && channelsById[id].FirstOrDefault()?.Kind != ChannelKind.DigitalInput)) problem = "재료 자리의 확인 신호는 디지털 입력이어야 합니다";
                if (slots.Kind == MaterialSlotKind.Buffer && (slots.ReceivingUnitId == component.UnitId
                    || !project.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == slots.ReceivingUnitId))) problem = "서로 다른 보내는 유닛과 받는 유닛을 선택하세요";
                if (slots.ReceivingRobotId is { } receiver && (!devicesById[receiver].Any(device => device.Robot is not null)
                    || !layout.Components.Any(part => part.BehaviorBindingId == receiver && part.UnitId == slots.ReceivingUnitId))) problem = "받는 유닛의 로봇을 선택하세요";
                if (slots.SampleCameraIds?.Any(id => id is not ("" or "*") && !devicesById[id].Any(device => device.Camera is not null)) == true)
                    problem = "제품별 시편의 검사 카메라를 찾을 수 없습니다";
                if (problem is not null) errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding, layout.Id, component.Id, problem));
            }
            if (!Enum.IsDefined(component.Kind))
            {
                continue;
            }

            switch (component.Kind)
            {
                case LayoutComponentKind.MachineFrame:
                    if (!string.IsNullOrWhiteSpace(component.BehaviorBindingId))
                    {
                        errors.Add(Error(
                            MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding,
                            layout.Id,
                            component.Id,
                            "MachineFrame does not support a behavior binding."));
                    }
                    break;

                case LayoutComponentKind.LinearStage:
                    ValidateStageBinding(
                        layout,
                        component,
                        axesById,
                        Axes.AxisKind.Linear,
                        MachineProjectLayoutValidationErrorCode.AxisBindingMustBeLinear,
                        errors);
                    break;

                case LayoutComponentKind.RotaryStage:
                    ValidateStageBinding(
                        layout,
                        component,
                        axesById,
                        Axes.AxisKind.Rotary,
                        MachineProjectLayoutValidationErrorCode.AxisBindingMustBeRotary,
                        errors);
                    break;

                case LayoutComponentKind.DigitalSensor:
                    ValidateDigitalSensorBinding(
                        layout,
                        component,
                        devicesById,
                        channelsById,
                        componentsById,
                        errors);
                    break;

                case LayoutComponentKind.PneumaticCylinder:
                    ValidatePneumaticCylinderBinding(
                        layout,
                        component,
                        devicesById,
                        channelsById,
                        errors);
                    break;

                case LayoutComponentKind.Conveyor:
                    ValidateConveyorBinding(
                        layout,
                        component,
                        devicesById,
                        channelsById,
                        errors);
                    break;

                case LayoutComponentKind.Workpiece:
                    ValidateWorkpieceBinding(
                        layout,
                        component,
                        devicesById,
                        componentsById,
                        errors);
                    break;

                case LayoutComponentKind.DigitalIo:
                    var ioBlock = devicesById[component.BehaviorBindingId ?? string.Empty].FirstOrDefault();
                    if (ioBlock is { Kind: DeviceKind.IoBlock })
                    {
                        var points = ioBlock.ChannelIds ?? new List<string>();
                        if (points.Count == 0 || points.Distinct(StringComparer.Ordinal).Count() != points.Count
                            || points.Any(pointId => channelsById[pointId ?? string.Empty].FirstOrDefault() is not { Kind: ChannelKind.DigitalInput or ChannelKind.DigitalOutput or ChannelKind.AnalogInput }))
                        {
                            errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding, layout.Id, component.Id, "I/O point block requires one or more declared digital or analog input channels."));
                        }
                        break;
                    }

                    var ioChannels = channelsById[component.BehaviorBindingId ?? string.Empty].ToArray();
                    if (ioChannels.Length != 1 || ioChannels[0].Kind is not (ChannelKind.DigitalInput or ChannelKind.DigitalOutput))
                    {
                        errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding, layout.Id, component.Id, "Digital I/O requires exactly one declared digital channel."));
                    }
                    break;

                case LayoutComponentKind.Camera:
                    ValidateCameraBinding(layout, component, devicesById, errors);
                    break;

                case LayoutComponentKind.Robot:
                    ValidateRobotBinding(layout, component, devicesById, channelsById, errors);
                    break;

                case LayoutComponentKind.FeedPosition:
                case LayoutComponentKind.ExitPosition:
                    if (!string.IsNullOrWhiteSpace(component.BehaviorBindingId))
                        errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding, layout.Id, component.Id, "Material positions use the owning unit slot, not a device behavior binding."));
                    if (component.MaterialConveyorId is { } conveyorId && !layout.Components.Any(candidate => candidate.Id == conveyorId
                        && (candidate.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.LinearStage && candidate.UnitId == component.UnitId
                            || candidate.Kind == LayoutComponentKind.RotaryStage && devicesById.SelectMany(group => group).Any(device => device.IndexTable?.RotaryStageComponentId == conveyorId))))
                        errors.Add(Error(MachineProjectLayoutValidationErrorCode.WorkpieceCarrierMustBeConveyor, layout.Id, component.Id, "Material position conveyor must belong to the same layout and unit."));
                    // The feed angle around the table center sets where the product starts, so the feed must lie near the table radius.
                    if (component.Kind == LayoutComponentKind.FeedPosition && component.MaterialConveyorId is { } tableStageId
                        && devicesById.SelectMany(group => group).FirstOrDefault(device => device.IndexTable?.RotaryStageComponentId == tableStageId)?.IndexTable is { } indexTable
                        && layout.Components.FirstOrDefault(candidate => candidate.Id == tableStageId) is { } tableStage
                        && !indexTable.IsFeedDistanceAllowed(Math.Sqrt(Math.Pow(component.Transform.X - tableStage.Transform.X, 2) + Math.Pow(component.Transform.Y - tableStage.Transform.Y, 2))))
                        errors.Add(Error(MachineProjectLayoutValidationErrorCode.WorkpieceCarrierMustBeConveyor, layout.Id, component.Id, "Feed position must lie near the index table radius."));
                    if (component.MaterialRoute is { } route && (component.Kind != LayoutComponentKind.ExitPosition || route is not ("auto" or "COMMON" or "OK" or "NG")))
                        errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding, layout.Id, component.Id, "Exit route must be auto, OK or NG."));
                    break;
            }
        }

        return new MachineProjectLayoutValidationResult(errors);
    }

    private static void ValidateStageBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, Axes.VirtualAxisDefinition> axesById,
        Axes.AxisKind expectedAxisKind,
        MachineProjectLayoutValidationErrorCode kindMismatchCode,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        string stageKind = component.Kind.ToString();
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.MissingBehaviorBinding,
                layout.Id,
                component.Id,
                $"{stageKind} requires an axis behavior binding."));
            return;
        }

        var matchingAxes = axesById[component.BehaviorBindingId].Take(2).ToArray();
        if (matchingAxes.Length == 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AxisBindingNotFound,
                layout.Id,
                component.Id,
                $"{stageKind} axis '{component.BehaviorBindingId}' was not found."));
        }
        else if (matchingAxes.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"{stageKind} axis binding '{component.BehaviorBindingId}' is ambiguous."));
        }
        else if (matchingAxes[0].Kind != expectedAxisKind)
        {
            errors.Add(Error(
                kindMismatchCode,
                layout.Id,
                component.Id,
                $"{stageKind} binding '{component.BehaviorBindingId}' must identify a {expectedAxisKind} axis."));
        }
    }

    private static void ValidateDigitalSensorBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, DeviceDefinition> devicesById,
        ILookup<string, ChannelDefinition> channelsById,
        ILookup<string, (MachineLayoutDefinition Layout, LayoutComponentDefinition Component)> componentsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.MissingBehaviorBinding,
                layout.Id,
                component.Id,
                "DigitalSensor requires a sensor-device behavior binding."));
            return;
        }

        var matchingDevices = devicesById[component.BehaviorBindingId].Take(2).ToArray();
        if (matchingDevices.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"DigitalSensor device binding '{component.BehaviorBindingId}' is ambiguous."));
            return;
        }

        var device = matchingDevices.SingleOrDefault();
        if (device is not { Kind: DeviceKind.Sensor, Sensor: not null })
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.SensorDeviceBindingInvalid,
                layout.Id,
                component.Id,
                $"DigitalSensor binding '{component.BehaviorBindingId}' must identify a Sensor device with sensor settings."));
            return;
        }

        ValidateSensorDefinition(
            layout,
            component,
            device.Sensor,
            channelsById,
            componentsById,
            errors);
    }

    private static void ValidateSensorDefinition(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        DigitalSensorDefinition sensor,
        ILookup<string, ChannelDefinition> channelsById,
        ILookup<string, (MachineLayoutDefinition Layout, LayoutComponentDefinition Component)> componentsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(sensor.OutputChannelId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.SensorOutputChannelRequired,
                layout.Id,
                component.Id,
                "Digital sensor output channel id is required."));
        }
        else
        {
            var matchingChannels = channelsById[sensor.OutputChannelId].Take(2).ToArray();
            if (matchingChannels.Length == 0)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.SensorOutputChannelNotFound,
                    layout.Id,
                    component.Id,
                    $"Digital sensor output channel '{sensor.OutputChannelId}' was not found."));
            }
            else if (matchingChannels.Length > 1)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                    layout.Id,
                    component.Id,
                    $"Digital sensor output channel '{sensor.OutputChannelId}' is ambiguous."));
            }
            else if (matchingChannels[0].Kind != ChannelKind.DigitalInput)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.SensorOutputChannelMustBeDigitalInput,
                    layout.Id,
                    component.Id,
                    $"Digital sensor output channel '{sensor.OutputChannelId}' must be a DigitalInput."));
            }
        }

        if (sensor.DetectAllProducts == true)
        {
            // The explicit all-products mode has no single component reference.
        }
        else if (string.IsNullOrWhiteSpace(sensor.TargetComponentId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.SensorTargetComponentRequired,
                layout.Id,
                component.Id,
                "Digital sensor target component id is required."));
        }
        else
        {
            var matchingComponents = componentsById[sensor.TargetComponentId].Take(2).ToArray();
            if (matchingComponents.Length == 0)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.SensorTargetComponentNotFound,
                    layout.Id,
                    component.Id,
                    $"Digital sensor target component '{sensor.TargetComponentId}' was not found."));
            }
            else if (matchingComponents.Length > 1)
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                    layout.Id,
                    component.Id,
                    $"Digital sensor target component '{sensor.TargetComponentId}' is ambiguous."));
            }
            else if (!string.Equals(
                         matchingComponents[0].Layout.Id,
                         layout.Id,
                         StringComparison.Ordinal))
            {
                errors.Add(Error(
                    MachineProjectLayoutValidationErrorCode.SensorTargetComponentMustBeInSameLayout,
                    layout.Id,
                    component.Id,
                    $"Digital sensor target component '{sensor.TargetComponentId}' must be in the same layout."));
            }
        }

        if (sensor.DetectionCenterY is { } centerY && !double.IsFinite(centerY))
        {
            errors.Add(Error(MachineProjectLayoutValidationErrorCode.SensorDetectionCenterInvalid, layout.Id, component.Id, "Digital sensor detection center Y must be finite."));
        }

        if (sensor.OnDelayMilliseconds < 0 || sensor.OffDelayMilliseconds < 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.SensorDelayInvalid,
                layout.Id,
                component.Id,
                "Digital sensor on/off delays cannot be negative."));
        }
    }

    private static void ValidatePneumaticCylinderBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, DeviceDefinition> devicesById,
        ILookup<string, ChannelDefinition> channelsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.MissingBehaviorBinding,
                layout.Id,
                component.Id,
                "PneumaticCylinder requires a cylinder-device behavior binding."));
            return;
        }

        var matchingDevices = devicesById[component.BehaviorBindingId].Take(2).ToArray();
        if (matchingDevices.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"PneumaticCylinder device binding '{component.BehaviorBindingId}' is ambiguous."));
            return;
        }

        var device = matchingDevices.SingleOrDefault();
        if (device is not { Kind: DeviceKind.Cylinder, Cylinder: not null })
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderDeviceBindingInvalid,
                layout.Id,
                component.Id,
                $"PneumaticCylinder binding '{component.BehaviorBindingId}' must identify a Cylinder device with cylinder settings."));
            return;
        }

        var cylinder = device.Cylinder;
        ValidateCylinderChannel(
            layout,
            component,
            cylinder.ExtendCommandChannelId,
            ChannelKind.DigitalOutput,
            "extend command",
            channelsById,
            errors);
        ValidateCylinderChannel(
            layout,
            component,
            cylinder.ExtendedSensorChannelId,
            ChannelKind.DigitalInput,
            "extended sensor",
            channelsById,
            errors);
        ValidateCylinderChannel(
            layout,
            component,
            cylinder.RetractedSensorChannelId,
            ChannelKind.DigitalInput,
            "retracted sensor",
            channelsById,
            errors);

        var channelIds = new[]
        {
            cylinder.ExtendCommandChannelId,
            cylinder.ExtendedSensorChannelId,
            cylinder.RetractedSensorChannelId
        };
        if (channelIds.All(id => !string.IsNullOrWhiteSpace(id))
            && channelIds.Distinct(StringComparer.Ordinal).Count() != channelIds.Length)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderChannelIdsMustBeDistinct,
                layout.Id,
                component.Id,
                "Cylinder command, extended sensor, and retracted sensor channels must be distinct."));
        }

        if (cylinder.ExtendDurationMilliseconds <= 0 || cylinder.RetractDurationMilliseconds <= 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderDurationInvalid,
                layout.Id,
                component.Id,
                "Cylinder extend and retract durations must be positive."));
        }

        if (cylinder.ExtendedSensorDelayMilliseconds < 0
            || cylinder.RetractedSensorDelayMilliseconds < 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderSensorDelayInvalid,
                layout.Id,
                component.Id,
                "Cylinder end-position sensor delays cannot be negative."));
        }

        if (!double.IsFinite(cylinder.Stroke) || cylinder.Stroke <= 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderStrokeInvalid,
                layout.Id,
                component.Id,
                "Cylinder stroke must be finite and positive."));
        }
    }

    private static void ValidateCylinderChannel(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        string channelId,
        ChannelKind expectedKind,
        string role,
        ILookup<string, ChannelDefinition> channelsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(channelId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderChannelIdRequired,
                layout.Id,
                component.Id,
                $"Cylinder {role} channel id is required."));
            return;
        }

        var matchingChannels = channelsById[channelId].Take(2).ToArray();
        if (matchingChannels.Length == 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CylinderChannelNotFound,
                layout.Id,
                component.Id,
                $"Cylinder {role} channel '{channelId}' was not found."));
        }
        else if (matchingChannels.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"Cylinder {role} channel '{channelId}' is ambiguous."));
        }
        else if (matchingChannels[0].Kind != expectedKind)
        {
            errors.Add(Error(
                expectedKind == ChannelKind.DigitalOutput
                    ? MachineProjectLayoutValidationErrorCode.CylinderCommandMustBeDigitalOutput
                    : MachineProjectLayoutValidationErrorCode.CylinderFeedbackMustBeDigitalInput,
                layout.Id,
                component.Id,
                $"Cylinder {role} channel '{channelId}' must be a {expectedKind}."));
        }
    }

    private static void ValidateConveyorBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, DeviceDefinition> devicesById,
        ILookup<string, ChannelDefinition> channelsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.MissingBehaviorBinding,
                layout.Id,
                component.Id,
                "Conveyor requires a conveyor-device behavior binding."));
            return;
        }

        var matchingDevices = devicesById[component.BehaviorBindingId].Take(2).ToArray();
        if (matchingDevices.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"Conveyor device binding '{component.BehaviorBindingId}' is ambiguous."));
            return;
        }

        var device = matchingDevices.SingleOrDefault();
        if (device is not { Kind: DeviceKind.Conveyor, Conveyor: not null })
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ConveyorDeviceBindingInvalid,
                layout.Id,
                component.Id,
                $"Conveyor binding '{component.BehaviorBindingId}' must identify a Conveyor device with conveyor settings."));
            return;
        }

        var conveyor = device.Conveyor;
        ValidateConveyorChannel(
            layout,
            component,
            conveyor.RunCommandChannelId,
            "run command",
            channelsById,
            errors);
        ValidateConveyorChannel(
            layout,
            component,
            conveyor.ReverseCommandChannelId,
            "reverse command",
            channelsById,
            errors);

        if (!string.IsNullOrWhiteSpace(conveyor.RunCommandChannelId)
            && !string.IsNullOrWhiteSpace(conveyor.ReverseCommandChannelId)
            && string.Equals(
                conveyor.RunCommandChannelId,
                conveyor.ReverseCommandChannelId,
                StringComparison.Ordinal))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ConveyorChannelIdsMustBeDistinct,
                layout.Id,
                component.Id,
                "Conveyor run and reverse command channels must be distinct."));
        }

        if (!double.IsFinite(conveyor.SpeedUnitsPerSecond) || conveyor.SpeedUnitsPerSecond <= 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ConveyorSpeedInvalid,
                layout.Id,
                component.Id,
                "Conveyor speed must be finite and positive."));
        }
    }

    private static void ValidateConveyorChannel(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        string channelId,
        string role,
        ILookup<string, ChannelDefinition> channelsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(channelId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ConveyorChannelIdRequired,
                layout.Id,
                component.Id,
                $"Conveyor {role} channel id is required."));
            return;
        }

        var matchingChannels = channelsById[channelId].Take(2).ToArray();
        if (matchingChannels.Length == 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ConveyorChannelNotFound,
                layout.Id,
                component.Id,
                $"Conveyor {role} channel '{channelId}' was not found."));
        }
        else if (matchingChannels.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"Conveyor {role} channel '{channelId}' is ambiguous."));
        }
        else if (matchingChannels[0].Kind != ChannelKind.DigitalOutput)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.ConveyorCommandMustBeDigitalOutput,
                layout.Id,
                component.Id,
                $"Conveyor {role} channel '{channelId}' must be a DigitalOutput."));
        }
    }

    private static void ValidateWorkpieceBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, DeviceDefinition> devicesById,
        ILookup<string, (MachineLayoutDefinition Layout, LayoutComponentDefinition Component)> componentsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.MissingBehaviorBinding,
                layout.Id,
                component.Id,
                "Workpiece requires a workpiece-device behavior binding."));
            return;
        }

        var matchingDevices = devicesById[component.BehaviorBindingId].Take(2).ToArray();
        if (matchingDevices.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"Workpiece device binding '{component.BehaviorBindingId}' is ambiguous."));
            return;
        }

        var device = matchingDevices.SingleOrDefault();
        if (device is not { Kind: DeviceKind.Workpiece, Workpiece: not null })
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.WorkpieceDeviceBindingInvalid,
                layout.Id,
                component.Id,
                $"Workpiece binding '{component.BehaviorBindingId}' must identify a Workpiece device with workpiece settings."));
            return;
        }

        var workpiece = device.Workpiece;
        if (string.IsNullOrWhiteSpace(workpiece.Type))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.WorkpieceTypeRequired,
                layout.Id,
                component.Id,
                "Workpiece type is required."));
        }

        if (!Enum.IsDefined(workpiece.InspectionState))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.WorkpieceInspectionStateInvalid,
                layout.Id,
                component.Id,
                $"Workpiece inspection state '{workpiece.InspectionState}' is unsupported."));
        }

        if (string.IsNullOrWhiteSpace(workpiece.ConveyorComponentId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.WorkpieceConveyorComponentRequired,
                layout.Id,
                component.Id,
                "Workpiece conveyor component id is required."));
            return;
        }

        var matchingComponents = componentsById[workpiece.ConveyorComponentId].Take(2).ToArray();
        if (matchingComponents.Length == 0)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.WorkpieceConveyorComponentNotFound,
                layout.Id,
                component.Id,
                $"Workpiece conveyor component '{workpiece.ConveyorComponentId}' was not found."));
        }
        else if (matchingComponents.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"Workpiece conveyor component '{workpiece.ConveyorComponentId}' is ambiguous."));
        }
        else if (matchingComponents[0].Component.Kind != LayoutComponentKind.Conveyor
                 || !string.Equals(matchingComponents[0].Layout.Id, layout.Id, StringComparison.Ordinal))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.WorkpieceCarrierMustBeConveyor,
                layout.Id,
                component.Id,
                $"Workpiece carrier '{workpiece.ConveyorComponentId}' must identify a Conveyor in the same layout."));
        }
    }

    private static void ValidateCameraBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, DeviceDefinition> devicesById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId))
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.MissingBehaviorBinding,
                layout.Id,
                component.Id,
                "Camera requires a virtual-camera behavior binding."));
            return;
        }

        var matchingDevices = devicesById[component.BehaviorBindingId].Take(2).ToArray();
        if (matchingDevices.Length > 1)
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.AmbiguousBehaviorBinding,
                layout.Id,
                component.Id,
                $"Camera device binding '{component.BehaviorBindingId}' is ambiguous."));
            return;
        }

        if (matchingDevices.SingleOrDefault() is not { Kind: DeviceKind.Camera })
        {
            errors.Add(Error(
                MachineProjectLayoutValidationErrorCode.CameraDeviceBindingInvalid,
                layout.Id,
                component.Id,
                $"Camera binding '{component.BehaviorBindingId}' must identify a Camera device."));
        }
    }

    private static void ValidateRobotBinding(
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component,
        ILookup<string, DeviceDefinition> devicesById,
        ILookup<string, ChannelDefinition> channelsById,
        ICollection<MachineProjectLayoutValidationError> errors)
    {
        var devices = devicesById[component.BehaviorBindingId ?? string.Empty].Take(2).ToArray();
        string? problem = devices.Length != 1 || devices[0] is not { Kind: DeviceKind.Robot, Robot: not null }
            ? $"Robot binding '{component.BehaviorBindingId}' must identify one Robot device with robot settings."
            : RobotSettingsProblem(devices[0].Robot!, channelsById);
        if (problem is not null)
        {
            errors.Add(Error(MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding, layout.Id, component.Id, problem));
        }
    }

    private static string? RobotSettingsProblem(RobotDefinition robot, ILookup<string, ChannelDefinition> channelsById)
    {
        var points = robot.Points ?? new List<RobotPointDefinition>();
        if (points.Count == 0 || points.Any(point => point is null || string.IsNullOrWhiteSpace(point.Id))
            || points.Select(point => point.Id).Distinct(StringComparer.Ordinal).Count() != points.Count)
        {
            return "Robot requires one or more taught points with unique ids.";
        }

        if (points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y)) || !double.IsFinite(robot.Speed) || robot.Speed <= 0)
        {
            return "Robot requires finite point coordinates and a finite speed greater than zero.";
        }

        bool IsKind(string? channelId, ChannelKind kind) => channelsById[channelId ?? string.Empty].FirstOrDefault() is { } channel && channel.Kind == kind;
        return points.All(point => IsKind(point.MoveCommandChannelId, ChannelKind.DigitalOutput)) && IsKind(robot.GripCommandChannelId, ChannelKind.DigitalOutput)
            && IsKind(robot.InPositionChannelId, ChannelKind.DigitalInput) && IsKind(robot.GrippedChannelId, ChannelKind.DigitalInput)
            ? null
            : "Robot move and grip commands must be declared DigitalOutput channels; in-position and gripped must be declared DigitalInput channels.";
    }

    private static MachineProjectLayoutValidationError Error(
        MachineProjectLayoutValidationErrorCode code,
        string? layoutId,
        string? componentId,
        string message) =>
        new(code, layoutId, componentId, message);
}
