using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Models;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record LayoutPasteResult(
    bool IsSuccess,
    IReadOnlyList<string> ComponentIds,
    MachineProjectLayoutValidationError? Error = null)
{
    public double ArrayOriginX { get; init; }
    public LayoutArrayFailure ArrayFailure { get; init; }
}

internal enum LayoutArrayFailure { None, InvalidInput, OutOfRange, Overlap, PasteFailed }

internal sealed class LayoutComponentClipboard
{
    private readonly ProjectDocumentStore _projectStore = new();
    private string? _projectJson;
    private string? _layoutId;
    private IReadOnlyList<string> _componentIds = Array.Empty<string>();
    private int _pasteCount;

    public bool HasContent => _projectJson is not null && _layoutId is not null && _componentIds.Count > 0;

    public int Copy(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        IEnumerable<string> componentIds)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(componentIds);
        _componentIds = componentIds.ToArray();
        if (_componentIds.Count == 0)
        {
            Clear();
            return 0;
        }

        _projectJson = _projectStore.Serialize(project);
        _layoutId = layout.Id;
        _pasteCount = 0;
        return _componentIds.Count;
    }

    public LayoutPasteResult Paste(
        MachineProjectDocument targetProject,
        MachineLayoutDefinition targetLayout,
        bool duplicate = false)
    {
        ArgumentNullException.ThrowIfNull(targetProject);
        ArgumentNullException.ThrowIfNull(targetLayout);
        if (!HasContent)
        {
            return new LayoutPasteResult(false, Array.Empty<string>());
        }

        var sourceProject = _projectStore.Load(_projectJson!);
        var sourceLayout = sourceProject.Layouts.FirstOrDefault(layout => string.Equals(
            layout.Id,
            _layoutId,
            StringComparison.Ordinal));
        var sourceComponents = _componentIds
            .Select(id => sourceLayout?.Components.FirstOrDefault(component => string.Equals(
                component.Id,
                id,
                StringComparison.Ordinal)))
            .Where(component => component is not null)
            .Cast<LayoutComponentDefinition>()
            .ToArray();
        if (sourceComponents.Length == 0)
        {
            return new LayoutPasteResult(false, Array.Empty<string>());
        }

        var materialPosition = sourceComponents.FirstOrDefault(component => component.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition or LayoutComponentKind.Robot);
        if (materialPosition is not null)
        {
            // Feed positions, exit positions and robots are not pasted (conveyor/unit linking is undecided; a robot owns a device with channels); reject before NextComponentId throws.
            var unsupportedError = new MachineProjectLayoutValidationError(MachineProjectLayoutValidationErrorCode.UnsupportedComponentKind, sourceLayout!.Id, materialPosition.Id, "Feed positions, exit positions and robots cannot be pasted; add them from the library.");
            return new LayoutPasteResult(false, Array.Empty<string>(), unsupportedError);
        }

        var usedComponentIds = targetProject.Layouts
            .SelectMany(layout => layout.Components)
            .Select(component => component.Id)
            .ToHashSet(StringComparer.Ordinal);
        var componentIdMap = sourceComponents.ToDictionary(
            source => source.Id,
            source => NextComponentId(source.Kind, usedComponentIds),
            StringComparer.Ordinal);
        var axisIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var deviceIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var channelIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // spec5:676 — 이름 충돌은 같은 레이아웃 전체 장치 이름 기준이며, 이번에 함께 붙는 복사본끼리도 겹치지 않게 한다.
        var usedNames = targetLayout.Components.Select(component => component.Name).ToHashSet(StringComparer.Ordinal);
        var pasteOffset = targetLayout.GridSize * (_pasteCount + 1);
        var duplicateShiftX = duplicate ? ComputeDuplicateShiftX(sourceComponents, sourceLayout!.Components, sourceProject, targetProject, targetLayout) : 0d;
        var sourceIds = sourceComponents.Select(component => component.Id).ToHashSet(StringComparer.Ordinal);
        var componentCount = targetLayout.Components.Count;
        var axisCount = targetProject.Axes.Count;
        var deviceCount = targetProject.Devices.Count;
        var channelCount = targetProject.Channels.Count;

        try
        {
            foreach (var component in sourceComponents)
            {
                var sourceId = component.Id;
                component.Id = componentIdMap[sourceId];
                component.Name = NextCopyName(component.Name, usedNames);
                var axisCamera = duplicate ? AxisMountedCamera(component, sourceProject, sourceLayout!.Components, sourceIds) : null;
                if (duplicate)
                {
                    // spec5:677 — 복제는 X만 옮기고 Y는 그대로 둔다. 축 장착 카메라는 transform 대신 offX를 늘린다.
                    if (axisCamera is null) component.Transform.X += duplicateShiftX;
                }
                else
                {
                    component.Transform.X += pasteOffset;
                    component.Transform.Y += pasteOffset;
                }
                if (component.MaterialConveyorId is { } materialConveyorId)
                    component.MaterialConveyorId = componentIdMap.GetValueOrDefault(materialConveyorId, materialConveyorId);
                if (component.MountedOnComponentId is { } mountedOnComponentId)
                    component.MountedOnComponentId = componentIdMap.GetValueOrDefault(mountedOnComponentId, mountedOnComponentId);
                component.BehaviorBindingId = CloneBehaviorBinding(
                    sourceProject,
                    targetProject,
                    component,
                    component.BehaviorBindingId,
                    componentIdMap,
                    axisIdMap,
                    deviceIdMap,
                    channelIdMap);
                if (axisCamera is not null &&targetProject.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId)?.Camera is { Geometry: { } geometry } cloned)
                {
                    cloned.Geometry = geometry with { OffsetX = geometry.OffsetX + duplicateShiftX };
                }
                targetLayout.Components.Add(component);
            }

            var validation = new MachineProjectLayoutValidator().Validate(targetProject);
            if (!validation.IsValid)
            {
                RollbackPaste(targetProject, targetLayout, componentCount, axisCount, deviceCount, channelCount);
                return new LayoutPasteResult(false, Array.Empty<string>(), validation.Errors[0]);
            }
        }
        catch
        {
            RollbackPaste(targetProject, targetLayout, componentCount, axisCount, deviceCount, channelCount);
            throw;
        }

        _pasteCount++;
        return new LayoutPasteResult(true, sourceComponents.Select(component => component.Id).ToArray());
    }

    public LayoutPasteResult PasteArray(MachineProjectDocument targetProject, MachineLayoutDefinition targetLayout, int copies, double pitch)
    {
        ArgumentNullException.ThrowIfNull(targetProject);
        ArgumentNullException.ThrowIfNull(targetLayout);
        static LayoutPasteResult Fail(LayoutArrayFailure reason) => new(false, []) { ArrayFailure = reason };
        if (!HasContent || _componentIds.Count != 1 || copies is < 1 or > 20 || !double.IsFinite(pitch) || pitch == 0)
            return Fail(LayoutArrayFailure.InvalidInput);

        var snapshot = _projectStore.Load(_projectJson!);
        var layout = snapshot.Layouts.FirstOrDefault(item => item.Id == _layoutId);
        if (layout is null || layout.Components.FirstOrDefault(item => item.Id == _componentIds[0]) is not { } source)
            return Fail(LayoutArrayFailure.InvalidInput);

        var mount = AxisMountedCamera(source, snapshot, layout.Components, null);
        var startX = mount is { } camera ? camera.Stage.Transform.X + camera.OffsetX : source.Transform.X;
        double CenterX(LayoutComponentDefinition other) =>
            AxisMountedCamera(other, targetProject, targetLayout.Components, null) is { } mounted
                ? mounted.Stage.Transform.X + mounted.OffsetX : other.Transform.X;

        var componentCount = targetLayout.Components.Count;
        var axisCount = targetProject.Axes.Count;
        var deviceCount = targetProject.Devices.Count;
        var channelCount = targetProject.Channels.Count;
        var pasteCount = _pasteCount;
        var ids = new List<string>(copies);
        try
        {
            for (var index = 1; index <= copies; index++)
            {
                var shift = index * pitch;
                var x = startX + shift;
                if (!double.IsFinite(x) || Math.Abs(x) > DuplicateMaxX ||
                    mount is { } axisMount && Math.Abs(axisMount.OffsetX + shift) > DuplicateMaxOffsetX)
                    return Fail(LayoutArrayFailure.OutOfRange);

                if (targetLayout.Components.Any(other => other.Kind == source.Kind && other.UnitId == source.UnitId &&
                    Overlap(x, HalfExtentX(source), CenterX(other), HalfExtentX(other)) > DuplicateOverlapTolerance &&
                    Overlap(source.Transform.Y, HalfExtentY(source), other.Transform.Y, HalfExtentY(other)) > DuplicateOverlapTolerance))
                    return Fail(LayoutArrayFailure.Overlap);

                var result = Paste(targetProject, targetLayout, duplicate: true);
                if (!result.IsSuccess) return result with { ArrayFailure = LayoutArrayFailure.PasteFailed };

                // 복제의 자동 이동 대신 원본 기준 피치를 적용하고 바인딩 위치도 함께 맞춘다.
                var clone = targetLayout.Components[^1];
                if (mount is { } mounted)
                {
                    var definition = targetProject.Devices[^1].Camera!;
                    definition.Geometry = definition.Geometry! with { OffsetX = mounted.OffsetX + shift };
                }
                else
                {
                    clone.Transform.X = x;
                    if (targetProject.Axes.Count > axisCount)
                    {
                        var axis = targetProject.Axes[^1];
                        axis.Position = axis.Position with { X = x };
                        if (axis.DriveSignals is { } signals)
                        {
                            // CloneChannel은 복사할 채널을 직접 바꾸므로 축마다 동결한 원본을 다시 읽는다.
                            var channels = _projectStore.Load(_projectJson!);
                            var map = new Dictionary<string, string>(StringComparer.Ordinal);
                            string? Clone(string? id) => id is null ? null : CloneChannel(channels, targetProject, id, axis.Id, map);
                            signals.ServoOnChannelId = Clone(signals.ServoOnChannelId);
                            signals.InPositionChannelId = Clone(signals.InPositionChannelId);
                            signals.AlarmChannelId = Clone(signals.AlarmChannelId);
                            signals.HomedChannelId = Clone(signals.HomedChannelId);
                        }
                    }
                    if (targetProject.Devices.Count > deviceCount)
                        targetProject.Devices[^1].MountPosition = targetProject.Devices[^1].MountPosition with { X = x };
                }

                ids.Add(clone.Id);
            }

            return new(true, ids) { ArrayOriginX = startX };
        }
        finally
        {
            _pasteCount = pasteCount;
            if (ids.Count != copies) RollbackPaste(targetProject, targetLayout, componentCount, axisCount, deviceCount, channelCount);
        }
    }

    private static string NextCopyName(string sourceName, HashSet<string> usedNames)
    {
        // spec5:676 — 저장되는 이름이라 UI 언어와 무관하게 "복사"로 고정한다. 이미 "복사"로 끝나는 이름도 명세 그대로 "〈이름〉 복사 복사"가 된다.
        const string suffix = "복사";
        var name = $"{sourceName} {suffix}";
        for (var number = 2; usedNames.Contains(name); number++) name = $"{sourceName} {suffix} {number}";
        usedNames.Add(name);
        return name;
    }

    private const double DuplicateGap = 20, DuplicateMaxX = 5000, DuplicateMaxOffsetX = 1000, DuplicateOverlapTolerance = 1;
    private const int DuplicateMaxExtraShifts = 20;

    // 축 장착 카메라(장착 스테이지가 복제 묶음 밖인 것)의 스테이지와 offX. 그 밖이면 null.
    private static (LayoutComponentDefinition Stage, double OffsetX)? AxisMountedCamera(
        LayoutComponentDefinition component,
        MachineProjectDocument project,
        IEnumerable<LayoutComponentDefinition> layoutComponents,
        ISet<string>? bundleIds)
    {
        if (component.Kind != LayoutComponentKind.Camera || component.MountedOnComponentId is not { } stageId ||
            bundleIds?.Contains(stageId) == true ||
            layoutComponents.FirstOrDefault(item => item.Id == stageId) is not { Kind: LayoutComponentKind.LinearStage } stage ||
            project.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId)?.Camera?.Geometry is not { } geometry)
        {
            return null;
        }

        return (stage, geometry.OffsetX);
    }

    // spec5:677 복제 X 이동량(+는 오른쪽). 묶음 전체를 한 번에 계산한다.
    // shortcut: 축 현재 위치·스테이지 회전은 무시(장착 카메라 X = 스테이지 transform.X + offX)하고 바닥 사각형은 회전을 반영한 축 정렬 상자다. 필요해지면 LayoutMountResolver 식으로 바꾼다.
    private static double ComputeDuplicateShiftX(
        IReadOnlyList<LayoutComponentDefinition> sources,
        IReadOnlyList<LayoutComponentDefinition> sourceLayoutComponents,
        MachineProjectDocument sourceProject,
        MachineProjectDocument targetProject,
        MachineLayoutDefinition targetLayout)
    {
        var bundleIds = sources.Select(component => component.Id).ToHashSet(StringComparer.Ordinal);
        double CenterX(LayoutComponentDefinition component, IEnumerable<LayoutComponentDefinition> layoutComponents, MachineProjectDocument project, ISet<string>? ids) =>
            AxisMountedCamera(component, project, layoutComponents, ids) is { } mounted ? mounted.Stage.Transform.X + mounted.OffsetX : component.Transform.X;

        var items = sources.Select(component => (Component: component, X: CenterX(component, sourceLayoutComponents, sourceProject, bundleIds), Mounted: AxisMountedCamera(component, sourceProject, sourceLayoutComponents, bundleIds) is not null)).ToArray();
        var left = items.Min(item => item.X - HalfExtentX(item.Component));
        var right = items.Max(item => item.X + HalfExtentX(item.Component));
        var step = right - left + DuplicateGap;
        var direction = items.Any(item => item.X + step > DuplicateMaxX) ? -1 : 1;

        bool InBounds(int multiple) => items.All(item => item.Mounted
            ? Math.Abs(AxisMountedCamera(item.Component, sourceProject, sourceLayoutComponents, bundleIds)!.Value.OffsetX + (direction * step * multiple)) <= DuplicateMaxOffsetX
            : Math.Abs(item.X + (direction * step * multiple)) <= DuplicateMaxX);
        bool Overlaps(int multiple) => items.Any(item => targetLayout.Components.Any(other =>
            other.Kind == item.Component.Kind && other.UnitId == item.Component.UnitId &&
            Overlap(
                item.X + (direction * step * multiple), HalfExtentX(item.Component),
                CenterX(other, targetLayout.Components, targetProject, null), HalfExtentX(other)) > DuplicateOverlapTolerance &&
            Overlap(item.Component.Transform.Y, HalfExtentY(item.Component), other.Transform.Y, HalfExtentY(other)) > DuplicateOverlapTolerance));

        var chosen = 1;
        for (var multiple = 1; multiple <= DuplicateMaxExtraShifts + 1; multiple++)
        {
            if (multiple > 1 && !InBounds(multiple)) break;
            chosen = multiple;
            if (!Overlaps(multiple)) break;
        }

        return direction * step * chosen;
    }

    private static double Overlap(double centerA, double halfA, double centerB, double halfB) =>
        halfA + halfB - Math.Abs(centerA - centerB);

    private static double HalfExtentX(LayoutComponentDefinition component)
    {
        var radians = component.Transform.RotationDegrees * Math.PI / 180d;
        return (Math.Abs(Math.Cos(radians)) * component.Size.Width / 2d) + (Math.Abs(Math.Sin(radians)) * component.Size.Height / 2d);
    }

    private static double HalfExtentY(LayoutComponentDefinition component)
    {
        var radians = component.Transform.RotationDegrees * Math.PI / 180d;
        return (Math.Abs(Math.Sin(radians)) * component.Size.Width / 2d) + (Math.Abs(Math.Cos(radians)) * component.Size.Height / 2d);
    }

    private static void RollbackPaste(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        int componentCount,
        int axisCount,
        int deviceCount,
        int channelCount)
    {
        layout.Components.RemoveRange(componentCount, layout.Components.Count - componentCount);
        project.Axes.RemoveRange(axisCount, project.Axes.Count - axisCount);
        project.Devices.RemoveRange(deviceCount, project.Devices.Count - deviceCount);
        project.Channels.RemoveRange(channelCount, project.Channels.Count - channelCount);
    }

    public void Clear()
    {
        _projectJson = null;
        _layoutId = null;
        _componentIds = Array.Empty<string>();
        _pasteCount = 0;
    }

    private static string NextComponentId(
        LayoutComponentKind kind,
        ISet<string> usedIds)
    {
        var prefix = kind switch
        {
            LayoutComponentKind.MachineFrame => "frame",
            LayoutComponentKind.LinearStage => "stage",
            LayoutComponentKind.RotaryStage => "rotary-stage",
            LayoutComponentKind.DigitalSensor => "sensor",
            LayoutComponentKind.PneumaticCylinder => "cylinder",
            LayoutComponentKind.Conveyor => "conveyor",
            LayoutComponentKind.Workpiece => "workpiece",
            LayoutComponentKind.Camera => "camera",
            LayoutComponentKind.DigitalIo => "io",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
        var id = $"{prefix}-{NextOrdinal(prefix, usedIds)}";
        usedIds.Add(id);
        return id;
    }

    private static string? CloneBehaviorBinding(
        MachineProjectDocument sourceProject,
        MachineProjectDocument targetProject,
        LayoutComponentDefinition component,
        string? sourceBindingId,
        IReadOnlyDictionary<string, string> componentIdMap,
        IDictionary<string, string> axisIdMap,
        IDictionary<string, string> deviceIdMap,
        IDictionary<string, string> channelIdMap)
    {
        if (string.IsNullOrWhiteSpace(sourceBindingId))
        {
            return null;
        }

        if (component.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)
        {
            if (axisIdMap.TryGetValue(sourceBindingId, out var existingAxisId))
            {
                return existingAxisId;
            }

            var axis = sourceProject.Axes.Single(item => item.Id == sourceBindingId);
            var axisId = $"axis-{NextOrdinal("axis", targetProject.Axes.Select(item => item.Id).Concat(axisIdMap.Values))}";
            axisIdMap[sourceBindingId] = axisId;
            axis.Id = axisId;
            axis.Name = $"{axis.Name} Copy";
            axis.Position = new Coordinate3D(component.Transform.X, component.Transform.Y, axis.Position.Z);
            targetProject.Axes.Add(axis);
            return axisId;
        }

        if (deviceIdMap.TryGetValue(sourceBindingId, out var existingDeviceId))
        {
            return existingDeviceId;
        }

        // A plain digital I/O is bound to one channel, not to an I/O block device.
        if (component.Kind == LayoutComponentKind.DigitalIo && !sourceProject.Devices.Any(item => item.Id == sourceBindingId))
        {
            return CloneChannel(sourceProject, targetProject, sourceBindingId, component.Id, channelIdMap, omitSuffix: true, rename: (sourceProject.Channels.Single(item => item.Id == sourceBindingId).Name, component.Name));
        }

        var device = sourceProject.Devices.Single(item => item.Id == sourceBindingId);
        var sourceDeviceName = device.Name;
        var deviceId = NextUniqueId(
            $"device.{component.Id}",
            targetProject.Devices.Select(item => item.Id).Concat(deviceIdMap.Values));
        deviceIdMap[sourceBindingId] = deviceId;
        device.Id = deviceId;
        device.Name = $"{device.Name} Copy";
        device.MountPosition = new Coordinate3D(component.Transform.X, component.Transform.Y, device.MountPosition.Z);
        device.ChannelIds = device.ChannelIds
            .Select(channelId => CloneChannel(sourceProject, targetProject, channelId, component.Id, channelIdMap, rename: (sourceDeviceName, component.Name)))
            .ToList();

        if (device.Sensor is { } sensor)
        {
            sensor.OutputChannelId = channelIdMap[sensor.OutputChannelId];
            if (componentIdMap.TryGetValue(sensor.TargetComponentId, out var targetId))
            {
                sensor.TargetComponentId = targetId;
            }
        }
        else if (device.Cylinder is { } cylinder)
        {
            cylinder.ExtendCommandChannelId = channelIdMap[cylinder.ExtendCommandChannelId];
            cylinder.ExtendedSensorChannelId = channelIdMap[cylinder.ExtendedSensorChannelId];
            cylinder.RetractedSensorChannelId = channelIdMap[cylinder.RetractedSensorChannelId];
        }
        else if (device.Conveyor is { } conveyor)
        {
            conveyor.RunCommandChannelId = channelIdMap[conveyor.RunCommandChannelId];
            conveyor.ReverseCommandChannelId = channelIdMap[conveyor.ReverseCommandChannelId];
        }
        else if (device.Workpiece is { } workpiece &&
                 componentIdMap.TryGetValue(workpiece.ConveyorComponentId, out var conveyorId))
        {
            workpiece.ConveyorComponentId = conveyorId;
        }

        targetProject.Devices.Add(device);
        return deviceId;
    }

    private static string CloneChannel(
        MachineProjectDocument sourceProject,
        MachineProjectDocument targetProject,
        string sourceChannelId,
        string componentId,
        IDictionary<string, string> channelIdMap,
        bool omitSuffix = false,
        (string From, string To)? rename = null)
    {
        if (channelIdMap.TryGetValue(sourceChannelId, out var existingChannelId))
        {
            return existingChannelId;
        }

        var channel = sourceProject.Channels.Single(item => item.Id == sourceChannelId);
        var suffix = sourceChannelId[(sourceChannelId.LastIndexOf('.') + 1)..];
        var prefix = channel.Kind == ChannelKind.DigitalInput ? "di" : "do";
        var baseId = omitSuffix ? $"{prefix}.{componentId}" : $"{prefix}.{componentId}.{suffix}";
        var channelId = baseId;
        var ordinal = 2;
        while (targetProject.Channels.Any(item => item.Id == channelId) ||
               channelIdMap.Values.Contains(channelId, StringComparer.Ordinal))
        {
            channelId = $"{baseId}-{ordinal++}";
        }

        channelIdMap[sourceChannelId] = channelId;
        channel.Id = channelId;
        // spec5:676 채널 이름은 새 장치를 추가할 때와 같은 규칙("〈장치 이름〉 〈신호〉")이다. 원본 장치 이름으로 시작하면 그 앞부분만 새 장치 이름으로 바꾼다.
        if (rename is { } map && channel.Name.StartsWith(map.From, StringComparison.Ordinal)) channel.Name = map.To + channel.Name[map.From.Length..];
        targetProject.Channels.Add(channel);
        return channelId;
    }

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

    private static string NextUniqueId(string baseId, IEnumerable<string> ids)
    {
        var existing = ids.ToHashSet(StringComparer.Ordinal);
        if (!existing.Contains(baseId))
        {
            return baseId;
        }

        var ordinal = 2;
        while (existing.Contains($"{baseId}-{ordinal}"))
        {
            ordinal++;
        }
        return $"{baseId}-{ordinal}";
    }
}
