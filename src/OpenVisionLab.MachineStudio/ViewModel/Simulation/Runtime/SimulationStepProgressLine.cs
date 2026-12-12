namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 시뮬레이션 아래 단계 목록 칸의 진행 막대 하나와 글 줄 하나(사용자 결정 2026-12-05: 스텝마다 그리던 상자 26개를 대신한다).
/// 흐름: MainViewModel.SimulationStepProgress가 진행 카드와 같은 원천(BuildSimulationProgress · SimulationProgressStatusText)으로 만든다.
///   글 = 진행 카드 머리 상태 글 + 현재 스텝 이름("6 / 26 · 카메라 이동 완료 대기", "알람 · 6 / 26 · …", "대기 · 26스텝").
///   막대 = 실행 전 0, 끝난 사이클 1, 현재 스텝이 있으면 (현재 번호 / 전체), 없으면 (지나간 스텝 / 전체).
///   Tone = 상태 점 색 종류(Bad 알람 · Warn 정지 · Ok 끝남 · Accent 진행 중 · Neutral 실행 전). 화면은 점과 글을 함께 보인다(규칙 37).
/// 상태: 읽기 전용 값.
/// </summary>
public sealed record SimulationStepProgressLine(string Text, double Value, string Tone)
{
    internal static SimulationStepProgressLine Build(string statusText, IReadOnlyList<MainViewModel.SimulationProgressChip> chips,
        int current, int passed, string stopKind, bool beforeRun, bool completed)
    {
        int total = chips.Count;
        bool hasCurrent = current >= 0 && current < total;
        string text = hasCurrent ? statusText + " · " + chips[current].Name : statusText;
        double value = total == 0 || beforeRun ? 0
            : hasCurrent ? (current + 1) / (double)total
            : completed ? 1
            : passed / (double)total;
        string tone = stopKind switch
        {
            "alarm" => "Bad",
            "stop" => "Warn",
            _ => beforeRun ? "Neutral" : hasCurrent ? "Accent" : completed ? "Ok" : "Neutral",
        };
        return new(text, Math.Clamp(value, 0, 1), tone);
    }
}
