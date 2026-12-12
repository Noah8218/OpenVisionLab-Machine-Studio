using System.ComponentModel;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 통합 설정 창(이 PC 설정)의 값을 다른 화면 코드가 읽는 통로. 쓰기는 설정 창만 한다.
/// 상태: 값이 바뀌면 PropertyChanged를 올린다. 저장 위치는 ui-preferences.json이고, 아직 고르지 않은 값은 아래 기본값이다.
/// 연관 클래스: StudioSettingsViewModel(구현, MainViewModel.Settings로 노출), StudioUiPreferences(저장 필드).
/// </summary>
public interface IStudioSettings : INotifyPropertyChanged
{
    /// <summary>상태 표시줄에 확인 필요 수를 보인다. 기본 true.</summary>
    bool ShowAttention { get; }

    /// <summary>검증이 끝나면 첫 실패 항목의 원인 카드를 자동으로 연다. 기본 true.</summary>
    bool AutoOpenCauseCard { get; }

    /// <summary>실패 항목을 고르면 하단 도크를 타이밍 차트로 바꾼다. 기본 true.</summary>
    bool TimingFollowsFailure { get; }

    /// <summary>장치·스텝을 지울 때 확인 창을 띄운다. 기본 true.</summary>
    bool ConfirmDeleteDeviceStep { get; }

    /// <summary>검증 결과를 지울 때 확인 창을 띄운다. 기본 true.</summary>
    bool ConfirmClearResults { get; }

    /// <summary>실행 중 편집하려 하면 정지 방법을 안내한다. 기본 true.</summary>
    bool ConfirmEditWhileRun { get; }

    /// <summary>작업 모드(작업 영역)마다 마지막 도크 배치를 저장하고 복원한다. 기본 true.</summary>
    bool LayoutPerMode { get; }

    /// <summary>시작 화면 최근 레시피 목록에 보이는 개수(5, 8, 15). 기본 8.</summary>
    int RecentRecipeCount { get; }

    /// <summary>보관할 실행 기록 수(0 = 제한 없음, 10, 20, 50). 기본 0 — 이전 버전처럼 지우지 않는다. 적용은 RunHistoryViewModel이 한다.</summary>
    int RunHistoryKeep { get; }

    /// <summary>"start"(장비 작업 시작 화면) 또는 "last"(마지막 레시피 열기). 기본 "start".</summary>
    string StartScreen { get; }
}
