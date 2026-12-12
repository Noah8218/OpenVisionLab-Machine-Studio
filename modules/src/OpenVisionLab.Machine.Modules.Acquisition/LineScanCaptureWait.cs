using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>
/// 컨베이어 이송 라인스캔 카메라가 촬영 스텝에서 제품이 시야 가운데에 올 때까지 기다려야 하는지 판정한다(시안 R5Z0).
/// 가장자리에서 찍으면 스캔 범위 경계에 걸려 판정 불가가 나므로, 켜진 스캔 컨베이어 위 제품이 가운데로 오는 중이면 기다린다. 장면은 바꾸지 않는다.
/// </summary>
public static class LineScanCaptureWait
{
    public static bool ShouldWait(MachineProjectDocument project, SimulationSnapshot snapshot, string cameraId)
    {
        var camera = project.Devices.FirstOrDefault(device => device.Id == cameraId && device.Kind == DeviceKind.Camera)?.Camera;
        if (camera is not { ScanLength: > 0 }) return false;
        if (MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, cameraId) is not { Problem: ScanConveyorProblem.None, ScanAxisId: null, ConveyorComponentId: { } conveyorId })
            return false;
        if (snapshot.LayoutComponents.FirstOrDefault(component => component.Id == conveyorId) is not { ConveyorRunning: true } conveyor) return false;

        var components = project.Layouts.SelectMany(layout => layout.Components).OrderBy(component => component.ZIndex)
            .ThenBy(component => component.Id, StringComparer.Ordinal).ToArray();
        var cameraPart = components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Camera && component.BehaviorBindingId == cameraId);
        if (cameraPart is null) return false;
        double partX = snapshot.LayoutComponents.FirstOrDefault(component => component.Id == cameraPart.Id)?.X ?? cameraPart.Transform.X;
        var (cameraX, cameraY) = LayoutMountResolver.ResolveCameraPosition(components, LayoutMountResolver.AxisPositions(project.Axes, snapshot.Axes), cameraPart, camera, partX);
        double fovWidth = camera.Geometry?.FieldOfViewWidth ?? camera.NumericalInput?.FieldOfView ?? 120;
        double halfFovHeight = (camera.Geometry?.FieldOfViewHeight ?? camera.NumericalInput?.FieldOfViewHeight ?? fovWidth) / 2;

        // 이송 방향: 제품 이동 코드(WorkpieceRuntimeState.Tick)와 같이 컨베이어 로컬 +X = (cos, sin)(회전), 역방향은 부호 반전.
        double radians = conveyor.RotationDegrees * Math.PI / 180d, cos = Math.Cos(radians), sin = Math.Sin(radians);
        double sign = conveyor.ConveyorDirection == ConveyorDirection.Reverse ? -1d : 1d;
        double dx = cos * sign, dy = sin * sign;
        // 컨베이어 끝(이송 방향 앞쪽 가장자리)의 카메라 기준 투영. 제품 가운데는 끝에서 제품 길이 / 2 앞까지만 간다(제품 이동 코드의 clamp).
        double endT = (conveyor.X - cameraX) * dx + (conveyor.Y - cameraY) * dy + conveyor.Width / 2;

        var products = new List<(double X, double Y, double Width)>();
        foreach (var product in snapshot.LayoutComponents.Where(component => component.Kind == LayoutComponentKind.Workpiece
            && component.IsWorkpiecePresent == true && component.WorkpieceInstanceId is not null))
            products.Add((product.X, product.Y, product.Width));
        var authoredGeometry = UnitWorkpieceScenePoseResolver.CreateGeometry(components, snapshot.LayoutComponents);
        var frames = UnitWorkpieceScenePoseResolver.CreateReferenceFrames(project.Stations.SelectMany(station => station.Units), authoredGeometry);
        var sceneGeometry = UnitWorkpieceScenePoseResolver.CreateGeometry(frames.Concat(components), snapshot.LayoutComponents);
        foreach (var (_, piece) in UnitWorkpieceScenePoseResolver.Resolve(sceneGeometry, snapshot.UnitMaterialSlots))
            products.Add((piece.Transform.X, piece.Transform.Y, piece.Size.Width));

        bool approaching = false;
        foreach (var (x, y, width) in products)
        {
            double offsetX = x - conveyor.X, offsetY = y - conveyor.Y;
            // 컨베이어 사각형(회전 반영) 안의 제품만 본다.
            if (Math.Abs(offsetX * cos + offsetY * sin) > conveyor.Width / 2 || Math.Abs(-offsetX * sin + offsetY * cos) > conveyor.Height / 2) continue;
            double fromCameraX = x - cameraX, fromCameraY = y - cameraY;
            if (Math.Abs(-fromCameraX * dy + fromCameraY * dx) > halfFovHeight) continue;
            double t = fromCameraX * dx + fromCameraY * dy;
            // 가운데를 지났어도 시야 안이면 그 제품으로 촬영하고, 시야를 벗어나 이미 지나간 제품은 다음 제품을 기다리는 데 영향을 주지 않는다.
            if (t >= 0)
            {
                if (t <= fovWidth / 2) return false;
                continue;
            }
            // shortcut: 끝 도달 가능 여부는 제품 가운데가 끝에서 제품 길이 / 2 앞까지만 간다는 이동 clamp로 본다. 제품마다 다른 길이 · 컨베이어 사이 인계는 보지 않는다.
            if (endT - width / 2 > 0) approaching = true;
        }
        return approaching;
    }
}
