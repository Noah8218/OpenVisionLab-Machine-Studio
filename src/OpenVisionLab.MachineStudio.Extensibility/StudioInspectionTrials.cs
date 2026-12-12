using System.ComponentModel;
using System.Windows;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.Extensibility;

// 첫 연동 체험 안내와 따라 하기의 외부 검사 과제. 셸은 실행 · 기록 · 초기화를 알리고, 과제 순서와 완료 판정은 모듈이 맡는다.
// Tag를 뺀 모든 멤버는 UI 스레드에서 부른다.

public interface IStudioInspectionTrials
{
    /// <summary>따라 하기의 외부 검사 과제.</summary>
    IStudioLesson Lesson { get; }

    /// <summary>안내 카드의 화면 모델. 셸은 ReopenCommand만 이름으로 묶는다.</summary>
    INotifyPropertyChanged Guide { get; }

    /// <summary>작업면 위 안내 카드. 보일 때와 자리(Grid.Row · 여백)는 카드가 정한다. 셸 창마다 한 번 부른다.</summary>
    FrameworkElement CreateGuideCard();

    /// <summary>시작 화면의 소개 창. 닫으면 null이다. 소유 창은 부른 쪽이 정한다.</summary>
    StudioTrialIntroduction CreateIntroduction();

    /// <summary>과제를 시작한다. 조건이 안 맞으면 알림을 띄우고 거짓.</summary>
    bool StartLesson();

    void EndLesson();

    /// <summary>과제의 실행이 시작 준비 중이거나 진행 중이면 참. 이때 저장된 연동 설정 대신 앱 안에서 응답한다.</summary>
    bool IsRunActive { get; }

    /// <summary>셸 상태가 바뀌어 안내를 다시 판정한다. <see cref="DeferRefresh"/> 안에서 부르면 끝날 때 한 번만 한다.</summary>
    void RequestRefresh();

    void DeferRefresh(Action update);

    void RefreshLocalization();

    /// <summary>실행 기록이 목록에 들어왔다.</summary>
    void RunRecorded();

    void ImageApplied(string cameraId);

    /// <summary>안내에서 시작한 실행. null이면 지금 과제와 맞지 않아 시작하지 않는다.</summary>
    IStudioTrialRun? BeginRun(FirstUseAttemptRecord attempt, bool isPlainOneCycle);

    /// <summary>안내에서 시작한 실행의 기록에 시험 종류를 붙인다. 아무 스레드에서나 부른다.</summary>
    MachineRunRecord Tag(MachineRunRecord record);

    /// <summary>안내에서 시작한 실행의 검사 요청 기록. 바꿀 것이 없으면 기록의 값을 그대로 돌려준다.</summary>
    IReadOnlyList<RunRequestRecord>? ReadRequests(MachineRunRecord record);

    /// <summary>다음 과제를 하려면 앞 실행을 초기화하고 편집으로 돌아가야 할 때의 앞 실행. 아니면 null.</summary>
    StudioTrialEdit? PendingEdit { get; }
}

/// <summary>Task는 과제를 다시 시작할 때마다 바뀐다.</summary>
public sealed record StudioTrialEdit(object Task, string PreviousRunId);

public sealed record StudioTrialIntroduction(Window Window, Func<bool> IsBuiltInChosen);

public interface IStudioTrialRun
{
    /// <summary>따라 하기 과제의 실행이면 그 카메라. 첫 연동 체험 레시피의 실행이면 null.</summary>
    string? LessonCameraId { get; }

    /// <summary>요청한 과제 · 입력이 그대로면 참. 거짓이면 실행을 시작하지 않는다.</summary>
    bool IsCurrent();

    Task<bool> PrepareAsync(CancellationToken cancellationToken);

    void Started(string runId);

    void Finished();
}

/// <summary>첫 연동 체험이 셸에서 쓰는 것.</summary>
public interface IStudioTrialContext
{
    bool IsStartScreenVisible { get; }

    /// <summary>지금 보는 유닛. 없으면 하나뿐인 유닛, 그것도 아니면 null.</summary>
    string? CurrentUnitId { get; }

    /// <summary>레시피를 바꿀 때마다 올라가는 번호.</summary>
    long ProjectRevision { get; }

    bool IsEditLocked { get; }

    /// <summary>실행 중이라 편집할 수 없다고 알린다.</summary>
    void NotifyEditLocked();

    /// <summary>실행 기록. 새 것부터.</summary>
    IReadOnlyList<MachineRunRecord> RunRecords { get; }

    /// <summary>고른 카메라에 쓸 입력이 있으면 참.</summary>
    bool HasCameraInput { get; }

    bool IsInspectionScreen { get; }

    bool IsSimulationScreen { get; }

    void ShowSimulation();

    /// <summary>비전 설정을 연다. openStatus가 참이면 검사 상태 자리까지 연다.</summary>
    void ShowInspection(bool openStatus);

    /// <summary>결과 분석에서 두 실행의 비교를 연다. 실제로 보였으면 참.</summary>
    bool ShowComparison(MachineProjectDocument project, string projectPath, string baselineRunId, string selectedRunId);

    /// <summary>결과 분석에서 실행의 검사 요청을 연다. 실제로 보였으면 참.</summary>
    bool ShowRequests(string runId);

    /// <summary>검사 설정을 되돌리기 한 건으로 바꾼다. 편집할 수 없으면 거짓.</summary>
    bool EditInspection(Action change);

    /// <summary>시뮬레이션 화면으로 옮겨 한 사이클을 시작한다. 시작할 수 없으면 거짓.</summary>
    bool RunOneCycle(FirstUseAttemptRecord attempt);

    bool IsDesignMode { get; }

    bool CanReset { get; }

    void Reset();

    /// <summary>초기화를 마쳐 편집으로 돌아갈 수 있으면 참.</summary>
    bool CanReturnToEditing { get; }

    void ReturnToEditing();

    void ShowProjectState();
}
