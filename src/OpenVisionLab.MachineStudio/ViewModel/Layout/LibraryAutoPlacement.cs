using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 라이브러리 클릭으로 넣은 장치의 종류별 기본 자리와 같은 묶음끼리 겹칠 때의 옆 칸을 계산한다(spec5 자동 위치 규칙).
/// 흐름: LayoutAuthoringMutationWorkflow.TryAdd가 장치를 배치에 넣은 직후 부르고, 돌려준 자리를 같은 변경 안에서 적용한다.
/// 상태: 상태 없는 정적 계산이다. 배치는 읽기만 한다. 장치 바닥 크기는 LayoutComponentDefinition.Size(중심 기준)를 쓴다.
/// 연관 클래스: LayoutAuthoringMutationWorkflow(호출 · 적용), LayoutComponentPlacementService(좌표 적용).
/// </summary>
internal static class LibraryAutoPlacement
{
    private const int CandidateLimit = 20;
    private const double PositionLimit = 5000;
    private const double AxisBaseX = 180;
    private const double AxisBaseY = -160;
    internal const double CameraMountOffset = 60;

    /// <summary>added가 이미 layout.Components에 들어 있다고 보고 자리를 돌려준다. 이 규칙이 다루지 않는 종류 · 조건이면 null(자리 그대로).</summary>
    internal static (double X, double Y)? Compute(MachineLayoutDefinition layout, LayoutComponentDefinition added) =>
        Compute(layout, added, useConveyorLeadingEdge: false);

    internal static (double X, double Y) EquipmentMenuFeedSpot(LayoutComponentDefinition conveyor) =>
        ConveyorFrame.FromCenteredBelt(conveyor).ToWorld(45, 0);

    internal static (double X, double Y)? Compute(MachineLayoutDefinition layout, LayoutComponentDefinition added, bool useConveyorLeadingEdge)
    {
        var peers = layout.Components.Where(item => !ReferenceEquals(item, added) && string.Equals(item.UnitId, added.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        var n = peers.Count(item => item.Kind == added.Kind);
        var cvLength = cv?.Size.Width ?? 0;
        var group = GroupOf(added);
        var belt = useConveyorLeadingEdge && cv is not null ? ConveyorFrame.FromCenteredBelt(cv) : (ConveyorFrame?)null;
        double startX = belt is null ? cv?.Transform.X ?? 0 : 0;
        double startY = belt is null ? cv?.Transform.Y ?? 0 : 0;

        switch (added.Kind)
        {
            case LayoutComponentKind.Conveyor:
                return (0, n * 180);
            case LayoutComponentKind.FeedPosition:
                return Spread(added, peers, group, startX + 45, startY, belt);
            case LayoutComponentKind.ExitPosition:
            {
                var step = 140 * Math.Ceiling(n / 2d);
                // spec5:2100 T5-1b: NG 배출 위치는 보이는 쪽(+Y, 푸셔가 미는 쪽)에만 둔다. -Y 로 가면 3D 에서 벨트에 가린다.
                var ngSide = string.Equals(added.MaterialRoute, "NG", StringComparison.Ordinal);
                var side = n % 2 == 1 || ngSide ? step : -step;
                // 시안 r55QuickAddPart(H:11931): X = 벨트 시작 + 길이 − 50. 벨트 기준(라이브러리 클릭 · 형태 카드)이면 컨베이어 가운데 좌표에서 벨트 시작을 구한다.
                if (belt is { } exitBelt) return exitBelt.ToWorld(cvLength - 50, side);
                return (cv is null ? 520 : cv.Transform.X + cvLength - 50, (cv?.Transform.Y ?? 0) + side);
            }
            case LayoutComponentKind.DigitalSensor:
                return cv is null ? null : At(belt, startX + 280 + n * 140, startY + 72);
            case LayoutComponentKind.Camera:
                // 시안 H:12029: X = 벨트 시작 + 300, Y = 벨트 Y. 정지 자리 예측 · 벨트 가운데(CameraStopX · CameraCenterX)가 이어서 덮어쓴다.
                return cv is null ? null : belt is { } cameraBelt ? cameraBelt.ToWorld(300, 0) : (cv.Transform.X + 300, cv.Transform.Y);
            case LayoutComponentKind.LinearStage:
            case LayoutComponentKind.RotaryStage when group == "axis":
                return PlaceAxis(added, peers, group, cv, AxisBaseX, AxisBaseY);
            case LayoutComponentKind.RotaryStage:
                return cv is null ? null : Spread(added, peers, group, startX + cvLength + 300, startY, belt);
            case LayoutComponentKind.PneumaticCylinder:
            {
                // spec5:375 R5Z45: 같은 유닛 로봇 위치에서 바닥 120 mm 안이면 기본 X를 100 mm씩(최대 8번) 민다.
                var robotPart = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Robot);
                // 시안 H:12015 기본 자리(420, -140)는 벨트 시작이 0 · 벨트 Y가 0인 장면 좌표다. 벨트 기준이면 벨트 시작 · 벨트 Y에서 잰다(회전한 벨트는 기존 장면 좌표).
                var beltRelative = useConveyorLeadingEdge && cv is not null && cv.Transform.RotationDegrees == 0;
                var baseX = beltRelative ? BeltStartX(cv!, true) + PusherDefaultX : PusherDefaultX;
                var baseY = beltRelative ? cv!.Transform.Y - 140 : -140;
                baseX = AvoidRobotBody(robotPart, baseX, baseY);
                return PlaceCylinder(added, peers, group, cv, baseX, baseY, BeltEndX(cv, useConveyorLeadingEdge));
            }
            case LayoutComponentKind.DigitalIo:
                // I/O 점 블록(프리셋이 있는 것)과 디지털 I/O는 컨베이어 뒤 가장자리 한 줄을 함께 쓴다(spec5:723).
                if (cv is not null) return Row(added, peers, group, startX + 40, startY - cv.Size.Height / 2 - 24, belt);
                return added.Preset is null ? Spread(added, peers, group, 0, 0) : AvoidCameraPillar(added, peers, Row(added, peers, group, 660, -220));
            case LayoutComponentKind.Robot:
            {
                // spec5:724 · R5ZW8: 로봇 X = P1.X + 200 + n×120, Y = cv.Y + 150(컨베이어가 둘이면 두 컨베이어 사이 Y 가운데). 컨베이어가 없으면 팩토리 기본 자리 그대로.
                var secondConveyor = peers.Where(item => item.Kind == LayoutComponentKind.Conveyor).Skip(1).FirstOrDefault();
                if (RobotPoints(cv, secondConveyor, useConveyorLeadingEdge) is not { } points) return null;
                var pick = belt is { } frame ? frame.ToLocal(points.P1) : points.P1;
                var place = belt is { } placeFrame ? placeFrame.ToLocal(points.P2) : points.P2;
                return At(belt, pick.X + 200 + n * 120, (pick.Y + place.Y) / 2);
            }
            default:
                return null;
        }
    }

    private readonly record struct ConveyorFrame(double X, double Y, double Cos, double Sin)
    {
        internal static ConveyorFrame FromCenteredBelt(LayoutComponentDefinition belt)
        {
            var angle = belt.Transform.RotationDegrees * Math.PI / 180d;
            var (sin, cos) = Math.SinCos(angle);
            var half = belt.Size.Width / 2d;
            return new(belt.Transform.X - cos * half, belt.Transform.Y - sin * half, cos, sin);
        }

        internal (double X, double Y) ToWorld(double x, double y) =>
            (X + Cos * x - Sin * y, Y + Sin * x + Cos * y);

        internal (double X, double Y) ToLocal((double X, double Y) point) =>
            (Cos * (point.X - X) + Sin * (point.Y - Y), -Sin * (point.X - X) + Cos * (point.Y - Y));
    }

    // R54 R5ZU4: the rear I/O row leaves longitudinal clearance at product positions and camera supports.
    private static bool ReservesIoRowPosition(LayoutComponentDefinition peer, ConveyorFrame belt, double alongBelt)
    {
        var clearance = peer.Kind switch
        {
            LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition =>
                (peer.Size.Width > 0 ? peer.Size.Width : 80) / 2 + 34,
            LayoutComponentKind.Camera => 84,
            _ => 0
        };
        if (clearance == 0) return false;
        var peerLocal = belt.ToLocal((peer.Transform.X, peer.Transform.Y));
        return Math.Abs(peerLocal.X - alongBelt) < clearance;
    }

    private static (double X, double Y) At(ConveyorFrame? belt, double x, double y) =>
        belt is { } frame ? frame.ToWorld(x, y) : (x, y);

    // 이 파일의 규칙은 시안처럼 컨베이어 X를 벨트 시작으로 읽는다(옛 규칙 시험 좌표). 레시피의 컨베이어 Transform.X는 가운데라(엔진 · 생성기 · 배치 서비스와 같음)
    // 벨트 기준(라이브러리 클릭 · 형태 카드 · 그 고칠 단추, useConveyorLeadingEdge)이면 가운데 − 길이/2를 벨트 시작으로 읽는다. 회전은 보지 않는다(X축 벨트 기준).
    private static double BeltStartX(LayoutComponentDefinition cv, bool useConveyorLeadingEdge) =>
        useConveyorLeadingEdge ? cv.Transform.X - cv.Size.Width / 2 : cv.Transform.X;

    private static double BeltEndX(LayoutComponentDefinition? cv, bool useConveyorLeadingEdge) =>
        cv is null ? 0 : BeltStartX(cv, useConveyorLeadingEdge) + cv.Size.Width;

    // 묶음: 축 / 실린더 / 투입 위치 / 회전 테이블 / 디지털 I/O / 카메라. 그 밖의 종류는 겹침을 건드리지 않는다.
    private static string? GroupOf(LayoutComponentDefinition item) => item.Kind switch
    {
        LayoutComponentKind.LinearStage => "axis",
        LayoutComponentKind.RotaryStage => string.Equals(item.Preset, "table", StringComparison.Ordinal) ? "table" : "axis",
        LayoutComponentKind.PneumaticCylinder => "cylinder",
        LayoutComponentKind.FeedPosition => "feed",
        LayoutComponentKind.DigitalIo => "io",
        LayoutComponentKind.Camera => "camera",
        _ => null
    };

    internal static double Pitch(double value) => Math.Ceiling((value + 20) / 10) * 10;

    /// <summary>로봇 티칭 점 P1(픽) = (cv.X+길이−60, cv.Y). P2는 같은 X, Y+300. 컨베이어가 없으면 null.</summary>
    internal static (double X, double Y)? RobotPickPoint(LayoutComponentDefinition? cv) =>
        cv is null ? null : (cv.Transform.X + cv.Size.Width - 60, cv.Transform.Y);

    /// <summary>spec5 R5ZW8: 로봇 티칭 점. P1(픽) = 첫 컨베이어 끝 − 60, P2(플레이스) = 둘째 컨베이어가 있으면 그 위(X는 P1과 둘째 끝 − 60 중 작은 쪽), 없으면 P1 X · Y + 300.</summary>
    internal static ((double X, double Y) P1, (double X, double Y) P2)? RobotPoints(LayoutComponentDefinition? cv, LayoutComponentDefinition? cv2) =>
        RobotPoints(cv, cv2, useConveyorLeadingEdge: false);

    internal static ((double X, double Y) P1, (double X, double Y) P2)? RobotPoints(LayoutComponentDefinition? cv, LayoutComponentDefinition? cv2, bool useConveyorLeadingEdge)
    {
        if (useConveyorLeadingEdge && cv is not null)
        {
            var belt = ConveyorFrame.FromCenteredBelt(cv);
            var pickX = cv.Size.Width - 60;
            var other = cv2 is null
                ? (X: pickX, Y: 300d)
                : belt.ToLocal(ConveyorFrame.FromCenteredBelt(cv2).ToWorld(cv2.Size.Width - 60, 0));
            return (belt.ToWorld(pickX, 0), belt.ToWorld(Math.Min(pickX, other.X), other.Y));
        }

        if (RobotPickPoint(cv) is not { } pick) return null;
        return (pick, cv2 is null ? (pick.X, pick.Y + 300) : (Math.Min(pick.X, cv2.Transform.X + cv2.Size.Width - 60), cv2.Transform.Y));
    }

    internal static double AdditionalRobotShiftX(MachineLayoutDefinition layout, MachineProjectDocument project,
        LayoutComponentDefinition added, RobotDefinition robot)
    {
        if (added.UnitId is null) return 0;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, added) && item.UnitId == added.UnitId
            && item.Kind is LayoutComponentKind.Robot or LayoutComponentKind.Camera).ToArray();
        if (!peers.Any(item => item.Kind == LayoutComponentKind.Robot)) return 0;

