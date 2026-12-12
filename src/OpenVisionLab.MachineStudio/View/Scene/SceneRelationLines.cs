using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Scene;

internal enum SceneRelationKind { Mount, TriggerInput, Light, FeedConveyor }

/// <summary>관계선 한 줄. 주체(카메라 · 투입 위치) → 대상(축 · 신호의 장치 · 컨베이어) 방향이고, 둘 다 배치 부품 ID다.</summary>
internal readonly record struct SceneRelationEdge(SceneRelationKind Kind, string SubjectId, string TargetId);

internal readonly record struct SceneRelationCamera(string ComponentId, string? AxisId, bool HardwareTrigger, string? TriggerChannelId, string? LightChannelId);

internal readonly record struct SceneRelationFeed(string ComponentId, string? ConveyorId);

/// <summary>
/// 관계선(spec5:776)의 순수 계산: 선택 장치가 한쪽 끝인 연결 고르기, 끝점, 장착 브래킷 경로, 이름표 겹침 회피.
/// 그리기와 데이터 조회(프로젝트 · 장면 상태)는 MachineSceneViewport가 한다.
/// </summary>
internal static class SceneRelationLines
{
    internal const double LabelStep = 16;
    internal const int MaxLabelShifts = 10;

    /// <summary>
    /// 선택 장치가 주체이거나 대상인 연결만 돌려준다(반대 방향도 주체 → 대상 방향 그대로). 전체 O(카메라 + 투입 위치).
    /// 트리거 입력은 HW일 때만, 신호 · 축 · 컨베이어를 못 찾는 끊긴 참조와 자기 자신으로 가는 선은 뺀다.
    /// </summary>
    internal static IReadOnlyList<SceneRelationEdge> Collect(
        string selectedId,
        IEnumerable<SceneRelationCamera> cameras,
        IEnumerable<SceneRelationFeed> feeds,
        IReadOnlyDictionary<string, string> axisComponentByAxisId,
        IReadOnlyDictionary<string, string> componentByChannelId,
        ISet<string> conveyorIds)
    {
        var edges = new List<SceneRelationEdge>();
        void Add(SceneRelationKind kind, string subject, string? target)
        {
            if (target is null || target == subject || subject != selectedId && target != selectedId) return;
            edges.Add(new SceneRelationEdge(kind, subject, target));
        }
        foreach (var camera in cameras)
        {
            if (camera.AxisId is { Length: > 0 } axisId && axisComponentByAxisId.TryGetValue(axisId, out var axis)) Add(SceneRelationKind.Mount, camera.ComponentId, axis);
            if (camera.HardwareTrigger && camera.TriggerChannelId is { Length: > 0 } trigger && componentByChannelId.TryGetValue(trigger, out var triggerDevice)) Add(SceneRelationKind.TriggerInput, camera.ComponentId, triggerDevice);
            if (camera.LightChannelId is { Length: > 0 } light && componentByChannelId.TryGetValue(light, out var lightDevice)) Add(SceneRelationKind.Light, camera.ComponentId, lightDevice);
        }
        foreach (var feed in feeds)
            if (feed.ConveyorId is { Length: > 0 } conveyor && conveyorIds.Contains(conveyor)) Add(SceneRelationKind.FeedConveyor, feed.ComponentId, conveyor);
        return edges;
    }

    /// <summary>장착 끝점(축 쪽): 축 상자 윗면에서 카메라 X에 가장 가까운 점. X는 축 범위로 자르고 Y는 축 중심, Z는 윗면.</summary>
    internal static (double X, double Y, double Z) MountEndpoint(SceneViewportGeometry axisBox, double cameraX) =>
        (Math.Clamp(cameraX, axisBox.X - axisBox.Width / 2, axisBox.X + axisBox.Width / 2), axisBox.Y, axisBox.BaseElevation + axisBox.VerticalHeight);

    /// <summary>
    /// R1e 장착 줄: 카메라 윗면 → 팔(팔 높이) → 기둥(이송 블록 위) → 이송 블록 윗면 순서의 꺾은선.
    /// 팔 높이는 카메라 윗면 + 7(브래킷 팔 상자 윗면 +4 ~ +10의 가운데). 마지막 점에 화살촉이 온다.
    /// </summary>
    internal static (double X, double Y, double Z)[] MountBracketPath(double cameraX, double cameraY, double cameraTop, double carriageX, double axisY, double carriageTop)
    {
        var armZ = cameraTop + 7;
        return [(cameraX, cameraY, cameraTop), (cameraX, cameraY, armZ), (carriageX, cameraY, armZ), (carriageX, axisY, armZ), (carriageX, axisY, carriageTop)];
    }

    /// <summary>
    /// 이름표 겹침 회피: 앞에서 확정한 이름표와 겹치면 아래로 16 px씩 비킨다(이름표마다 최대 10번). 입력 순서대로 확정하므로 O(n²)이지만
    /// 선택 장치 하나의 연결 수만큼이라 작다.
    /// </summary>
    internal static Rect[] StackLabels(IReadOnlyList<Rect> labels)
    {
        var placed = new Rect[labels.Count];
        for (var index = 0; index < labels.Count; index++)
        {
            var rect = labels[index];
            for (var shift = 0; shift < MaxLabelShifts && Overlaps(rect, placed, index); shift++) rect.Offset(0, LabelStep);
            placed[index] = rect;
        }
        return placed;

        static bool Overlaps(Rect rect, Rect[] others, int count)
        {
            for (var i = 0; i < count; i++) if (rect.IntersectsWith(others[i])) return true;
            return false;
        }
    }
}
