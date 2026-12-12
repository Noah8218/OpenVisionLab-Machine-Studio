using System.Windows;
using OpenVisionLab.Machine.Simulation.Analysis;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>
/// 아래 도크 타이밍 차트 자리를 채우는 모듈 기여(1-b). 셸은 이 기여가 있을 때만 타이밍 탭 · [1사이클 타이밍 기록] ·
/// 실패 카드의 [타이밍 보기] · 관련 설정을 만든다. 여럿이면 먼저 올라온 모듈의 것을 쓴다.
/// Create는 셸(MainViewModel)마다 한 번, UI 스레드에서 부른다. 셸이 닫힐 때 돌려받은 차트를 Dispose한다.
/// </summary>
public interface IStudioTimingChartContribution
{
    IStudioTimingChart Create(IStudioHost host);
}

/// <summary>
/// 셸이 실행 기록을 넘기는 타이밍 차트. 모든 멤버는 UI 스레드에서 부른다.
/// 실행 중 기록은 셸이 정한 간격(250 ms)으로, 실행이 끝나면 마지막 기록을 <see cref="Apply"/>로 넘긴다. 새 실행 · 다른 레시피면 null을 넘겨 비운다.
/// </summary>
public interface IStudioTimingChart : IDisposable
{
    /// <summary>도크 칸에 넣을 화면. 처음 읽을 때 만든다.</summary>
    FrameworkElement View { get; }

    /// <summary>기록이 하나라도 있는지(차트를 그릴 수 있는지).</summary>
    bool HasTrace { get; }

    /// <summary>사용자가 [따라가기]를 켰는지. 켜져 있을 때만 셸이 실행 중 기록을 넘긴다.</summary>
    bool FollowLatest { get; }

    void Apply(SimulationTimingTrace? trace);

    /// <summary>검증 케이스 실행의 기록을 목록에 더한다. key는 케이스 ID, label은 이미 번역한 이름, focusTick은 실패 시점.</summary>
    void AddVerificationRecord(string key, string label, SimulationTimingTrace trace, long? focusTick);

    /// <summary>목록에서 그 기록을 고른다. 없으면 false.</summary>
    bool SelectRecord(string key);

    void ClearVerificationRecords();
}
