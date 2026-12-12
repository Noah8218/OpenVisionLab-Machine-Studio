using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Compilation;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>
/// 역할: 라인스캔 카메라의 시야 아래 컨베이어 문제(없음 · 축 장착 · 속도 0 이하)에 대한 카메라 부품 · 문구 인수 · 고칠 길을 만든다.
/// 흐름: 컴파일러 판정(ResolveScanConveyor) 결과를 받음 → 카메라 부품 찾기 → 컨베이어 위로 옮길 값 계산 → 고칠 길 목록 구성.
/// 상태: 없음(static). 프로젝트를 읽기만 하고, 판정은 컴파일러 함수만 쓴다.
/// 연관 클래스: MachineProjectRuntimeCameraCompiler(판정), RunCheckItemBuilder(점검), RunAlarmItemBuilder(알람), 값 고치기 구현(옮기기 값 적용).
/// </summary>
internal static class ScanConveyorRule
{
    private const double TieTolerance = 1e-6;

    /// <summary>컴파일러가 보는 카메라 부품(활성 레이아웃의 첫 일치 부품). 점검 · 옮기기 값도 이 부품을 쓴다.</summary>
    internal static LayoutComponentDefinition? ScanCameraPart(MachineProjectDocument project, string cameraDeviceId)
    {
        ArgumentNullException.ThrowIfNull(project);
        return ActiveParts(project).FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == cameraDeviceId);
    }

    /// <summary>문구 인수: [카메라 이름], 속도 문제면 [카메라 이름, 컨베이어 이름]. 이름이 비면 장치 · 부품 ID를 인자 하나로 넘기고 Studio가 화면 이름으로 바꾼다(RunCheckItem 인자 규칙).</summary>
    internal static IReadOnlyList<string> Arguments(MachineProjectDocument project, ScanConveyorResolution resolution, LayoutComponentDefinition cameraPart)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(cameraPart);
        string cameraName = string.IsNullOrWhiteSpace(cameraPart.Name) ? cameraPart.BehaviorBindingId ?? cameraPart.Id : cameraPart.Name;
        if (resolution.Problem != ScanConveyorProblem.ConveyorSpeedInvalid) return [cameraName];
        return [cameraName, ActiveParts(project).FirstOrDefault(part => part.Id == resolution.ConveyorComponentId) is { } conveyor ? PartName(conveyor) : resolution.ConveyorComponentId ?? ""];
    }

    /// <summary>앞이 주 단추. 끝의 단계 이동은 호출자가 붙인다.</summary>
    internal static IReadOnlyList<RunCheckFix> Fixes(MachineProjectDocument project, ScanConveyorResolution resolution, LayoutComponentDefinition cameraPart)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(cameraPart);
        var fixes = new List<RunCheckFix>();
        if (resolution.Problem == ScanConveyorProblem.NoConveyorUnderView && MoveOverConveyorFix(project, cameraPart) is { } move) fixes.Add(move);
        // 속도 값은 장치 설정이라 SetValue를 주지 않는다.
        if (resolution.Problem == ScanConveyorProblem.ConveyorSpeedInvalid && resolution.ConveyorComponentId is { } conveyorId) fixes.Add(GoToComponent(conveyorId));
        fixes.Add(GoToComponent(cameraPart.Id));
        return fixes;
    }

    /// <summary>가장 가까운 컨베이어가 하나로 정해질 때만 카메라를 그 위로 옮기는 고칠 길. 아니면 null(값을 지어내지 않음).</summary>
    internal static RunCheckFix? MoveOverConveyorFix(MachineProjectDocument project, LayoutComponentDefinition cameraPart)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(cameraPart);
        if (cameraPart.MountedOnComponentId is not null) return null;
        double cameraX = cameraPart.Transform.X, cameraY = cameraPart.Transform.Y;
        var ranked = ActiveParts(project)
            .Where(part => part.Kind == LayoutComponentKind.Conveyor && part.Transform.RotationDegrees == 0 && !string.IsNullOrEmpty(part.BehaviorBindingId)
                && (cameraPart.UnitId is null || part.UnitId == cameraPart.UnitId))
            .Select(part => (Part: part, Distance: Math.Sqrt(Math.Pow(Outside(cameraX, part.Transform.X, part.Size.Width), 2) + Math.Pow(Outside(cameraY, part.Transform.Y, part.Size.Height), 2))))
            .Where(item => double.IsFinite(item.Distance)).OrderBy(item => item.Distance).Take(2).ToList();
        if (ranked.Count == 0 || ranked.Count > 1 && ranked[1].Distance <= ranked[0].Distance + TieTolerance) return null;

        var conveyor = ranked[0].Part;
        double newX = Math.Clamp(cameraX, conveyor.Transform.X - conveyor.Size.Width / 2, conveyor.Transform.X + conveyor.Size.Width / 2), newY = conveyor.Transform.Y;
        return new RunCheckFix(RunCheckFixKind.SetValue, "MoveCameraOverConveyor", [PartName(conveyor), $"X {Format(cameraX)}, Y {Format(cameraY)}", $"X {Format(newX)}, Y {Format(newY)}"],
            new RunCheckTarget(RunCheckTargetKind.Component, cameraPart.Id, null, "Transform.Position"), $"{Format(newX)};{Format(newY)}");
    }

    // 컴파일러와 같은 활성 레이아웃(ActiveLayoutId, 없으면 첫 레이아웃).
    private static IReadOnlyList<LayoutComponentDefinition> ActiveParts(MachineProjectDocument project) =>
        (project.Layouts.FirstOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault())?.Components ?? [];

    // 사각형(중심 ± 크기/2) 밖으로 벗어난 거리. 안이면 0.
    private static double Outside(double point, double center, double size) => Math.Max(Math.Abs(point - center) - size / 2, 0);

    private static RunCheckFix GoToComponent(string componentId) => new(RunCheckFixKind.GoToTarget, "GoToComponent", [], new RunCheckTarget(RunCheckTargetKind.Component, componentId));

    private static string PartName(LayoutComponentDefinition part) => string.IsNullOrWhiteSpace(part.Name) ? part.Id : part.Name;

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
