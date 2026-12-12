using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Extensibility;

// 1-e 따라 하기 계약. 셸은 사용자가 한 일(예제 열기 · 실행 · 저장 · 장치 추가 등)을 알리기만 하고, 과제 순서와 완료 판정은 모듈이 맡는다.
// Begin…이 null이나 빈 토큰을 돌려주면 지금 과제와 관계없는 동작이다. 모든 멤버는 UI 스레드에서 부른다.

/// <summary>따라 하기 과제. 없으면 셸은 메뉴 항목 · 시작 화면 카드 · 안내 패널을 만들지 않는다. 여럿이면 먼저 올라온 것을 쓴다.</summary>
public interface IStudioLessonsContribution
{
    /// <summary>셸마다 한 번 부른다. 이때 화면 요소를 만들지 않는다(UI 스레드가 아닐 수 있다).</summary>
    IStudioLessons Create(IStudioHost host, IStudioLessonContext context);
}

public interface IStudioLessons : INotifyPropertyChanged, IDisposable
{
    /// <summary>안내 패널이 열려 있으면 참. 셸이 가진 과제(<see cref="IStudioLessonContext.ExternalInspection"/>)도 포함한다.</summary>
    bool IsVisible { get; }

    /// <summary>예제를 고르는 과제 중이면 참. 예제 고르기 화면이 안내 패널을 자기 안에 보인다.</summary>
    bool IsChoosingExample { get; }

    /// <summary>실행 단추를 누를 자리로 표시하면 참.</summary>
    bool HighlightsRun { get; }

    /// <summary>저장 단추를 누를 자리로 표시하면 참.</summary>
    bool HighlightsSave { get; }

    /// <summary>장면에서 테두리로 표시할 장치. 없으면 null.</summary>
    string? HighlightedDeviceId { get; }

    /// <summary>레벨 고르기 창을 연다.</summary>
    ICommand OpenCommand { get; }

    /// <summary>안내 패널. 셸 창마다 한 번, 예제 고르기 화면에서 한 번 부른다. 지금 과제를 따라 스스로 바뀐다.</summary>
    FrameworkElement CreatePanel();

    void RefreshLocalization();

    /// <summary>예제 카드로 복사본을 열기 시작했다.</summary>
    IStudioLessonExampleCopy? BeginExampleCopy();

    /// <summary>레시피가 바뀌었다. openedPath는 파일에서 정상으로 연 경우의 경로이고, 새 레시피 · 복구본이면 null이다.</summary>
    void ProjectReplaced(MachineProjectDocument project, string? openedPath);

    /// <summary>실행 요청을 받았다. isPlainOneCycle은 타이밍 기록 · 한 걸음 실행이 아닌 1사이클이다.</summary>
    IStudioLessonRun? BeginRun(bool isPlainOneCycle);

    /// <summary>실행 기록이 목록에 들어왔다.</summary>
    void RunRecorded();

    /// <summary>초기화를 시작했다. 받아들여지면 초기화 전후 상태로 부른다.</summary>
    Action<SimulationSnapshot, SimulationSnapshot>? BeginReset();

    /// <summary>초기화 뒤 새 사이클을 시작하는 과제이면 그 조건, 아니면 null.</summary>
    StudioLessonRestart? Restart { get; }

    /// <summary>저장을 시작했다. 변경 없이 저장이 끝났으면 저장한 경로, 아니면 null로 부른다.</summary>
    Action<string?>? BeginSave();

    /// <summary>장면에서 장치를 골랐다. picked는 누른 부품, selected는 선택된 부품이다.</summary>
    void DevicePicked(LayoutComponentDefinition? picked, LayoutComponentDefinition? selected);

    void LayoutApplied();

    void DeviceAdded(string componentId);

    /// <summary>사용자가 유닛 시퀀스를 자동 생성했다. 값이 있으면 셸이 실행 점검을 하고 오류 수로 부른다.</summary>
    Action<int>? BeginSequenceCheck(string unitId);

    /// <summary>촬영을 시작했다. currentAcquisitionId는 시작 직전의 마지막 촬영이다. 돌려준 토큰을 <see cref="CaptureAccepted"/>에 넘긴다.</summary>
    object? BeginCapture(string? currentAcquisitionId);

    void CaptureAccepted(object? token, string cameraId, string acquisitionId);

