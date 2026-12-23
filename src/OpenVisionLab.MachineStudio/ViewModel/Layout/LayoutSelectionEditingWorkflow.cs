using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record LayoutAlignmentInput(LayoutItem Anchor, double X, double Y);

internal sealed record LayoutAlignmentRow(LayoutItem Item, double StartX, double StartY, double X, double Y,
    double? CenterY, bool Fixed, DeviceDefinition? SensorDevice = null, string? InputSignal = null);

internal sealed record LayoutAlignmentReview(string Title, string Message, LayoutAlignmentRow[] Rows)
{
    internal bool CanApply => Rows.Any(row => row.StartX != row.X || row.StartY != row.Y);
}

internal sealed record ConveyorSnapCandidate(LayoutItem Item, double StartX, double StartY, double X, double Y,
    LayoutComponentDefinition? Anchor = null, double Distance = 0, double RailOffset = 0, string? AxisId = null, double AxisOffsetX = 0)
{
    internal bool AlignsEnds => Item.Component?.Kind == LayoutComponentKind.Conveyor && Anchor is not null;
}

public sealed class LineAlignmentPreview
{
    internal LineAlignmentPreview(ConveyorSnapCandidate[] choices, int index, bool pinned)
    {
        Choices = choices;
        Index = index;
        Pinned = pinned;
    }

    internal ConveyorSnapCandidate[] Choices { get; }
    internal int Index { get; }
    internal bool Pinned { get; }
    internal ConveyorSnapCandidate Candidate => Choices[Index];

    public string Reference => string.Format(OpenVisionLanguageService.T("Layout.ConveyorSnap.Reference"), Index + 1, Choices.Length);
    public string Name => Candidate.Anchor!.Name;
    public string End => OpenVisionLanguageService.T(Candidate.RailOffset == 0 ? "Layout.ConveyorSnap.Start" : "Layout.ConveyorSnap.End");
    public string Movement => string.Format(OpenVisionLanguageService.T("Layout.ConveyorSnap.Movement"),
        Candidate.X - Candidate.StartX, Candidate.Y - Candidate.StartY);
    public bool CanCycle => Choices.Length > 1;
}

/// <summary>
/// Owns WPF-neutral selection editing state and geometry. The parent ViewModel
/// supplies the current selection and keeps responsibility for notifications,
/// project ownership, and edit-session presentation.
/// </summary>
internal sealed class LayoutSelectionEditingWorkflow
{
    private IReadOnlyDictionary<LayoutItem, (double X, double Y)>? _dragStartPositions;
    private LayoutTransformStart? _transformStart;
    private IReadOnlyCollection<LayoutItem> _dragXLockedItems = Array.Empty<LayoutItem>();
    private IReadOnlyDictionary<LayoutItem, (DigitalSensorDefinition Sensor, double CenterY)> _dragSensorStarts =
        new Dictionary<LayoutItem, (DigitalSensorDefinition, double)>();
    private IReadOnlyDictionary<LayoutItem, (VirtualCameraDefinition Camera, double CenterY)> _dragCameraStarts =
        new Dictionary<LayoutItem, (VirtualCameraDefinition, double)>();

    private const double PositionLimit = 5000d;
    private const double SnapRadius = 45d;
    private const double SensorCenterLimit = 1000d;

    /// <summary>센서 장치가 가리키는 정의(프로젝트 Devices). 없으면 감지 중심은 따라 움직이지 않는다.</summary>
    internal Func<LayoutItem, DigitalSensorDefinition?>? SensorResolver { get; set; }

    /// <summary>카메라 장치가 가리키는 정의(프로젝트 Devices). 없으면 보는 점(lookZ)은 따라 움직이지 않는다.</summary>
    internal Func<LayoutItem, VirtualCameraDefinition?>? CameraResolver { get; set; }

    internal bool IsDragging(LayoutItem item) => _dragStartPositions?.ContainsKey(item) == true;

    internal bool HasActiveGesture => _dragStartPositions is not null || _transformStart is not null;

    // 묶음은 모양을 유지하려고 가장 먼저 한계(±5000 mm)에 닿는 항목 기준으로 이동량을 줄인다(spec5:636).
    // 이미 한계 밖인 항목은 제한하지 않는다(기존 데이터를 끌어 당기지 않는다).
    private static double ClampDelta(double delta, IEnumerable<double> starts)
    {
        foreach (var start in starts)
        {
            if (Math.Abs(start) > PositionLimit) continue;
            delta = Math.Min(PositionLimit - start, Math.Max(-PositionLimit - start, delta));
        }
        return delta;
    }

    // 센서를 Y로 옮기면 감지 중심(zoneZ)도 같은 만큼 옮긴다. 중심은 ±1000 mm에서 멈춘다(spec5:636).
    private static void ShiftSensorCenter(DigitalSensorDefinition sensor, double centerY, double deltaY) =>
        sensor.DetectionCenterY = deltaY == 0 ? centerY : Math.Clamp(centerY + deltaY, -SensorCenterLimit, SensorCenterLimit);

    // 끝난 끌기의 센서 시작값. 끌기 뒤 Y 되돌리기가 ±1000에서 멈춘 중심이 아니라 시작 중심 + 누적 이동량으로 계산하게 한다.
    private sealed class SensorShiftTrack(DigitalSensorDefinition sensor, double startCenterY, double startY, double lastY, double lastCenterY)
    {
        public DigitalSensorDefinition Sensor { get; } = sensor;
        public double StartCenterY { get; } = startCenterY;
        public double StartY { get; } = startY;
        public double LastY { get; set; } = lastY;
        public double LastCenterY { get; set; } = lastCenterY;
    }

    private readonly Dictionary<LayoutItem, SensorShiftTrack> _completedSensorTracks = new();

    /// <summary>이미 옮긴 센서의 감지 중심을 deltaY만큼 옮긴다(화살표 이동 · 끌기 뒤 Y 되돌리기). 호출 전에 item.CurrentY는 이미 바뀌어 있어야 한다.</summary>
    internal void ShiftSensorCenterBy(LayoutItem item, double deltaY)
    {
        if (deltaY == 0 || SensorResolver?.Invoke(item) is not { DetectionCenterY: { } centerY } sensor)
        {
            return;
        }

        // 직전 끌기 뒤 위치·중심이 그대로일 때만 시작값 기준으로 잇는다. 그 사이 실행 취소·속성 편집이 있었으면 현재 값 + 이동량으로 돌아간다.
        if (_completedSensorTracks.TryGetValue(item, out var track))
        {
            if (ReferenceEquals(track.Sensor, sensor) && centerY == track.LastCenterY && Math.Abs(item.CurrentY - deltaY - track.LastY) < 0.000001d)
            {
                ShiftSensorCenter(sensor, track.StartCenterY, item.CurrentY - track.StartY);
                track.LastY = item.CurrentY;
                track.LastCenterY = sensor.DetectionCenterY!.Value;
                return;
            }

            _completedSensorTracks.Remove(item);
        }

        ShiftSensorCenter(sensor, centerY, deltaY);
    }

    // 카메라를 Y로 옮기면 보는 점(lookZ = Geometry.CenterY)도 같은 만큼 옮긴다. ±1000 mm에서 멈춘다(spec5:636).
    // Geometry가 없는 카메라는 만들지 않고 그대로 둔다.
    private static void ShiftCameraLook(VirtualCameraDefinition camera, double centerY, double deltaY)
    {
        if (camera.Geometry is { } geometry)
        {
            camera.Geometry = geometry with { CenterY = deltaY == 0 ? centerY : Math.Clamp(centerY + deltaY, -SensorCenterLimit, SensorCenterLimit) };
        }
    }

    /// <summary>이미 옮긴 카메라의 현재 보는 점에 deltaY를 더한다(화살표 이동 · 끌기 뒤 Y 되돌리기).</summary>
    internal void ShiftCameraLookBy(LayoutItem item, double deltaY)
    {
        if (deltaY != 0 && CameraResolver?.Invoke(item) is { Geometry: { } geometry } camera)
        {
            ShiftCameraLook(camera, geometry.CenterY, deltaY);
        }
    }

    // 축에 장착된 카메라의 X는 축 위치가 정한다. 축이 선택에 함께 없으면 X는 옮기지 않는다(spec5:658, 674).
    internal static bool IsXLockedMountedCamera(
        LayoutItem item,
        IReadOnlyCollection<LayoutItem> selectedItems,
        IEnumerable<LayoutComponentDefinition>? components)
    {
        if (item.Component is not { Kind: LayoutComponentKind.Camera, MountedOnComponentId: { } axisId } ||
            components is null)
        {
            return false;
        }

        return components.Any(component => component.Id == axisId && component.Kind == LayoutComponentKind.LinearStage) &&
            !selectedItems.Any(selected => selected.Component?.Id == axisId);
    }

