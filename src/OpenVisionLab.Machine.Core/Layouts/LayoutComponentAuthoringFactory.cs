using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Models;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>
/// Creates one authored layout component and any bound project artifacts it requires.
/// It does not choose placement or validate the complete project graph.
/// </summary>
public sealed class LayoutComponentAuthoringFactory
{
    public LayoutComponentDefinition? TryCreate(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        LayoutComponentKind kind,
        string? selectedComponentId,
        out LayoutComponentAuthoringFailure? failure,
        NumericalCameraInputKind? cameraInputKind = null,
        string? unitId = null,
        string? presetId = null, double? worldX = null, double? worldY = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(layout);

        failure = null;
        var custom = presetId?.StartsWith("user-", StringComparison.Ordinal) == true
            ? project.CustomEquipmentTypes?.FirstOrDefault(type => type.Id == presetId && type.IsUsable)
            : null;
        var preset = presetId is null ? null : LayoutComponentPresetCatalog.Find(presetId) ?? custom?.CreatePreset();
        if (presetId is not null && (preset is null || preset.Kind != kind || cameraInputKind is { } requested && preset.CameraInputKind is { } presetInput && requested != presetInput))
        {
            failure = new(LayoutComponentAuthoringFailureKind.UnsupportedComponentKind);
            return null;
        }

        cameraInputKind ??= preset?.CameraInputKind;
        var previousAxisCount = project.Axes.Count;
        var previousDeviceCount = project.Devices.Count;
        var created = kind switch
        {
            LayoutComponentKind.MachineFrame => CreateMachineFrame(project),
            LayoutComponentKind.DigitalIo => CreateDigitalIo(project, preset),
            LayoutComponentKind.LinearStage => CreateAxisStage(project, layout, AxisKind.Linear, reuseUnplaced: custom is null),
            LayoutComponentKind.RotaryStage => CreateAxisStage(project, layout, AxisKind.Rotary),
            LayoutComponentKind.DigitalSensor => CreateDigitalSensor(
                project,
                layout,
                selectedComponentId,
                out failure,
                unitId, worldX, worldY),
            LayoutComponentKind.PneumaticCylinder => CreatePneumaticCylinder(project),
            LayoutComponentKind.Conveyor => CreateConveyor(project),
            LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition => CreateMaterialPosition(project, kind),
            LayoutComponentKind.Workpiece => CreateWorkpiece(project, layout, out failure),
            LayoutComponentKind.Camera => CreateCamera(project, layout, out failure, cameraInputKind, layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.LinearStage && string.Equals(item.Id, selectedComponentId, StringComparison.Ordinal)), reuseUnplaced: custom is null),
            LayoutComponentKind.Robot => CreateRobot(project, layout, unitId),
            _ => null
        } ?? SetUnsupportedFailure(ref failure);
        if (created is null) return null;
        var envelope = kind switch
        {
            LayoutComponentKind.LinearStage => (0d, 33d),
            LayoutComponentKind.PneumaticCylinder => (0d, 28d),
            LayoutComponentKind.Camera => (0d, 125d),
            LayoutComponentKind.Conveyor => (-4d, 18d),
            LayoutComponentKind.DigitalSensor => (0d, 44d),
            LayoutComponentKind.Robot => (0d, 140d),
            _ => (created.VerticalEnvelope?.BaseElevation ?? 0, created.VerticalEnvelope?.Height ?? 0)
        };
        if (envelope.Item2 > 0)
        {
            if (BaseSize(kind) is { } baseSize) created.Size = new Size2D { Width = baseSize.Width, Height = baseSize.Height };
            created.VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = envelope.Item1, Height = envelope.Item2 };
        }
        if (preset is { IsDefault: false }) ApplyPreset(project, created, preset, previousAxisCount, previousDeviceCount);
        if (custom is not null) ApplyCustomSignalNames(project, created, custom);
        return created;
    }

    private static void ApplyCustomSignalNames(MachineProjectDocument project, LayoutComponentDefinition component, CustomEquipmentTypeDefinition custom)
    {
        var device = project.Devices.FirstOrDefault(candidate => candidate.Id == component.BehaviorBindingId);
        var axis = project.Axes.FirstOrDefault(candidate => candidate.Id == component.BehaviorBindingId);
        string?[] channelIds = custom.Action switch
        {
            CustomEquipmentAction.Actuator =>
                new[] { device?.Cylinder?.ExtendCommandChannelId, device?.Cylinder?.ExtendedSensorChannelId, device?.Cylinder?.RetractedSensorChannelId },
            CustomEquipmentAction.Sensor => [device?.Sensor?.OutputChannelId],
            CustomEquipmentAction.Conveyor => [device?.Conveyor?.RunCommandChannelId],
            CustomEquipmentAction.Axis =>
                [axis?.DriveSignals?.ServoOnChannelId, axis?.DriveSignals?.InPositionChannelId, axis?.DriveSignals?.AlarmChannelId, axis?.DriveSignals?.HomedChannelId],
            CustomEquipmentAction.IoBlock or CustomEquipmentAction.DigitalInput or CustomEquipmentAction.DigitalOutput =>
                device?.ChannelIds.ToArray() ?? [],
            _ => []
        };
        var names = custom.Action == CustomEquipmentAction.IoBlock ? (custom.IoPoints ?? []).Select(point => point.Name) : custom.SignalNames;
        foreach (var (channelId, name) in channelIds.Zip(names))
        {
            if (!string.IsNullOrWhiteSpace(name) && project.Channels.FirstOrDefault(channel => channel.Id == channelId) is { } channel)
                channel.Name = name;
        }
    }

    /// <summary>
    /// Footprint (width × depth, mm) of a component the library creates, before and after its preset. The drop preview
    /// reads this so the box it draws is the size TryCreate produces. Kinds without a fixed footprint return null.
    /// </summary>
    public static (double Width, double Height)? GetDefaultSize(LayoutComponentKind kind, string? presetId = null)
    {
        if (BaseSize(kind) is not { } size) return null;
        var preset = presetId is null ? null : LayoutComponentPresetCatalog.Find(presetId);
        return preset is null || preset.Kind != kind ? size : ApplyPresetSize(size, preset);
    }

    // spec5:758 끄는 중 카메라 바닥 FOV 점선 상자: 2D 120 × 90, 3D 높이 센서 100 × 75(폭 × 높이, mm). 입력 종류를 모르면 2D.
    public static (double Width, double Height)? GetDefaultCameraFov(NumericalCameraInputKind? inputKind) =>
        inputKind == NumericalCameraInputKind.HeightMap3D ? (100d, 75d) : (120d, 90d);

    // spec5:714 컨베이어 600 × 120, spec5:717 센서 감지 영역 20 × 120(Size가 감지 영역이다). 생성부와 미리보기가 함께 읽는 유일한 표다.
    private static (double Width, double Height)? BaseSize(LayoutComponentKind kind) => kind switch
    {
        LayoutComponentKind.LinearStage => (90d, 38d),
        LayoutComponentKind.PneumaticCylinder => (58d, 32d),
        LayoutComponentKind.Camera => (52d, 67d),
        LayoutComponentKind.Conveyor => (600d, 120d),
        LayoutComponentKind.DigitalSensor => (20d, 120d),
        LayoutComponentKind.Robot => (60d, 60d),
        LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition => (80d, 40d), // spec5:809 투입 · 배출 영역 80(Size.Width가 영역 폭)
        LayoutComponentKind.DigitalIo => (25d, 24d),
        LayoutComponentKind.RotaryStage => (72d, 72d),
        _ => null
    };

    private static (double Width, double Height) ApplyPresetSize((double Width, double Height) size, LayoutComponentPreset preset)
    {
        if (preset.ZoneWidth is { } zoneWidth) size.Width = zoneWidth;
        if (preset.ConveyorLength is { } length) size.Width = length;
        if (preset.IndexStationCount is not null) size = (IndexPlateSide(preset.IndexRadius ?? 160), IndexPlateSide(preset.IndexRadius ?? 160));
        return size;
    }

    // Stations sit on the index radius, so the drawn table plate covers radius + 40 mm on each side.
    private static double IndexPlateSide(double radius) => 2 * (radius + IndexTableDefinition.DiscMarginMm);

    private static void ApplyPreset(MachineProjectDocument project, LayoutComponentDefinition created, LayoutComponentPreset preset, int previousAxisCount, int previousDeviceCount)
    {
        created.Preset = preset.Id;
        created.Name = $"{preset.EnglishName} {created.Id[(created.Id.LastIndexOf('-') + 1)..]}";
        var presetSize = ApplyPresetSize((created.Size.Width, created.Size.Height), preset);
        created.Size = new Size2D { Width = presetSize.Width, Height = presetSize.Height };

        // A reused unbound axis or camera device is user data, so only objects created by this call are overwritten.
        var axis = project.Axes.Skip(previousAxisCount).FirstOrDefault(item => item.Id == created.BehaviorBindingId);
        if (axis is not null)
        {
            if (preset.MaxVelocity is { } maxVelocity) axis.MaxVelocity = maxVelocity;
            if (preset.SoftLimitMin is { } softMin) axis.SoftLimitMin = softMin;
            if (preset.SoftLimitMax is { } softMax) axis.SoftLimitMax = softMax;
            RenameDriveSignal(project, axis.DriveSignals?.ServoOnChannelId, axis.Name, preset.ServoOnSignalName);
            RenameDriveSignal(project, axis.DriveSignals?.AlarmChannelId, axis.Name, preset.AlarmSignalName);
        }

        if (preset.IndexStationCount is { } stationCount) AddIndexTable(project, created, stationCount, preset.IndexRadius ?? 160);

        var device = project.Devices.Skip(previousDeviceCount).FirstOrDefault(item => item.Id == created.BehaviorBindingId);
        if (device is null) return;
        device.Name = created.Name;
        if (device.Cylinder is { } cylinder)
        {
            if (preset.Stroke is { } stroke) cylinder.Stroke = stroke;
            if (preset.TravelMilliseconds is { } travel)
            {
                var step = Math.Max(1, project.Simulation.FixedStepMilliseconds);
                cylinder.ExtendDurationMilliseconds = cylinder.RetractDurationMilliseconds = Math.Max(1, (int)Math.Round(travel / (double)step)) * step;
            }
        }

        if (device.Sensor is { } sensor && preset.DetectionDelayMilliseconds is { } delay)
        {
            sensor.OnDelayMilliseconds = sensor.OffDelayMilliseconds = delay;
            sensor.UseMillisecondDelays = true;
        }

        if (device.Conveyor is { } conveyor && preset.ConveyorSpeed is { } speed) conveyor.SpeedUnitsPerSecond = speed;
        if (device.Camera?.NumericalInput is { } input)
            device.Camera.NumericalInput = input with { FieldOfView = preset.FieldOfView ?? input.FieldOfView, FieldOfViewHeight = preset.FieldOfViewHeight ?? input.FieldOfViewHeight };
        if (device.Camera is { } scanCamera && preset.ScanLength is { } scanLength) scanCamera.ScanLength = scanLength;
    }

    // The stage component keeps the axis as its binding; the index table is a separate device that references the stage.
    private static void AddIndexTable(MachineProjectDocument project, LayoutComponentDefinition stage, int stationCount, double radius)
    {
        stage.Size = new Size2D { Width = IndexPlateSide(radius), Height = IndexPlateSide(radius) };
        var commandId = $"do.{stage.Id}.index";
        var inPositionId = $"di.{stage.Id}.in-position";
        var homeId = $"di.{stage.Id}.home";
        project.Channels.Add(new ChannelDefinition { Id = commandId, Name = $"{stage.Name} Index Command", Kind = ChannelKind.DigitalOutput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = inPositionId, Name = $"{stage.Name} In Position", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = homeId, Name = $"{stage.Name} Home", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        project.Devices.Add(new DeviceDefinition
        {
            Id = $"device.{stage.Id}",
            Name = stage.Name,
            Kind = DeviceKind.IndexTable,
            MountPosition = new Coordinate3D(stage.Transform.X, stage.Transform.Y, 0),
            ChannelIds = { commandId, inPositionId, homeId },
            IndexTable = new IndexTableDefinition
            {
                RotaryStageComponentId = stage.Id,
                StationCount = stationCount,
                Radius = radius,
                IndexCommandChannelId = commandId,
                InPositionChannelId = inPositionId,
                HomeChannelId = homeId
            }
        });
    }

    private static void RenameDriveSignal(MachineProjectDocument project, string? channelId, string axisName, string? signalName)
    {
        if (channelId is null || signalName is null) return;
        var channel = project.Channels.FirstOrDefault(item => item.Id == channelId);
        if (channel is not null) channel.Name = $"{axisName} {signalName}";
    }

    private static LayoutComponentDefinition CreateMaterialPosition(MachineProjectDocument project, LayoutComponentKind kind)
    {
        var prefix = kind == LayoutComponentKind.FeedPosition ? "feed-position" : "exit-position";
        var ordinal = NextOrdinal(prefix, AllLayoutComponentIds(project));
        return new LayoutComponentDefinition
        {
            Id = $"{prefix}-{ordinal}",
            Name = kind == LayoutComponentKind.FeedPosition ? $"Feed position {ordinal}" : $"Exit position {ordinal}",
            Kind = kind,
            Transform = new Transform2D(),
            Size = new Size2D { Width = BaseSize(kind)!.Value.Width, Height = BaseSize(kind)!.Value.Height },
            VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = 0, Height = 20 },
            ZIndex = 25
        };
    }

    private static LayoutComponentDefinition? SetUnsupportedFailure(
        ref LayoutComponentAuthoringFailure? failure)
    {
        failure ??= new(LayoutComponentAuthoringFailureKind.UnsupportedComponentKind);
        return null;
    }

    private static LayoutComponentDefinition CreateDigitalIo(MachineProjectDocument project, LayoutComponentPreset? preset)
    {
        if (preset?.IoPoints is { Count: > 0 } points) return CreateIoBlock(project, preset, points);
        int ordinal = NextOrdinal("io", AllLayoutComponentIds(project).Concat(project.Channels.Select(channel => channel.Id.Replace("do.", string.Empty, StringComparison.Ordinal).Replace(".out", string.Empty, StringComparison.Ordinal))));
        string id = $"io-{ordinal}";
        string channelId = $"do.{id}.out";
        project.Channels.Add(new ChannelDefinition { Id = channelId, Name = $"I/O {ordinal}", Kind = ChannelKind.DigitalOutput, InitialValue = 1 });
        return new LayoutComponentDefinition
        {
            Id = id,
            Name = $"I/O {ordinal}",
            Kind = LayoutComponentKind.DigitalIo,
            Transform = new Transform2D { X = 500, Y = 200 },
            Size = new Size2D { Width = BaseSize(LayoutComponentKind.DigitalIo)!.Value.Width, Height = BaseSize(LayoutComponentKind.DigitalIo)!.Value.Height },
            VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = 0, Height = 26 },
            ZIndex = 30,
            BehaviorBindingId = channelId
        };
    }

    private static LayoutComponentDefinition CreateIoBlock(MachineProjectDocument project, LayoutComponentPreset preset, IReadOnlyList<LayoutComponentIoPoint> points)
    {
        var componentIds = AllLayoutComponentIds(project).ToHashSet(StringComparer.Ordinal);
        var deviceIds = project.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (componentIds.Contains($"io-{ordinal}") || deviceIds.Contains($"device.io-{ordinal}")
               || project.Channels.Any(channel => channel.Id is { } existing && (existing == $"do.io-{ordinal}" || existing.StartsWith($"do.io-{ordinal}.", StringComparison.Ordinal) || existing.StartsWith($"di.io-{ordinal}.", StringComparison.Ordinal) || existing.StartsWith($"ai.io-{ordinal}.", StringComparison.Ordinal))))
        {
            ordinal++;
        }

        var id = $"io-{ordinal}";
        var deviceId = $"device.{id}";
        // ApplyPreset names the component "{EnglishName} {ordinal}"; channels are named from the same text.
        var name = $"{preset.EnglishName} {ordinal}";
        var channelIds = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < points.Count; index++)
        {
            var analog = points[index].IsAnalog;
            var prefix = analog ? "ai" : points[index].IsOutput ? "do" : "di";
            var suffix = analog ? "ai" : points[index].IsOutput ? "out" : "in";
            seen[prefix] = seen.GetValueOrDefault(prefix) + 1;
            var channelId = $"{prefix}.{id}.{suffix}{(seen[prefix] == 1 ? string.Empty : seen[prefix].ToString())}";
            channelIds.Add(channelId);
            project.Channels.Add(new ChannelDefinition { Id = channelId, Name = $"{name} {points[index].Name}", Kind = analog ? ChannelKind.AnalogInput : points[index].IsOutput ? ChannelKind.DigitalOutput : ChannelKind.DigitalInput, InitialValue = 0 });
        }

        var device = new DeviceDefinition { Id = deviceId, Name = name, Kind = DeviceKind.IoBlock, MountPosition = new Coordinate3D(500, 200, 0), ChannelIds = channelIds };
        if (preset.Id == "sens-press-an")
        {
            device.Properties["pressure.input"] = channelIds[0];
            device.Properties["pressure.ready"] = channelIds[1];
            device.Properties["pressure.minBar"] = "0";
            device.Properties["pressure.maxBar"] = "10";
            device.Properties["pressure.thresholdBar"] = "4";
        }
        project.Devices.Add(device);
        return new LayoutComponentDefinition
        {
            Id = id,
            Name = name,
            Kind = LayoutComponentKind.DigitalIo,
            Transform = new Transform2D { X = 500, Y = 200 },
            Size = new Size2D { Width = BaseSize(LayoutComponentKind.DigitalIo)!.Value.Width, Height = BaseSize(LayoutComponentKind.DigitalIo)!.Value.Height },
            VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = 0, Height = 26 },
            ZIndex = 30,
            BehaviorBindingId = deviceId
        };
    }

    private static LayoutComponentDefinition CreateMachineFrame(MachineProjectDocument project)
    {
        var index = NextOrdinal("frame", AllLayoutComponentIds(project));
        return new LayoutComponentDefinition
        {
            Id = $"frame-{index}",
            Name = $"Machine Frame {index}",
            Kind = LayoutComponentKind.MachineFrame,
            Transform = new Transform2D { X = 150 + ((index - 1) * 20), Y = 200 },
            Size = new Size2D { Width = 520, Height = 300 },
            ZIndex = -100
        };
    }

    private static LayoutComponentDefinition CreateAxisStage(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        AxisKind axisKind,
        bool reuseUnplaced = true)
    {
        var boundAxisIds = layout.Components
            .Where(item => item.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)
            .Select(item => item.BehaviorBindingId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        var axis = reuseUnplaced ? project.Axes.FirstOrDefault(item =>
            item.Kind == axisKind && !boundAxisIds.Contains(item.Id)) : null;
        if (axis is null)
        {
            var axisIndex = NextAxisOrdinal(project);
            var rotary = axisKind == AxisKind.Rotary;
            axis = new VirtualAxisDefinition
            {
                Id = $"axis-{axisIndex}",
                Name = rotary ? $"Rotation Axis {axisIndex}" : $"Transfer Axis {axisIndex}",
                Kind = axisKind,
                Unit = rotary ? "deg" : "mm",
                HomePosition = 0,
                SoftLimitMin = rotary ? -360 : 0,
                SoftLimitMax = rotary ? 360 : 240, // spec5:718 이동 거리 240(속도 180은 MaxVelocity 그대로)
                MaxVelocity = rotary ? 240 : 180,
                MaxAcceleration = rotary ? 900 : 600,
                MaxDeceleration = rotary ? 900 : 600,
                FollowingErrorLimit = VirtualAxisDefinition.DefaultFollowingErrorLimit,
                Position = new Coordinate3D(40, 180 + ((axisIndex - 1) * 90), 0)
            };
            AddAxisDriveSignals(project, axis);
            project.Axes.Add(axis);
        }

        var isRotary = axisKind == AxisKind.Rotary;
        var stagePrefix = isRotary ? "rotary-stage" : "stage";
        var stageIndex = NextOrdinal(stagePrefix, AllLayoutComponentIds(project));
        return new LayoutComponentDefinition
        {
            Id = $"{stagePrefix}-{stageIndex}",
            Name = isRotary ? $"Rotary Stage {stageIndex}" : $"Linear Stage {stageIndex}",
            Kind = isRotary ? LayoutComponentKind.RotaryStage : LayoutComponentKind.LinearStage,
            Transform = new Transform2D
            {
                X = 40,
                Y = 180 + ((stageIndex - 1) * 90)
            },
            Size = isRotary
                ? new Size2D { Width = BaseSize(LayoutComponentKind.RotaryStage)!.Value.Width, Height = BaseSize(LayoutComponentKind.RotaryStage)!.Value.Height }
                : new Size2D { Width = 84, Height = 48 },
            ZIndex = 20,
            BehaviorBindingId = axis.Id
        };
    }

    private static void AddAxisDriveSignals(MachineProjectDocument project, VirtualAxisDefinition axis)
    {
        var signals = new AxisDriveSignalsDefinition
        {
            ServoOnChannelId = $"do.{axis.Id}.servo-on",
            InPositionChannelId = $"di.{axis.Id}.in-position",
            AlarmChannelId = $"di.{axis.Id}.alarm",
            HomedChannelId = $"di.{axis.Id}.homed"
        };
        project.Channels.Add(new ChannelDefinition { Id = signals.ServoOnChannelId, Name = $"{axis.Name} Servo On", Kind = ChannelKind.DigitalOutput, InitialValue = 1 });
        project.Channels.Add(new ChannelDefinition { Id = signals.InPositionChannelId, Name = $"{axis.Name} In Position", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = signals.AlarmChannelId, Name = $"{axis.Name} Servo Alarm", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = signals.HomedChannelId, Name = $"{axis.Name} Homed", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        axis.DriveSignals = signals;
    }

    private static int NextAxisOrdinal(MachineProjectDocument project)
    {
        var axisIds = project.Axes.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var channelIds = project.Channels.Select(channel => channel.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (axisIds.Contains($"axis-{ordinal}")
               || channelIds.Contains($"do.axis-{ordinal}.servo-on")
               || channelIds.Contains($"di.axis-{ordinal}.in-position")
               || channelIds.Contains($"di.axis-{ordinal}.alarm")
               || channelIds.Contains($"di.axis-{ordinal}.homed"))
        {
            ordinal++;
        }

        return ordinal;
    }

    // shortcut: footprint ignores conveyor rotation; upgrade if rotated conveyors need exact containment.
    private static LayoutComponentDefinition? FindUnitConveyor(MachineLayoutDefinition layout, string unitId, double? worldX, double? worldY)
    {
        var conveyors = layout.Components.Where(item => item.Kind == LayoutComponentKind.Conveyor && item.UnitId == unitId).ToList();
        if (worldX is not { } x || worldY is not { } y) return conveyors.FirstOrDefault();
        return conveyors.FirstOrDefault(item => Math.Abs(item.Transform.X - x) <= item.Size.Width / 2 && Math.Abs(item.Transform.Y - y) <= item.Size.Height / 2)
            ?? conveyors.MinBy(item => Math.Pow(item.Transform.X - x, 2) + Math.Pow(item.Transform.Y - y, 2));
    }

    private static LayoutComponentDefinition? CreateDigitalSensor(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        string? selectedComponentId,
        out LayoutComponentAuthoringFailure? failure,
        string? unitId, double? worldX = null, double? worldY = null)
    {
        failure = null;
        var selectedTarget = layout.Components.FirstOrDefault(item =>
                string.Equals(item.Id, selectedComponentId, StringComparison.Ordinal)) is
            { Kind: LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage or LayoutComponentKind.Workpiece } selected
            ? selected
            : null;
        // Unit material products have no authored component, so unit sensors detect every product on their conveyor.
        var detectAllProducts = selectedTarget is null && unitId is not null;
        var conveyor = detectAllProducts ? FindUnitConveyor(layout, unitId!, worldX, worldY) : null;
        var target = selectedTarget
            ?? (detectAllProducts ? null : layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Workpiece)
              ?? layout.Components.FirstOrDefault(item => item.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage));
        if (target is null && !detectAllProducts)
        {
            failure = new(LayoutComponentAuthoringFailureKind.SensorTargetRequired);
            return null;
        }

        var mountX = detectAllProducts ? conveyor?.Transform.X ?? 0 : target!.Transform.X + 180;
        var mountY = detectAllProducts
            ? conveyor is null ? 0 : conveyor.Transform.Y + 72
            : target!.Transform.Y;

        var sensorIndex = NextSensorOrdinal(project);
        var componentId = $"sensor-{sensorIndex}";
        var channelId = $"di.{componentId}.det";
        var deviceId = $"device.{componentId}";

        project.Channels.Add(new ChannelDefinition
        {
            Id = channelId,
            Name = $"Stage Sensor {sensorIndex}",
            Kind = ChannelKind.DigitalInput,
            InitialValue = 0
        });
        project.Devices.Add(new DeviceDefinition
        {
            Id = deviceId,
            Name = $"Stage Sensor {sensorIndex}",
            Kind = DeviceKind.Sensor,
            MountPosition = new Coordinate3D(mountX, mountY, 0),
            ChannelIds = { channelId },
            Sensor = new DigitalSensorDefinition
            {
                OutputChannelId = channelId,
                TargetComponentId = target?.Id ?? string.Empty,
                DetectAllProducts = detectAllProducts ? true : null,
                DetectionCenterY = conveyor?.Transform.Y,
                UseMillisecondDelays = true, // spec5:717 지연 10 ms는 밀리초 값으로 컴파일된다
                OnDelayMilliseconds = 10,
                OffDelayMilliseconds = 10
            }
        });

        return new LayoutComponentDefinition
        {
            Id = componentId,
            Name = $"Digital Sensor {sensorIndex}",
            Kind = LayoutComponentKind.DigitalSensor,
            Transform = new Transform2D { X = mountX, Y = mountY },
            Size = new Size2D { Width = 20, Height = 120 },
            ZIndex = 30,
            BehaviorBindingId = deviceId
        };
    }

    private static LayoutComponentDefinition CreateConveyor(MachineProjectDocument project)
    {
        var conveyorIndex = NextConveyorOrdinal(project);
        var componentId = $"conveyor-{conveyorIndex}";
        var deviceId = $"device.{componentId}";
        var runChannelId = $"do.{componentId}.run";
        var reverseChannelId = $"do.{componentId}.reverse";
        var y = 260 + ((conveyorIndex - 1) * 110);

        project.Channels.Add(new ChannelDefinition
        {
            Id = runChannelId,
            Name = $"Conveyor {conveyorIndex} Run",
            Kind = ChannelKind.DigitalOutput,
            InitialValue = 0
        });
        project.Channels.Add(new ChannelDefinition
        {
            Id = reverseChannelId,
            Name = $"Conveyor {conveyorIndex} Reverse",
            Kind = ChannelKind.DigitalOutput,
            InitialValue = 0
        });
        project.Devices.Add(new DeviceDefinition
        {
            Id = deviceId,
            Name = $"Conveyor {conveyorIndex}",
            Kind = DeviceKind.Conveyor,
            MountPosition = new Coordinate3D(220, y, 0),
            ChannelIds = { runChannelId, reverseChannelId },
            Conveyor = new ConveyorDefinition
            {
                RunCommandChannelId = runChannelId,
                ReverseCommandChannelId = reverseChannelId,
                SpeedUnitsPerSecond = 180 // spec5:714
            }
        });

        return new LayoutComponentDefinition
        {
            Id = componentId,
            Name = $"Conveyor {conveyorIndex}",
            Kind = LayoutComponentKind.Conveyor,
            Transform = new Transform2D { X = 220, Y = y },
            Size = new Size2D { Width = 600, Height = 120 },
            ZIndex = 10,
            BehaviorBindingId = deviceId
        };
    }

    private static LayoutComponentDefinition? CreateWorkpiece(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        out LayoutComponentAuthoringFailure? failure)
    {
        failure = null;
        var conveyor = layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        if (conveyor is null)
        {
            failure = new(LayoutComponentAuthoringFailureKind.WorkpieceCarrierRequired);
            return null;
        }

        var workpieceIndex = NextWorkpieceOrdinal(project);
        var componentId = $"workpiece-{workpieceIndex}";
        var deviceId = $"device.{componentId}";
        var radians = conveyor.Transform.RotationDegrees * Math.PI / 180d;
        var initialOffset = -((conveyor.Size.Width - 42) / 2d) + 20;
        var x = conveyor.Transform.X + (initialOffset * Math.Cos(radians));
        var y = conveyor.Transform.Y + (initialOffset * Math.Sin(radians));

        project.Devices.Add(new DeviceDefinition
        {
            Id = deviceId,
            Name = $"Workpiece {workpieceIndex}",
            Kind = DeviceKind.Workpiece,
            MountPosition = new Coordinate3D(x, y, 0),
            Workpiece = new WorkpieceDefinition
            {
                Type = "Generic Part",
                ConveyorComponentId = conveyor.Id,
                InspectionState = WorkpieceInspectionState.Pending
            }
        });

        return new LayoutComponentDefinition
        {
            Id = componentId,
            Name = $"Workpiece {workpieceIndex}",
            Kind = LayoutComponentKind.Workpiece,
            Transform = new Transform2D
            {
                X = x,
                Y = y,
                RotationDegrees = conveyor.Transform.RotationDegrees
            },
            Size = new Size2D { Width = 42, Height = 42 },
            ZIndex = 20,
            BehaviorBindingId = deviceId
        };
    }

    private const double DefaultCylinderStroke = 160;
    private const double DefaultCylinderSpeed = 320;

    private static int DefaultCylinderTravelMilliseconds(MachineProjectDocument project)
    {
        var step = Math.Max(1, project.Simulation.FixedStepMilliseconds);
        return Math.Max(1, (int)Math.Round(DefaultCylinderStroke / DefaultCylinderSpeed * 1000 / step)) * step;
    }

    private static LayoutComponentDefinition CreatePneumaticCylinder(MachineProjectDocument project)
    {
        var cylinderIndex = NextCylinderOrdinal(project);
        var componentId = $"cylinder-{cylinderIndex}";
        var deviceId = $"device.{componentId}";
        var commandChannelId = $"do.{componentId}.ext";
        var extendedChannelId = $"di.{componentId}.extended";
        var retractedChannelId = $"di.{componentId}.retracted";
        var y = 110 + ((cylinderIndex - 1) * 70);

        project.Channels.Add(new ChannelDefinition
        {
            Id = commandChannelId,
            Name = $"Cylinder {cylinderIndex} Extend Command",
            Kind = ChannelKind.DigitalOutput,
            InitialValue = 0
        });
        project.Channels.Add(new ChannelDefinition
        {
            Id = extendedChannelId,
            Name = $"Cylinder {cylinderIndex} Extended",
            Kind = ChannelKind.DigitalInput,
            InitialValue = 0
        });
        project.Channels.Add(new ChannelDefinition
        {
            Id = retractedChannelId,
            Name = $"Cylinder {cylinderIndex} Retracted",
            Kind = ChannelKind.DigitalInput,
            InitialValue = 1
        });
        project.Devices.Add(new DeviceDefinition
        {
            Id = deviceId,
            Name = $"Pneumatic Cylinder {cylinderIndex}",
            Kind = DeviceKind.Cylinder,
            MountPosition = new Coordinate3D(360, y, 0),
            ChannelIds = { commandChannelId, extendedChannelId, retractedChannelId },
            Cylinder = new PneumaticCylinderDefinition
            {
                ExtendCommandChannelId = commandChannelId,
                ExtendedSensorChannelId = extendedChannelId,
                RetractedSensorChannelId = retractedChannelId,
                // spec5:719 속도 320 = 스트로크 160 ÷ 0.5 s. 시간은 시뮬레이션 고정 스텝의 배수로 맞춘다(프리셋 TravelMilliseconds와 같은 규칙).
                ExtendDurationMilliseconds = DefaultCylinderTravelMilliseconds(project),
                RetractDurationMilliseconds = DefaultCylinderTravelMilliseconds(project),
                ExtendedSensorDelayMilliseconds = 10,
                RetractedSensorDelayMilliseconds = 10,
                Stroke = DefaultCylinderStroke
            }
        });

        return new LayoutComponentDefinition
        {
            Id = componentId,
            Name = $"Pneumatic Cylinder {cylinderIndex}",
            Kind = LayoutComponentKind.PneumaticCylinder,
            Transform = new Transform2D { X = 360, Y = y },
            Size = new Size2D { Width = 96, Height = 36 },
            ZIndex = 25,
            BehaviorBindingId = deviceId
        };
    }

    private static LayoutComponentDefinition? CreateCamera(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        out LayoutComponentAuthoringFailure? failure,
        NumericalCameraInputKind? cameraInputKind,
        LayoutComponentDefinition? mountStage,
        bool reuseUnplaced)
    {
        failure = null;
        var placedCameraIds = project.Layouts.SelectMany(candidate => candidate.Components).Concat(layout.Components)
            .Where(component => component.Kind == LayoutComponentKind.Camera)
            .Select(component => component.BehaviorBindingId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        var camera = reuseUnplaced ? project.Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Camera && !placedCameraIds.Contains(device.Id)
                && (cameraInputKind is null || device.Camera?.NumericalInput?.InputKind == cameraInputKind)) : null;
        var componentIndex = NextOrdinal("camera", AllLayoutComponentIds(project).Concat(layout.Components.Select(component => component.Id)));
        if (camera is null)
        {
            var cameraIndex = NextOrdinal("device.camera", project.Devices.Select(device => device.Id));
            camera = new DeviceDefinition
            {
                Id = $"device.camera-{cameraIndex}",
                Name = cameraInputKind switch
                {
                    NumericalCameraInputKind.Image2D => $"2D Camera {cameraIndex}",
                    NumericalCameraInputKind.HeightMap3D => $"3D Height Sensor {cameraIndex}",
                    _ => $"Virtual Camera {cameraIndex}"
                },
                Kind = DeviceKind.Camera,
                Camera = new VirtualCameraDefinition
                {
                    NumericalInput = cameraInputKind is { } inputKind ? new NumericalCameraSettings { InputKind = inputKind, NoiseSigma = NumericalCameraSettings.DefaultNoiseSigma, GenerationDelayMilliseconds = NumericalCameraSettings.DefaultGenerationDelayMilliseconds, ResponseDelayMilliseconds = NumericalCameraSettings.DefaultResponseDelayMilliseconds } : null
                }
            };
            project.Devices.Add(camera);
        }

        // Selected linear stage: mount the camera on it and bind its geometry to the stage axis at a 40 offset (other geometry values keep their current or default value).
        if (mountStage is not null)
        {
            camera.Camera ??= new VirtualCameraDefinition();
            camera.Camera.Geometry = (camera.Camera.Geometry ?? new CameraGeometryDefinition(camera.Camera.NumericalInput?.FieldOfView ?? 120, camera.Camera.NumericalInput?.FieldOfViewHeight ?? camera.Camera.NumericalInput?.FieldOfView ?? 120, camera.Camera.SingleImageSource?.Width ?? 128, camera.Camera.SingleImageSource?.Height ?? 128, null, 0, 0)) with { AxisId = mountStage.BehaviorBindingId, OffsetX = 40 };
        }

        return new LayoutComponentDefinition
        {
            Id = $"camera-{componentIndex}",
            Name = camera.Name,
            Kind = LayoutComponentKind.Camera,
            MountedOnComponentId = mountStage?.Id,
            Transform = new Transform2D
            {
                X = camera.MountPosition.X,
                Y = camera.MountPosition.Y
            },
            Size = new Size2D { Width = 28, Height = 20 },
            ZIndex = 35,
            BehaviorBindingId = camera.Id
        };
    }

    // Taught points follow the unit's conveyor end (pick) and sit 300 mm beside it (place); without a conveyor they start at the origin.
    private static LayoutComponentDefinition CreateRobot(MachineProjectDocument project, MachineLayoutDefinition layout, string? unitId)
    {
        var componentIds = AllLayoutComponentIds(project).Concat(layout.Components.Select(component => component.Id)).ToHashSet(StringComparer.Ordinal);
        var deviceIds = project.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var channelIds = project.Channels.Select(channel => channel.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (componentIds.Contains($"robot-{ordinal}") || deviceIds.Contains($"device.robot-{ordinal}")
               || channelIds.Any(existing => existing.StartsWith($"do.robot-{ordinal}.", StringComparison.Ordinal) || existing.StartsWith($"di.robot-{ordinal}.", StringComparison.Ordinal)))
        {
            ordinal++;
        }

        var id = $"robot-{ordinal}";
        var name = $"Pick-and-place robot {ordinal}";
        var conveyor = layout.Components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Conveyor && (unitId is null || component.UnitId == unitId))
            ?? layout.Components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Conveyor);
        var (pickX, pickY) = conveyor is null ? (0d, 0d) : (conveyor.Transform.X + conveyor.Size.Width / 2 - 60, conveyor.Transform.Y);
        var (baseX, baseY) = conveyor is null ? (200d, 150d) : (pickX + 200 + ordinal * 120, pickY + 150);

        var goPick = $"do.{id}.go-p1";
        var goPlace = $"do.{id}.go-p2";
        var grip = $"do.{id}.grip";
        var inPosition = $"di.{id}.in-position";
        var gripped = $"di.{id}.gripped";
        project.Channels.Add(new ChannelDefinition { Id = goPick, Name = $"{name} Move To P1", Kind = ChannelKind.DigitalOutput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = goPlace, Name = $"{name} Move To P2", Kind = ChannelKind.DigitalOutput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = grip, Name = $"{name} Gripper Close", Kind = ChannelKind.DigitalOutput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = inPosition, Name = $"{name} In Position", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        project.Channels.Add(new ChannelDefinition { Id = gripped, Name = $"{name} Gripper Detected", Kind = ChannelKind.DigitalInput, InitialValue = 0 });
        var deviceId = $"device.{id}";
        project.Devices.Add(new DeviceDefinition
        {
            Id = deviceId,
            Name = name,
            Kind = DeviceKind.Robot,
            MountPosition = new Coordinate3D(baseX, baseY, 0),
            ChannelIds = { goPick, goPlace, grip, inPosition, gripped },
            Robot = new RobotDefinition
            {
                Points =
                {
                    new RobotPointDefinition { Id = "p1", Name = "픽 위치", X = pickX, Y = pickY, MoveCommandChannelId = goPick },
                    new RobotPointDefinition { Id = "p2", Name = "플레이스 위치", X = pickX, Y = pickY + 300, MoveCommandChannelId = goPlace }
                },
                GripCommandChannelId = grip,
                InPositionChannelId = inPosition,
                GrippedChannelId = gripped
            }
        });
        return new LayoutComponentDefinition
        {
            Id = id,
            Name = name,
            Kind = LayoutComponentKind.Robot,
            Transform = new Transform2D { X = baseX, Y = baseY },
            Size = new Size2D { Width = 60, Height = 60 },
            ZIndex = 30,
            BehaviorBindingId = deviceId
        };
    }

    /// <summary>로봇의 P3 "NG Place"와 이동 명령 채널(do.&lt;부품 ID&gt;.go-p3)을 만든다(인스펙터 NG 놓기 위치 입력과 로봇 이재 자동 생성이 같이 쓴다). 채널 · 장치 채널 목록은 이미 있으면 다시 넣지 않는다.</summary>
    /// <param name="pointName">점 이름. 화면 언어의 이름은 Studio가 넘긴다. 넘기지 않으면 예전 기본 이름(<see cref="LegacyNgPlacePointName"/>)이며, 화면은 이 이름을 카탈로그 글로 바꿔 보인다.</param>
    public static void AddRobotNgPoint(MachineProjectDocument project, DeviceDefinition? device, string componentId, string fallbackName, RobotDefinition robot, double x, double y, string? pointName = null)
        => AddRobotGeneratedPoint(project, device, componentId, fallbackName, robot, "p3", string.IsNullOrWhiteSpace(pointName) ? LegacyNgPlacePointName : pointName, x, y);

    /// <summary>예전 레시피 · 예제에 저장된 NG 놓기 점(P3)의 기본 이름. 저장 형식을 바꾸지 않으려고 읽을 때 그대로 두고 화면에서만 바꿔 보인다.</summary>
    public const string LegacyNgPlacePointName = "NG Place";

    public static void AddRobotGeneratedPoint(MachineProjectDocument project, DeviceDefinition? device, string componentId, string fallbackName,
        RobotDefinition robot, string pointId, string pointName, double x, double y)
    {
        var channelId = $"do.{componentId}.go-{pointId}";
        if (robot.Points.Any(point => point.Id == pointId)) return;
        if (project.Channels.All(channel => channel.Id != channelId))
            project.Channels.Add(new ChannelDefinition { Id = channelId, Name = $"{device?.Name ?? fallbackName} Move To {pointId.ToUpperInvariant()}", Kind = ChannelKind.DigitalOutput, InitialValue = 0 });
        if (device is not null && !device.ChannelIds.Contains(channelId)) device.ChannelIds.Add(channelId);
        robot.Points.Add(new RobotPointDefinition { Id = pointId, Name = pointName, X = x, Y = y, MoveCommandChannelId = channelId });
    }

    /// <summary>R5C1: NG 놓기 Y 기본값. 컨베이어 A 건너편(로봇 반대쪽) 가장자리에서 200 mm 밖(로봇 Y가 A와 같으면 -Y쪽). 로봇 이재 자동 생성과 로봇 인스펙터가 같이 쓴다.</summary>
    public static double NgPlaceFarEdgeY(LayoutComponentDefinition robotPart, LayoutComponentDefinition conveyorA) =>
        conveyorA.Transform.Y + (robotPart.Transform.Y < conveyorA.Transform.Y ? 1 : -1) * (conveyorA.Size.Height / 2 + 200);

    private static int NextOrdinal(string prefix, IEnumerable<string> ids)
    {
        var existing = ids.ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (existing.Contains($"{prefix}-{ordinal}"))
        {
            ordinal++;
        }

        return ordinal;
    }

    private static IEnumerable<string> AllLayoutComponentIds(MachineProjectDocument project) =>
        project.Layouts.SelectMany(layout => layout.Components).Select(component => component.Id);

    private static int NextSensorOrdinal(MachineProjectDocument project)
    {
        var componentIds = AllLayoutComponentIds(project).ToHashSet(StringComparer.Ordinal);
        var deviceIds = project.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var channelIds = project.Channels.Select(channel => channel.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (componentIds.Contains($"sensor-{ordinal}")
               || deviceIds.Contains($"device.sensor-{ordinal}")
               || channelIds.Contains($"di.sensor-{ordinal}.det") || channelIds.Contains($"di.sensor-{ordinal}"))
        {
            ordinal++;
        }

        return ordinal;
    }

    private static int NextCylinderOrdinal(MachineProjectDocument project)
    {
        var componentIds = AllLayoutComponentIds(project).ToHashSet(StringComparer.Ordinal);
        var deviceIds = project.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var channelIds = project.Channels.Select(channel => channel.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (componentIds.Contains($"cylinder-{ordinal}")
               || deviceIds.Contains($"device.cylinder-{ordinal}")
               || channelIds.Contains($"do.cylinder-{ordinal}.ext") || channelIds.Contains($"do.cylinder-{ordinal}.extend")
               || channelIds.Contains($"di.cylinder-{ordinal}.extended")
               || channelIds.Contains($"di.cylinder-{ordinal}.retracted"))
        {
            ordinal++;
        }

        return ordinal;
    }

    private static int NextConveyorOrdinal(MachineProjectDocument project)
    {
        var componentIds = AllLayoutComponentIds(project).ToHashSet(StringComparer.Ordinal);
        var deviceIds = project.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var channelIds = project.Channels.Select(channel => channel.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (componentIds.Contains($"conveyor-{ordinal}")
               || deviceIds.Contains($"device.conveyor-{ordinal}")
               || channelIds.Contains($"do.conveyor-{ordinal}.run")
               || channelIds.Contains($"do.conveyor-{ordinal}.reverse"))
        {
            ordinal++;
        }

        return ordinal;
    }

    private static int NextWorkpieceOrdinal(MachineProjectDocument project)
    {
        var componentIds = AllLayoutComponentIds(project).ToHashSet(StringComparer.Ordinal);
        var deviceIds = project.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (componentIds.Contains($"workpiece-{ordinal}")
               || deviceIds.Contains($"device.workpiece-{ordinal}"))
        {
            ordinal++;
        }

        return ordinal;
    }
}