        var obstacles = peers.Select(item => (item.Transform.X, item.Transform.Y)).ToList();
        foreach (var peer in peers.Where(item => item.Kind == LayoutComponentKind.Robot))
            if (project.Devices.FirstOrDefault(device => device.Id == peer.BehaviorBindingId)?.Robot is { } otherRobot)
                obstacles.AddRange(otherRobot.Points.Select(point => (point.X, point.Y)));

        var positions = new[] { (added.Transform.X, added.Transform.Y) }.Concat(robot.Points.Select(point => (point.X, point.Y))).ToArray();
        for (var attempt = 0; attempt <= CandidateLimit; attempt++)
        {
            var offset = attempt * RobotBodyDistance;
            if (Math.Abs(added.Transform.X + offset) > PositionLimit) return 0;
            if (!positions.Any(position => obstacles.Any(other =>
                Math.Abs(position.X + offset - other.X) < RobotBodyDistance && Math.Abs(position.Y - other.Y) < RobotBodyDistance)))
                return offset;
        }
        return 0;
    }

    /// <summary>
    /// spec5:761 센서 → 컨베이어 윗면: 놓은 점이 같은 유닛 컨베이어 사각형 안이면 기둥 Y = 컨베이어 Y + 폭/2 + 12, 감지 중심 = 컨베이어 Y, 감지 폭 = 컨베이어 폭. 아니면 null.
    /// 컨베이어 Transform.X · Y는 중심 좌표다(위 Compute의 cv.X 왼쪽 끝 계산과 다르다).
    /// </summary>
    // shortcut: 컨베이어 회전은 무시한다(축 정렬 사각형으로 판정), 회전한 컨베이어 위 드롭을 지원할 때 회전을 반영한다.
    internal static (double Y, double CenterY, double Width)? SensorOnConveyor(MachineLayoutDefinition layout, LayoutComponentDefinition sensor, double worldX, double worldY)
    {
        var cv = layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor && string.Equals(item.UnitId, sensor.UnitId, StringComparison.Ordinal)
            && Math.Abs(worldX - item.Transform.X) <= item.Size.Width / 2 && Math.Abs(worldY - item.Transform.Y) <= item.Size.Height / 2);
        return cv is null ? null : (cv.Transform.Y + cv.Size.Height / 2 + 12, cv.Transform.Y, cv.Size.Height);
    }

    internal static string OkExitName => OpenVisionLanguageService.T("InspectionExample.OkExit");
    internal static string NgExitName => OpenVisionLanguageService.T("SequenceGeneration.NgExitName");

    /// <summary>같은 유닛의 첫 배출구는 OK, 기존 양품·공용 배출구가 있으면 NG다. 기본 이름은 추가할 때만 번역한다.</summary>
    internal static (string Name, string Route) ExitNameAndRoute(MachineLayoutDefinition layout, LayoutComponentDefinition added) =>
        layout.Components.Any(item => !ReferenceEquals(item, added) && item.Kind == LayoutComponentKind.ExitPosition
            && string.Equals(item.UnitId, added.UnitId, StringComparison.Ordinal) && !string.Equals(item.MaterialRoute, "NG", StringComparison.Ordinal))
            ? (NgExitName, "NG")
            : (OkExitName, "OK");

    // I/O 점 블록 · 디지털 I/O 줄: X = x0 + 70×n, 같은 묶음과 겹치지 않는 첫 n(30칸까지, ±5000 mm 안). 없으면 첫 칸.
    private static (double X, double Y) Row(LayoutComponentDefinition added, LayoutComponentDefinition[] peers, string? group, double x0, double y, ConveyorFrame? belt = null)
    {
        for (var n = 0; n < 30; n++)
        {
            var alongBelt = x0 + 70 * n;
            if (belt is { } frame && peers.Any(peer => ReservesIoRowPosition(peer, frame, alongBelt))) continue;
            var spot = At(belt, alongBelt, y);
            if (InRange(spot.X, spot.Y) && !Overlaps(added, spot.X, spot.Y, peers, group)) return spot;
        }

        return At(belt, x0, y);
    }

    /// <summary>
    /// spec5:732 ②: 같은 유닛 다른 카메라와 FOV 중심 차 &lt; (fw+fw')/2 + 19이면 옮길 양 Δ(정수)를 돌려준다. 옮길 필요가 없거나 컨베이어가 없으면 null.
    /// 장착 카메라의 중심은 축 X + 오프셋, 고정 카메라는 자기 X다. FOV 폭은 장치 지오메트리 → 수치 입력 → 120 순으로 읽는다(장면 그리기와 같은 순서).
    /// </summary>
    internal static double? CameraShift(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera,
        double? proposedCenterX = null)
    {
        var sameUnit = layout.Components.Where(item => string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = sameUnit.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        var others = sameUnit.Where(item => item.Kind == LayoutComponentKind.Camera && !ReferenceEquals(item, camera)).Select(item => CameraSpan(layout, project, item)).ToArray();
        if (cv is null || others.Length == 0) return null;

        var (cx, fw) = CameraSpan(layout, project, camera);
        cx = proposedCenterX ?? cx;
        if (!others.Any(other => Math.Abs(other.Cx - cx) < (fw + other.Fw) / 2 + 19)) return null;

        var right = others.MaxBy(other => other.Cx);
        var target = right.Cx + (right.Fw + fw) / 2 + 20;
        if (target + fw / 2 > cv.Transform.X + cv.Size.Width)
        {
            var left = others.MinBy(other => other.Cx);
            var leftTarget = left.Cx - (left.Fw + fw) / 2 - 20;
            if (leftTarget - fw / 2 >= cv.Transform.X) target = leftTarget;
        }

        return Math.Round(target - cx, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// spec5:378 R5ZE1: 고정 카메라 기둥 바닥이 같은 유닛 로봇의 티칭 점(60 mm) · 팔 경로(받침 → P1, 점 → 점 30 mm)와 겹치면 Y를 20 mm 간격으로 가까운 빈 자리(±400 mm, +20 · −20 · +40 …)로 옮긴다.
    /// 시야 중심(Geometry.CenterY)은 그대로 두고, 아직 없으면 옮기기 전 Y로 고정해 촬영 범위를 유지한다. 옮겼으면 (앞 Y, 뒤 Y), 장착 카메라 · 로봇 없음 · 겹치지 않음 · 빈 자리 없음이면 null.
    /// </summary>
    internal static (double From, double To)? AvoidRobotArm(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        if (camera.MountedOnComponentId is not null) return null;
        var robotPart = layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Robot && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal));
        var robot = robotPart is null ? null : project.Devices.FirstOrDefault(item => string.Equals(item.Id, robotPart.BehaviorBindingId, StringComparison.Ordinal))?.Robot;
        if (robotPart is null || robot is null || robot.Points.Count == 0) return null;

        var path = new List<(double X, double Y)> { (robotPart.Transform.X, robotPart.Transform.Y) };
        path.AddRange(robot.Points.Select(point => (point.X, point.Y)));
        bool Clear(double y) =>
            robot.Points.All(point => Math.Sqrt(Math.Pow(camera.Transform.X - point.X, 2) + Math.Pow(y - point.Y, 2)) >= 60)
            && Enumerable.Range(0, path.Count - 1).All(i => SegmentDistance(camera.Transform.X, y, path[i], path[i + 1]) >= 30);

        var from = camera.Transform.Y;
        if (Clear(from)) return null;
        for (var step = 1; step <= 20; step++)
        {
            foreach (var sign in new[] { 1, -1 })
            {
                var y = from + sign * step * 20;
                if (!Clear(y)) continue;
                PinFieldOfViewCenter(project, camera, from);
                new LayoutComponentPlacementService().Place(project, layout, camera, camera.Transform.X, y, snapToGrid: false);
                return (from, y);
            }
        }

        return null;
    }

    /// <summary>
    /// spec5 R6D2: 컨베이어 유닛의 새 고정 카메라가 같은 유닛의 다른 고정 카메라와 X(50 mm 미만) · Y(20 mm 미만) · 보는 방향이 모두 같으면 같은 자리에 포개지므로
    /// 카메라 몸체 Y만 30 mm 옮긴다(시야 중심은 그대로 두어 같은 곳을 본다). 옮겼으면 (앞 Y, 뒤 Y), 조건이 아니거나 범위 밖이면 null.
    /// 옮겼으면 FOV 겹침 X 이동(CameraShift)은 하지 않는다 — X를 비키면 제품이 시야에 일부만 들어 FOV 경계 알람이 난다.
    /// R6D3 · R6D3b는 <see cref="OverlapShift"/>가 고정 카메라의 X 이동을 막는 것으로 맡는다(시안 최종 코드는 곁 50 mm 간격 이동을 하지 않는다).
    /// </summary>
    internal static (double From, double To)? SameSpotLift(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        if (camera.Kind != LayoutComponentKind.Camera || camera.MountedOnComponentId is not null) return null;
        var sameUnit = layout.Components.Where(item => string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal)).ToArray();
        if (!sameUnit.Any(item => item.Kind == LayoutComponentKind.Conveyor)) return null;

        CameraViewDirection ViewOf(LayoutComponentDefinition item) =>
            project.Devices.FirstOrDefault(device => string.Equals(device.Id, item.BehaviorBindingId, StringComparison.Ordinal))?.Camera?.Geometry?.View ?? CameraViewDirection.Top;
        var view = ViewOf(camera);
        if (!sameUnit.Any(item => item.Kind == LayoutComponentKind.Camera && item.MountedOnComponentId is null && !ReferenceEquals(item, camera)
            && Math.Abs(item.Transform.X - camera.Transform.X) < 50 && Math.Abs(item.Transform.Y - camera.Transform.Y) < 20 && ViewOf(item) == view)) return null;

        var from = camera.Transform.Y;
        var to = from + SameSpotLiftY;
        if (!InRange(camera.Transform.X, to)) return null;
        PinFieldOfViewCenter(project, camera, from);
        new LayoutComponentPlacementService().Place(project, layout, camera, camera.Transform.X, to, snapToGrid: false);
        return (from, to);
    }

    /// <summary>
    /// spec5 R6D3 · R6D3b(시안 r55QuickAddPart 최종 동작): 라이브러리 클릭으로 넣은 고정 카메라(축 장착 아님)는 겹침 규칙 X로 옮기지 않고 예측 정지 자리(없으면 컨베이어 가운데)에 둔다 —
    /// 비키면 제품이 시야에 일부만 들어 FOV 경계 알람이 난다. 그래서 고정 카메라는 컨베이어 유닛의 <see cref="CameraShift"/>를 건너뛰고(고정 지그 유닛의 <see cref="JigCameraShift"/>만),
    /// 축에 얹은 카메라는 둘 다 오프셋 이동량을 돌려준다. 옮길 필요가 없으면 null.
    /// </summary>
    internal static double? OverlapShift(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera) =>
        camera.MountedOnComponentId is null ? JigCameraShift(layout, project, camera) : CameraShift(layout, project, camera) ?? JigCameraShift(layout, project, camera);

    // 카메라를 옮겨도 시야 중심은 그대로이게, 시야 설정이 아직 없으면 옮기기 전 Y로 고정한다(이미 있으면 그 CenterY가 시야 중심이다).
    private static void PinFieldOfViewCenter(MachineProjectDocument project, LayoutComponentDefinition camera, double centerY)
    {
        var device = project.Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal));
        if (device is null) return;
        device.Camera ??= new VirtualCameraDefinition();
        var input = device.Camera.NumericalInput;
        device.Camera.Geometry ??= new CameraGeometryDefinition(input?.FieldOfView ?? 120, input?.FieldOfViewHeight ?? input?.FieldOfView ?? 120, device.Camera.SingleImageSource?.Width ?? 128, device.Camera.SingleImageSource?.Height ?? 128, null, 0, centerY);
    }

    /// <summary>
    /// spec5 R6A0: 자동 생성이 로봇 티칭 점을 다 정한 뒤, 같은 유닛 로봇의 팔 경로(받침 → 점들)와 고정 카메라 기둥이 겹치면(R5R5 경고와 같은 CameraArmOverlap.Hits)
    /// 카메라 Y만 20 mm씩 -, + 순서로 ±400 mm 안의 첫 빈 자리로 옮긴다. 시야 중심은 그대로. 빈 자리가 없으면 그대로 둔다(겹침 경고가 남는다).
    /// 장면이 경고를 내는 조건(위에서 보는 고정 카메라, 렌즈 높이 + 33 ≥ 160)만 본다. shortcut: 렌즈 높이는 장치 설치 높이(없으면 126)로 보고 장면의 도형 높이 추정은 쓰지 않는다, 어긋나면 장면 경고와 같은 기준으로 맞춘다.
    /// </summary>
    internal static IReadOnlyList<(string Name, string Id, double From, double To)> AvoidArmPillars(MachineLayoutDefinition layout, MachineProjectDocument project, string unitId)
    {
        var moved = new List<(string, string, double, double)>();
        var peers = layout.Components.Where(item => string.Equals(item.UnitId, unitId, StringComparison.Ordinal)).ToArray();
        foreach (var robotPart in peers.Where(item => item.Kind == LayoutComponentKind.Robot))
        {
            var points = project.Devices.FirstOrDefault(item => string.Equals(item.Id, robotPart.BehaviorBindingId, StringComparison.Ordinal))?.Robot?.Points;
            if (points is null || points.Count == 0) continue;
            var path = new[] { new View.Scene.ArmPoint(robotPart.Transform.X, robotPart.Transform.Y) }.Concat(points.Select(point => new View.Scene.ArmPoint(point.X, point.Y))).ToArray();
            foreach (var camera in peers.Where(item => item.Kind == LayoutComponentKind.Camera && item.MountedOnComponentId is null))
            {
                var device = project.Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal));
                if ((device?.Camera?.Geometry?.View ?? CameraViewDirection.Top) != CameraViewDirection.Top || (device is { MountPosition.Z: > 0 } ? device.MountPosition.Z : 126) + 33 < 160) continue;
                double x = camera.Transform.X, from = camera.Transform.Y;
                if (!View.Scene.CameraArmOverlap.Hits(path, x, from)) continue;
                double? pick = null;
                for (var distance = 20; distance <= 400 && pick is null; distance += 20)
                {
                    foreach (var sign in new[] { -1, 1 })
                    {
                        var y = from + sign * distance;
                        if (Math.Abs(y) > 1000 || View.Scene.CameraArmOverlap.Hits(path, x, y)) continue;
                        pick = y;
                        break;
                    }
                }

                if (pick is not { } target) continue;
                PinFieldOfViewCenter(project, camera, from);
                new LayoutComponentPlacementService().Place(project, layout, camera, x, target, snapToGrid: false);
                moved.Add((camera.Name, camera.Id, from, target));
            }
        }

        return moved;
    }

    /// <summary>
    /// spec5 R5ZA3: 컨베이어 없는 유닛의 I/O 점 블록 기본 자리가 축에 안 단 카메라 기둥 바닥(±20 mm)과 겹치면 X를 (블록 폭 + 40)을 10 단위로 올린 간격씩 오른쪽으로 민다(20번까지).
    /// </summary>
    private static (double X, double Y) AvoidCameraPillar(LayoutComponentDefinition added, LayoutComponentDefinition[] peers, (double X, double Y) spot)
    {
        var pillars = peers.Where(item => item.Kind == LayoutComponentKind.Camera && item.MountedOnComponentId is null).ToArray();
        var blocks = peers.Where(item => item.Kind == LayoutComponentKind.DigitalIo).ToArray();
        var pitch = Pitch(added.Size.Width + 20);
        for (var i = 0; i <= CandidateLimit; i++)
        {
            var x = spot.X + i * pitch;
            if (!InRange(x, spot.Y)) continue; // R5ZF2: 범위 밖 후보는 건너뛴다(오류 로그 없음). 모두 범위 밖이면 아래에서 기본 자리 그대로.
            if (pillars.Any(pillar => Math.Abs(pillar.Transform.X - x) < added.Size.Width / 2 + PillarHalf && Math.Abs(pillar.Transform.Y - spot.Y) < added.Size.Height / 2 + PillarHalf)) continue;
            if (!HitsIoBlock(blocks, HalfX(added), HalfY(added), x, spot.Y)) return (x, spot.Y);
        }

        return spot;
    }

    /// <summary>
    /// spec5 R5ZA4: 고정 지그(고정 제품)가 있는 컨베이어 없는 유닛에서 축에 안 단 카메라를 다른 카메라 시야와 20 mm 빈틈을 두고 지그 X에 가장 가까운 자리로 옮길 양 Δ를 돌려준다(첫 카메라 왼쪽도 쓴다). 옮길 필요가 없거나 조건이 아니면 null.
    /// 지그 = 같은 유닛의 축에 안 얹힌 제품(Workpiece) 부품이다(그 X가 지그 X).
    /// </summary>
    internal static double? JigCameraShift(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        if (camera.MountedOnComponentId is not null) return null;
        var sameUnit = layout.Components.Where(item => string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal)).ToArray();
        var jig = sameUnit.FirstOrDefault(item => item.Kind == LayoutComponentKind.Workpiece && item.MountedOnComponentId is null);
        var others = sameUnit.Where(item => item.Kind == LayoutComponentKind.Camera && !ReferenceEquals(item, camera)).Select(item => CameraSpan(layout, project, item)).ToArray();
        if (jig is null || others.Length == 0 || sameUnit.Any(item => item.Kind == LayoutComponentKind.Conveyor)) return null;

        var (cx, fw) = CameraSpan(layout, project, camera);
        bool Free(double center) => others.All(other => Math.Abs(other.Cx - center) >= (fw + other.Fw) / 2 + 20 - 1e-9);
        // R5ZF2 · R5ZK2: 배치 범위 밖이거나 기둥 바닥이 I/O 점 블록과 겹치는 후보는 건너뛴다. 후보가 모두 걸러지면 null(기본 자리 그대로).
        var blocks = sameUnit.Where(item => item.Kind == LayoutComponentKind.DigitalIo).ToArray();
        bool Placeable(double center) => InRange(center, camera.Transform.Y) && !HitsIoBlock(blocks, PillarHalf, PillarHalf, center, camera.Transform.Y);
        var best = others.SelectMany(other => new[] { other.Cx + (other.Fw + fw) / 2 + 20, other.Cx - (other.Fw + fw) / 2 - 20 }).Append(jig.Transform.X)
            .Where(center => Free(center) && Placeable(center)).OrderBy(center => Math.Abs(center - jig.Transform.X)).ThenBy(center => center).Cast<double?>().FirstOrDefault();
        if (best is not { } target) return null;
        var shift = Math.Round(target - cx, MidpointRounding.AwayFromZero);
        return shift == 0 ? null : shift;
    }

    /// <summary>
    /// spec5 R6D20 · R6D21: 타워램프가 벨트 가장자리와 60 mm 이상, 카메라 기둥 · 브래킷과 바닥에서 150 mm 이상 떨어진 빈 자리가 아니면 반지름 90~520 mm 고리(10 mm · 15도 간격, 안쪽 먼저)에서 첫 빈 자리로 옮긴다.
    /// 컨베이어가 없고 고정 카메라가 있으면 카메라 기둥 줄(+ 지그 제품 자리)의 왼쪽 · 오른쪽 바깥 구석(150 mm 밖, Y 그대로) 중 지금 자리에서 가까운 쪽이다. 지금 자리가 이미 괜찮거나 빈 자리가 없으면 null.
    /// </summary>
    internal static (double X, double Y)? TowerLampSpot(MachineLayoutDefinition layout, LayoutComponentDefinition tower, bool useConveyorLeadingEdge = false)
    {
        if (!string.Equals(tower.Preset, "tower", StringComparison.Ordinal)) return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, tower) && string.Equals(item.UnitId, tower.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        var cameras = peers.Where(item => item.Kind == LayoutComponentKind.Camera).ToArray();
        bool Clear(double x, double y)
        {
            if (!InRange(x, y)) return false;
            if (cameras.Any(camera => Math.Sqrt(Math.Pow(camera.Transform.X - x, 2) + Math.Pow(camera.Transform.Y - y, 2)) < 150)) return false;
            if (cv is not null)
            {
                var dx = Math.Max(0, Math.Max(BeltStartX(cv, useConveyorLeadingEdge) - x, x - BeltEndX(cv, useConveyorLeadingEdge)) - HalfX(tower));
                var dy = Math.Max(0, Math.Abs(y - cv.Transform.Y) - cv.Size.Height / 2 - HalfY(tower));
                if (Math.Sqrt(dx * dx + dy * dy) < 60) return false;
            }

            return !peers.Any(peer => peer.Kind is not (LayoutComponentKind.MachineFrame or LayoutComponentKind.Conveyor)
                && HalfX(tower) + HalfX(peer) - Math.Abs(peer.Transform.X - x) > 1 && HalfY(tower) + HalfY(peer) - Math.Abs(peer.Transform.Y - y) > 1);
        }

        double x0 = tower.Transform.X, y0 = tower.Transform.Y;
        if (Clear(x0, y0)) return null;
        var pillars = cameras.Where(item => item.MountedOnComponentId is null).ToArray();
        if (cv is null && pillars.Length > 0)
        {
            var xs = pillars.Select(item => item.Transform.X).Concat(peers.Where(item => item.Kind == LayoutComponentKind.Workpiece && item.MountedOnComponentId is null).Select(item => item.Transform.X)).ToArray();
            var left = xs.Min() - 150;
            var right = xs.Max() + 150;
            return Math.Abs(x0 - left) < Math.Abs(x0 - right) ? (left, y0) : (right, y0);
        }

        // spec5:2101 C6-2: 컨베이어 유닛은 고리 탐색 앞에 바닥판(MachineFrame, 중심 기준) 벨트 뒤(-Y) 왼쪽 구석 후보를 둔다(X = 판 왼쪽 끝 + 60, Y = 판 뒤쪽 끝 + 60). 판이 없거나 후보가 막히면 아래 고리 탐색.
        if (cv is not null && peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.MachineFrame) is { } frame)
        {
            var cornerX = Math.Round(frame.Transform.X - HalfX(frame) + 60);
            var cornerY = Math.Round(frame.Transform.Y - HalfY(frame) + 60);
            if (Clear(cornerX, cornerY)) return (cornerX, cornerY);
        }

        for (var radius = 90; radius <= 520; radius += 10)
        {
            for (var degrees = 0; degrees < 360; degrees += 15)
            {
                var x = x0 + radius * Math.Cos(degrees * Math.PI / 180);
                var y = y0 + radius * Math.Sin(degrees * Math.PI / 180);
                if (Clear(x, y)) return (Math.Round(x), Math.Round(y));
            }
        }

        return null;
    }

    internal sealed record IoBlockMove(string Name, double FromX, double FromY, double ToX, double ToY, string? CameraName)
    {
        internal string Notice() => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(CameraName is null ? "R6C7.IoMoved" : "R6C7.LightMoved"), Name, FromX, ToX, FromY, ToY, CameraName);
    }

    /// <summary>
    /// spec5 R6C7~R6C9: 라이브러리로 넣은 조명 · 외부 트리거 I/O 점 블록(바닥 24 × 24)이 같은 유닛의 벨트 · 장치 바닥 · 카메라 기둥(시야 중심 X ± 40, 기둥 Y ± 40)과 여유 10 mm 안에서 겹치면
    /// 지금 자리에서 가까운 빈 자리(반지름 90 · 130 · 170 · 210 · 250 mm 고리, 90 · -90 · 0 · 180 · 45 · 135 · -45 · -135도 순서)로 옮긴다.
    /// 조명은 겹치지 않아도 첫 고정 카메라(없으면 첫 카메라)의 시야 중심 곁 빈 자리로 옮긴다(카메라가 없으면 겹칠 때만). 타워램프는 TowerLampSpot이 맡는다. 4 mm 이하로만 움직이거나 빈 자리가 없으면 null.
    /// </summary>
    internal static IoBlockMove? IoBlockSpot(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition block)
    {
        var isLight = string.Equals(block.Preset, "light", StringComparison.Ordinal);
        if (block.Kind != LayoutComponentKind.DigitalIo || !isLight && !string.Equals(block.Preset, "trigger", StringComparison.Ordinal)) return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, block) && string.Equals(item.UnitId, block.UnitId, StringComparison.Ordinal)).ToArray();
        var obstacles = new List<(double X0, double X1, double Y0, double Y1)>();
        foreach (var peer in peers)
        {
            double x = peer.Transform.X, y = peer.Transform.Y;
            switch (peer.Kind)
            {
                case LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece:
                    break;
                case LayoutComponentKind.Conveyor:
                    obstacles.Add((x, x + peer.Size.Width, y - peer.Size.Height / 2, y + peer.Size.Height / 2));
                    break;
                case LayoutComponentKind.ExitPosition when peer.MaterialRoute == "NG":
                    obstacles.Add((x - peer.Size.Width / 2, x + peer.Size.Width / 2, y - NgExitHalfDepth, y + NgExitHalfDepth));
                    break;
                case LayoutComponentKind.PneumaticCylinder:
                    var stroke = project.Devices.FirstOrDefault(device => string.Equals(device.Id, peer.BehaviorBindingId, StringComparison.Ordinal))?.Cylinder?.Stroke ?? 0;
                    obstacles.Add((x - 26, x + 26, y - 30, y + 30 + stroke + 6));
                    break;
                case LayoutComponentKind.Camera:
                    if (peer.MountedOnComponentId is null) obstacles.Add((x - IoCameraPillar, x + IoCameraPillar, y - IoCameraPillar, y + IoCameraPillar));
                    break;
                default:
                    obstacles.Add((x - HalfX(peer), x + HalfX(peer), y - HalfY(peer), y + HalfY(peer)));
                    break;
            }
        }

        bool Fit(double x, double y) => InRange(x, y) && !obstacles.Any(o =>
            Math.Min(x + IoBlockHalf, o.X1) - Math.Max(x - IoBlockHalf, o.X0) > -IoClearance
            && Math.Min(y + IoBlockHalf, o.Y1) - Math.Max(y - IoBlockHalf, o.Y0) > -IoClearance);

        double x0 = block.Transform.X, y0 = block.Transform.Y;
        var cameras = peers.Where(item => item.Kind == LayoutComponentKind.Camera).ToArray();
        var camera = isLight ? cameras.FirstOrDefault(item => item.MountedOnComponentId is null) ?? cameras.FirstOrDefault() : null;
        double ax = x0, ay = y0;
        if (camera is not null)
        {
            ax = CameraSpan(layout, project, camera).Cx;
            ay = project.Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal))?.Camera?.Geometry?.CenterY ?? camera.Transform.Y;
        }
        else if (Fit(x0, y0)) return null;

        (double X, double Y)? best = null;
        foreach (var radius in new[] { 90, 130, 170, 210, 250 })
        {
            foreach (var degrees in new[] { 90, -90, 0, 180, 45, 135, -45, -135 })
            {
                var x = Math.Round(ax + radius * Math.Cos(degrees * Math.PI / 180), MidpointRounding.AwayFromZero);
                var y = Math.Round(ay + radius * Math.Sin(degrees * Math.PI / 180), MidpointRounding.AwayFromZero);
                if (best is null && Fit(x, y)) best = (x, y);
            }

            if (best is not null) break;
        }

        if (best is not { } spot || Math.Abs(spot.X - x0) <= 4 && Math.Abs(spot.Y - y0) <= 4) return null;
        new LayoutComponentPlacementService().Place(project, layout, block, spot.X, spot.Y, snapToGrid: false);
        return new IoBlockMove(block.Name, x0, y0, spot.X, spot.Y, camera?.Name);
    }

    /// <summary>
    /// spec5 R5T1: 컨베이어가 있는 유닛의 축에 안 단 라이브러리 카메라 X = 첫 컨베이어 길이 가운데. 컨베이어가 없거나 축 장착이면 null(기존 자리).
    /// 이 값을 정한 뒤 CameraShift · JigCameraShift의 겹침 이동이 이어서 적용된다.
    /// </summary>
    internal static double? CameraPlacementX(MachineProjectDocument project, MachineLayoutDefinition layout,
        LayoutComponentDefinition camera, bool useConveyorLeadingEdge) =>
        CameraStopX(project, layout, camera) ?? CameraSensorStopX(layout, camera)
        ?? CameraCenterX(layout, camera, useConveyorLeadingEdge);

    // A single straight line has a deterministic mounting point. Do not guess between belts or axis mounts.
    internal static (LayoutComponentDefinition Belt, double X, double Y)? InspectionSpot(
        MachineProjectDocument project, MachineLayoutDefinition layout, string unitId, LayoutComponentKind kind)
    {
        if (kind is not (LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor)) return null;
        var peers = layout.Components.Where(item => item.UnitId == unitId).ToArray();
        if (peers.Where(item => item.Kind == LayoutComponentKind.Conveyor).ToArray() is not [var belt] ||
            belt.Transform.RotationDegrees != 0 || peers.Any(item => item.Kind is LayoutComponentKind.RotaryStage or LayoutComponentKind.LinearStage) ||
            kind == LayoutComponentKind.Camera && peers.Any(item => item.Kind is LayoutComponentKind.Camera or LayoutComponentKind.PneumaticCylinder))
            return null;
        var part = new LayoutComponentDefinition { Kind = kind, UnitId = unitId };
        if (Compute(layout, part, true) is not { } spot) return null;
        double x = kind == LayoutComponentKind.Camera ? CameraPlacementX(project, layout, part, true) ?? spot.X : spot.X;
        if (!double.IsFinite(x) || !double.IsFinite(spot.Y) || Math.Abs(x - belt.Transform.X) > belt.Size.Width / 2 ||
            Math.Abs(x) > 5000 || Math.Abs(spot.Y) > 5000) return null;
        return (belt, x, spot.Y);
    }

    internal static double? CameraCenterX(MachineLayoutDefinition layout, LayoutComponentDefinition camera, bool useConveyorLeadingEdge = false)
    {
        if (camera.MountedOnComponentId is not null) return null;
        var cv = layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal));
        return cv is null ? null : BeltStartX(cv, useConveyorLeadingEdge) + cv.Size.Width / 2;
    }

    private const double DefaultDetectWidth = 20;
    // shortcut: 프로젝트에 제품 길이 필드가 없어 시안 기본값 60 고정, 제품 길이를 담는 필드가 생기면 그 값을 쓴다
    internal const double DefaultProductLength = 60;

    /// <summary>
    /// spec5 R5T1b: 시안 r5k1Pred처럼 유닛 시퀀스 정의만으로(시험 가동 없이) 제품 정지 X를 예측한다.
    /// 정지 X = 센서 X - 감지 폭/2 - 제품 길이/2 + 속도 × 센서 켜짐 지연 + 속도 × (센서 대기 뒤 run ON 중 Delay 합). 예측이 안 되면 null.
    /// 호출자는 null일 때 CameraCenterX를 쓴다. 이 값을 정한 뒤 CameraShift · JigCameraShift의 겹침 이동이 이어진다.
    /// </summary>
    // shortcut: 시퀀스가 첫 이송 Delay 앞까지 NextStepId로 이어진 한 줄이고 센서 대기 → Delay 순서이며 회전 0 컨베이어일 때만 예측, 갈래 · 회전 · 다단 이송은 컨베이어 가운데로 되돌린다 — 필요해지면 생성기의 정지 자리 계산을 공유
    internal static double? CameraStopX(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition camera)
    {
        if (camera.MountedOnComponentId is not null) return null;
        var cv = layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal));
        var steps = project.Sequences.FirstOrDefault(item => item.UnitId is not null && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal))?.Steps;
        if (cv is null || cv.Transform.RotationDegrees != 0 || steps is null) return null;

        var delayIndex = steps.FindIndex(step => step.Action == SequenceStepAction.Delay);
        if (delayIndex < 1 || steps[delayIndex - 1].Action != SequenceStepAction.WaitSignal) return null;
        for (var i = 0; i < delayIndex; i++)
            if (steps[i].Action is SequenceStepAction.TriggerCamera or SequenceStepAction.BranchInspection || steps[i].NextStepId != steps[i + 1].Id) return null;

        // dx: 마지막 센서 대기 뒤 컨베이어 run ON인 동안의 Delay 초 합. run OFF · 촬영 · 끊긴 연결에서 멈춘다(그 뒤 Delay는 다음 정지 몫).
        var runChannel = steps.Take(delayIndex).LastOrDefault(step => step.Action == SequenceStepAction.SetSignal && step.Parameter == "true")?.TargetId;
        var seconds = 0d;
        for (var i = delayIndex; i < steps.Count; i++)
        {
            if (steps[i].Action == SequenceStepAction.Delay)
            {
                if (!double.TryParse(steps[i].Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var delay) || delay < 0) return null;
                seconds += delay;
            }
            else if (steps[i].Action == SequenceStepAction.TriggerCamera || steps[i].Action == SequenceStepAction.SetSignal && steps[i].TargetId == runChannel && steps[i].Parameter == "false") break;
            if (steps[i].NextStepId != (i + 1 < steps.Count ? steps[i + 1].Id : null)) break;
        }

        var channel = steps[delayIndex - 1].TargetId;
        var sensorDevice = project.Devices.FirstOrDefault(item => item.Sensor is not null && item.Sensor.OutputChannelId == channel);
        var sensor = layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.DigitalSensor && sensorDevice is not null
            && item.BehaviorBindingId == sensorDevice.Id && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal));
        if (sensor is null) return null;

        var cvDevice = project.Devices.FirstOrDefault(item => item.Id == cv.BehaviorBindingId);
        var speed = cvDevice?.Conveyor?.SpeedUnitsPerSecond is > 0 and var value ? value : 100;
        var detectWidth = sensor.Size.Width > 0 ? sensor.Size.Width : DefaultDetectWidth;
        return sensor.Transform.X - detectWidth / 2 - DefaultProductLength / 2 + speed * sensorDevice!.Sensor!.OnDelayMilliseconds / 1000d + seconds * speed;
    }

    /// <summary>
    /// spec5:720 + R5T1: CameraStopX가 못 읽는 시퀀스(아직 없거나 모양이 다름)일 때 같은 유닛 첫 센서 기준 정지 자리 = round10(센서 X - 감지 폭/2 - 제품 길이/2).
    /// 컨베이어가 없거나 회전했거나 센서가 없거나 축 장착이면 null(호출자가 CameraCenterX를 쓴다). 센서 켜짐 지연 · 이송 Delay는 시퀀스가 있을 때의 CameraStopX 몫이다.
    /// </summary>
    internal static double? CameraSensorStopX(MachineLayoutDefinition layout, LayoutComponentDefinition camera)
    {
        if (camera.MountedOnComponentId is not null) return null;
        var peers = layout.Components.Where(item => string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        var sensor = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.DigitalSensor);
        if (cv is null || cv.Transform.RotationDegrees != 0 || sensor is null) return null;

        var detectWidth = sensor.Size.Width > 0 ? sensor.Size.Width : DefaultDetectWidth;
        return Math.Floor((sensor.Transform.X - detectWidth / 2 - DefaultProductLength / 2) / 10 + 0.5) * 10; // 시안 Math.round와 같은 반올림(음수 .5는 위로)
    }

    // spec5:364-369 R5C0 · R5G8 · R5D8: 숫자는 명세 값이다(34 mm 시야 여유, 70 mm 같은 쪽 실린더 간격, 40 mm 이웃 NG 배출 빈틈, 10 mm 단위, 5000 mm 한도).
    private const double PusherDefaultX = 420;
    private const double ViewMargin = 34;
    private const double CylinderGap = 70;
    private const double NgExitGap = 40;
    private const double StretchStep = 10;
    private const double ConveyorLengthLimit = 5000;

    /// <summary>늘린 컨베이어와 같이 옮긴 배출 위치(없으면 ExitName이 null) 기록이다. 알림 문구를 만들 때 쓴다.</summary>
    internal sealed record BeltStretch(string ConveyorName, double From, double To, string? ExitName, double ExitShift);

    internal sealed record Avoidance(double X, BeltStretch? Stretch);

    /// <summary>
    /// R5C0 · R5G8: 카메라가 있는 컨베이어 유닛에 NG 푸셔(스토퍼 · 그리퍼 · 클램프 제외)를 넣을 때 기본 X 420이 카메라 시야 ±34 · 같은 쪽 실린더 ±70 · 벨트 위 OK 배출 영역 ±34 ·
    /// 이웃 NG 배출 상자(영역 폭 + 40)에 걸리면 +X로 10 mm씩 밀어 첫 빈 X에 놓는다. 벨트 끝 · OK 배출 영역에 걸리면 컨베이어를 10 mm 단위로 늘리고 뒤 OK 배출 위치 · 센서를 같은 만큼 옮긴다.
    /// 5000 mm를 넘거나 빈 X가 없거나 피할 것이 없으면 null(자리 그대로).
    /// </summary>
    internal static Avoidance? AvoidCameras(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition added, bool useConveyorLeadingEdge = false)
    {
        if (added.Kind != LayoutComponentKind.PneumaticCylinder || added.Preset is "stopper" or "gripper" or "clamp") return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, added) && string.Equals(item.UnitId, added.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        if (cv is null) return null;

        var side = Math.Sign(added.Transform.Y - cv.Transform.Y);
        var cameras = peers.Where(item => item.Kind == LayoutComponentKind.Camera).Select(item => CameraSpan(layout, project, item)).ToArray();
        var cylinders = peers.Where(item => item.Kind == LayoutComponentKind.PneumaticCylinder && Math.Sign(item.Transform.Y - cv.Transform.Y) == side).ToArray();
        var ngExits = peers.Where(item => item.Kind == LayoutComponentKind.ExitPosition && item.MaterialRoute == "NG" && Math.Sign(item.Transform.Y - cv.Transform.Y) == side).ToArray();
        var okExits = OnBeltExits(peers, cv);
        bool NgBlocked(double x) => ngExits.Any(exit => Math.Abs(x - exit.Transform.X) < exit.Size.Width + NgExitGap);
        bool Blocked(double x) => cameras.Any(camera => Math.Abs(x - camera.Cx) < camera.Fw / 2 + ViewMargin)
            || cylinders.Any(cylinder => Math.Abs(x - cylinder.Transform.X) < CylinderGap) || NgBlocked(x);
        bool InZone(double x) => okExits.Any(exit => Math.Abs(x - exit.Transform.X) < ViewMargin + exit.Size.Width / 2);

        // 기본 X 420은 벨트 시작에서 잰 값이다(Compute와 같은 기준).
        var x = useConveyorLeadingEdge && cv.Transform.RotationDegrees == 0 ? BeltStartX(cv, true) + PusherDefaultX : PusherDefaultX;
        if (cameras.Length > 0 ? !Blocked(x) && !InZone(x) : !NgBlocked(x)) return null;
        while (Blocked(x) && x <= PositionLimit) x += StretchStep;
        if (x > PositionLimit) return null;

        var stretch = StretchBelt(project, layout, cv, peers, x, ViewMargin, useConveyorLeadingEdge);
        if (stretch is false) return null;
        new LayoutComponentPlacementService().Place(project, layout, added, x, added.Transform.Y, snapToGrid: false);
        return new Avoidance(x, stretch as BeltStretch);
    }

    /// <summary>
    /// R5D8: 축에 장착하지 않은(고정) 카메라의 자동 X가 같은 컨베이어 푸셔 · 실린더 X를 시야 폭 ± 34 mm 안에 품으면 +X로 10 mm씩 밀어 푸셔 · 다른 카메라 시야와 겹치지 않는 첫 X에 놓는다.
    /// 시야가 벨트 끝 · OK 배출 영역에 걸리면 컨베이어를 10 mm 단위로 늘리고 뒤 OK 배출 위치 · 센서를 옮긴다. 피할 것이 없거나 5000 mm를 넘으면 null.
    /// </summary>
    internal static Avoidance? AvoidPushers(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera, bool useConveyorLeadingEdge = false)
    {
        if (camera.Kind != LayoutComponentKind.Camera || camera.MountedOnComponentId is not null) return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, camera) && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        if (cv is null) return null;

        var fw = CameraSpan(layout, project, camera).Fw;
        var pushers = peers.Where(item => item.Kind == LayoutComponentKind.PneumaticCylinder).ToArray();
        var others = peers.Where(item => item.Kind == LayoutComponentKind.Camera).Select(item => CameraSpan(layout, project, item)).ToArray();
        bool Blocked(double x) => pushers.Any(pusher => Math.Abs(x - pusher.Transform.X) < fw / 2 + ViewMargin);
        bool Overlapping(double x) => others.Any(other => Math.Abs(x - other.Cx) < (fw + other.Fw) / 2 + 19);

        var x = camera.Transform.X;
        if (!Blocked(x)) return null;
        while ((Blocked(x) || Overlapping(x)) && x <= PositionLimit) x += StretchStep;
        if (x > PositionLimit) return null;

        var stretch = StretchBelt(project, layout, cv, peers, x, fw / 2, useConveyorLeadingEdge);
        if (stretch is false) return null;
        new LayoutComponentPlacementService().Place(project, layout, camera, x, camera.Transform.Y, snapToGrid: false);
        return new Avoidance(x, stretch as BeltStretch);
    }

    private static LayoutComponentDefinition[] OnBeltExits(LayoutComponentDefinition[] peers, LayoutComponentDefinition cv) =>
        peers.Where(item => item.Kind == LayoutComponentKind.ExitPosition && item.MaterialRoute != "NG" && Math.Abs(item.Transform.Y - cv.Transform.Y) <= cv.Size.Height / 2).ToArray();

    // x 중심 halfSpan 범위가 벨트 끝 · OK 배출 영역에 걸리는 만큼(10 mm 단위) 컨베이어를 늘리고 그 뒤 OK 배출 위치 · 센서를 옮긴다.
    // 돌려주는 값: 늘릴 것이 없으면 true, 5000 mm를 넘으면 false(아무것도 바꾸지 않음), 늘렸으면 BeltStretch.
    private static object StretchBelt(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition cv, LayoutComponentDefinition[] peers, double x, double halfSpan,
        bool useConveyorLeadingEdge = false)
    {
        var okExits = OnBeltExits(peers, cv);
        var needed = x + halfSpan - BeltEndX(cv, useConveyorLeadingEdge);
        foreach (var exit in okExits.Where(exit => Math.Abs(x - exit.Transform.X) < halfSpan + exit.Size.Width / 2))
            needed = Math.Max(needed, x + halfSpan + exit.Size.Width / 2 - exit.Transform.X);
        if (needed <= 0) return true;

        var d = Math.Ceiling(needed / StretchStep) * StretchStep;
        var from = cv.Size.Width;
        if (from + d > ConveyorLengthLimit) return false;

        cv.Size = new Size2D { Width = from + d, Height = cv.Size.Height };
        var placement = new LayoutComponentPlacementService();
        // 가운데 좌표 벨트는 길이만 늘리면 양 끝이 반씩 늘어난다. 벨트 시작을 지키도록 가운데를 늘린 길이의 반만큼 옮긴다.
        if (useConveyorLeadingEdge) placement.Place(project, layout, cv, cv.Transform.X + d / 2, cv.Transform.Y, snapToGrid: false);
        string? movedExit = null;
        foreach (var exit in okExits.Where(exit => exit.Transform.X > x - halfSpan - exit.Size.Width / 2))
        {
            placement.Place(project, layout, exit, exit.Transform.X + d, exit.Transform.Y, snapToGrid: false);
            movedExit ??= exit.Name;
        }

        foreach (var sensor in peers.Where(item => item.Kind == LayoutComponentKind.DigitalSensor && item.Transform.X >= x))
            placement.Place(project, layout, sensor, sensor.Transform.X + d, sensor.Transform.Y, snapToGrid: false);
        return new BeltStretch(cv.Name, from, from + d, movedExit, movedExit is null ? 0 : d);
    }

    private static double SegmentDistance(double px, double py, (double X, double Y) a, (double X, double Y) b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length = dx * dx + dy * dy;
        var t = length == 0 ? 0 : Math.Clamp(((px - a.X) * dx + (py - a.Y) * dy) / length, 0, 1);
        return Math.Sqrt(Math.Pow(px - (a.X + t * dx), 2) + Math.Pow(py - (a.Y + t * dy), 2));
    }

    internal static (double Cx, double Fw) CameraSpan(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        var device = project.Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal));
        var geometry = device?.Camera?.Geometry;
        var fw = geometry?.FieldOfViewWidth ?? device?.Camera?.NumericalInput?.FieldOfView ?? 120;
        var stage = camera.MountedOnComponentId is { } mounted ? layout.Components.FirstOrDefault(item => string.Equals(item.Id, mounted, StringComparison.Ordinal)) : null;
        return (stage is null ? camera.Transform.X : stage.Transform.X + (geometry?.OffsetX ?? 0), fw);
    }

    private static bool Overlaps(LayoutComponentDefinition added, double x, double y, IEnumerable<LayoutComponentDefinition> peers, string? group) =>
        peers.Any(peer => GroupOf(peer) == group
            && HalfX(added) + HalfX(peer) - Math.Abs(peer.Transform.X - x) > 1
            && HalfY(added) + HalfY(peer) - Math.Abs(peer.Transform.Y - y) > 1);

    private static double HalfX(LayoutComponentDefinition item)
    {
        var radians = item.Transform.RotationDegrees * Math.PI / 180d;
        return Math.Abs(Math.Cos(radians)) * item.Size.Width / 2d + Math.Abs(Math.Sin(radians)) * item.Size.Height / 2d;
    }

    private static double HalfY(LayoutComponentDefinition item)
    {
        var radians = item.Transform.RotationDegrees * Math.PI / 180d;
        return Math.Abs(Math.Sin(radians)) * item.Size.Width / 2d + Math.Abs(Math.Cos(radians)) * item.Size.Height / 2d;
    }

    private static bool InRange(double x, double y) => Math.Abs(x) <= PositionLimit && Math.Abs(y) <= PositionLimit;

    // 투입 위치 · 회전 테이블 · 디지털 I/O: X 방향으로만 pitch(W)씩 민다.
    private static (double X, double Y) Spread(LayoutComponentDefinition added, LayoutComponentDefinition[] peers, string? group, double x, double y, ConveyorFrame? belt = null)
    {
        var start = At(belt, x, y);
        if (!Overlaps(added, start.X, start.Y, peers, group)) return start;
        var pitch = Pitch(added.Size.Width);
        for (var i = 1; i <= CandidateLimit; i++)
        {
            var candidate = At(belt, x + i * pitch, y);
            if (InRange(candidate.X, candidate.Y) && !Overlaps(added, candidate.X, candidate.Y, peers, group)) return candidate;
        }

        return start;
    }

    // 명세 수치: R5ZA3 기둥 바닥 반폭 20 · R5ZK2 I/O 점 블록 여유 10 · R5Z45 로봇 몸체 120 / 100 mm 8번 · R5ZJ4 원판 바깥 70 · R5ZU8 벨트 가장자리 밖 80 · 같은 자리 판정 0.5 mm.
    private const double PillarHalf = 20;
    private const double IoClearance = 10;
    private const double IoBlockHalf = 12;
    private const double SameSpotLiftY = 30;
    private const double IoCameraPillar = 40;
    private const double RobotBodyDistance = 120;
    private const double RobotShiftStep = 100;
    private const int RobotShiftLimit = 8;
    private const double RotaryPusherOffset = 70;
    private const double BeltSideOffset = 80;
    private const double AlignTolerance = 0.5;

    // 후보 바닥(반폭 halfX · halfY)이 같은 유닛의 다른 I/O 점 블록 바닥 + 여유 10 mm와 겹치는지.
    private static bool HitsIoBlock(LayoutComponentDefinition[] blocks, double halfX, double halfY, double x, double y) =>
        blocks.Any(block => halfX + HalfX(block) + IoClearance - Math.Abs(block.Transform.X - x) > 0 && halfY + HalfY(block) + IoClearance - Math.Abs(block.Transform.Y - y) > 0);

    // R5Z45: 로봇 몸체에서 120 mm 안이면 X를 100 mm씩(최대 8번) 민다.
    private static double AvoidRobotBody(LayoutComponentDefinition? robotPart, double x, double y)
    {
        for (var i = 0; robotPart is not null && i < RobotShiftLimit && Math.Sqrt(Math.Pow(x - robotPart.Transform.X, 2) + Math.Pow(y - robotPart.Transform.Y, 2)) < RobotBodyDistance; i++) x += RobotShiftStep;
        return x;
    }

    private sealed record IndexTableGeometry(LayoutComponentDefinition Stage, IndexTableDefinition Table, double FeedAngle)
    {
        public int StationOf(LayoutComponentDefinition part) => StationAt(part.Transform.X, part.Transform.Y);

        public int StationAt(double x, double y)
        {
            var angle = Math.Atan2(y - Stage.Transform.Y, x - Stage.Transform.X) * 180d / Math.PI;
            var count = Table.StationCount;
            return ((int)Math.Round((angle - FeedAngle) / (360d / count), MidpointRounding.AwayFromZero) % count + count) % count;
        }

        // 칸 index의 점: 중심 + 반지름 × (cos, sin)(투입 각도 + 360 × index ÷ 칸 수). CameraSlotInfo.SpotOf와 같은 식.
        public (double X, double Y) SpotOf(int index, double radius)
        {
            var radians = (FeedAngle + index * 360d / Table.StationCount) * Math.PI / 180d;
            return (Math.Round(Stage.Transform.X + radius * Math.Cos(radians), 2), Math.Round(Stage.Transform.Y + radius * Math.Sin(radians), 2));
        }
    }

    // IndexTableCameraSlots.Describe와 같은 규칙: 회전 테이블 부품에 묶인 IndexTable 장치, 칸 각도 기준은 투입 위치 각도(없으면 0도).
    private static IndexTableGeometry? FindIndexTable(MachineProjectDocument project, LayoutComponentDefinition[] peers)
    {
        var found = peers.Where(part => part.Kind == LayoutComponentKind.RotaryStage)
            .Select(part => (Stage: part, Table: project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)?.IndexTable))
            .FirstOrDefault(item => item.Table is not null);
        if (found.Table is null || found.Table.StationCount < 1) return null;
        var feed = peers.FirstOrDefault(part => part.Kind == LayoutComponentKind.FeedPosition);
        var feedAngle = feed is null ? 0 : Math.Atan2(feed.Transform.Y - found.Stage.Transform.Y, feed.Transform.X - found.Stage.Transform.X) * 180d / Math.PI;
        return new IndexTableGeometry(found.Stage, found.Table, feedAngle);
    }

    private static bool IsPusher(LayoutComponentDefinition item) =>
        item.Kind == LayoutComponentKind.PneumaticCylinder && item.MountedOnComponentId is null && item.Preset is not ("stopper" or "gripper" or "clamp");

    /// <summary>
    /// spec5 R5ZJ4: 컨베이어 없는 회전 테이블 유닛에 새로 넣는 푸셔의 기본 자리 = NG 배출 위치가 있는 칸의 원판 가장자리 바깥 70 mm(칸 각도 방향), 이어서 로봇 몸체 비킴(R5Z45).
    /// 푸셔가 아니거나 컨베이어 · 회전 테이블이 없으면 null(기본 X 420 · Y -140 규칙).
    /// </summary>
    // shortcut: NG 배출 위치(MaterialRoute "NG")가 있을 때만 — 없을 때의 추천 NG 칸 · 사용자가 고른 칸은 코드에 자료가 없어 기본 자리로 되돌린다. 그 자료가 생기면 칸 번호만 바꿔 끼운다
    internal static (double X, double Y)? RotaryPusherSpot(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition added)
    {
        if (!IsPusher(added)) return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, added) && string.Equals(item.UnitId, added.UnitId, StringComparison.Ordinal)).ToArray();
        if (peers.Any(item => item.Kind == LayoutComponentKind.Conveyor) || FindIndexTable(project, peers) is not { } table) return null;
        var exit = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.ExitPosition && item.MaterialRoute == "NG");
        if (exit is null) return null;

        var radians = (table.FeedAngle + table.StationOf(exit) * 360d / table.Table.StationCount) * Math.PI / 180d;
        var radius = table.Table.Radius + RotaryPusherOffset;
        var x = Math.Round(table.Stage.Transform.X + radius * Math.Cos(radians), 2);
        var y = Math.Round(table.Stage.Transform.Y + radius * Math.Sin(radians), 2);
        return (AvoidRobotBody(peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Robot), x, y), y);
    }

    /// <summary>테이블 칸 자리(칸 번호 · 좌표). SharedWithName은 빈 칸이 없어 이미 있는 장치와 같은 자리에 놓았을 때 그 장치 이름(아니면 null).</summary>
    internal sealed record TableStationPlacement(int Station, double X, double Y, string? SharedWithName)
    {
        internal string? Notice() => SharedWithName is null ? null
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("A2-4b.SharedSlot", "빈 칸이 없어 {0}와(과) 같은 자리에 놓았습니다 · 끌어서 옮기세요", "No free slot, so it was placed at the same spot as {0} · drag to move it"), SharedWithName);
    }

    /// <summary>
    /// spec5:722 · 732(A2-4b): 컨베이어 없는 회전 테이블 유닛에 새로 넣는 투입 위치(칸 0) · 배출 위치(칸 2)의 자리 = 칸 점(테이블 반지름).
    /// 같은 종류가 이미 있으면 기본 칸부터 차례로 보아 투입 위치 · 카메라(축에 안 단 것) · 배출 위치 · 센서(감지 영역 가운데) 중 어느 것도 없는 첫 칸에 놓고,
    /// 빈 칸이 없으면 기본 칸에 그대로 놓고 SharedWithName에 그 칸의 장치 이름을 담는다. 첫 장치는 빈 칸 검사 없이 기본 칸이다.
    /// 조건이 아니면 null(아무것도 안 바꿈). added는 이미 layout에 들어 있다고 본다.
    /// </summary>
    // shortcut: 카메라 · 센서를 새로 넣을 때의 같은 종류 규칙은 R5ZN0 · R5K2 경로가 따로 있어 여기서 다루지 않는다
    internal static TableStationPlacement? TableStationSpot(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition added)
    {
        if (added.Kind is not (LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition)) return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, added) && string.Equals(item.UnitId, added.UnitId, StringComparison.Ordinal)).ToArray();
        if (peers.Any(item => item.Kind == LayoutComponentKind.Conveyor) || FindIndexTable(project, peers) is not { } table) return null;

        var count = table.Table.StationCount;
        var defaultStation = (added.Kind == LayoutComponentKind.FeedPosition ? 0 : 2) % count;
        int StationOfOccupant(LayoutComponentDefinition part) =>
            part.Kind == LayoutComponentKind.DigitalSensor ? table.StationAt(SensorZoneCenter(project, part).X, SensorZoneCenter(project, part).Y) : table.StationOf(part);
        var occupants = peers.Where(item => item.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition or LayoutComponentKind.DigitalSensor
            || item.Kind == LayoutComponentKind.Camera && item.MountedOnComponentId is null).ToArray();

        var station = defaultStation;
        string? sharedWith = null;
        if (peers.Any(item => item.Kind == added.Kind))
        {
            var taken = occupants.Select(StationOfOccupant).ToHashSet();
            var free = Enumerable.Range(0, count).Select(offset => (defaultStation + offset) % count).Where(slot => !taken.Contains(slot)).Select(slot => (int?)slot).FirstOrDefault();
            if (free is { } found) station = found;
            else
            {
                var atDefault = occupants.Where(item => StationOfOccupant(item) == defaultStation).ToArray();
                sharedWith = (atDefault.FirstOrDefault(item => item.Kind == added.Kind) ?? atDefault.FirstOrDefault() ?? peers.First(item => item.Kind == added.Kind)).Name;
            }
        }

        var spot = table.SpotOf(station, table.Table.Radius);
        return new TableStationPlacement(station, spot.X, spot.Y, sharedWith);
    }

    private const double SensorBodyGap = 12;
    private const double PlateMargin = 40; // 그려지는 원판은 칸 반지름 + 40 mm(spec5 R380 원판 여유)

    /// <summary>센서 감지 영역 가운데(X = 센서 X, Y = 센서 정의의 DetectionCenterY, 없으면 센서 Y). 칸 번호는 몸체가 아니라 이 점으로 센다.</summary>
    internal static (double X, double Y) SensorZoneCenter(MachineProjectDocument project, LayoutComponentDefinition sensor) =>
        (sensor.Transform.X, project.Devices.FirstOrDefault(device => string.Equals(device.Id, sensor.BehaviorBindingId, StringComparison.Ordinal))?.Sensor?.DetectionCenterY ?? sensor.Transform.Y);

    /// <summary>
    /// spec5 R5K2: 컨베이어 없는 회전 테이블 유닛에 새로 넣은 센서의 감지 영역 가운데를 첫 고정 카메라 칸(카메라가 없으면 칸 1)의 점에 맞추고,
    /// 같은 칸에 센서가 이미 있으면 투입 칸 0을 뺀 다음 빈 칸으로 간다. 센서 몸체(X는 감지 영역과 같음)는 칸 점에서 가까운 쪽(Y) 그려지는 원판 가장자리(반지름 + 40) + 12 mm 밖에 둔다. 이름은 바꾸지 않는다.
    /// 조건이 아니거나 빈 칸이 없으면 null(아무것도 안 바꿈). 놓았으면 칸 번호.
    /// </summary>
    // shortcut: 빈 칸은 다른 센서 감지 영역 가운데만 본다(카메라 · 배출 위치와는 같은 칸을 써도 된다) · 카메라가 없을 때 반지름은 투입 위치 거리, 없으면 max(반지름 × 0.5, 반지름 − 60)(R427, OK 출구 거리는 보지 않음)
    internal static int? PlaceSensorOnIndexTable(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition sensor)
    {
        if (sensor.Kind != LayoutComponentKind.DigitalSensor) return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, sensor) && string.Equals(item.UnitId, sensor.UnitId, StringComparison.Ordinal)).ToArray();
        if (peers.Any(item => item.Kind == LayoutComponentKind.Conveyor) || FindIndexTable(project, peers) is not { } table) return null;
        var definition = project.Devices.FirstOrDefault(device => string.Equals(device.Id, sensor.BehaviorBindingId, StringComparison.Ordinal))?.Sensor;
        if (definition is null) return null;

        var count = table.Table.StationCount;
        var camera = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera && item.MountedOnComponentId is null);
        var taken = peers.Where(item => item.Kind == LayoutComponentKind.DigitalSensor)
            .Select(item => SensorZoneCenter(project, item)).Select(center => table.StationAt(center.X, center.Y)).ToHashSet();
        var start = camera is null ? 1 % count : table.StationOf(camera);
        var slot = Enumerable.Range(0, count).Select(offset => (Slot: (start + offset) % count, Offset: offset))
            .Where(item => !taken.Contains(item.Slot) && (item.Offset == 0 || item.Slot != 0))
            .Select(item => (int?)item.Slot).FirstOrDefault();
        if (slot is null) return null;

        double DistanceFromStage(LayoutComponentDefinition? part) => part is null ? 0 : Math.Sqrt(Math.Pow(part.Transform.X - table.Stage.Transform.X, 2) + Math.Pow(part.Transform.Y - table.Stage.Transform.Y, 2));
        var radius = DistanceFromStage(camera) is > 1e-6 and var cameraDistance ? cameraDistance
            : DistanceFromStage(peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.FeedPosition)) is > 1e-6 and var feedDistance ? feedDistance
            : Math.Max(table.Table.Radius - 60, table.Table.Radius * 0.5);
        var spot = table.SpotOf(slot.Value, radius);
        var edge = table.Table.Radius + PlateMargin + SensorBodyGap;
        var dx = spot.X - table.Stage.Transform.X;
        var dy = Math.Ceiling(Math.Sqrt(Math.Max(edge * edge - dx * dx, 0)) * 100) / 100;
        var bodyY = table.Stage.Transform.Y + (spot.Y < table.Stage.Transform.Y ? -dy : dy);

        new LayoutComponentPlacementService().Place(project, layout, sensor, spot.X, bodyY, snapToGrid: false);
        definition.DetectionCenterY = spot.Y;
        return slot;
    }

    /// <summary>
    /// spec5 R5ZN0: 컨베이어 없는 회전 테이블 유닛(센서 없음)에 새로 넣은 축에 안 단 카메라의 기본 칸이 첫 배출 칸 이후 칸이면, 투입 칸 다음이면서 첫 배출 칸보다 앞인 첫 빈 칸으로 옮기고
    /// 시야 중심 Y도 그 칸 Y로 맞춘다(R5ZM2와 같은 칸 자리 식). 그런 칸이 없거나 배출 위치가 없으면 null(옮기지 않음). 옮겼으면 칸 번호.
    /// </summary>
    internal static int? MoveCameraToInspectionSlot(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        if (FindInspectionSlot(layout, project, camera) is not { Target: { } target } found) return null;
        var info = found.Info;

        var spot = info.SpotOf(target.Index);
        var device = project.Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal));
        if (device is not null)
        {
            device.Camera ??= new VirtualCameraDefinition();
            var input = device.Camera.NumericalInput;
            device.Camera.Geometry ??= new CameraGeometryDefinition(input?.FieldOfView ?? 120, input?.FieldOfViewHeight ?? input?.FieldOfView ?? 120, device.Camera.SingleImageSource?.Width ?? 128, device.Camera.SingleImageSource?.Height ?? 128, null, 0, spot.Y);
            device.Camera.Geometry = device.Camera.Geometry with { CenterY = spot.Y };
        }

        new LayoutComponentPlacementService().Place(project, layout, camera, spot.X, spot.Y, snapToGrid: false);
        return target.Index;
    }

    // MoveCameraToInspectionSlot의 "옮길 수 있는 경우" 판정과 목표 칸 고르기 한 곳(준비 점검 R5ZN1도 같은 값을 쓴다). 카메라가 배출 칸 뒤 칸에 있는 경우만 값이 있고, 옮길 빈 칸이 없으면 Target만 null.
    private static (CameraSlotInfo Info, CameraSlot? Target)? FindInspectionSlot(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        if (camera.Kind != LayoutComponentKind.Camera || camera.MountedOnComponentId is not null) return null;
        if (layout.Components.Any(item => item.Kind == LayoutComponentKind.DigitalSensor && string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal))) return null;
        if (IndexTableCameraSlots.Describe(project, camera) is not { } info || info.Slots[info.CurrentIndex] is not { IsAfterExit: true }) return null;
        return (info, info.Slots.FirstOrDefault(slot => slot.Index >= 1 && !slot.IsOccupied && !slot.IsAfterExit));
    }

    /// <summary>
    /// spec5 R5ZN1: 카메라가 첫 배출 칸 뒤 칸에 있으면 (배출 칸 번호, 옮길 빈 칸 번호 또는 null). 옮길 수 없는 카메라(장착 · 센서 있음 · 배출 칸 앞)는 null.
    /// 준비 점검 빌더(Simulation 어셈블리)에 넘기는 값이며 칸 규칙은 MoveCameraToInspectionSlot과 같은 FindInspectionSlot이다.
    /// </summary>
    internal static (int ExitSlot, int? TargetSlot)? DescribeInspectionMove(MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        if (project.Layouts.FirstOrDefault(layout => layout.Components.Contains(camera)) is not { } layout
            || FindInspectionSlot(layout, project, camera) is not { } found) return null;
        return (found.Info.ExitSlot, found.Target?.Index);
    }

    /// <summary>푸셔 · NG 배출 위치를 같은 X, 벨트 건너편에 맞춘 기록(알림 문구용).</summary>
    internal sealed record PusherNgAlignment(string PusherName, string ExitName, double X, double PusherY, double ExitY)
    {
        internal string Notice() => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZU8.Aligned"), PusherName, ExitName, X, PusherY, ExitY) + " " + OpenVisionLanguageService.T("R5C0.Undo");

        // 시안 한 문장 토스트(R5ZU8): 되돌리기 안내까지 문구 한 줄에 들어 있다.
        internal string ToastNotice() => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZU8.AlignedToast"), PusherName, ExitName, X, PusherY, ExitY);
    }

    /// <summary>
    /// spec5 R5ZU8 (3): 컨베이어 라인(회전 테이블 · 로봇 없는 유닛)의 푸셔와 NG 배출 위치를 같은 X로, 푸셔 = 벨트 Y − (폭/2 + 80), NG 위치 = 벨트 Y + (폭/2 + 80)에 맞춘다.
    /// added(방금 넣은 푸셔 또는 NG 배출 위치, [NG 배출에 쓰기]는 그 푸셔)를 먼저 상대 X · 자기 쪽 Y로 옮기고, 상대는 벨트 안쪽이거나 반대쪽이라 건너편에 못 있을 때만 Y를 옮긴다(X는 그대로).
    /// 이미 맞거나 조건이 아니면 null(아무것도 안 바꿈).
    /// </summary>
    // shortcut: 같은 유닛의 첫 푸셔 · 첫 NG 배출 위치 한 쌍만 맞춘다 — 여럿이면 짝 지정 규칙이 필요하다
    internal static PusherNgAlignment? AlignPusherWithNgExit(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition added)
    {
        var peers = layout.Components.Where(item => string.Equals(item.UnitId, added.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        if (cv is null || peers.Any(item => item.Kind == LayoutComponentKind.Robot || GroupOf(item) == "table")) return null;

        static bool IsNgExit(LayoutComponentDefinition item) => item.Kind == LayoutComponentKind.ExitPosition && item.MaterialRoute == "NG";
        var addedIsPusher = IsPusher(added);
        if (!addedIsPusher && !IsNgExit(added)) return null;
        var pusher = addedIsPusher ? added : peers.FirstOrDefault(IsPusher);
        var exit = addedIsPusher ? peers.FirstOrDefault(IsNgExit) : added;
        if (pusher is null || exit is null) return null;

        var edge = cv.Size.Height / 2;
        var pusherTarget = cv.Transform.Y - edge - BeltSideOffset;
        var exitTarget = cv.Transform.Y + edge + BeltSideOffset;
        // 상대(added가 아닌 쪽)가 자기 쪽 벨트 가장자리 밖에 있으면 Y를 두고, 아니면 자기 쪽 값으로 옮긴다.
        var x = addedIsPusher ? exit.Transform.X : pusher.Transform.X;
        var pusherY = addedIsPusher || pusher.Transform.Y > cv.Transform.Y - edge ? pusherTarget : pusher.Transform.Y;
        var exitY = !addedIsPusher || exit.Transform.Y < cv.Transform.Y + edge ? exitTarget : exit.Transform.Y;
        if (Math.Abs(pusher.Transform.X - x) < AlignTolerance && Math.Abs(exit.Transform.X - x) < AlignTolerance
            && Math.Abs(pusher.Transform.Y - pusherY) < AlignTolerance && Math.Abs(exit.Transform.Y - exitY) < AlignTolerance) return null;

        var placement = new LayoutComponentPlacementService();
        placement.Place(project, layout, pusher, x, pusherY, snapToGrid: false);
        placement.Place(project, layout, exit, x, exitY, snapToGrid: false);
        return new PusherNgAlignment(pusher.Name, exit.Name, x, pusherY, exitY);
    }

    // R5ZR2: match the sequence generator's table alignment for the explicit inspector edit when auto generation is off.
    internal static string? AlignTablePusherWithNgExit(MachineLayoutDefinition layout, MachineProjectDocument project,
        LayoutComponentDefinition pusher, SequenceStepDefinition? ejection)
    {
        if (ejection is null || ejection.Parameter is not ("NG" or "auto")) return null;
        var peers = layout.Components.Where(part => part.UnitId == pusher.UnitId).ToArray();
        if (peers.Any(part => part.Kind == LayoutComponentKind.Conveyor) ||
            !peers.Any(part => part.Kind == LayoutComponentKind.RotaryStage
                && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id))) return null;

        var exit = peers.FirstOrDefault(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG"
            && (ejection.TargetId == pusher.UnitId || ejection.TargetId == part.Id));
        if (exit is null) return null;

        const double maxBehind = 130;
        var behind = exit.Transform.Y - pusher.Transform.Y;
        var x = Math.Round(exit.Transform.X, 1);
        var y = Math.Round(behind is > 0 and <= maxBehind ? pusher.Transform.Y : exit.Transform.Y - maxBehind, 1);
        if (Math.Abs(pusher.Transform.X - x) <= .5 && Math.Abs(pusher.Transform.Y - y) <= .5) return null;

        new LayoutComponentPlacementService().Place(project, layout, pusher, x, y, snapToGrid: false);
        // 부품 ID 대신 장비 목록과 같은 "이름 · 태그"(사용자 지시 2026-12-03). 자동 생성 경로(UnitSequenceGenerationWorkflow)의 같은 알림과 같은 표기다.
        var tags = DeviceDisplayTag.ForLayout(project, layout);
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZR2.PusherMoved"),
            PartLabel(pusher, tags), x.ToString("0.###", CultureInfo.InvariantCulture), y.ToString("0.###", CultureInfo.InvariantCulture), PartLabel(exit, tags));
    }

    // "이름 · 태그"(UnitSequenceGenerationWorkflow.StageLabel과 같은 규칙). 이름이 비면 "이름 없는 장치", 태그가 없으면 이름만.
    private static string PartLabel(LayoutComponentDefinition part, IReadOnlyDictionary<string, string> tags)
    {
        var name = string.IsNullOrWhiteSpace(part.Name) ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : part.Name;
        return tags.TryGetValue(part.Id, out var tag) ? name + " · " + tag : name;
    }

    // spec5 R6C0~R6C4 수치(시안 29585): 바닥 사각형 여유 6 mm · NG 박스 깊이 ±32 · 푸셔 몸 ±26 · 카메라 기둥 ±16 · Y 70 mm씩 3번 · X는 영역 폭 + 20 mm씩 4번.
    private const double NgExitMargin = 6;
    private const double NgExitHalfDepth = 32;
    private const double NgExitStepY = 70;
    private const double NgExitStepGap = 20;

    internal sealed record NgExitMove(string Name, double FromX, double FromY, double ToX, double ToY)
    {
        internal string Notice() => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R6C0.ExitMoved"), Name, FromX, ToX, FromY, ToY);
    }

    /// <summary>
    /// spec5 R6C0~R6C4: 컨베이어 라인(로봇 · 회전 테이블 없는 유닛)에 라이브러리 · 알람으로 막 넣은 NG 배출 위치의 바닥 사각형(영역 폭 × 64)이
    /// 같은 유닛의 컨베이어 · 투입 · OK 배출 · 다른 NG 배출 · 푸셔가 쓸고 가는 길(+Y 쪽) · 고정 카메라 기둥 · 그 밖 장치와 여유 6 mm 안에서 겹치면 옮긴다.
    /// 같은 쪽 같은 X에 NG 박스가 이미 있으면 그 박스와 같은 Y 줄 옆으로 X를 영역 폭 + 20 mm씩(4번), 아니면 같은 쪽 바깥으로 Y 70 mm씩(3번), 그래도 막히면 X를 영역 폭 + 20 mm씩 옮겨 처음 빈 자리에 둔다.
    /// 푸셔 X(40 mm 안)에 맞춘 박스는 X를 지키고 Y만 옮긴다. 겹치지 않거나 조건이 아니거나 빈 자리가 없으면 null(자리 그대로).
    /// </summary>
    internal static NgExitMove? AvoidNgExitOverlap(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition exit, bool useConveyorLeadingEdge = false)
    {
        if (exit.Kind != LayoutComponentKind.ExitPosition || exit.MaterialRoute != "NG") return null;
        var peers = layout.Components.Where(item => !ReferenceEquals(item, exit) && string.Equals(item.UnitId, exit.UnitId, StringComparison.Ordinal)).ToArray();
        var cv = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor);
        if (cv is null || peers.Any(item => item.Kind == LayoutComponentKind.Robot || GroupOf(item) == "table")) return null;

        var zone = exit.Size.Width;
        var obstacles = new List<(double X0, double X1, double Y0, double Y1)>();
        foreach (var peer in peers)
        {
            double x = peer.Transform.X, y = peer.Transform.Y;
            switch (peer.Kind)
            {
                case LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece:
                    break;
                case LayoutComponentKind.Conveyor:
                    // 이 파일의 다른 규칙처럼 컨베이어 X는 벨트 시작(벨트 기준이면 가운데 − 길이/2), Y는 벨트 가운데로 읽는다.
                    var beltStart = BeltStartX(peer, useConveyorLeadingEdge);
                    obstacles.Add((beltStart, beltStart + peer.Size.Width, y - peer.Size.Height / 2, y + peer.Size.Height / 2));
                    break;
                case LayoutComponentKind.ExitPosition when peer.MaterialRoute == "NG":
                    obstacles.Add((x - peer.Size.Width / 2, x + peer.Size.Width / 2, y - NgExitHalfDepth, y + NgExitHalfDepth));
                    break;
                case LayoutComponentKind.PneumaticCylinder:
                    // 푸셔는 +Y 쪽으로만 민다(R5ZU8): 몸 앞 면 − 30 → 몸 + 30 + 행정 + 6.
                    var stroke = project.Devices.FirstOrDefault(device => string.Equals(device.Id, peer.BehaviorBindingId, StringComparison.Ordinal))?.Cylinder?.Stroke ?? 0;
                    obstacles.Add((x - 26, x + 26, y - 30, y + 30 + stroke + 6));
                    break;
                case LayoutComponentKind.Camera:
                    if (peer.MountedOnComponentId is null) obstacles.Add((x - 16, x + 16, y - 16, y + 16));
                    break;
                default:
                    obstacles.Add((x - HalfX(peer), x + HalfX(peer), y - HalfY(peer), y + HalfY(peer)));
                    break;
            }
        }

        bool Fit(double x, double y) => !obstacles.Any(o =>
            Math.Min(x + zone / 2, o.X1) - Math.Max(x - zone / 2, o.X0) > -NgExitMargin
            && Math.Min(y + NgExitHalfDepth, o.Y1) - Math.Max(y - NgExitHalfDepth, o.Y0) > -NgExitMargin);

        double x0 = exit.Transform.X, y0 = exit.Transform.Y;
        var side = y0 >= cv.Transform.Y ? 1 : -1;
        var pushX = peers.Any(item => item.Kind == LayoutComponentKind.PneumaticCylinder && item.MountedOnComponentId is null && Math.Abs(item.Transform.X - x0) <= 40);
        double nx = x0, ny = y0;
        var found = false;

        // 같은 쪽 같은 X에 NG 박스가 이미 있으면 줄 세우지 않고 그 박스와 같은 Y 줄 옆으로 X를 비킨다(3D에서 앞 박스에 가려 겹쳐 보임).
        var stacked = peers.FirstOrDefault(item => item.Kind == LayoutComponentKind.ExitPosition && item.MaterialRoute == "NG"
            && Math.Sign(item.Transform.Y - cv.Transform.Y) == Math.Sign(y0 - cv.Transform.Y)
            && Math.Abs(item.Transform.X - x0) < zone + 10 && Math.Abs(item.Transform.Y - y0) <= 300);
        if (stacked is not null)
        {
            for (var k = 1; k <= 4 && !found; k++)
                foreach (var d in new[] { 1, -1 })
                {
                    var x = x0 + d * k * (zone + NgExitStepGap);
                    if (!found && x - zone / 2 >= BeltStartX(cv, useConveyorLeadingEdge) && x + zone / 2 <= BeltEndX(cv, useConveyorLeadingEdge) && Fit(x, stacked.Transform.Y))
                        (nx, ny, found) = (x, stacked.Transform.Y, true);
                }
        }

        if (!found && Fit(x0, y0)) return null;
        for (var k = 1; k <= 3 && !found; k++)
            if (Fit(x0, y0 + side * NgExitStepY * k)) (ny, found) = (y0 + side * NgExitStepY * k, true);
        if (!found && !pushX)
        {
            for (var k = 1; k <= 4 && !found; k++)
                foreach (var d in new[] { -1, 1 })
                {
                    var x = x0 + d * k * (zone + NgExitStepGap);
                    if (!found && Math.Abs(x) <= PositionLimit && Fit(x, y0)) (nx, found) = (x, true);
                }
        }

        if (!found) return null;
        new LayoutComponentPlacementService().Place(project, layout, exit, nx, ny, snapToGrid: false);
        return new NgExitMove(exit.Name, x0, y0, nx, ny);
    }

    /// <summary>
    /// spec5 R5Q0 · C3(2105): 라이브러리에서 축을 또 넣을 때, 기본 자리(180 · -160)가 같은 유닛의 첫 축(다른 축에 안 얹힘, 방향 무관)의 이송 방향 범위(이송 + 60) 안 · 그 직각 방향 36 미만이면 그 첫 축을 돌려준다(새 축은 첫 축과 90도 차로 그 위에 얹힘).
    /// 겹침 규칙이 옆으로 비킨 자리가 아니라 기본 자리로 "같은 자리"를 판단한다. 새 축이 이미 얹혔거나 Y 방향(이미 직교인 경우 포함)이면 null.
    /// </summary>
    internal static LayoutComponentDefinition? AxisStackBase(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition added)
    {
        if (added.Kind != LayoutComponentKind.LinearStage || added.MountedOnComponentId is not null || !IsXStage(added)) return null;
        foreach (var first in layout.Components)
        {
            if (ReferenceEquals(first, added) || first.Kind != LayoutComponentKind.LinearStage || first.MountedOnComponentId is not null
                || !string.Equals(first.UnitId, added.UnitId, StringComparison.Ordinal)) continue;
            var travel = project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, first.BehaviorBindingId, StringComparison.Ordinal))?.SoftLimitMax ?? 0;
            // 첫 축이 Y 방향이면 이송 방향과 직각 방향이 X · Y 서로 바뀐다.
            var along = IsXStage(first) ? Math.Abs(AxisBaseX - first.Transform.X) : Math.Abs(AxisBaseY - first.Transform.Y);
            var across = IsXStage(first) ? Math.Abs(AxisBaseY - first.Transform.Y) : Math.Abs(AxisBaseX - first.Transform.X);
            return along <= travel + 60 && across < 36 ? first : null;
        }

        return null;
    }

    internal static bool IsXStage(LayoutComponentDefinition stage) => Math.Abs(Math.Sin(stage.Transform.RotationDegrees * Math.PI / 180)) < 0.5;

    private static double Direction(LayoutComponentDefinition? cv, double baseY) => cv is not null && baseY > cv.Transform.Y ? 1 : -1;

    private static (double X, double Y) PlaceAxis(LayoutComponentDefinition added, LayoutComponentDefinition[] peers, string? group, LayoutComponentDefinition? cv, double baseX, double baseY)
    {
        if (!Overlaps(added, baseX, baseY, peers, group)) return (baseX, baseY);
        var pitch = Pitch(added.Size.Height);
        var s = Direction(cv, baseY);
        var cvEnd = cv is null ? 0 : cv.Transform.X + cv.Size.Width;
        for (var n = 1; n <= CandidateLimit; n++)
        {
            var x = baseX + 140 * n;
            if (cv is not null && x + added.Size.Width / 2 > cvEnd + 40) x = baseX;
            var y = baseY + s * n * pitch;
            if (InRange(x, y) && !Overlaps(added, x, y, peers, group)) return (x, y);
        }

        return (baseX, baseY);
    }

    private static (double X, double Y) PlaceCylinder(LayoutComponentDefinition added, LayoutComponentDefinition[] peers, string? group, LayoutComponentDefinition? cv, double baseX, double baseY, double cvEnd)
    {
        if (!Overlaps(added, baseX, baseY, peers, group)) return (baseX, baseY);
        var pitchX = Pitch(added.Size.Width);
        var pitchY = Pitch(added.Size.Height);
        var s = Direction(cv, baseY);
        var half = added.Size.Width / 2;
        var columns = 8;
        if (cv is not null && baseX + half <= cvEnd)
        {
            columns = 0;
            while (baseX + columns * pitchX + half <= cvEnd) columns++;
        }

        var tried = 0;
        for (var row = 0; tried < CandidateLimit; row++)
        {
            for (var col = 0; col < columns && tried < CandidateLimit; col++)
            {
                if (row == 0 && col == 0) continue;
                tried++;
                var x = baseX + col * pitchX;
                var y = baseY + s * row * pitchY;
                if (InRange(x, y) && !Overlaps(added, x, y, peers, group)) return (x, y);
            }
        }

        return (baseX, baseY);
    }
}