    /// <summary>판정(OK · NG)이 있는 현재 촬영이 화면에 보인다.</summary>
    void VerdictShown(string cameraId, string acquisitionId);

    /// <summary>이상 조건 빠른 전환을 시작했다. 끝나면 종류 · 대상 채널 · 고정한 값(정상이면 null)으로 부른다.</summary>
    Action<string, string, bool?>? BeginFaultToggle();

    /// <summary>이상 조건 모두 끄기를 시작했다. 끝나면 아직 남은 보류 입력 수로 부른다.</summary>
    Action<int>? BeginFaultClearAll();

    /// <summary>알람 목록에서 원인 스텝으로 이동하기 시작했다. 이동했으면 레시피 ID와 오류로 부른다.</summary>
    Action<string, SequenceExecutionError>? BeginAlarmNavigation();
}

public interface IStudioLessonExampleCopy
{
    /// <summary>복사본을 이 경로로 연다.</summary>
    void Opening(string path);

    void Complete(bool copied);
}

public interface IStudioLessonRun
{
    /// <summary>실행 확인 창을 지나 시작 방식이 정해졌다. asRequested가 거짓이면 사용자가 확인 창에서 다른 방식을 골랐다.</summary>
    void Confirmed(bool isPlainOneCycle, bool asRequested);

    void Started(string? runId);

    /// <summary>completed는 고장 없이 끝났는지다.</summary>
    void Finished(bool completed);
}

/// <summary>초기화 뒤 새 사이클 시작. IsCurrent가 거짓이 되면 이 요청은 쓰지 않는다.</summary>
public sealed record StudioLessonRestart(string SequenceId, long RuntimeGeneration, string StartText, string MethodText, Func<bool> IsCurrent);

/// <summary>안내 패널이 보이는 과제 하나.</summary>
public interface IStudioLesson : INotifyPropertyChanged
{
    bool IsVisible { get; }
    bool HasTask { get; }
    bool IsCollapsed { get; set; }
    bool ShowTasks { get; }
    string HeaderText { get; }
    string ProgressText { get; }
    string InstructionText { get; }
    string CheckText { get; }
    /// <summary>레벨 고르기 창에 보일 진행 상태.</summary>
    string StatusText { get; }
    IReadOnlyList<string> TaskTexts { get; }
    ICommand EndCommand { get; }
    ICommand SkipCommand { get; }
    ICommand RetryCommand { get; }
    ICommand ShowTasksCommand { get; }
}

/// <summary>따라 하기가 셸에서 쓰는 것.</summary>
public interface IStudioLessonContext
{
    bool IsStartScreenVisible { get; }

    IStudioRecipeGallery? Gallery { get; }

    /// <summary>장비 배치에서 장치를 넣을 유닛. 전체 라인을 보고 있으면 null.</summary>
    string? AuthoringUnitId { get; }

    /// <summary>지금 보는 유닛. 없으면 하나뿐인 유닛, 그것도 아니면 null.</summary>
    string? CurrentUnitId { get; }

    void ShowUnit(string unitId);

    void ShowEquipment(bool openInspector = false);

    void ShowProcess();

    void ShowSimulation();

    /// <summary>실행이 없으면 편집 모드로 바꾼다.</summary>
    void EnterEditing();

    void SelectDevice(string componentId);

    void SelectCamera(string cameraId);

    /// <summary>실행 시뮬레이션 화면에서 장면을 보기만 하는 때면 참.</summary>
    bool IsObservingSimulation { get; }

    string? ActiveRunId { get; }

    SimulationRunTerminal? LastTerminalRun { get; }

    /// <summary>열린 레시피의 실행 기록. 없으면 null.</summary>
    MachineRunRecord? FindRun(string runId);

    /// <summary>시퀀스 화면에서 고른 스텝. 시퀀스 화면이 아니면 null.</summary>
    StudioSequenceLocation? SelectedStep { get; }

    /// <summary>외부 검사 연동 과제. 검사 연동 모듈이 없으면 null.</summary>
    IStudioLesson? ExternalInspection { get; }

    /// <summary>외부 검사 연동 과제를 시작한다. 조건이 안 맞으면 알림을 띄우고 거짓.</summary>
    bool StartExternalInspection();
}

public sealed record StudioSequenceLocation(string? UnitId, string? SequenceId, string? StepId);
