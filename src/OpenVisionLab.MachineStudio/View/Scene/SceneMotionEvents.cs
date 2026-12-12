using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>일회성 모션 이벤트. IsFlash면 카메라(Key = 카메라 ID) 촬영, 아니면 Key 부품(Workpiece)이 (X, Y) 레이아웃 평면 자리에 새로 놓임.</summary>
internal readonly record struct SceneMotionEvent(bool IsFlash, string Key, double X, double Y);

/// <summary>
/// 역할: 직전 스냅샷과 비교해 촬영 섬광 · 착지 파동 이벤트를 뽑는 순수 함수(2D MachineSceneViewport와 3D MachineScene3DViewport가 같이 쓴다).
/// 규칙: 카메라 AcquisitionOrdinal 증가 = 촬영. Workpiece 부품의 IsWorkpiecePresent가 없음/false에서 true로 바뀌고 WorkpieceInstanceId가 있음 = 제품이 새로 놓임(이송 · 공급 · 유닛 담체 포함).
/// 같은 프로젝트 · 실행 세대에서 TickIndex가 앞으로 갔을 때만 비교해 리셋 · 다른 실행에서 생기는 존재 변화는 이벤트로 보지 않는다. 시계 · 시계 잠금 · 목록 관리는 호출자 몫이다.
/// </summary>
internal static class SceneMotionEvents
{
    private static readonly SceneMotionEvent[] None = [];

    public static IReadOnlyList<SceneMotionEvent> Detect(SimulationSnapshot? previous, SimulationSnapshot? snapshot)
    {
        if (snapshot is null || previous is null) return None;
        if (snapshot.ProjectId != previous.ProjectId || snapshot.RuntimeGeneration != previous.RuntimeGeneration || snapshot.TickIndex <= previous.TickIndex) return None;
        List<SceneMotionEvent>? events = null;
        foreach (var camera in snapshot.Cameras)
        {
            var before = previous.Cameras.FirstOrDefault(item => item.Id == camera.Id);
            if (before is not null && camera.AcquisitionOrdinal > before.AcquisitionOrdinal) (events ??= []).Add(new SceneMotionEvent(true, camera.Id, 0d, 0d));
        }
        foreach (var component in snapshot.LayoutComponents)
        {
            if (component.Kind != LayoutComponentKind.Workpiece || component.IsWorkpiecePresent != true || component.WorkpieceInstanceId is null) continue;
            if (previous.LayoutComponents.FirstOrDefault(item => item.Id == component.Id)?.IsWorkpiecePresent == true) continue;
            (events ??= []).Add(new SceneMotionEvent(false, component.Id, component.X, component.Y));
        }
        return events ?? (IReadOnlyList<SceneMotionEvent>)None;
    }
}
