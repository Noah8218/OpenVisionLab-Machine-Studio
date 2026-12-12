namespace OpenVisionLab.Machine.Core.Projects;

/// <summary>
/// 역할: 규칙과 실행 전체 투입 순번만으로 NG 샘플 여부를 결정적으로 계산한다.
/// 흐름: 순번 검사 후 규칙별로 3의 배수 또는 Mulberry32 첫 값(시안 rng)을 비교한다.
/// 상태: 상태가 없는 정적 유틸리티이며 시계 · 전역 상태 · System.Random을 쓰지 않는다.
/// 연관 클래스: NgSampleRule(규칙 종류).
/// </summary>
public static class NgSamplePlan
{
    // 시안 rng(7+순번×131)과 같은 식, 같은 번호면 같은 제품이 NG 샘플. 사용자 설정·저장 값이 아니다.
    public const int ReproNumber = 7;

    /// <param name="rule">NG 샘플 규칙.</param>
    /// <param name="feedOrdinal">실행 전체 투입 순번, 1부터.</param>
    public static bool IsNgSample(NgSampleRule rule, int feedOrdinal)
    {
        if (feedOrdinal < 1) return false;
        return rule switch
        {
            NgSampleRule.Every3 => feedOrdinal % 3 == 0,
            NgSampleRule.Random20 => Random20Sample(feedOrdinal) < 0.2,
            _ => false
        };
    }

    /// <summary>MaterialFlowDefinition.NgCameraId 값: 카메라마다 차례로(spec5 1096 R258b).</summary>
    public const string EachCamera = "@each";

    /// <summary>NG 샘플 제품 한 개가 이 카메라 촬영에서 결함을 보이는지(spec5 1096).</summary>
    /// <param name="setting">저장 값. null · 빈 문자열 = 모든 카메라, "@each" = 카메라마다 차례로, 그 밖은 카메라 id.</param>
    /// <param name="ngOrdinal">NG 샘플 순번, 1부터(투입 순번이 아니다).</param>
    /// <param name="lineCameraIds">그 제품이 거칠 수 있는 촬영 카메라 id(중복 제거). 이송 라인은 유닛 순서대로 각 유닛의 촬영 스텝 순서를 이은 라인 전체 목록이다.
    /// 이 목록에 없는 설정값을 지워진 카메라로 읽으므로, 촬영하는 유닛의 카메라만 넘기면 다른 유닛 카메라 지정이 모든 카메라로 바뀐다.</param>
    /// <param name="cameraId">지금 촬영하는 카메라 id.</param>
    public static bool ShowsDefect(string? setting, int ngOrdinal, IReadOnlyList<string> lineCameraIds, string cameraId)
    {
        if (string.IsNullOrEmpty(setting) || lineCameraIds.Count == 0) return true;
        if (setting == EachCamera) return ngOrdinal < 1 || lineCameraIds[(ngOrdinal - 1) % lineCameraIds.Count] == cameraId;
        // 지워진 카메라 id는 모든 카메라로 읽는다.
        return !lineCameraIds.Contains(setting) || setting == cameraId;
    }

    /// <summary>모든 카메라 NG 갈래를 보려면 필요한 최소 투입 수(NG 샘플 간격 3 × 카메라 수, 100 상한). 정해진 수가 없으면(무작위 · 없음) null. R281 · R5ZW3 · R6B18.</summary>
    public static int? MinFeedForEachCamera(NgSampleRule rule, int cameraCount) =>
        rule == NgSampleRule.Every3 && cameraCount >= 1 ? Math.Min(100, 3 * cameraCount) : null;

    /// <summary>시안 rng(7+순번×131)()의 첫 값(0 이상 1 미만). 시안 Mulberry32를 uint 산술로 그대로 옮겼다.</summary>
    public static double Random20Sample(int feedOrdinal)
    {
        unchecked
        {
            uint a = (uint)(ReproNumber + feedOrdinal * 131);
            a += 0x6D2B79F5u;
            uint t = (a ^ (a >> 15)) * (a | 1u);
            t = (t + (t ^ (t >> 7)) * (t | 61u)) ^ t;
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }
}
