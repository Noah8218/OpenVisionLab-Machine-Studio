using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns WPF-neutral routing from scene viewport requests to layout state.
/// The layout owns selection and gesture state; component creation remains an
/// explicit callback to the existing authoring workflow.
/// </summary>
internal sealed class SceneViewportInteractionWorkflow
{
    private readonly MachineLayoutViewModel _layout;
    private readonly Func<LayoutComponentKind, double?, double?, bool> _addLayoutComponent;

    private readonly Action<string>? _setStatus;
    private readonly Func<bool>? _isEditLocked;
    private readonly Action? _notifyEditLocked;
    private readonly Func<bool>? _isSimulationViewLocked;
    private readonly Action? _notifySimulationViewLocked;
    private bool _dragStarted;
    private bool _reviewingConveyorSnap;
    private (double X, double Y) _dragDelta;
    private readonly Func<ConveyorSnapCandidate, bool>? _confirmConveyorSnap;
    private readonly Action<string, string?, Action?>? _showActionNotice;
    private (LayoutItem Item, double X, double Y)[] _dragStarts = [];

    internal SceneViewportInteractionWorkflow(
        MachineLayoutViewModel layout,
        Func<LayoutComponentKind, double?, double?, bool> addLayoutComponent,
        Action<string>? setStatus = null,
        Func<bool>? isEditLocked = null,
        Action? notifyEditLocked = null,
        Action<string, string?, Action?>? showActionNotice = null,
        Func<bool>? isSimulationViewLocked = null,
        Action? notifySimulationViewLocked = null,
        Func<ConveyorSnapCandidate, bool>? confirmConveyorSnap = null)
    {
        _confirmConveyorSnap = confirmConveyorSnap;
        _isSimulationViewLocked = isSimulationViewLocked;
        _notifySimulationViewLocked = notifySimulationViewLocked;
        _showActionNotice = showActionNotice;
        _isEditLocked = isEditLocked;
        _notifyEditLocked = notifyEditLocked;
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _addLayoutComponent = addLayoutComponent ?? throw new ArgumentNullException(nameof(addLayoutComponent));
        _setStatus = setStatus;
    }

