using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record ConveyorSnapCandidate(LayoutItem Item, double StartX, double StartY, double X, double Y,
    LayoutComponentDefinition? Anchor = null, double Distance = 0, double RailOffset = 0, string? AxisId = null, double AxisOffsetX = 0);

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
    private const double SensorCenterLimit = 1000d;

    /// <summary>센서 장치가 가리키는 정의(프로젝트 Devices). 없으면 감지 중심은 따라 움직이지 않는다.</summary>
    internal Func<LayoutItem, DigitalSensorDefinition?>? SensorResolver { get; set; }

    /// <summary>카메라 장치가 가리키는 정의(프로젝트 Devices). 없으면 보는 점(lookZ)은 따라 움직이지 않는다.</summary>
    internal Func<LayoutItem, VirtualCameraDefinition?>? CameraResolver { get; set; }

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
        double gridSize)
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

        foreach (var (item, start) in _dragStartPositions)
        {
            if (!_dragXLockedItems.Contains(item))
            {
                item.SetCurrentX(start.X + appliedX, snapToGrid: false);
            }
            item.SetCurrentY(start.Y + appliedY, snapToGrid: false);
        }

        foreach (var (sensor, centerY) in _dragSensorStarts.Values)
        {
            ShiftSensorCenter(sensor, centerY, appliedY);
        }

        foreach (var (camera, centerY) in _dragCameraStarts.Values)
        {
            ShiftCameraLook(camera, centerY, appliedY);
        }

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

    internal static ConveyorSnapCandidate? PlanConveyorSnap(
        MachineProjectDocument project, MachineLayoutDefinition layout, LayoutItem item,
        double startX, double startY, double dropX, double dropY, double freeX, double freeY)
    {
        if (item.Component is not { MountedOnComponentId: null } part || item.UnitId is not { Length: > 0 } unitId ||
            LayoutGroupNormalizer.GroupOf(layout, item.Id) is not null ||
            !double.IsFinite(dropX) || !double.IsFinite(dropY)) return null;

        var free = new ConveyorSnapCandidate(item, startX, startY, freeX, freeY);
        var device = project.Devices.FirstOrDefault(candidate => candidate.Id == part.BehaviorBindingId);
        var candidates = new List<ConveyorSnapCandidate>();
        foreach (var anchor in layout.Components.Where(anchor => anchor.UnitId == unitId && anchor.Id != part.Id))
        {
            if (part.Kind == LayoutComponentKind.Camera && anchor is { Kind: LayoutComponentKind.LinearStage, MountedOnComponentId: null } &&
                anchor.Transform.RotationDegrees % 360 == 0 && device?.Camera is { } camera &&
                camera.Geometry?.AxisId is null && camera.NumericalInput?.AxisId is null)
            {
                var axis = project.Axes.FirstOrDefault(axis => axis.Id == anchor.BehaviorBindingId && axis.Unit == "mm");
                if (axis is null) continue;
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

        return candidates.Where(plan => plan.Distance <= 45 && IsLegalDrop(plan))
            .OrderBy(plan => plan.Distance).ThenBy(plan => plan.Anchor!.Id, StringComparer.Ordinal).FirstOrDefault()
            ?? (freeX != startX || freeY != startY ? free : null);
    }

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
        if (selected.Length < 2 || primary?.Component is null)
        {
            return false;
        }

        var (primaryHalfWidth, primaryHalfHeight) = GetRotatedHalfExtents(primary);
        var anchor = alignment switch
        {
            LayoutSelectionAlignment.Left => primary.CurrentX - primaryHalfWidth,
            LayoutSelectionAlignment.HorizontalCenter => primary.CurrentX,
            LayoutSelectionAlignment.Right => primary.CurrentX + primaryHalfWidth,
            LayoutSelectionAlignment.Top => primary.CurrentY - primaryHalfHeight,
            LayoutSelectionAlignment.VerticalCenter => primary.CurrentY,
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

    private static (double HalfWidth, double HalfHeight) GetRotatedHalfExtents(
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