    internal bool BeginSelectionDrag(
        IEnumerable<LayoutItem> selectedItems,
        bool isEditable,
        IEnumerable<LayoutComponentDefinition>? components = null)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);
        if (!isEditable || _dragStartPositions is not null || _transformStart is not null)
        {
            return false;
        }

        var selected = selectedItems.Where(item => item.Component is not null).ToArray();
        if (selected.Length == 0)
        {
            return false;
        }

        _completedSensorTracks.Clear();
        _dragXLockedItems = selected.Where(item => IsXLockedMountedCamera(item, selected, components)).ToArray();
        _dragStartPositions = selected.ToDictionary(item => item, item => (item.CurrentX, item.CurrentY));
        // 취소 때 되돌리도록 센서 감지 중심의 시작값을 같이 기억한다(DetectionCenterY가 없으면 따라 움직일 중심도 없다).
        _dragSensorStarts = selected
            .Select(item => (Item: item, Sensor: SensorResolver?.Invoke(item)))
            .Where(entry => entry.Sensor?.DetectionCenterY is not null)
            .ToDictionary(entry => entry.Item, entry => (entry.Sensor!, entry.Sensor!.DetectionCenterY!.Value));
        _dragCameraStarts = selected
            .Select(item => (Item: item, Camera: CameraResolver?.Invoke(item)))
            .Where(entry => entry.Camera?.Geometry is not null)
            .ToDictionary(entry => entry.Item, entry => (entry.Camera!, entry.Camera!.Geometry!.CenterY));
        return true;
    }

    internal bool UpdateSelectionDrag(
        double deltaX,
        double deltaY,
        LayoutItem? primaryItem,
        bool snapToGrid,
        double gridSize,
        Action? previewChanged = null)
    {
        if (_dragStartPositions is null || _dragStartPositions.Count == 0 ||
            !double.IsFinite(deltaX) || !double.IsFinite(deltaY) ||
            snapToGrid && (!double.IsFinite(gridSize) || gridSize <= 0))
        {
            return false;
        }

        var primary = primaryItem is not null && _dragStartPositions.ContainsKey(primaryItem)
            ? primaryItem
            : _dragStartPositions.Keys.First();
        var primaryStart = _dragStartPositions[primary];
        // Shift로 고정한 축(이동량 0)은 스냅으로도 건드리지 않는다(spec5:634).
        var appliedX = snapToGrid && deltaX != 0
            ? SnapCoordinate(primaryStart.X + deltaX, gridSize) - primaryStart.X
            : deltaX;
        var appliedY = snapToGrid && deltaY != 0
            ? SnapCoordinate(primaryStart.Y + deltaY, gridSize) - primaryStart.Y
            : deltaY;

        if (_dragStartPositions.Any(entry =>
            !double.IsFinite(entry.Value.X + appliedX) || !double.IsFinite(entry.Value.Y + appliedY)))
        {
            return false;
        }

        appliedX = ClampDelta(appliedX, _dragStartPositions.Where(entry => !_dragXLockedItems.Contains(entry.Key)).Select(entry => entry.Value.X));
        appliedY = ClampDelta(appliedY, _dragStartPositions.Values.Select(start => start.Y));

        bool moved = false;
        foreach (var (item, start) in _dragStartPositions)
        {
            var previous = (item.CurrentX, item.CurrentY);
            if (!_dragXLockedItems.Contains(item))
            {
                item.SetCurrentX(start.X + appliedX, snapToGrid: false);
            }
            item.SetCurrentY(start.Y + appliedY, snapToGrid: false);
            moved |= previous != (item.CurrentX, item.CurrentY);
        }

        foreach (var (sensor, centerY) in _dragSensorStarts.Values)
        {
            ShiftSensorCenter(sensor, centerY, appliedY);
        }

        foreach (var (camera, centerY) in _dragCameraStarts.Values)
        {
            ShiftCameraLook(camera, centerY, appliedY);
        }

        if (moved) previewChanged?.Invoke();
        return true;
    }

    // 확정 직전 호출: 기준 항목(없으면 첫 항목)의 시작 위치 대비 이동량(spec5:611).
    internal (LayoutItem Item, int Count, double DeltaX, double DeltaY)? GetSelectionDragMove(LayoutItem? primaryItem)
    {
        if (_dragStartPositions is null || _dragStartPositions.Count == 0)
        {
            return null;
        }

        var primary = primaryItem is not null && _dragStartPositions.ContainsKey(primaryItem)
            ? primaryItem
            : _dragStartPositions.Keys.First();
        var start = _dragStartPositions[primary];
        return (primary, _dragStartPositions.Count, primary.CurrentX - start.X, primary.CurrentY - start.Y);
    }

    internal ConveyorSnapCandidate[] SuggestPlacements(MachineProjectDocument project, MachineLayoutDefinition layout,
        IEnumerable<LayoutItem> visible, LayoutItem item)
    {
        if (_dragStartPositions is not null || _transformStart is not null ||
            item.Component is not { MountedOnComponentId: null, MaterialConveyorId: null } part ||
            string.IsNullOrWhiteSpace(item.UnitId) || LayoutGroupNormalizer.GroupOf(layout, item.Id) is not null ||
            layout.Components.Any(other => other.MountedOnComponentId == part.Id || other.MaterialConveyorId == part.Id)) return [];

        var shown = visible.Select(entry => entry.Component).ToHashSet();
        var devices = project.Devices.ToLookup(device => device.Id);
        var parts = layout.Components.ToLookup(component => component.Id);
        var bindings = layout.Components.ToLookup(component => component.BehaviorBindingId);
        bool Available(LayoutComponentDefinition component) =>
            shown.Contains(component) && !string.IsNullOrWhiteSpace(component.Id) && parts[component.Id].Count() == 1 &&
            !string.IsNullOrWhiteSpace(component.BehaviorBindingId) && bindings[component.BehaviorBindingId].Count() == 1 &&
            double.IsFinite(component.Transform.X) && double.IsFinite(component.Transform.Y) && double.IsFinite(component.Transform.RotationDegrees) &&
            component.Size.Width > 0 && component.Size.Height > 0 && double.IsFinite(component.Size.Width + component.Size.Height);
        if (!Available(part) || devices[part.BehaviorBindingId!].ToArray() is not [var device]) return [];

        bool supported = part.Kind switch
        {
            LayoutComponentKind.Camera => device is { Kind: DeviceKind.Camera, Camera: { ScanLength: null } camera, Sensor: null, Cylinder: null } &&
                camera.Geometry?.AxisId is null && camera.NumericalInput?.AxisId is null && !HardwareLineScanProfile.IsEnabled(device),
            LayoutComponentKind.DigitalSensor => device is { Kind: DeviceKind.Sensor, Sensor: { } sensor, Camera: null, Cylinder: null } &&
                string.IsNullOrWhiteSpace(sensor.TargetComponentId),
            LayoutComponentKind.PneumaticCylinder => device is { Kind: DeviceKind.Cylinder, Cylinder.Stroke: > 0, Camera: null, Sensor: null } &&
                part.Preset is null or "pusher" or "cylinder" or "cyl-electric" &&
                string.IsNullOrEmpty(device.Properties.GetValueOrDefault("materialPushExitId")),
            _ => false
        };
        if (!supported) return [];

        bool CanPlace(ConveyorSnapCandidate candidate)
        {
            if (candidate.Anchor is not { } anchor || !Available(anchor) ||
                !(Math.Abs(candidate.X) <= PositionLimit && Math.Abs(candidate.Y) <= PositionLimit)) return false;
            if (candidate.AxisId is { } axisId)
                return project.Axes.Where(axis => axis.Id == axisId).ToArray() is [{ Kind: AxisKind.Linear }] &&
                    !layout.Components.Any(other => other.MountedOnComponentId == anchor.Id) &&
                    !project.Devices.Any(other => other.Camera?.Geometry?.AxisId == axisId || other.Camera?.NumericalInput?.AxisId == axisId);
            if (!IsStraightConveyor(anchor, devices)) return false;
            bool moved = double.Hypot(candidate.X - item.CurrentX, candidate.Y - item.CurrentY) > 1e-9;
            if (device.Sensor is { } sensor)
                return moved || sensor.DetectionCenterY != anchor.Transform.Y || item.CurrentHeight != anchor.Size.Height;
            // Keep the authored forward direction. Only the rail facing into the belt is a valid pusher position.
            double relative = part.Transform.RotationDegrees - anchor.Transform.RotationDegrees;
            if (!moved || Math.Abs(Math.IEEERemainder(relative - 90, 180)) > 1e-9) return false;
            var direction = Machine.Simulation.Layout.LayoutMountResolver.StageDirection(part.Transform.RotationDegrees);
            double reach = (anchor.Transform.X - candidate.X) * direction.X + (anchor.Transform.Y - candidate.Y) * direction.Y;
            return reach > 0 && reach - anchor.Size.Height / 2 <= device.Cylinder!.Stroke + 1e-9;
        }

        return PlanConveyorSnaps(project, layout, item, item.CurrentX, item.CurrentY, item.CurrentX, item.CurrentY,
            item.CurrentX, item.CurrentY, suggestPlacement: true).Where(CanPlace).ToArray();
    }

    internal static ConveyorSnapCandidate[] PlanConveyorSnaps(
        MachineProjectDocument project, MachineLayoutDefinition layout, LayoutItem item,
        double startX, double startY, double dropX, double dropY, double freeX, double freeY,
        bool alignConveyors = false, bool suggestPlacement = false)
    {
        if (item.Component is not { MountedOnComponentId: null } part || item.UnitId is not { Length: > 0 } unitId ||
            LayoutGroupNormalizer.GroupOf(layout, item.Id) is not null ||
            !double.IsFinite(dropX) || !double.IsFinite(dropY)) return [];

        var free = new ConveyorSnapCandidate(item, startX, startY, freeX, freeY);
        bool alignEnds = alignConveyors && part.Kind == LayoutComponentKind.Conveyor;
        if (alignEnds && (string.IsNullOrWhiteSpace(unitId) || IsLineAnchor(project, layout, part))) return [];

        var bindings = alignEnds ? project.Devices.ToLookup(device => device.Id) : null;
        if (bindings is not null && !IsStraightConveyor(part, bindings)) return [];
        var device = alignEnds ? null : project.Devices.FirstOrDefault(candidate => candidate.Id == part.BehaviorBindingId);
        var candidates = new List<ConveyorSnapCandidate>();
        foreach (var anchor in layout.Components.Where(anchor => anchor.UnitId == unitId && anchor.Id != part.Id))
        {
            if (bindings is not null)
            {
                if (!IsStraightConveyor(anchor, bindings) || !TryLineOffset(anchor, part, out double offsetX, out double offsetY)) continue;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    double x = anchor.Transform.X + sign * offsetX, y = anchor.Transform.Y + sign * offsetY;
                    double distance = Math.Sqrt(Math.Pow(x - dropX, 2) + Math.Pow(y - dropY, 2));
                    if (distance > SnapRadius) continue;
                    candidates.Add(free with { X = x, Y = y, Anchor = anchor, Distance = distance, RailOffset = sign < 0 ? 0 : anchor.Size.Width });
                }
                continue;
            }

            if (part.Kind == LayoutComponentKind.Camera && anchor is { Kind: LayoutComponentKind.LinearStage, MountedOnComponentId: null } &&
                anchor.Transform.RotationDegrees % 360 == 0 && device?.Camera is { } camera &&
                camera.Geometry?.AxisId is null && camera.NumericalInput?.AxisId is null)
            {
                var axis = project.Axes.FirstOrDefault(axis => axis.Id == anchor.BehaviorBindingId && axis.Unit == "mm");
                if (axis is null) continue;
                if (suggestPlacement)
                {
                    double mount = anchor.Transform.X + LibraryAutoPlacement.CameraMountOffset;
                    double shift = LibraryAutoPlacement.CameraShift(layout, project, part, mount) ?? 0;
                    double suggestedOffset = Math.Clamp(LibraryAutoPlacement.CameraMountOffset + shift, -1000, 1000);
                    double x = anchor.Transform.X + axis.HomePosition + suggestedOffset;
                    candidates.Add(free with { X = x, Anchor = anchor, Distance = double.Hypot(x - startX, anchor.Transform.Y - startY),
                        AxisId = axis.Id, AxisOffsetX = suggestedOffset });
                    continue;
                }
                double offset = dropX - anchor.Transform.X - axis.HomePosition;
                double distance = Math.Sqrt(offset * offset + Math.Pow(dropY - anchor.Transform.Y, 2));
                candidates.Add(free with { X = dropX, Y = dropY, Anchor = anchor, Distance = distance, AxisId = axis.Id, AxisOffsetX = offset });
                continue;
            }

            if (anchor.Kind != LayoutComponentKind.Conveyor || !(anchor.Size.Width > 0) || !(anchor.Size.Height > 0)) continue;
            var edges = part.Kind switch
            {
                LayoutComponentKind.FeedPosition when part.MaterialConveyorId is null ||
                    layout.Components.Any(linked => linked.Id == part.MaterialConveyorId && linked.Kind == LayoutComponentKind.Conveyor) => new[] { 0d },
                LayoutComponentKind.ExitPosition when part.MaterialConveyorId is null || part.MaterialConveyorId == anchor.Id => new[] { 0d },
                LayoutComponentKind.DigitalSensor when device?.Sensor is not null &&
                    anchor.Transform.RotationDegrees % 180 == 0 && part.Transform.RotationDegrees % 180 == 0 &&
                    Math.Abs(anchor.Transform.Y) <= SensorCenterLimit => new[] { -anchor.Size.Height / 2 - 12, anchor.Size.Height / 2 + 12 },
                LayoutComponentKind.PneumaticCylinder when device?.Cylinder is { Stroke: var stroke } && double.IsFinite(stroke) =>
                    new[] { -anchor.Size.Height / 2 - Math.Max(30, stroke / 2), anchor.Size.Height / 2 + 12 },
                _ => Array.Empty<double>()
            };
            if (edges.Length == 0) continue;

            // Dev stores the conveyor center; R54 starts its distance at the leading end.
            double radians = anchor.Transform.RotationDegrees * Math.PI / 180d;
            double cos = Math.Cos(radians), sin = Math.Sin(radians);
            double dx = dropX - anchor.Transform.X, dy = dropY - anchor.Transform.Y;
            double along = Math.Clamp(dx * cos + dy * sin, -anchor.Size.Width / 2, anchor.Size.Width / 2);
            foreach (double edge in edges)
            {
                double x = anchor.Transform.X + along * cos - edge * sin;
                double y = anchor.Transform.Y + along * sin + edge * cos;
                double distance = Math.Sqrt(Math.Pow(x - dropX, 2) + Math.Pow(y - dropY, 2));
                candidates.Add(free with { X = x, Y = y, Anchor = anchor, Distance = distance, RailOffset = along + anchor.Size.Width / 2 });
            }
        }

        if (suggestPlacement) return candidates.OrderBy(plan => plan.Distance).ToArray();
        var matches = candidates.Where(plan => plan.Distance <= SnapRadius && IsLegalDrop(plan))
            .OrderBy(plan => plan.Distance).ThenBy(plan => plan.Anchor!.Id, StringComparer.Ordinal).ToArray();
        return matches.Length == 0 && !alignEnds && (freeX != startX || freeY != startY) ? [free] : matches;
    }

    internal static bool IsLineAnchor(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition part) =>
        part.MountedOnComponentId is not null || part.MaterialConveyorId is not null ||
        LayoutGroupNormalizer.GroupOf(layout, part.Id) is not null ||
        layout.Components.Any(other => other.MountedOnComponentId == part.Id || other.MaterialConveyorId == part.Id) ||
        project.Devices.Any(other => other.Workpiece?.ConveyorComponentId == part.Id);

    internal static (LayoutComponentDefinition Source, LayoutComponentDefinition Destination)? FindTransferPair(
        MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition selected)
    {
        if (string.IsNullOrWhiteSpace(selected.UnitId)) return null;
        var parts = layout.Components.Where(part => part.UnitId == selected.UnitId).ToArray();
        var feeds = parts.Where(part => part.Kind == LayoutComponentKind.FeedPosition).Select(part => part.MaterialConveyorId).Distinct();
        if (feeds.ToArray() is not [string feedId]) return null;
        var bindings = project.Devices.ToLookup(device => device.Id);
        if (parts.FirstOrDefault(part => part.Id == feedId) is not { } source || !IsStraightConveyor(source, bindings)) return null;
        LayoutComponentDefinition? destination = null;
        foreach (var part in parts)
        {
            if (part == source || (selected != source && part != selected) || !IsStraightConveyor(part, bindings) ||
                !TryLineOffset(source, part, out double dx, out double dy)) continue;
            double x = part.Transform.X - source.Transform.X, y = part.Transform.Y - source.Transform.Y;
            if (double.Hypot(x - dx, y - dy) > 1e-6 && double.Hypot(x + dx, y + dy) > 1e-6) continue;
            if (destination is not null) return null;
            destination = part;
        }
        return destination is null ? null : (source, destination);
    }

    private static bool TryLineOffset(LayoutComponentDefinition anchor, LayoutComponentDefinition part, out double x, out double y)
    {
        // Parallel belts touch when their centers are the sum of their half-lengths apart.
        double halfTurn = anchor.Transform.RotationDegrees % 360 / 180;
        double span = (anchor.Size.Width + part.Size.Width) / 2;
        x = span * double.CosPi(halfTurn);
        y = span * double.SinPi(halfTurn);
        return Math.Abs(Math.IEEERemainder(part.Transform.RotationDegrees - anchor.Transform.RotationDegrees, 180)) <= 1e-9 &&
            Math.Abs(ConveyorTop(part) - ConveyorTop(anchor)) <= 1e-9;
    }

    private static bool IsStraightConveyor(LayoutComponentDefinition part, ILookup<string, DeviceDefinition> bindings) =>
        part is { Kind: LayoutComponentKind.Conveyor, MountedOnComponentId: null, MaterialConveyorId: null,
            Size: { Width: > 0, Height: > 0 }, Transform: not null } &&
        !string.IsNullOrWhiteSpace(part.Id) && !string.IsNullOrWhiteSpace(part.BehaviorBindingId) &&
        bindings[part.BehaviorBindingId].Take(2).ToArray() is [{ Kind: DeviceKind.Conveyor, Conveyor: not null, Sensor: null, Camera: null }] &&
        (part.Preset is null || LayoutComponentPresetCatalog.Find(part.Preset)?.Kind == LayoutComponentKind.Conveyor) &&
        double.IsFinite(part.Size.Width) && double.IsFinite(part.Size.Height) &&
        double.IsFinite(part.Transform.X) && double.IsFinite(part.Transform.Y) && double.IsFinite(part.Transform.RotationDegrees) &&
        (part.VerticalEnvelope is null or { Height: > 0 }) && double.IsFinite(ConveyorTop(part));

    private static double ConveyorTop(LayoutComponentDefinition part) => part.VerticalEnvelope is { } envelope
        ? envelope.BaseElevation + envelope.Height
        : LayoutVerticalEnvelope.GetSchematicHeight(part.Size.Width, part.Size.Height);

    private static bool IsLegalDrop(ConveyorSnapCandidate plan) =>
        double.IsFinite(plan.X) && double.IsFinite(plan.Y) &&
        (Math.Abs(plan.StartX) > PositionLimit || Math.Abs(plan.X) <= PositionLimit) &&
        (Math.Abs(plan.StartY) > PositionLimit || Math.Abs(plan.Y) <= PositionLimit);

    internal bool CompleteSelectionDrag()
    {
        if (_dragStartPositions is null)
        {
            return false;
        }

        var changed = _dragStartPositions.Any(entry =>
            entry.Key.CurrentX != entry.Value.X || entry.Key.CurrentY != entry.Value.Y);
        _completedSensorTracks.Clear();
        foreach (var (item, (sensor, startCenterY)) in _dragSensorStarts)
        {
            if (sensor.DetectionCenterY is { } lastCenterY)
            {
                _completedSensorTracks[item] = new SensorShiftTrack(sensor, startCenterY, _dragStartPositions[item].Y, item.CurrentY, lastCenterY);
            }
        }

        _dragStartPositions = null;
        _dragSensorStarts = new Dictionary<LayoutItem, (DigitalSensorDefinition, double)>();
        _dragCameraStarts = new Dictionary<LayoutItem, (VirtualCameraDefinition, double)>();
        return changed;
    }

    internal void CancelSelectionDrag()
    {
        if (_dragStartPositions is null)
        {
            return;
        }

        foreach (var (item, start) in _dragStartPositions)
        {
            item.SetCurrentX(start.X, snapToGrid: false);
            item.SetCurrentY(start.Y, snapToGrid: false);
        }

        foreach (var (sensor, centerY) in _dragSensorStarts.Values)
        {
            sensor.DetectionCenterY = centerY;
        }

        foreach (var (camera, centerY) in _dragCameraStarts.Values)
        {
            ShiftCameraLook(camera, centerY, 0);
        }

        _dragSensorStarts = new Dictionary<LayoutItem, (DigitalSensorDefinition, double)>();
        _completedSensorTracks.Clear();
        _dragCameraStarts = new Dictionary<LayoutItem, (VirtualCameraDefinition, double)>();
        _dragStartPositions = null;
    }

    internal bool BeginSelectionTransform(
        IEnumerable<LayoutItem> selectedItems,
        LayoutTransformHandle handle,
        bool isEditable)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);
        if (!isEditable || _dragStartPositions is not null || _transformStart is not null)
        {
            return false;
        }

        var selected = selectedItems.Where(item => item.Component is not null).ToArray();
        if (selected.Length == 0)
        {
            return false;
        }

        var items = selected.Select(item => new LayoutTransformItemStart(
            item,
            item.CurrentX,
            item.CurrentY,
            item.CurrentWidth,
            item.CurrentHeight,
            item.CurrentRotationDegrees)).ToArray();
        var bounds = GetTransformBounds(items);
        _transformStart = new LayoutTransformStart(
            items,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            handle);
        return true;
    }

    internal bool UpdateSelectionTransform(
        double pointerX,
        double pointerY,
        bool snapToGrid,
        double gridSize,
        bool preserveAspectRatio = false)
    {
        if (_transformStart is not { } start ||
            !double.IsFinite(pointerX) ||
            !double.IsFinite(pointerY))
        {
            return false;
        }

        if (start.Items.Count == 1)
        {
            return UpdateSingleSelectionTransform(
                start,
                pointerX,
                pointerY,
                snapToGrid,
                gridSize,
                preserveAspectRatio);
        }

        return start.Handle == LayoutTransformHandle.Rotation
            ? UpdateGroupRotation(start, pointerX, pointerY)
            : UpdateGroupResize(start, pointerX, pointerY, snapToGrid, gridSize, preserveAspectRatio);
    }

    internal bool CompleteSelectionTransform()
    {
        if (_transformStart is not { } start)
        {
            return false;
        }

        var changed = start.Items.Any(item =>
            item.Item.CurrentX != item.X ||
            item.Item.CurrentY != item.Y ||
            item.Item.CurrentWidth != item.Width ||
            item.Item.CurrentHeight != item.Height ||
            item.Item.CurrentRotationDegrees != item.RotationDegrees);
        _transformStart = null;
        return changed;
    }

    internal void CancelSelectionTransform()
    {
        if (_transformStart is not { } start)
        {
            return;
        }

        SetTransformValues(start.Items.Select(item => new LayoutTransformValue(
            item.Item,
            item.X,
            item.Y,
            item.Width,
            item.Height,
            item.RotationDegrees)));
        _transformStart = null;
    }

    internal bool NudgeSelection(
        IEnumerable<LayoutItem> selectedItems,
        string direction,
        bool snapToGrid,
        double gridSize)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);
        if (snapToGrid && (!double.IsFinite(gridSize) || gridSize <= 0))
        {
            return false;
        }

        var step = snapToGrid ? gridSize : 1d;
        return direction switch
        {
            "Left" => MoveSelection(selectedItems, -step, 0),
            "Right" => MoveSelection(selectedItems, step, 0),
            "Up" => MoveSelection(selectedItems, 0, -step),
            "Down" => MoveSelection(selectedItems, 0, step),
            _ => false
        };
    }

    internal bool MoveSelectionBy(
        IEnumerable<LayoutItem> selectedItems,
        double deltaX,
        double deltaY,
        bool isEditable)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);
        if (!isEditable || !double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            return false;
        }

        if (Math.Abs(deltaX) < 0.000001d && Math.Abs(deltaY) < 0.000001d)
        {
            return false;
        }

        return MoveSelection(selectedItems, deltaX, deltaY);
    }

    internal bool AlignSelection(
        IEnumerable<LayoutItem> selectedItems,
        LayoutItem? primary,
        LayoutSelectionAlignment alignment)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);
        var selected = selectedItems.Where(item => item.Component is not null).ToArray();
        if (selected.Length < 2 || primary?.Component is null ||
            alignment is LayoutSelectionAlignment.HorizontalSpacing or LayoutSelectionAlignment.VerticalSpacing or LayoutSelectionAlignment.SensorFlow or LayoutSelectionAlignment.RelativePosition)
        {
            return false;
        }

        var (primaryHalfWidth, primaryHalfHeight) = GetRotatedHalfExtents(primary);
        var anchor = alignment switch
        {
            LayoutSelectionAlignment.Left => primary.CurrentX - primaryHalfWidth,
            LayoutSelectionAlignment.HorizontalCenter => CenterCoordinate(primary, alignment),
            LayoutSelectionAlignment.Right => primary.CurrentX + primaryHalfWidth,
            LayoutSelectionAlignment.Top => primary.CurrentY - primaryHalfHeight,
            LayoutSelectionAlignment.VerticalCenter => CenterCoordinate(primary, alignment),
            LayoutSelectionAlignment.Bottom => primary.CurrentY + primaryHalfHeight,
            _ => throw new ArgumentOutOfRangeException(nameof(alignment), alignment, null)
        };

        var changed = false;
        foreach (var item in selected)
        {
            var (halfWidth, halfHeight) = GetRotatedHalfExtents(item);
            switch (alignment)
            {
                case LayoutSelectionAlignment.Left:
                    changed |= SetX(item, anchor + halfWidth);
                    break;
                case LayoutSelectionAlignment.HorizontalCenter:
                    changed |= SetX(item, anchor);
                    break;
                case LayoutSelectionAlignment.Right:
                    changed |= SetX(item, anchor - halfWidth);
                    break;
                case LayoutSelectionAlignment.Top:
                    changed |= SetY(item, anchor + halfHeight);
                    break;
                case LayoutSelectionAlignment.VerticalCenter:
                    changed |= SetY(item, anchor);
                    break;
                case LayoutSelectionAlignment.Bottom:
                    changed |= SetY(item, anchor - halfHeight);
                    break;
            }
        }

        return changed;
    }

    private static double CenterCoordinate(LayoutItem primary, LayoutSelectionAlignment alignment) =>
        alignment == LayoutSelectionAlignment.HorizontalCenter ? primary.CurrentX : primary.CurrentY;

    internal LayoutAlignmentReview? PlanAlignment(MachineProjectDocument project, MachineLayoutDefinition layout,
        IEnumerable<LayoutItem> visible, IReadOnlyList<LayoutItem> selected, LayoutItem? primary, LayoutSelectionAlignment alignment,
        LayoutAlignmentInput? input = null)
    {
        if (_dragStartPositions is not null || _transformStart is not null) return null;
        if (alignment == LayoutSelectionAlignment.SensorFlow) return PlanSensorFlow(project, layout, visible, selected);
        if (alignment is not (LayoutSelectionAlignment.VerticalCenter or LayoutSelectionAlignment.HorizontalCenter or
                LayoutSelectionAlignment.HorizontalSpacing or LayoutSelectionAlignment.VerticalSpacing or LayoutSelectionAlignment.RelativePosition)) return null;
        bool relative = alignment == LayoutSelectionAlignment.RelativePosition;
        if (relative && input is null) return null;
        var title = OpenVisionLanguageService.T(relative ? "Layout.Relative.RelativePosition" : $"Layout.Arrange.{alignment}");
        LayoutAlignmentReview Block(string reason, params object[] values) =>
            new(title, string.Format(OpenVisionLanguageService.T("Layout.Arrange." + reason), values), []);
        var spacing = alignment is LayoutSelectionAlignment.HorizontalSpacing or LayoutSelectionAlignment.VerticalSpacing;
        var horizontal = alignment is LayoutSelectionAlignment.VerticalCenter or LayoutSelectionAlignment.HorizontalSpacing;
        if (input is not null)
        {
            if (!selected.Contains(input.Anchor) || !double.IsFinite(input.X) || !double.IsFinite(input.Y) || spacing && input.X < 0)
                return new(title, OpenVisionLanguageService.T("Layout.Relative.Invalid"), []);
            primary = input.Anchor;
        }
        if (relative && selected.Count != 2) return new(title, OpenVisionLanguageService.T("Layout.Relative.Pair"), []);
        if (primary is null || selected.Count < (spacing && input is null ? 3 : 2)) return Block(spacing && input is null ? "NeedThree" : "NeedTwo");
        var shown = visible.ToHashSet();
        if (string.IsNullOrWhiteSpace(primary.UnitId) || selected.Any(item => item.UnitId != primary.UnitId || !shown.Contains(item)))
            return Block("SameUnit");

        foreach (var item in selected)
        {
            if (item.Component is not { } part || !layout.Components.Contains(part) ||
                part.Transform.X != item.CurrentX || part.Transform.Y != item.CurrentY ||
                !double.IsFinite(item.CurrentX) || !double.IsFinite(item.CurrentY) || !double.IsFinite(item.RotationDegrees) ||
                !(item.Width > 0 && item.Height > 0) || !double.IsFinite(item.Width + item.Height))
                return Block("Geometry", item.Name);
            if (LayoutGroupNormalizer.GroupOf(layout, item.Id) is { } group)
                return Block("Group", item.Name, string.Join(", ", layout.Components.Where(p => group.Members.Contains(p.Id)).Select(p => p.Name)));
            var linked = layout.Components.Where(other => other.MountedOnComponentId == item.Id || other.MaterialConveyorId == item.Id ||
                other.Id == part.MountedOnComponentId || other.Id == part.MaterialConveyorId).Select(other => other.Name)
                .Concat(project.Devices.Where(device => device.Workpiece?.ConveyorComponentId == item.Id).Select(device => device.Name)).ToArray();
            if (linked.Length > 0) return Block("Linked", item.Name, string.Join(", ", linked));
            if (part.MountedOnComponentId is not null || part.MaterialConveyorId is not null ||
                part.Kind is not (LayoutComponentKind.DigitalSensor or LayoutComponentKind.Camera or LayoutComponentKind.Conveyor or
                    LayoutComponentKind.DigitalIo or LayoutComponentKind.PneumaticCylinder)) return Block("Unsupported", item.Name);
            if (part.Kind is LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor)
            {
                if (string.IsNullOrWhiteSpace(item.BehaviorBindingId) ||
                    layout.Components.Count(p => p.BehaviorBindingId == item.BehaviorBindingId) != 1 ||
                    project.Devices.Count(device => device.Id == item.BehaviorBindingId) != 1 ||
                    (part.Kind == LayoutComponentKind.DigitalSensor ? SensorResolver?.Invoke(item) is null :
                        CameraResolver?.Invoke(item) is not { } camera || camera.Geometry?.AxisId is not null || camera.NumericalInput?.AxisId is not null))
                    return Block("Binding", item.Name);
            }
        }

        double Along(LayoutItem item) => horizontal ? item.CurrentX : item.CurrentY;
        double Half(LayoutItem item)
        {
            var extents = GetRotatedHalfExtents(item);
            return horizontal ? extents.HalfWidth : extents.HalfHeight;
        }
        var ordered = selected.OrderBy(Along).ToArray();
        const double tolerance = 1e-9;
        for (int i = 1; i < ordered.Length; ++i)
        {
            var distance = Along(ordered[i]) - Along(ordered[i - 1]);
            if (spacing && distance <= tolerance) return Block("Order", ordered[i - 1].Name, ordered[i].Name);
            if (!spacing && !relative && distance + tolerance < Half(ordered[i - 1]) + Half(ordered[i]))
                return Block("Overlap", ordered[i - 1].Name, ordered[i].Name);
        }
        // 직접 입력한 간격은 기준 장치 양쪽으로 적용한다. 자동 분배는 두 끝을 고정한다.
        var gap = input?.X ?? (Along(ordered[^1]) - Along(ordered[0]) + Half(ordered[0]) + Half(ordered[^1]) -
            ordered.Sum(item => 2 * Half(item))) / (ordered.Length - 1);
        if (spacing && (!double.IsFinite(gap) || gap < -tolerance)) return Block("NoRoom");
        gap = Math.Max(0, gap);
        var lines = new List<string>
        {
            spacing && input is null ? string.Format(OpenVisionLanguageService.T("Layout.Arrange.Gap"), ordered[0].Name, ordered[^1].Name, gap)
                : string.Format(OpenVisionLanguageService.T("Layout.Arrange.Anchor"), primary.Name)
        };
        var rows = new LayoutAlignmentRow[ordered.Length];
        double next = Along(ordered[0]);
        if (spacing && input is not null)
        {
            next = Along(primary);
            for (int i = Array.IndexOf(ordered, primary); i > 0; i--)
                next -= Half(ordered[i - 1]) + gap + Half(ordered[i]);
        }
        static double StartOffset(LayoutItem item) => item.Component?.Kind == LayoutComponentKind.Conveyor ? item.Width / 2 : 0;
        for (int i = 0; i < ordered.Length; i++)
        {
            var item = ordered[i];
            var fixedItem = spacing && input is null ? i == 0 || i == ordered.Length - 1 : item == primary;
            if (spacing && i > 0) next += Half(ordered[i - 1]) + gap + Half(item);
            double x = item.CurrentX, y = item.CurrentY;
            if (!fixedItem && relative)
            {
                x = primary.CurrentX - StartOffset(primary) + input!.X + StartOffset(item);
                y = primary.CurrentY + input.Y;
                var anchorSize = GetRotatedHalfExtents(primary);
                var size = GetRotatedHalfExtents(item);
                if (Math.Abs(primary.CurrentX - x) + tolerance < anchorSize.HalfWidth + size.HalfWidth &&
                    Math.Abs(primary.CurrentY - y) + tolerance < anchorSize.HalfHeight + size.HalfHeight)
                    return Block("Overlap", primary.Name, item.Name);
            }
            else if (!fixedItem)
            {
                var value = spacing ? next : CenterCoordinate(primary, alignment);
                if (spacing == horizontal) x = value;
                else y = value;
            }
            if (Math.Abs(x - item.CurrentX) <= tolerance) x = item.CurrentX;
            if (Math.Abs(y - item.CurrentY) <= tolerance) y = item.CurrentY;
            if (Math.Abs(x) > PositionLimit || Math.Abs(y) > PositionLimit ||
                input is not null && Math.Abs(x - StartOffset(item)) > PositionLimit) return Block("Geometry", item.Name);
            var center = SensorResolver?.Invoke(item)?.DetectionCenterY ?? CameraResolver?.Invoke(item)?.Geometry?.CenterY;
            if (center is { } original && !IsValidMovedCenter(original, y - item.CurrentY)) return Block("CenterLimit", item.Name);
            var row = rows[i] = new(item, item.CurrentX, item.CurrentY, x, y, center, fixedItem);
            lines.Add(DescribeAlignment(row));
        }
        if (rows.All(row => row.StartX == row.X && row.StartY == row.Y)) lines.Insert(0, OpenVisionLanguageService.T("Layout.Arrange.Already"));
        lines.Add(OpenVisionLanguageService.T("Layout.Arrange.Scope"));
        return new(title, string.Join(Environment.NewLine + Environment.NewLine, lines), rows);
    }

    private sealed record SensorRouteWait(int Number, string Signal, string Section, double Start, double End);

    // 같은 제품의 공통 구간은 한 번만 세고, 판정 뒤의 두 경로는 실제로 연결된 출구까지 따로 따라간다.
    private static string? ReadSensorRoutes(MachineProjectDocument project, SequenceDefinition sequence, CompiledSequence compiled,
        LayoutComponentDefinition[] parts, LayoutComponentDefinition belt, out bool branched, List<SensorRouteWait> waits)
    {
        branched = false;
        if (sequence.Steps.Any(step => !string.IsNullOrWhiteSpace(step.ErrorStepId) ||
                !string.IsNullOrWhiteSpace(step.FailureStepId) && step.FailureStepId != step.NextStepId &&
                step.Action is not (SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection)) ||
            compiled.Steps.Any(step => step is CallSubsequenceStep or LoopStep or IfSignalStep)) return "Branch";

        static string? Alternate(CompiledSequenceStep step) => step switch
        {
            WaitVisionResultStep result when result.FailureStepId != result.NextStepId => result.FailureStepId,
            BranchInspectionStep branch => branch.FailureStepId,
            _ => null
        };

        List<CompiledSequenceStep>? Walk(string? id)
        {
            var result = new List<CompiledSequenceStep>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (id is not null)
            {
                if (!seen.Add(id) || !compiled.TryGetStep(id, out var step)) return null;
                result.Add(step);
                id = step.NextStepId;
            }
            return result;
        }

        if (Walk(compiled.EntryStepId) is not { } main) return "Branch";
        int split = main.FindLastIndex(step => Alternate(step) is not null);
        List<CompiledSequenceStep>? ng = null;
        if (split >= 0)
        {
            branched = true;
            var destination = Alternate(main[split]);
            int first = main.FindIndex(step => Alternate(step) is not null);
            if (main.Skip(first).Take(split - first + 1).Any(step => Alternate(step) != destination) ||
                Walk(destination) is not { Count: > 0 } failure || failure.Any(step => Alternate(step) is not null))
                return "Unclear";
            if (failure.Intersect(main).Any(step => step is not CompleteStep)) return "Merge";
            ng = [.. main.Take(split + 1), .. failure];
        }
        if (main.Concat(ng ?? []).Select(step => step.Id).Distinct().Count() != sequence.Steps.Count) return "Branch";

        var feeds = parts.Where(part => part.Kind == LayoutComponentKind.FeedPosition).ToArray();
        var exits = parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToArray();
        var motors = new Dictionary<string, string>(StringComparer.Ordinal);
        var reverse = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.Conveyor))
        {
            if (project.Devices.Where(device => device.Id == part.BehaviorBindingId).Take(2).ToArray() is not [{ Conveyor: { } drive }] ||
                string.IsNullOrWhiteSpace(drive.RunCommandChannelId) || !motors.TryAdd(drive.RunCommandChannelId, part.Id) ||
                project.Channels.Where(channel => channel.Id == drive.RunCommandChannelId).ToArray() is not [{ Kind: ChannelKind.DigitalOutput, InitialValue: 0 }])
                return "Drive";
            if (drive.ReverseCommandChannelId is { Length: > 0 } back) reverse.Add(back);
        }
        if (reverse.Overlaps(motors.Keys)) return "Drive";
        var signals = project.Devices.Select(device => device.Sensor?.OutputChannelId).OfType<string>().ToHashSet();
        var order = sequence.Steps.Select((step, index) => (step.Id, Number: index + 1)).ToDictionary(item => item.Id, item => item.Number);
        var common = main.Take(split + 1).Select(step => step.Id).ToHashSet();
        var owners = new Dictionary<string, int>();
        var error = Review(main, ng is null ? "" : "OK");
        if (error is null && ng is not null) error = Review(ng, "NG");
        return error;

        string? Review(List<CompiledSequenceStep> path, string branch)
        {
            LayoutComponentDefinition? feed = null;
            string? running = null;
            bool reviewed = false;
            var pending = new List<(int Number, string Signal, string Section)>();
            foreach (var step in path)
            {
                switch (step)
                {
                    case UnitOperationStep { Action: SequenceStepAction.FeedUnitWorkpiece } supply:
                        if (feed is not null || running is not null || feeds.Where(part => supply.FeedPositionId is null ||
                            part.Id == supply.FeedPositionId).ToArray() is not [var inlet] ||
                            inlet.MaterialConveyorId is null || !motors.ContainsValue(inlet.MaterialConveyorId)) return "BeltPath";
                        feed = inlet;
                        break;
                    case UnitOperationStep { Action: SequenceStepAction.EjectUnitWorkpiece } eject:
                        if (feed is null || running is not null || exits.Where(part => eject.ExitId is null ||
                            part.Id == eject.ExitId).ToArray() is not [var outlet] || feed.MaterialConveyorId != outlet.MaterialConveyorId)
                            return "BeltPath";
                        if (feed.MaterialConveyorId == belt.Id)
                        {
                            if (reviewed || !(feed.Transform.X < outlet.Transform.X)) return "Endpoints";
                            if (branch.Length > 0 && (eject.ExitId is null || eject.Route != branch || outlet.MaterialRoute != branch))
                                return "Unclear";
                            // 분류 센서는 배출구 중심보다 앞서거나 뒤에 있을 수 있으므로 배출구의 끝까지 본다.
                            double end = outlet.Transform.X + (branch.Length > 0 ? outlet.Size.Width / 2 : 0);
                            foreach (var wait in pending)
                                if (branch != "NG" || wait.Section != "Common")
                                    waits.Add(new(wait.Number, wait.Signal, wait.Section, feed.Transform.X, end));
                            reviewed = true;
                        }
                        feed = null;
                        pending.Clear();
                        break;
                    case UnitOperationStep:
                        return "Sequence";
                    case SetSignalStep output when reverse.Contains(output.SignalId) && output.Value:
                        return "Reverse";
                    case SetSignalStep output when motors.TryGetValue(output.SignalId, out var motor):
                        if (output.Value && (feed?.MaterialConveyorId != motor || running is not null && running != motor)) return "BeltPath";
                        if (output.Value || running == motor) running = output.Value ? motor : null;
                        break;
                    case WaitSignalStep wait when signals.Contains(wait.SignalId):
                        if (running is null || !wait.ExpectedValue || wait.Condition is not null) return "Wait";
                        int number = order[step.Id];
                        if (owners.TryGetValue(wait.SignalId, out var previous) && previous != number)
                            return branch == "NG" ? "Merge" : "Repeat";
                        owners[wait.SignalId] = number;
                        if (running == belt.Id)
                            pending.Add((number, wait.SignalId, common.Contains(step.Id) ? "Common" : branch));
                        break;
                }
            }
            return feed is not null || running is not null ? "Endpoints" : !reviewed ? "NotUsed" : null;
        }
    }

    private static LayoutAlignmentReview PlanSensorFlow(MachineProjectDocument project, MachineLayoutDefinition layout,
        IEnumerable<LayoutItem> visible, IReadOnlyList<LayoutItem> selected)
    {
        static string Text(string key, params object[] values) => string.Format(OpenVisionLanguageService.T("Layout.Flow." + key), values);
        var title = Text("Title");
        LayoutAlignmentReview Block(string reason) => new(title, Text(reason), []);
        var devices = project.Devices.ToLookup(device => device.Id);
        var shown = visible.ToLookup(item => item.Id);
        if (selected is not [{ Component: { } belt }] || !IsStraightConveyor(belt, devices) || belt.Transform.RotationDegrees % 360 != 0
            || !shown[belt.Id].Contains(selected[0]) || string.IsNullOrWhiteSpace(belt.UnitId)) return Block("Choose");
        var parts = layout.Components.Where(part => part.UnitId == belt.UnitId).ToArray();
        var belts = parts.Where(part => part.Kind == LayoutComponentKind.Conveyor).ToArray();
        if (belts.Any(other => !IsStraightConveyor(other, devices) || other.Transform.RotationDegrees % 360 != 0)) return Block("BeltPath");
        if (!project.MaterialFlow.Enabled || project.Stations.SelectMany(station => station.Units).Where(unit => unit.Id == belt.UnitId).ToArray() is not [var unit]
            || project.Sequences.Where(sequence => sequence.UnitId == unit.Id).ToArray() is not [var sequence]) return Block("Sequence");

        var drive = devices[belt.BehaviorBindingId!].Single().Conveyor!;
        var channels = project.Channels.ToLookup(channel => channel.Id);
        if (string.IsNullOrWhiteSpace(drive.RunCommandChannelId) || drive.RunCommandChannelId == drive.ReverseCommandChannelId
            || project.Devices.Count(device => device.Conveyor?.RunCommandChannelId == drive.RunCommandChannelId) != 1
            || project.Sequences.Where(other => other != sequence).SelectMany(other => other.Steps).Any(step =>
                step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
                && (step.TargetId == drive.RunCommandChannelId || step.TargetId == drive.ReverseCommandChannelId))) return Block("Drive");
        if (drive.SpeedUnitsPerSecond <= 0 || !double.IsFinite(drive.SpeedUnitsPerSecond)
            || !string.IsNullOrEmpty(drive.ReverseCommandChannelId)
            && channels[drive.ReverseCommandChannelId].ToArray() is not [{ Kind: ChannelKind.DigitalOutput, InitialValue: 0 }]) return Block("Reverse");

        var targets = new SequenceAuthoringTargetCatalog().BuildCompilationTargets(project);
        var compiled = new SequenceCompiler().Compile(sequence, targets, unit.RepeatCount).Sequence;
        if (compiled is null) return Block("Sequence");
        var waits = new List<SensorRouteWait>();
        if (ReadSensorRoutes(project, sequence, compiled, parts, belt, out var branched, waits) is { } issue) return Block(issue);
        if (waits.Count == 0) return Block("NotUsed");
        if (!branched && waits.Count < 2) return Block("NeedTwo");
        var sensors = new List<(SensorRouteWait Wait, LayoutItem Item, DeviceDefinition Device)>();
        foreach (var wait in waits)
        {
            var signal = wait.Signal;
            if (channels[signal].ToArray() is not [{ Kind: ChannelKind.DigitalInput }]
                || project.Devices.Count(owner => owner.ChannelIds.Contains(signal)) != 1
                || project.Devices.Where(device => device.Sensor?.OutputChannelId == signal).ToArray() is not [{ Kind: DeviceKind.Sensor, Sensor: { DetectAllProducts: true } sensor } device]
                || !device.ChannelIds.Contains(signal) || !string.IsNullOrWhiteSpace(sensor.TargetComponentId) || string.IsNullOrWhiteSpace(device.Id) || devices[device.Id].Count() != 1
                || layout.Components.Where(part => part.BehaviorBindingId == device.Id).ToArray() is not [{ Kind: LayoutComponentKind.DigitalSensor } part]
                || part.UnitId != unit.Id || shown[part.Id].ToArray() is not [var item] || item.Component != part) return Block("Link");
            if (part.MountedOnComponentId is not null || part.MaterialConveyorId is not null || LayoutGroupNormalizer.GroupOf(layout, part.Id) is not null
                || layout.Components.Any(other => other.MountedOnComponentId == part.Id || other.MaterialConveyorId == part.Id)) return Block("Group");
            if (item.CurrentX != part.Transform.X || item.CurrentY != part.Transform.Y || part.Transform.RotationDegrees % 360 != 0
                || !(item.Width > 0 && item.Height > 0 && double.IsFinite(item.Width + item.Height))
                || !(Math.Abs(item.CurrentX) <= PositionLimit && Math.Abs(item.CurrentY) <= PositionLimit)
                || Math.Abs(item.CurrentX - belt.Transform.X) > belt.Size.Width / 2
                || !(Math.Abs((sensor.DetectionCenterY ?? item.CurrentY) - belt.Transform.Y) <= item.Height / 2)
                || !(item.CurrentX > wait.Start && item.CurrentX <= wait.End)) return Block("Range");
            sensors.Add((wait, item, device));
        }

        var rows = new List<LayoutAlignmentRow>();
        var tags = DeviceDisplayTag.ForLayout(project, layout);
        var lines = new List<string>();
        double sharedEnd = double.NegativeInfinity;
        foreach (var section in branched ? new[] { "Common", "OK", "NG" } : new[] { "" })
        {
            var segment = sensors.Where(sensor => sensor.Wait.Section == section).ToArray();
            var positions = segment.Select(sensor => sensor.Item.CurrentX).Order().ToArray();
            if (branched) lines.Add(Text(section));
            if (segment.Length == 0) lines.Add(Text("NoWait"));
            for (int i = 0; i < segment.Length; i++)
            {
                var (wait, item, device) = segment[i];
                var areaY = device.Sensor!.DetectionCenterY ?? item.CurrentY;
                bool Ambiguous(double x) => belts.Any(other => other != belt &&
                    Math.Abs(x - other.Transform.X) < (item.Width + other.Size.Width) / 2 &&
                    Math.Abs(areaY - other.Transform.Y) < (item.Height + other.Size.Height) / 2);
                if (Ambiguous(item.CurrentX) || Ambiguous(positions[i])) return Block("AmbiguousBelt");
                if (section == "Common") sharedEnd = Math.Max(sharedEnd, positions[i] + item.Width / 2);
                else if (positions[i] - item.Width / 2 <= sharedEnd) return Block("Cross");
                if (rows.Any(row => Math.Abs(row.X - positions[i]) <= (item.Width + row.Item.Width) / 2)) return Block("Overlap");
                var row = new LayoutAlignmentRow(item, item.CurrentX, item.CurrentY, positions[i], item.CurrentY,
                    device.Sensor.DetectionCenterY, false, device, wait.Signal);
                rows.Add(row);
                if (!tags.TryGetValue(item.Id, out var tag)) return Block("Link");
                var label = string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Id || item.Name == device.Id ? tag : $"{item.Name} · {tag}";
                lines.Add(row.StartX == row.X
                    ? Text("Keep", wait.Number, label, row.X, row.Y)
                    : Text("Move", wait.Number, label, row.StartX, row.X, row.Y));
            }
        }
        int changed = rows.Count(row => row.StartX != row.X);
        if (!tags.TryGetValue(belt.Id, out var beltTag)) return Block("Link");
        var conveyorName = string.IsNullOrWhiteSpace(belt.Name) || belt.Name == belt.Id || belt.Name == belt.BehaviorBindingId ? beltTag : belt.Name;
        lines.Insert(0, changed == 0 ? Text("Already") : Text("Count", conveyorName, changed));
        if (belts.Length > 1) lines.Add(Text("Separate"));
        lines.Add(Text("Scope"));
        return new(title, string.Join(Environment.NewLine + Environment.NewLine, lines), rows.ToArray());
    }

    private static string DescribeAlignment(LayoutAlignmentRow row)
    {
        var item = row.Item;
        string name = item.Name;
        if (row.Fixed) name += OpenVisionLanguageService.T("Layout.Arrange.Fixed");
        else if (row.StartX == row.X && row.StartY == row.Y) name += OpenVisionLanguageService.T("Layout.Arrange.Unchanged");
        var offset = item.Component?.Kind == LayoutComponentKind.Conveyor ? item.Width / 2 : 0;
        static string Coordinate(double before, double after) => before == after ? $"{after:0.###}" : $"{before:0.###} → {after:0.###}";
        var text = row.StartX != row.X && row.StartY != row.Y
            ? string.Format(OpenVisionLanguageService.T("Layout.Arrange.Position"), name, row.StartX - offset, row.X - offset, row.StartY, row.Y)
            : $"{name}　X {Coordinate(row.StartX - offset, row.X - offset)} mm · Y {Coordinate(row.StartY, row.Y)} mm";
        if (row.CenterY is not { } center || row.StartY == row.Y) return text;
        var key = item.Component?.Kind == LayoutComponentKind.Camera ? "Layout.Arrange.Camera" : "Layout.Arrange.Sensor";
        return text + Environment.NewLine + string.Format(OpenVisionLanguageService.T(key), center, center + (row.Y - row.StartY));
    }

    internal void ApplyAlignment(LayoutAlignmentReview review)
    {
        foreach (var row in review.Rows)
        {
            if (SetX(row.Item, row.X) && row.SensorDevice is { } device)
                device.MountPosition = device.MountPosition with { X = row.X };
            if (!SetY(row.Item, row.Y) || row.CenterY is not { } center) continue;
            var delta = row.Y - row.StartY;
            if (SensorResolver?.Invoke(row.Item) is { } sensor) ShiftSensorCenter(sensor, center, delta);
            else if (CameraResolver?.Invoke(row.Item) is { } camera) ShiftCameraLook(camera, center, delta);
        }
    }

    internal bool CanChangeSelectionLayerOrder(
        IEnumerable<LayoutItem> allItems,
        IEnumerable<LayoutItem> selectedItems,
        LayoutLayerOrder order)
    {
        var (items, selected) = GetLayerOrderState(allItems, selectedItems);
        if (selected.Count == 0 || selected.Count == items.Count)
        {
            return false;
        }

        return order switch
        {
            LayoutLayerOrder.SendToBack or LayoutLayerOrder.SendBackward =>
                items.TakeWhile(selected.Contains).Count() != selected.Count,
            LayoutLayerOrder.BringForward or LayoutLayerOrder.BringToFront =>
                items.AsEnumerable().Reverse().TakeWhile(selected.Contains).Count() != selected.Count,
            _ => false
        };
    }

    internal bool ChangeSelectionLayerOrder(
        IEnumerable<LayoutItem> allItems,
        IEnumerable<LayoutItem> selectedItems,
        LayoutLayerOrder order)
    {
        if (!CanChangeSelectionLayerOrder(allItems, selectedItems, order))
        {
            return false;
        }

        var (items, selected) = GetLayerOrderState(allItems, selectedItems);
        switch (order)
        {
            case LayoutLayerOrder.SendToBack:
                items = items.Where(selected.Contains).Concat(items.Where(item => !selected.Contains(item))).ToList();
                break;
            case LayoutLayerOrder.BringToFront:
                items = items.Where(item => !selected.Contains(item)).Concat(items.Where(selected.Contains)).ToList();
                break;
            case LayoutLayerOrder.SendBackward:
                for (var index = 1; index < items.Count; index++)
                {
                    if (selected.Contains(items[index]) && !selected.Contains(items[index - 1]))
                    {
                        (items[index - 1], items[index]) = (items[index], items[index - 1]);
                    }
                }
                break;
            case LayoutLayerOrder.BringForward:
                for (var index = items.Count - 2; index >= 0; index--)
                {
                    if (selected.Contains(items[index]) && !selected.Contains(items[index + 1]))
                    {
                        (items[index], items[index + 1]) = (items[index + 1], items[index]);
                    }
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(order), order, null);
        }

        foreach (var (item, index) in items.Select((item, index) => (item, index)))
        {
            item.SetZIndex(index);
        }

        return true;
    }

    private bool UpdateSingleSelectionTransform(
        LayoutTransformStart start,
        double pointerX,
        double pointerY,
        bool snapToGrid,
        double gridSize,
        bool preserveAspectRatio)
    {
        var item = start.Items[0];
        if (start.Handle == LayoutTransformHandle.Rotation)
        {
            var deltaX = pointerX - item.X;
            var deltaY = pointerY - item.Y;
            if (Math.Abs(deltaX) < 0.000001d && Math.Abs(deltaY) < 0.000001d)
            {
                return false;
            }

            SetTransformValues(
                item.Item,
                item.X,
                item.Y,
                item.Width,
                item.Height,
                NormalizeRotation((Math.Atan2(deltaY, deltaX) * 180d / Math.PI) + 90d));
            return true;
        }

        var (signX, signY) = GetResizeSigns(start.Handle);
        var radians = item.RotationDegrees * Math.PI / 180d;
        var axisXX = Math.Cos(radians);
        var axisXY = Math.Sin(radians);
        var axisYX = -axisXY;
        var axisYY = axisXX;
        var fixedX = item.X - (signX * item.Width * axisXX / 2d) -
            (signY * item.Height * axisYX / 2d);
        var fixedY = item.Y - (signX * item.Width * axisXY / 2d) -
            (signY * item.Height * axisYY / 2d);
        var pointerDeltaX = pointerX - fixedX;
        var pointerDeltaY = pointerY - fixedY;
        var width = signX * ((pointerDeltaX * axisXX) + (pointerDeltaY * axisXY));
        var height = signY * ((pointerDeltaX * axisYX) + (pointerDeltaY * axisYY));
        var minimumSize = snapToGrid ? gridSize : 1d;
        if (preserveAspectRatio)
        {
            (width, height) = ConstrainAspectRatio(
                width,
                height,
                item.Width,
                item.Height,
                Math.Max(minimumSize / item.Width, minimumSize / item.Height),
                snapToGrid,
                gridSize);
        }
        else if (snapToGrid)
        {
            width = SnapCoordinate(width, gridSize);
            height = SnapCoordinate(height, gridSize);
        }
        width = Math.Max(minimumSize, width);
        height = Math.Max(minimumSize, height);

        SetTransformValues(
            item.Item,
            fixedX + (signX * width * axisXX / 2d) + (signY * height * axisYX / 2d),
            fixedY + (signX * width * axisXY / 2d) + (signY * height * axisYY / 2d),
            width,
            height,
            item.RotationDegrees);
        return true;
    }

    private bool UpdateGroupResize(
        LayoutTransformStart start,
        double pointerX,
        double pointerY,
        bool snapToGrid,
        double gridSize,
        bool preserveAspectRatio)
    {
        var (signX, signY) = GetResizeSigns(start.Handle);
        var fixedX = start.X - (signX * start.Width / 2d);
        var fixedY = start.Y - (signY * start.Height / 2d);
        var width = signX * (pointerX - fixedX);
        var height = signY * (pointerY - fixedY);
        var minimumSize = snapToGrid ? gridSize : 1d;
        var minimumWidth = start.Width * start.Items.Max(item => minimumSize / item.Width);
        var minimumHeight = start.Height * start.Items.Max(item => minimumSize / item.Height);
        if (preserveAspectRatio)
        {
            (width, height) = ConstrainAspectRatio(
                width,
                height,
                start.Width,
                start.Height,
                Math.Max(minimumWidth / start.Width, minimumHeight / start.Height),
                snapToGrid,
                gridSize);
        }
        else
        {
            if (snapToGrid)
            {
                width = SnapCoordinate(width, gridSize);
                height = SnapCoordinate(height, gridSize);
            }
            width = Math.Max(minimumWidth, width);
            height = Math.Max(minimumHeight, height);
        }
        var scaleX = width / start.Width;
        var scaleY = height / start.Height;

        SetTransformValues(start.Items.Select(item => new LayoutTransformValue(
            item.Item,
            fixedX + ((item.X - fixedX) * scaleX),
            fixedY + ((item.Y - fixedY) * scaleY),
            item.Width * scaleX,
            item.Height * scaleY,
            item.RotationDegrees)));
        return true;
    }

    private (double Width, double Height) ConstrainAspectRatio(
        double candidateWidth,
        double candidateHeight,
        double initialWidth,
        double initialHeight,
        double minimumScale,
        bool snapToGrid,
        double gridSize)
    {
        var scaleX = Math.Max(minimumScale, candidateWidth / initialWidth);
        var scaleY = Math.Max(minimumScale, candidateHeight / initialHeight);
        var useWidth = Math.Abs(scaleX - 1d) >= Math.Abs(scaleY - 1d);
        var scale = useWidth ? scaleX : scaleY;
        if (snapToGrid)
        {
            var initialPrimarySize = useWidth ? initialWidth : initialHeight;
            scale = Math.Max(
                minimumScale,
                SnapCoordinate(initialPrimarySize * scale, gridSize) / initialPrimarySize);
        }
        return (initialWidth * scale, initialHeight * scale);
    }

    private bool UpdateGroupRotation(
        LayoutTransformStart start,
        double pointerX,
        double pointerY)
    {
        var deltaX = pointerX - start.X;
        var deltaY = pointerY - start.Y;
        if (Math.Abs(deltaX) < 0.000001d && Math.Abs(deltaY) < 0.000001d)
        {
            return false;
        }

        var rotation = NormalizeRotation(
            (Math.Atan2(deltaY, deltaX) * 180d / Math.PI) + 90d);
        var radians = rotation * Math.PI / 180d;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        SetTransformValues(start.Items.Select(item =>
        {
            var x = item.X - start.X;
            var y = item.Y - start.Y;
            return new LayoutTransformValue(
                item.Item,
                start.X + (x * cosine) - (y * sine),
                start.Y + (x * sine) + (y * cosine),
                item.Width,
                item.Height,
                NormalizeRotation(item.RotationDegrees + rotation));
        }));
        return true;
    }

    private bool MoveSelection(IEnumerable<LayoutItem> selectedItems, double deltaX, double deltaY)
    {
        var selected = selectedItems.Where(item => item.Component is not null).ToArray();
        if (selected.Length == 0 || !double.IsFinite(deltaX) || !double.IsFinite(deltaY) ||
            selected.Any(item => !double.IsFinite(item.CurrentX + deltaX) || !double.IsFinite(item.CurrentY + deltaY)))
        {
            return false;
        }

        deltaX = ClampDelta(deltaX, selected.Select(item => item.CurrentX));
        deltaY = ClampDelta(deltaY, selected.Select(item => item.CurrentY));
        if (deltaX == 0 && deltaY == 0)
        {
            return false;
        }

        if (selected.Length == 1 && deltaY != 0)
        {
            var item = selected[0];
            var sensorCenter = SensorResolver?.Invoke(item)?.DetectionCenterY;
            var cameraCenter = CameraResolver?.Invoke(item)?.Geometry?.CenterY;
            if (sensorCenter is { } center && !IsValidMovedCenter(center, deltaY) ||
                cameraCenter is { } look && !IsValidMovedCenter(look, deltaY))
            {
                return false;
            }
        }

        foreach (var item in selected)
        {
            item.SetCurrentX(item.CurrentX + deltaX, snapToGrid: false);
            item.SetCurrentY(item.CurrentY + deltaY, snapToGrid: false);
            ShiftSensorCenterBy(item, deltaY);
            ShiftCameraLookBy(item, deltaY);
        }

        return true;
    }

    private static bool IsValidMovedCenter(double center, double deltaY) =>
        Math.Abs(center + deltaY) <= SensorCenterLimit;

    private static (List<LayoutItem> Items, HashSet<LayoutItem> Selected) GetLayerOrderState(
        IEnumerable<LayoutItem> allItems,
        IEnumerable<LayoutItem> selectedItems)
    {
        ArgumentNullException.ThrowIfNull(allItems);
        ArgumentNullException.ThrowIfNull(selectedItems);
        var items = allItems
            .Where(item => item.Component is not null)
            .OrderBy(item => item.ZIndex)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToList();
        return (items, selectedItems.Where(item => item.Component is not null).ToHashSet());
    }

    private static double SnapCoordinate(double value, double gridSize) =>
        Math.Round(value / gridSize, MidpointRounding.AwayFromZero) * gridSize;

    private static void SetTransformValues(
        LayoutItem item,
        double x,
        double y,
        double width,
        double height,
        double rotationDegrees)
    {
        item.SetCurrentX(x, snapToGrid: false);
        item.SetCurrentY(y, snapToGrid: false);
        item.CurrentWidth = width;
        item.CurrentHeight = height;
        item.CurrentRotationDegrees = rotationDegrees;
    }

    private static void SetTransformValues(IEnumerable<LayoutTransformValue> values)
    {
        foreach (var value in values)
        {
            value.Item.SetCurrentX(value.X, snapToGrid: false);
            value.Item.SetCurrentY(value.Y, snapToGrid: false);
            value.Item.CurrentWidth = value.Width;
            value.Item.CurrentHeight = value.Height;
            value.Item.CurrentRotationDegrees = value.RotationDegrees;
        }
    }

    private static (double SignX, double SignY) GetResizeSigns(LayoutTransformHandle handle) => handle switch
    {
        LayoutTransformHandle.TopLeft => (-1d, -1d),
        LayoutTransformHandle.TopRight => (1d, -1d),
        LayoutTransformHandle.BottomRight => (1d, 1d),
        LayoutTransformHandle.BottomLeft => (-1d, 1d),
        _ => throw new ArgumentOutOfRangeException(nameof(handle), handle, null)
    };

    private static double NormalizeRotation(double degrees)
    {
        var normalized = ((degrees % 360d) + 360d) % 360d;
        return normalized >= 180d ? normalized - 360d : normalized;
    }

    private static (double HalfWidth, double HalfHeight) GetRotatedHalfExtents(LayoutItem item) =>
        GetRotatedHalfExtents(item.Width, item.Height, item.RotationDegrees);

    internal static (double HalfWidth, double HalfHeight) GetRotatedHalfExtents(
        double width,
        double height,
        double rotationDegrees)
    {
        var radians = rotationDegrees * Math.PI / 180d;
        var cosine = Math.Abs(Math.Cos(radians));
        var sine = Math.Abs(Math.Sin(radians));
        return (
            ((width * cosine) + (height * sine)) / 2d,
            ((width * sine) + (height * cosine)) / 2d);
    }

    private static (double X, double Y, double Width, double Height) GetTransformBounds(
        IReadOnlyList<LayoutTransformItemStart> items)
    {
        var minimumX = double.PositiveInfinity;
        var minimumY = double.PositiveInfinity;
        var maximumX = double.NegativeInfinity;
        var maximumY = double.NegativeInfinity;
        foreach (var item in items)
        {
            var (halfWidth, halfHeight) = GetRotatedHalfExtents(
                item.Width,
                item.Height,
                item.RotationDegrees);
            minimumX = Math.Min(minimumX, item.X - halfWidth);
            minimumY = Math.Min(minimumY, item.Y - halfHeight);
            maximumX = Math.Max(maximumX, item.X + halfWidth);
            maximumY = Math.Max(maximumY, item.Y + halfHeight);
        }
        return (
            (minimumX + maximumX) / 2d,
            (minimumY + maximumY) / 2d,
            maximumX - minimumX,
            maximumY - minimumY);
    }

    private static bool SetX(LayoutItem item, double value)
    {
        if (item.CurrentX == value)
        {
            return false;
        }
        item.SetCurrentX(value, snapToGrid: false);
        return true;
    }

    private static bool SetY(LayoutItem item, double value)
    {
        if (item.CurrentY == value)
        {
            return false;
        }
        item.SetCurrentY(value, snapToGrid: false);
        return true;
    }

    private sealed record LayoutTransformItemStart(
        LayoutItem Item,
        double X,
        double Y,
        double Width,
        double Height,
        double RotationDegrees);

    private sealed record LayoutTransformStart(
        IReadOnlyList<LayoutTransformItemStart> Items,
        double X,
        double Y,
        double Width,
        double Height,
        LayoutTransformHandle Handle);

    private sealed record LayoutTransformValue(
        LayoutItem Item,
        double X,
        double Y,
        double Width,
        double Height,
        double RotationDegrees);
}
