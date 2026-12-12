using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>
/// 역할: 시안 예제 29(로봇 픽 앤 플레이스 2D 검사)의 장치 8개를 지정한 유닛에 놓는다. 시퀀스는 만들지 않는다.
/// 흐름: 투입 컨베이어 A · 투입구 · 픽 위치 센서 · 이재 로봇(P1 · P2) · 검사 컨베이어 B · 검사 위치 센서 · 상면 카메라 · 배출구 순으로 LayoutComponentAuthoringService.TryAdd를 부른다.
/// 연관 클래스: LayoutComponentAuthoringService(부품 추가), UnitSequenceGenerator(시퀀스 · NG 놓기 자리 생성은 호출한 쪽이 이어서 돈다).
/// 좌표: 월드 좌표는 시안 좌표 그대로이고, 컨베이어만 시안 x가 왼쪽 끝이라 중심 X = x + 길이/2로 옮긴다.
/// </summary>
public static class RobotPickPlaceExample
{
    private const double ConveyorAY = 0;
    private const double ConveyorBY = 300;
    private const double PickX = 470;

    /// <param name="cameraAtPickPoint">true면 카메라를 로봇 P1(픽 위치) 위쪽으로 옮긴다. 예제 카드가 쓴다.</param>
    /// <returns>실패하면 사유 문구, 성공하면 null. 실패 시 이미 놓인 부품은 호출한 쪽의 한 번 되돌리기 묶음이 되돌린다.</returns>
    public static string? TryAddParts(MachineProjectDocument project, string unitId, bool cameraAtPickPoint)
    {
        ArgumentNullException.ThrowIfNull(project);
        var service = new LayoutComponentAuthoringService();

        LayoutComponentDefinition? Add(LayoutComponentKind kind, double x, double y, out string? failure, string? presetId = null)
        {
            var added = service.TryAdd(project, kind, worldX: x, worldY: y, unitId: unitId, presetId: presetId);
            failure = added.IsSuccess ? null : added.Failure?.ValidationError?.ToString() ?? added.Failure?.Kind.ToString() ?? "TryAdd";
            if (added.Component is { } part) part.Transform.X = x; // 놓을 때 격자에 맞춰진 X를 시안 값으로 되돌린다.
            return added.Component;
        }

        var conveyorA = Add(LayoutComponentKind.Conveyor, 300, ConveyorAY, out var error);
        if (conveyorA is null) return error;
        conveyorA.Size.Width = 600;
        SetSpeed(project, conveyorA, 200);

        var feed = Add(LayoutComponentKind.FeedPosition, 60, ConveyorAY, out error);
        if (feed is null) return error;
        feed.MaterialConveyorId = conveyorA.Id;

        if (Add(LayoutComponentKind.DigitalSensor, 490, ConveyorAY + 72, out error) is null) return error;

        var robot = Add(LayoutComponentKind.Robot, 720, 150, out error, "robot");
        if (robot is null) return error;
        var points = project.Devices.Single(device => device.Id == robot.BehaviorBindingId).Robot!.Points;
        (points[0].X, points[0].Y, points[1].X, points[1].Y) = (PickX, ConveyorAY, PickX, ConveyorBY);

        var conveyorB = Add(LayoutComponentKind.Conveyor, 500, ConveyorBY, out error);
        if (conveyorB is null) return error;
        conveyorB.Size.Width = 1000;
        SetSpeed(project, conveyorB, 200);

        if (Add(LayoutComponentKind.DigitalSensor, 790, ConveyorBY + 72, out error) is null) return error;

        var camera = Add(LayoutComponentKind.Camera, 750, ConveyorBY - 60, out error);
        if (camera is null) return error;
        if (cameraAtPickPoint) MoveCameraToPickPoint(project, camera, PickX, ConveyorAY);

        var exit = Add(LayoutComponentKind.ExitPosition, 900, ConveyorBY, out error);
        if (exit is null) return error;
        (exit.MaterialConveyorId, exit.MaterialRoute, exit.Name) = (conveyorB.Id, "COMMON", "배출구");
        if (cameraAtPickPoint)
        {
            var unit = project.Stations.SelectMany(station => station.Units).Single(item => item.Id == unitId);
            (unit.SequenceGeneration ??= new UnitSequenceGenerationDefinition { Enabled = false }).InspectBeforeRobotPick = true;
        }
        return null;
    }

    private static void SetSpeed(MachineProjectDocument project, LayoutComponentDefinition conveyor, double speed) =>
        project.Devices.Single(device => device.Id == conveyor.BehaviorBindingId).Conveyor!.SpeedUnitsPerSecond = speed;

    private static void MoveCameraToPickPoint(MachineProjectDocument project, LayoutComponentDefinition camera, double x, double centerY)
    {
        double mountY = centerY - 60;
        camera.Transform.X = x;
        camera.Transform.Y = mountY;
        var device = project.Devices.Single(item => item.Id == camera.BehaviorBindingId);
        device.MountPosition = device.MountPosition with { X = x, Y = mountY };
        var definition = device.Camera!;
        var input = definition.NumericalInput;
        var source = definition.SingleImageSource;
        double width = input?.FieldOfView ?? 120;
        definition.Geometry = (definition.Geometry ?? new CameraGeometryDefinition(width, input?.FieldOfViewHeight ?? width,
            source?.Width ?? 128, source?.Height ?? 128, null, 0, centerY)) with { CenterY = centerY };
        if (input is not null) definition.NumericalInput = input with { CameraCenterY = centerY };
    }
}