    // 두 축이 모두 바뀐 이동만 알린다. 한 축만 바뀌면 알리지 않는다(spec5:611).
    private static string? DragMovedText((string Name, int Count, double DeltaX, double DeltaY)? move)
    {
        if (move is not { } m)
        {
            return null;
        }

        var dx = (int)Math.Round(m.DeltaX, MidpointRounding.AwayFromZero);
        var dy = (int)Math.Round(m.DeltaY, MidpointRounding.AwayFromZero);
        if (dx == 0 || dy == 0)
        {
            return null;
        }

        var subject = m.Count > 1
            ? string.Format(
                CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Status.SelectionDragDevices", "{0}개 장치", "{0} devices"),
                m.Count)
            : m.Name;
        return string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(
                "Status.SelectionDragMoved",
                "{0} 옮김 · ΔX {1:+0;−0;0} · ΔY {2:+0;−0;0} mm · Ctrl+Z로 되돌리기",
                "{0} moved · ΔX {1:+0;−0;0} · ΔY {2:+0;−0;0} mm · Ctrl+Z to undo"),
            subject,
            dx,
            dy);
    }

    // spec5:616 (R5D4 ②) + spec5:611 (R5G4): 끌기 이동 알림이 나올 때는 벨트 밖 문장을 합쳐 한 줄로, 아니면 벨트 밖 알림만 단독으로 낸다.
    private void NotifyDragResult((string Name, int Count, double DeltaX, double DeltaY)? move)
    {
        if (_setStatus is null) return;
        var movedText = DragMovedText(move);
        string? beltText = null;
        if (move is { } m && _layout.Definition is { } definition)
        {
            var ids = _layout.SelectedItems.Where(item => item.Component is not null).Select(item => item.Id).ToArray();
            beltText = BeltOutNotice(definition, ids, m.DeltaX, m.DeltaY, movedText);
        }

        var text = beltText ?? movedText;
        if (text is not null) _setStatus(text);
        if (text is not null && movedText is not null && move is { } moved) OfferAxisRevert(text, moved.DeltaX, moved.DeltaY);
    }

    // spec5:611 (R5G4): 작은 축 ≤ 큰 축의 1/2이면 그 축만 되돌리는 단추를 단 토스트를 낸다. 단추는 그 사이 다른 수정이 없을 때만 되돌린다.
    // shortcut: 그 사이 수정 여부는 편집 횟수(DefinitionChanged)와 옮긴 장치의 위치로 판단, 실행 취소만 한 경우도 위치가 달라져 막힌다
    private void OfferAxisRevert(string text, double deltaX, double deltaY)
    {
        if (_showActionNotice is null || _dragStarts.Length == 0) return;
        var dx = (int)Math.Round(deltaX, MidpointRounding.AwayFromZero);
        var dy = (int)Math.Round(deltaY, MidpointRounding.AwayFromZero);
        bool restoreX;
        if (Math.Abs(dy) * 2 <= Math.Abs(dx)) restoreX = false;
        else if (Math.Abs(dx) * 2 <= Math.Abs(dy)) restoreX = true;
        else return;

        var starts = _dragStarts;
        var after = starts.Select(s => (s.Item, X: s.Item.CurrentX, Y: s.Item.CurrentY)).ToArray();
        var revision = _layout.EditRevision;
        _showActionNotice(
            text,
            OpenVisionLanguageService.T(restoreX ? "R5G4.RevertX" : "R5G4.RevertY"),
            () =>
            {
                if (_layout.EditRevision != revision || after.Any(a => a.Item.CurrentX != a.X || a.Item.CurrentY != a.Y))
                {
                    _showActionNotice(OpenVisionLanguageService.T("R5G4.Stale2"), null, null);
                    return;
                }

                _layout.RestoreDragAxis(starts, restoreX);
            });
    }

    // 옮기기 전 같은 유닛 컨베이어 벨트 안에 있던 카메라(축 장착 제외) · 센서 · 투입/배출 위치 · 실린더가 옮긴 뒤 그 벨트 밖이면 알릴 문구(없으면 null). 편집은 막지 않는다.
    // joinedMoveText가 있으면 이동 알림에 합친 문구를 낸다(Ctrl+Z 안내는 이동 알림의 것 하나뿐).
    // shortcut: 카메라 시야 중심 대신 부품 중심, 시야 오프셋이 레이아웃에 생기면 교체
    internal static string? BeltOutNotice(MachineLayoutDefinition layout, IReadOnlyCollection<string> movedIds, double dx, double dy, string? joinedMoveText = null)
    {
        static string NameOf(LayoutComponentDefinition part) => string.IsNullOrEmpty(part.Name) ? part.Id : part.Name;
        foreach (var item in layout.Components)
        {
            if (!movedIds.Contains(item.Id) || item.MountedOnComponentId is not null || item.UnitId is null) continue;
            if (item.Kind is not (LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor or LayoutComponentKind.FeedPosition
                or LayoutComponentKind.ExitPosition or LayoutComponentKind.PneumaticCylinder)) continue;
            foreach (var belt in layout.Components)
            {
                if (belt.Kind != LayoutComponentKind.Conveyor || belt.UnitId != item.UnitId || movedIds.Contains(belt.Id)) continue;
                var (bx, by) = BeltLocal(belt, item.Transform.X - dx, item.Transform.Y - dy);
                if (Math.Abs(bx) > belt.Size.Width / 2 || Math.Abs(by) > belt.Size.Height / 2) continue;
                var (ax, ay) = BeltLocal(belt, item.Transform.X, item.Transform.Y);
                var overX = Math.Abs(ax) - belt.Size.Width / 2;
                var overY = Math.Abs(ay) - belt.Size.Height / 2;
                if (overX <= 0 && overY <= 0) continue;
                var onX = overX >= overY;
                var value = (int)Math.Round((onX ? Math.Sign(ax) * overX : Math.Sign(ay) * overY), MidpointRounding.AwayFromZero);
                return joinedMoveText is null
                    ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D4.BeltOut"), NameOf(item), NameOf(belt), onX ? "X" : "Y", value)
                    : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D4.BeltOutJoined"), joinedMoveText, NameOf(item), NameOf(belt), onX ? "X" : "Y", value);
            }
        }

        return null;
    }

    // 월드 점을 컨베이어 중심 · 회전 기준 벨트 좌표(X 길이 · Y 폭)로 바꾼다.
    private static (double X, double Y) BeltLocal(LayoutComponentDefinition belt, double px, double py)
    {
        var radians = belt.Transform.RotationDegrees * Math.PI / 180d;
        var cx = px - belt.Transform.X;
        var cy = py - belt.Transform.Y;
        return (cx * Math.Cos(radians) + cy * Math.Sin(radians), -cx * Math.Sin(radians) + cy * Math.Cos(radians));
    }

    // spec5:614 (R5G7) 끌어 놓기 · 복제 뒤 푸셔(실린더) 중심이 같은 유닛 컨베이어 벨트 안, 또는 몸체가 OK 배출 위치 영역에 겹치면 알릴 문구(없으면 null). 편집은 막지 않는다.
    // 컨베이어와 함께 옮긴 푸셔는 옮기기 전에도 같은 컨베이어 위라서 알리지 않는다. 복제한 푸셔는 함께 복제된 컨베이어 위일 때만 알리지 않는다.
    // shortcut: 버튼 [벨트 옆으로] · [OK 배출 위치에서 비키기] 없음, 알림 단추 기반이 생기면 붙인다
    internal static string? PusherPlacementNotice(MachineLayoutDefinition layout, IReadOnlyCollection<string> movedIds, double dx, double dy, bool pasted)
    {
        var parts = layout.Components;
        (double X, double Y) Pos(LayoutComponentDefinition part, bool after) =>
            after || !movedIds.Contains(part.Id) ? (part.Transform.X, part.Transform.Y) : (part.Transform.X - dx, part.Transform.Y - dy);

        LayoutComponentDefinition? Hit(LayoutComponentDefinition pusher, bool after)
        {
            var (px, py) = Pos(pusher, after);
            foreach (var part in parts)
            {
                if (part.UnitId is null || part.UnitId != pusher.UnitId) continue;
                var (cx, cy) = Pos(part, after);
                if (part.Kind == LayoutComponentKind.Conveyor)
                {
                    var radians = part.Transform.RotationDegrees * Math.PI / 180d;
                    var lx = (px - cx) * Math.Cos(radians) + (py - cy) * Math.Sin(radians);
                    var ly = -(px - cx) * Math.Sin(radians) + (py - cy) * Math.Cos(radians);
                    if (Math.Abs(lx) <= part.Size.Width / 2 && Math.Abs(ly) <= part.Size.Height / 2) return part;
                }
                else if (part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute is null or "OK" or "auto" or "COMMON"
                    && Math.Abs(px - cx) <= (pusher.Size.Width + part.Size.Width) / 2
                    && Math.Abs(py - cy) <= (pusher.Size.Height + part.Size.Height) / 2)
                {
                    return part;
                }
            }

            return null;
        }

        static string NameOf(LayoutComponentDefinition part) => string.IsNullOrEmpty(part.Name) ? part.Id : part.Name;
        foreach (var pusher in parts.Where(part => part.Kind == LayoutComponentKind.PneumaticCylinder && movedIds.Contains(part.Id)))
        {
            if (Hit(pusher, after: true) is not { } now) continue;
            if (pasted ? movedIds.Contains(now.Id) : Hit(pusher, after: false)?.Id == now.Id) continue;
            return string.Format(
                CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T(now.Kind == LayoutComponentKind.Conveyor ? "R5G7.PusherOnBelt" : "R5G7.PusherOnExit"),
                NameOf(pusher),
                NameOf(now));
        }

        return null;
    }

    // spec5:610 (R5K3 ①②, 끌기만) 푸셔 · NG 배출 위치가 같은 유닛 다른 바닥 장치 · 벨트 · OK 배출 위치와 새로 겹치거나, 푸셔가 벨트 옆인데 벨트 끝 밖이면 알릴 문구(없으면 null). 편집은 막지 않는다.
    // 끌기 전에도 겹쳐 있던(끝 밖이던) 짝은 뺀다. 여러 짝이 걸리면 첫 짝 하나만 낸다.
    // shortcut: 겹침은 축 정렬 사각형(벨트만 벨트 좌표로 중심 판정 + 장치 반 크기), 회전한 장치는 부정확, 겹침 해소 단추 · 복제 경로 없음
    internal static string? PusherOverlapNotice(MachineLayoutDefinition layout, IReadOnlyCollection<string> movedIds, double dx, double dy)
    {
        var parts = layout.Components;
        (double X, double Y) Pos(LayoutComponentDefinition part, bool after) =>
            after || !movedIds.Contains(part.Id) ? (part.Transform.X, part.Transform.Y) : (part.Transform.X - dx, part.Transform.Y - dy);

        static bool IsNg(LayoutComponentDefinition part) => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG";
        static bool IsOk(LayoutComponentDefinition part) => part.Kind == LayoutComponentKind.ExitPosition && !IsNg(part);
        // 푸셔 · NG 배출 위치와 서로 겹침을 따지는 바닥 장치(투입 위치 · 카메라 · 컨베이어 · 테이블 · OK 배출 표식 제외)
        static bool IsFloorDevice(LayoutComponentDefinition part) =>
            part.MountedOnComponentId is null
            && (part.Kind is LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.DigitalSensor or LayoutComponentKind.DigitalIo or LayoutComponentKind.Robot || IsNg(part));

        bool Overlaps(LayoutComponentDefinition a, LayoutComponentDefinition b, bool after)
        {
            var (ax, ay) = Pos(a, after);
            var (bx, by) = Pos(b, after);
            if (b.Kind != LayoutComponentKind.Conveyor)
            {
                return Math.Abs(ax - bx) < (a.Size.Width + b.Size.Width) / 2 && Math.Abs(ay - by) < (a.Size.Height + b.Size.Height) / 2;
            }

            var radians = b.Transform.RotationDegrees * Math.PI / 180d;
            var lx = (ax - bx) * Math.Cos(radians) + (ay - by) * Math.Sin(radians);
            var ly = -(ax - bx) * Math.Sin(radians) + (ay - by) * Math.Cos(radians);
            return Math.Abs(lx) < (a.Size.Width + b.Size.Width) / 2 && Math.Abs(ly) < (a.Size.Height + b.Size.Height) / 2;
        }

        // 벨트 옆(벨트 Y ± (폭/2 + 200))인데 중심 X가 벨트 길이 밖인가
        bool BeyondBeltEnd(LayoutComponentDefinition pusher, LayoutComponentDefinition belt, bool after)
        {
            var (px, py) = Pos(pusher, after);
            var (cx, cy) = Pos(belt, after);
            var radians = belt.Transform.RotationDegrees * Math.PI / 180d;
            var lx = (px - cx) * Math.Cos(radians) + (py - cy) * Math.Sin(radians);
            var ly = -(px - cx) * Math.Sin(radians) + (py - cy) * Math.Cos(radians);
            return Math.Abs(ly) <= belt.Size.Height / 2 + 200 && Math.Abs(lx) > belt.Size.Width / 2;
        }

        static string NameOf(LayoutComponentDefinition part) => string.IsNullOrEmpty(part.Name) ? part.Id : part.Name;
        string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);

        foreach (var item in parts)
        {
            if (!movedIds.Contains(item.Id) || item.UnitId is null || item.MountedOnComponentId is not null) continue;
            var isPusher = item.Kind == LayoutComponentKind.PneumaticCylinder;
            if (!isPusher && !IsNg(item)) continue;
            foreach (var other in parts)
            {
                if (other.Id == item.Id || other.UnitId != item.UnitId) continue;
                if (IsFloorDevice(other) && Overlaps(item, other, after: true) && !Overlaps(item, other, after: false))
                {
                    return Format("R5K3.Overlap", NameOf(item), NameOf(other));
                }

                if (!isPusher && other.Kind == LayoutComponentKind.Conveyor && Overlaps(item, other, after: true) && !Overlaps(item, other, after: false))
                {
                    return Format("R5K3.OverlapBelt", NameOf(item), NameOf(other));
                }

                if (!isPusher && IsOk(other) && Overlaps(item, other, after: true) && !Overlaps(item, other, after: false))
                {
                    return Format("R5K3.Overlap", NameOf(item), NameOf(other));
                }

                if (isPusher && other.Kind == LayoutComponentKind.Conveyor && BeyondBeltEnd(item, other, after: true) && !BeyondBeltEnd(item, other, after: false))
                {
                    return Format("R5K3.BeltEndOut", NameOf(item), NameOf(other));
                }
            }
        }

        return null;
    }

    private void NotifyPusherPlacement((string Name, int Count, double DeltaX, double DeltaY)? move)
    {
        if (_setStatus is null || move is not { } m || _layout.Definition is not { } definition) return;
        var ids = _layout.SelectedItems.Where(item => item.Component is not null).Select(item => item.Id).ToArray();
        // R5G7(벨트 위 · OK 배출 위치 위) 경고가 있으면 그 경고만 낸다
        var notice = PusherPlacementNotice(definition, ids, m.DeltaX, m.DeltaY, pasted: false) ?? PusherOverlapNotice(definition, ids, m.DeltaX, m.DeltaY);
        if (notice is not null) _setStatus(notice);
    }

    /// <summary>
    /// 누른 화살표(screenX, screenY: → (1,0), ← (-1,0), ↑ (0,-1), ↓ (0,1))와 화면에서 가장 가까운 월드 축 방향(spec5:672).
    /// 두 축의 내적 크기가 같으면(45°) 기본 보기 결과가 나오게 ←→는 X, ↑↓는 Y를 고른다.
    /// </summary>
    internal static (int X, int Y) ResolveArrowAxis(double screenX, double screenY, (double X, double Y) xAxisOnScreen, (double X, double Y) yAxisOnScreen)
    {
        double dotX = screenX * xAxisOnScreen.X + screenY * xAxisOnScreen.Y;
        double dotY = screenX * yAxisOnScreen.X + screenY * yAxisOnScreen.Y;
        var pickX = Math.Abs(Math.Abs(dotX) - Math.Abs(dotY)) < 1e-9 ? screenX != 0 : Math.Abs(dotX) > Math.Abs(dotY);
        return pickX ? (dotX >= 0 ? 1 : -1, 0) : (0, dotY >= 0 ? 1 : -1);
    }

    // 키보드 화살표 이동: Delta는 월드 축 단위 방향(Shift면 10배)이고, 한 번의 크기는 격자 스냅 값(끔이면 1 mm)이다(spec5:671).
    private void HandleKeyboardMove(double axisX, double axisY)
    {
        var step = _layout.ArrowStep;
        if (axisX != 0 && _layout.HasXLockedMountedCameraSelected)
        {
            _setStatus?.Invoke(OpenVisionLanguageService.T(
                "Status.MountedCameraMoveXBlocked",
                "축과 함께 그룹 이동하거나 축을 선택하세요.",
                "Move it together with the axis as a group, or select the axis."));
            return;
        }

        if (ExceedsPositionLimit(_layout.SelectedItems.Where(item => item.Component is not null).Select(item => (item.CurrentX, item.CurrentY)), axisX * step, axisY * step))
        {
            _setStatus?.Invoke(OpenVisionLanguageService.T(
                "Status.ArrowMoveOutOfRange",
                "위치는 -5000~5000 mm 범위 안에서만 옮길 수 있습니다. 지금 위치는 그대로입니다.",
                "Positions can only be moved within -5000 to 5000 mm. The current position is unchanged."));
            return;
        }

        _layout.NudgeBy(axisX * step, axisY * step);
    }

    // spec5:674 화살표는 이동 뒤 X · Y가 ±5000 mm를 넘으면 움직이지 않는다(끌기는 끝에서 멈춤, spec5:636). 이미 범위 밖인 항목은 막지 않는다(기존 데이터).
    internal static bool ExceedsPositionLimit(IEnumerable<(double X, double Y)> positions, double dx, double dy) =>
        positions.Any(p => (Math.Abs(p.X) <= PositionLimit && Math.Abs(p.X + dx) > PositionLimit) || (Math.Abs(p.Y) <= PositionLimit && Math.Abs(p.Y + dy) > PositionLimit));

    private const double PositionLimit = 5000d;

    // spec5:640 실행 취소 목록 이름: 한 번 끌기 = 1건 "〈장치〉 끌어 이동" · 여러 개면 "〈n〉개 장치 끌어 이동".
    internal static string DragEditName(string name, int count) => count > 1
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.EditName.DragMoveMany", "{0}개 장치 끌어 이동", "Move {0} devices by drag"), count)
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.EditName.DragMove", "{0} 끌어 이동", "Move {0} by drag"), name);

    // 확정(DefinitionChanged)이 이력 기록을 동기로 남기므로 그 호출 동안만 이름을 붙인다.
    private bool CompleteDragWithEditName((string Name, int Count, double DeltaX, double DeltaY)? move)
    {
        var prior = LayoutAuthoringHistoryViewModel.PendingEditName;
        if (move is { } m) LayoutAuthoringHistoryViewModel.PendingEditName = DragEditName(m.Name, m.Count);
        try { return _layout.CompleteSelectionDrag(); }
        finally { LayoutAuthoringHistoryViewModel.PendingEditName = prior; }
    }

    internal void HandleSelection(object? parameter)
    {
        if (parameter is SceneSelectionRequest request)
        {
            // Alt+클릭(Ctrl 없음): 그룹 장치도 그 장치 하나만 고른다.
            _layout.ApplySceneItemSelection(() =>
            {
                if (request.SingleDevice && !request.Toggle) _layout.Select(request.Item.Id, singleDevice: true);
                else _layout.ExtendSelection(request.Item, request.Toggle);
            });
        }
    }

    private bool TryReviewConveyorSnap()
    {
        if (_confirmConveyorSnap is null || !_layout.IsEditable || _dragStarts.Length != 1 || _dragDelta == default) return false;

        var (item, x, y) = _dragStarts[0];
        if (!_layout.IsConveyorSnapEnabled && !(_layout.IsLineAlignmentActive && item.Component?.Kind == LayoutComponentKind.Conveyor))
            return false;

        double dropX = x + _dragDelta.X, dropY = y + _dragDelta.Y;
        var candidate = _layout.IsLineAlignmentActive && item.Component?.Kind == LayoutComponentKind.Conveyor
            ? _layout.LinePreview?.Candidate
            : _layout.PlanConveyorSnaps(item, x, y, dropX, dropY).FirstOrDefault();
        if (candidate is null) return false;

        ReviewConveyorSnap(candidate, dropX, dropY, dragging: true);
        return true;
    }

    private void ShowAlignmentNotice(string key)
    {
        var text = OpenVisionLanguageService.T(key);
        if (_showActionNotice is not null) _showActionNotice(text, null, null);
        else _setStatus?.Invoke(text);
    }

    private void AlignSelectedConveyor()
    {
        if (_dragStarted || !_layout.IsLineAlignmentActive || !_layout.IsEditable || _confirmConveyorSnap is null ||
            _isSimulationViewLocked?.Invoke() == true) return;
        if (_isEditLocked?.Invoke() == true)
        {
            _notifyEditLocked?.Invoke();
            return;
        }
        if (!_layout.TryResolvePendingPlacementDraft()) return;

        if (_layout.SelectionCount == 1 && _layout.SelectedItem is { Component.Kind: LayoutComponentKind.Conveyor } item &&
            (_layout.LinePreview?.Candidate ?? _layout.PlanConveyorSnaps(item, item.CurrentX, item.CurrentY, item.CurrentX, item.CurrentY)
                .FirstOrDefault()) is { Anchor: not null } candidate)
        {
            ReviewConveyorSnap(candidate, item.CurrentX, item.CurrentY, dragging: false);
            return;
        }

        ShowAlignmentNotice("Layout.ConveyorSnap.NoEnd");
    }

    private void ReviewConveyorSnap(ConveyorSnapCandidate candidate, double dropX, double dropY, bool dragging)
    {
        var item = candidate.Item;
        bool alignEnds = candidate.AlignsEnds;
        var revision = _layout.EditRevision;
        var definition = _layout.Definition;
        var scope = _layout.ViewOptions.SimulationViewScopeVersion;
        bool MatchesPreview() => _layout.IsLineAlignmentActive && scope == _layout.ViewOptions.SimulationViewScopeVersion &&
            item.CurrentX == candidate.StartX && item.CurrentY == candidate.StartY &&
            _layout.PlanConveyorSnaps(item, candidate.StartX, candidate.StartY, dropX, dropY).Contains(candidate);
        _reviewingConveyorSnap = true;
        try
        {
            if (dragging || alignEnds) _layout.CancelSelectionDrag();
            if (alignEnds && !MatchesPreview())
            {
                ShowAlignmentNotice("Layout.ConveyorSnap.NoEnd");
                return;
            }
            if (alignEnds && Math.Abs(candidate.StartX - candidate.X) < 1e-9 && Math.Abs(candidate.StartY - candidate.Y) < 1e-9)
            {
                ShowAlignmentNotice("Layout.ConveyorSnap.AlreadyAligned");
                return;
            }

            if (_isEditLocked?.Invoke() == true || _isSimulationViewLocked?.Invoke() == true ||
                _confirmConveyorSnap?.Invoke(candidate) != true || _isEditLocked?.Invoke() == true || _isSimulationViewLocked?.Invoke() == true ||
                revision != _layout.EditRevision || !ReferenceEquals(definition, _layout.Definition)) return;
            if (alignEnds && !MatchesPreview()) return;

            var prior = LayoutAuthoringHistoryViewModel.PendingEditName;
            LayoutAuthoringHistoryViewModel.PendingEditName = alignEnds
                ? OpenVisionLanguageService.T("Layout.ConveyorSnap.LineTitle")
                : DragEditName(item.Name, 1);
            try { _layout.ApplyConveyorSnap(candidate); }
            finally { LayoutAuthoringHistoryViewModel.PendingEditName = prior; }
        }
        finally { _reviewingConveyorSnap = false; }
    }

    internal void HandleMove(object? parameter)
    {
        if (_reviewingConveyorSnap || parameter is not SceneMoveRequest request)
        {
            return;
        }

        // 정렬하는 동안 연결된 라인을 단독으로 끌거나 키보드로 밀어내지 않는다.
        if (request.Action is SceneViewportMoveAction.Begin or SceneViewportMoveAction.MoveBy or SceneViewportMoveAction.AlignConveyor
            && _layout.IsLineAnchorSelected)
        {
            ShowAlignmentNotice("Layout.ConveyorSnap.Fixed");
            return;
        }

        switch (request.Action)
        {
            case SceneViewportMoveAction.Begin:
                // 시뮬레이션 뷰에서는 배치를 바꿀 수 없다. 끌기마다 Begin이 한 번이므로 한 번만 알린다(spec5:1755).
                if (_isSimulationViewLocked?.Invoke() == true)
                {
                    _dragStarted = false;
                    _notifySimulationViewLocked?.Invoke();
                    break;
                }

                // 끌기는 5 px를 넘을 때 한 번만 Begin이 오므로 이유도 한 번만 알린다(spec5:637).
                if (_isEditLocked?.Invoke() == true)
                {
                    _dragStarted = false;
                    _notifyEditLocked?.Invoke();
                    break;
                }

                // 시안 v24 V9-b: 끌기 시작도 대상 전환이다. 속성 열에 적용하지 않은 변경이 있으면 먼저 묻고, [취소]면 끌지 않는다.
                if (!_layout.TryResolvePendingPlacementDraft())
                {
                    _dragStarted = false;
                    break;
                }

                _dragDelta = default;
                _dragStarted = _layout.BeginSelectionDrag();
                _dragStarts = _dragStarted
                    ? _layout.SelectedItems.Where(item => item.Component is not null).Select(item => (item, item.CurrentX, item.CurrentY)).ToArray()
                    : [];
                break;
            case SceneViewportMoveAction.Update:
                if (!_layout.UpdateSelectionDrag(request.Delta.X, request.Delta.Y)) break;
                _dragDelta = request.Delta;
                if (_layout.IsLineAlignmentActive && _dragStarts is [(var item, var x, var y)] &&
                    item.Component?.Kind == LayoutComponentKind.Conveyor)
                    _layout.PreviewLineEnds(item, x, y, x + _dragDelta.X, y + _dragDelta.Y);
                break;
            case SceneViewportMoveAction.Commit:
                var move = _dragStarted ? _layout.GetSelectionDragMove() : null;
                _dragStarted = false;
                if (move is not null && TryReviewConveyorSnap()) break;
                if (CompleteDragWithEditName(move))
                {
                    NotifyDragResult(move);
                    NotifyPusherPlacement(move);
                }
                break;
            case SceneViewportMoveAction.Cancel:
                _layout.CancelSelectionDrag();
                if (_dragStarted)
                {
                    _dragStarted = false;
                    _setStatus?.Invoke(OpenVisionLanguageService.T(
                        "Status.SelectionDragCanceled",
                        "이동을 취소했습니다. 위치와 변경 이력은 그대로입니다.",
                        "Move canceled. Positions and edit history are unchanged."));
                }
                break;
            case SceneViewportMoveAction.MoveBy:
                HandleKeyboardMove(request.Delta.X, request.Delta.Y);
                break;
            case SceneViewportMoveAction.AlignConveyor:
                AlignSelectedConveyor();
                break;
            case SceneViewportMoveAction.NextLineAnchor:
            case SceneViewportMoveAction.PreviousLineAnchor:
                _layout.CycleLineAnchor(request.Action == SceneViewportMoveAction.NextLineAnchor ? 1 : -1);
                break;
        }
    }

    internal void HandleMarqueeSelection(object? parameter)
    {
        if (parameter is SceneMarqueeSelectionRequest request)
        {
            _layout.SelectRegion(request.Items, request.Mode);
        }
    }

    internal void HandleTransform(object? parameter)
    {
        if (parameter is not SceneTransformRequest request)
        {
            return;
        }

        switch (request.Action)
        {
            case SceneViewportMoveAction.Begin:
                _layout.BeginSelectionTransform(request.Handle);
                break;
            case SceneViewportMoveAction.Update:
                _layout.UpdateSelectionTransform(
                    request.WorldPoint.X,
                    request.WorldPoint.Y,
                    request.PreserveAspectRatio);
                break;
            case SceneViewportMoveAction.Commit:
                _layout.CompleteSelectionTransform();
                break;
            case SceneViewportMoveAction.Cancel:
                _layout.CancelSelectionTransform();
                break;
        }
    }

    internal void HandleLibraryComponentDrop(object? parameter)
    {
        if (parameter is SceneLibraryComponentDropRequest request)
        {
            _addLayoutComponent(request.Kind, request.WorldPoint.X, request.WorldPoint.Y);
        }
    }
}
