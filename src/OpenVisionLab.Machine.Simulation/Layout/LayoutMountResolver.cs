using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Simulation.Axis;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>
/// 역할: 장착 부모(MountedOnComponentId)와 리니어 스테이지 축 이동을 따라가 부품·카메라의 월드 X/Y를 구한다.
/// 흐름: 부품 transform에 자기 스테이지 이동과 부모 사슬의 이동(스테이지 회전 방향, 0°=+X, 90°=+Y)을 더한다.
/// 상태: 없음(정적, 입력을 바꾸지 않는다). 축 값은 호출자가 주는 axisPosition 함수로 읽고, 더하는 값은 호출자가 넘긴 값 그대로다.
/// 연관 클래스: LayoutComponentDefinition(장착 필드), CameraCaptureInputResolver·촬영 자리 점검(ICaptureFitCheck, 호출부), LinearStageRuntimeState(같은 방향 규칙).
/// </summary>
public static class LayoutMountResolver
{
    /// <summary>회전 각도의 이동 방향. 90° 배수는 부동소수 오차 없이 정확한 단위 벡터를 돌려준다.</summary>
    public static (double X, double Y) StageDirection(double rotationDegrees)
    {
        double turn = rotationDegrees % 360;
        if (turn < 0) turn += 360;
        return turn switch
        {
            0 => (1, 0),
            90 => (0, 1),
            180 => (-1, 0),
            270 => (0, -1),
            _ => (Math.Cos(turn * Math.PI / 180), Math.Sin(turn * Math.PI / 180))
        };
    }

    /// <summary>축 id → 값(스냅샷 위치, 없으면 원점). 축 정의가 없으면 null — 호출부가 예전에 하던 조회와 같다.</summary>
    public static Func<string, double?> AxisPositions(IEnumerable<VirtualAxisDefinition> axes, IEnumerable<AxisSnapshot> snapshots) =>
        id => axes.FirstOrDefault(axis => axis.Id == id) is { } axis ? snapshots.FirstOrDefault(item => item.Id == id)?.Position ?? axis.HomePosition : null;

    /// <summary>부품의 월드 X/Y = transform + (리니어 스테이지면 자기 이동) + 부모 사슬의 이동. axisPosition이 null이면 그 스테이지는 이동 0으로 본다.</summary>
    public static (double X, double Y) ResolveWorldPosition(IReadOnlyList<LayoutComponentDefinition> components, Func<string, double?> axisPosition, string componentId)
    {
        var current = Find(components, componentId) ?? throw new ArgumentException($"Layout component '{componentId}' was not found.", nameof(componentId));
        double x = current.Transform.X, y = current.Transform.Y;
        // 순환은 검증기가 막지만, 잘못된 입력에서 무한 루프가 되지 않게 깊이를 제한한다.
        for (int depth = 0; current is not null && depth <= components.Count; depth++)
        {
            if (current.Kind == LayoutComponentKind.LinearStage && current.BehaviorBindingId is { } axisId && axisPosition(axisId) is { } distance)
            {
                var direction = StageDirection(current.Transform.RotationDegrees);
                x += distance * direction.X;
                y += distance * direction.Y;
            }
            current = current.MountedOnComponentId is { } parentId ? Find(components, parentId) : null;
        }
        return (x, y);
    }

    /// <summary>
    /// 카메라 월드 X/Y. 장착 스테이지가 있으면 X = 스테이지 위치(+OffsetX, 스테이지 방향), Y = Geometry.CenterY + 스테이지의 Y 이동.
    /// 장착 스테이지는 MountedOnComponentId의 부모(리니어), 없으면 예전 방식대로 Geometry.AxisId(없으면 NumericalInput.AxisId)에 묶인 리니어 스테이지다.
    /// 스테이지가 없으면 (unmountedX, CenterY).
    /// </summary>
    public static (double X, double Y) ResolveCameraPosition(IReadOnlyList<LayoutComponentDefinition> components, Func<string, double?> axisPosition,
        LayoutComponentDefinition cameraPart, VirtualCameraDefinition camera, double unmountedX)
    {
        double offsetX = camera.Geometry?.OffsetX ?? 0, centerY = camera.Geometry?.CenterY ?? 0;
        LayoutComponentDefinition? stage;
        if (cameraPart.MountedOnComponentId is { } parentId)
            stage = Find(components, parentId) is { Kind: LayoutComponentKind.LinearStage } parent ? parent : null;
        else
        {
            string? axisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
            stage = axisId is not null && axisPosition(axisId) is not null
                ? components.FirstOrDefault(component => component.Kind == LayoutComponentKind.LinearStage && component.BehaviorBindingId == axisId)
                : null;
        }
        if (stage is null) return (unmountedX, centerY);

        var position = ResolveWorldPosition(components, axisPosition, stage.Id);
        var direction = StageDirection(stage.Transform.RotationDegrees);
        return (position.X + offsetX * direction.X, centerY + (position.Y - stage.Transform.Y) + offsetX * direction.Y);
    }

    private static LayoutComponentDefinition? Find(IReadOnlyList<LayoutComponentDefinition> components, string id) =>
        components.FirstOrDefault(component => component.Id == id);
}
