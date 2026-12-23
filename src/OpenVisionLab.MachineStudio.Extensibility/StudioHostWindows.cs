using System.Windows;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Extensibility;

// 1-c 셸 창구(설계: studio-host-window-design-20261209.md). 모든 멤버는 UI 스레드에서 부르고 이벤트도 UI 스레드에서 올린다.

/// <summary>지금 고른 것. 여러 개를 고른 경우와 모듈이 고르기를 바꾸는 일은 아직 다루지 않는다.</summary>
public interface IStudioSelection
{
    /// <summary>장면 · 목록에서 고른 부품. 없으면 null.</summary>
    LayoutComponentDefinition? Component { get; }

    /// <summary>셸이 지금 보고 있는 축(고른 축 스테이지의 축 등). 없으면 null.</summary>
    VirtualAxisDefinition? Axis { get; }

    /// <summary>고른 부품이 직선 · 회전 스테이지인지.</summary>
    bool IsAxisStage { get; }

    event EventHandler? Changed;
}

/// <summary>실행 상태. 셸이 화면 투영을 갱신할 때 한 번 Changed를 올린다(엔진 틱마다 올리지 않는다).</summary>
public interface IStudioRunState
{
    /// <summary>엔진의 마지막 스냅숏(축 위치 · 상태 · 신호). 엔진이 아직 없으면 null.</summary>
    SimulationSnapshot? Snapshot { get; }

    /// <summary>화면 표시용 스냅숏: 시험 재생 중이면 재생 스냅숏, 아니면 장면의 최신 스냅숏(없으면 엔진의 것). 상태 글에 쓴다.</summary>
    SimulationSnapshot? DisplaySnapshot { get; }

    /// <summary>Selection.Axis의 마지막 상태(위치 · 속도 · 알람). 없으면 null.</summary>
    OpenVisionLab.Machine.Simulation.Axis.AxisSnapshot? CurrentAxis { get; }

    /// <summary>실행 모드(편집 모드가 아님).</summary>
    bool IsRunMode { get; }

    bool IsRunning { get; }

    /// <summary>레시피 적용 중 · 검증 실행 중 · 정의 미적용 중 하나라도 참이면 참. 이때 수동 명령을 막는다.</summary>
    bool IsBusy { get; }

    SimulationControlOwner ControlOwner { get; }

    bool IsAutomaticRunActive { get; }

    bool IsSequenceRunning { get; }

    event EventHandler? Changed;
}

/// <summary>엔진 명령. 모듈은 엔진을 직접 잡지 않고 셸의 보내기(상태 줄 · 로그 · 예외 처리 포함)를 거친다.</summary>
public interface IStudioCommands
{
    /// <summary>actionKey는 상태 줄에 보일 동작 이름의 문구 키. target은 상태 줄 · 기록에 쓰는 분류(축 · 센서 · 실린더 · 컨베이어 · 장비)다.</summary>
    Task<SimulationCommandResult> SendAsync(SimulationCommand command, string actionKey, StudioCommandTarget target = StudioCommandTarget.Axis);

    /// <summary>
    /// 수동 조작 탭의 장치 명령(센서 강제 · 실린더 · 컨베이어)을 받을 수 있는지. 셸의 수동 조작 흐름이 준비되어 있고
    /// 수동 조작을 시작하는 중이 아니며 세션 종료 요청이 없을 때 참이다. 장치별 조건(제어 주체가 수동인지 등)은 모듈이 더한다.
    /// </summary>
    bool CanSendDeviceCommand { get; }

    /// <summary>
    /// 속성 칸의 수동 단추를 누를 수 있는 상태인지. 셸 공통 조건(수동 조작 준비 · 다른 수동 단추 진행 중 아님 · 하나만 고름 · 장비 배치 화면 ·
    /// 적용 · 검증 중 아님 · 자동 실행과 시퀀스 실행 중 아님)만 본다. 단추 종류별 조건(값이 맞는지 등)은 모듈이 더한다.
    /// </summary>
    bool CanRunManualAction { get; }

    /// <summary>
    /// 수동 단추 하나를 실행한다. 셸이 진행 중 표시를 켜고, 수동 조작을 준비하고(필요하면 사용자 확인),
    /// 레시피와 고른 부품이 그대로일 때만 action을 부른다. 끝나면 진행 중 표시를 끈다.
    /// </summary>
    Task RunManualActionAsync(Func<Task> action);

    /// <summary>
    /// 수동 조작을 잠시 멈춘다(엔진 정지). 티칭처럼 레시피를 바꾸기 전에 RunManualActionAsync 안에서 부른다.
    /// 멈춤이 받아들여지지 않으면 아무 일도 하지 않는다.
    /// </summary>
    Task PauseManualControlAsync();

    /// <summary>멈춘 축의 현재 위치를 지정된 티칭 행의 값 초안에 넣을 수 있는지 확인한다.</summary>
    bool CanStageManualAxisTeaching(VirtualAxisDefinition axis, string name) => false;

    /// <summary>수동 조작을 끝내고 기존 위치 티칭 표에 정지 위치의 초안을 연다.</summary>
    Task StageManualAxisTeachingAsync(VirtualAxisDefinition axis, string name, Func<bool> isSelectionCurrent) => Task.CompletedTask;

    /// <summary>모듈 명령에서 난 예외를 셸의 오류 표시로 넘긴다.</summary>
    void ReportException(Exception exception);
}

/// <summary>명령의 상태 줄 · 기록 분류.</summary>
public enum StudioCommandTarget
{
    Axis,
    Sensor,
    Cylinder,
    Conveyor,
    Equipment,
}

/// <summary>레시피 편집과 되돌리기. 모듈은 지금 레시피를 Edit 밖에서 바꾸지 않는다.</summary>
public interface IStudioEditing
{
    /// <summary>실행 중 · 적용 중 등으로 편집을 막는 동안 false.</summary>
    bool CanEdit { get; }

    /// <summary>현재 축에서 고른 위치와 목표를 기준값 확인 후 되돌리기 한 건으로 반영한다.</summary>
    bool TryApplyTeachingBatch(TeachingBatchSelection selection) => false;

    bool TryConnectTeachingMove(OpenVisionLab.Machine.Sequence.Authoring.TeachingMoveConnection move, bool wait) => false;
    bool TryOpenTeachingMove(string componentId, string sequenceId, string stepId) => false;

    /// <summary>
    /// 셸이 변경 전 상태를 담고 → change를 지금 레시피에 적용하고 → 참이면 되돌리기 한 건으로 기록하고 변경 표시 · 화면 갱신까지 한다.
    /// change가 거짓이면(바꾼 것 없음) 기록하지 않는다. 편집을 막는 동안에는 change를 부르지 않고 false를 돌려준다.
    /// </summary>
    /// editName은 되돌리기 메뉴에 보일 이미 번역한 편집 이름이다.
    bool Edit(string editName, Func<MachineProjectDocument, bool> change);

    /// <summary>
    /// 수동 조작 중(실행 모드)에 기계에서 읽은 값을 레시피에 적는다(예: [현재값 티칭]). 실행 모드에서는 되돌리기 기록을 받지 않으므로
    /// 이 변경은 되돌리기 기록이 없다. change가 참이면 변경 표시를 하고 고른 장치의 설정 초안을 새 값으로 다시 읽는다.
    /// 세션 종료 중이면 change를 부르지 않고 false를 돌려준다.
    /// </summary>
    bool RecordFromMachine(Func<MachineProjectDocument, bool> change);
}

/// <summary>오른쪽 속성 영역에 끼우는 모듈 칸. 셸은 자리의 기여가 없으면 칸도 머리 글도 만들지 않는다.</summary>
public interface IStudioInspectorSectionContribution
{
    /// <summary>모듈 ID로 시작하는 고유 값.</summary>
    string Id { get; }

    /// <summary><see cref="StudioInspectorPlacements"/>의 값. 모르는 자리면 셸은 쓰지 않는다.</summary>
    string PlacementId { get; }

    /// <summary>같은 자리 안 순서(작은 것 먼저).</summary>
    int Order { get; }

    /// <summary>자리마다 한 번 UI 스레드에서 부른다. 보일지 말지는 화면이 고른 것 · 실행 상태를 보고 스스로 정한다.</summary>
    FrameworkElement CreateView(IStudioHost host);
}

/// <summary>셸이 읽는 속성 칸 자리 ID.</summary>
public static class StudioInspectorPlacements
{
    /// <summary>축 스테이지 설정의 위치 티칭 머리: 현재 위치 · 원점 · 목표 위치 이동 · 조그.</summary>
    public const string AxisMotion = "inspector.axis.motion";

    /// <summary>수동 조작 탭의 축 시운전 칸(속도 · 원점 · 이동 · 상태).</summary>
    public const string ManualAxis = "inspector.manual.axis";

    /// <summary>장비 배치 단일 부품 확인(수동 조작 패널)의 축 부분: 현재 위치 · 목표 · 조그 입력과 원점 · 목표 이동 · 조그 단추.</summary>
    public const string SinglePartAxis = "inspector.single-part.axis";

    /// <summary>수동 조작 탭의 센서 · 실린더 · 컨베이어 칸(축 칸 아래).</summary>
    public const string ManualDevices = "inspector.manual.devices";

    /// <summary>단일 부품 확인 패널의 실린더 · 컨베이어 · 센서 · 출력 · 투입 위치 부분(축 부분 아래, 카메라 부분 위).</summary>
    public const string SinglePartDevices = "inspector.single-part.devices";

    /// <summary>장비 배치에서 아무것도 고르지 않았을 때의 "전체 장비" 속성. 편집 중과 실행 중 모두 보인다.</summary>
    public const string EquipmentOverview = "inspector.equipment.overview";

    /// <summary>결과 작업면의 검증 기록 탭. 자리에 하나만 쓴다. 기여가 없으면 탭이 보이지 않는다.</summary>
    public const string ValidationRecords = "results.validation-records";
}

/// <summary>
/// 속성 칸 검색(칸 이름 찾기)이 찾는 칸 이름 글자 표지. 셸 화면과 모듈 화면이 같은 표지를 단다.
/// 켜고 끄는 칸(CheckBox)은 표지 없이도 찾는다.
/// </summary>
public static class StudioFieldLabel
{
    public static readonly DependencyProperty IsNameProperty = DependencyProperty.RegisterAttached(
        "IsName", typeof(bool), typeof(StudioFieldLabel), new FrameworkPropertyMetadata(false));

    public static bool GetIsName(DependencyObject element) => (bool)element.GetValue(IsNameProperty);
    public static void SetIsName(DependencyObject element, bool value) => element.SetValue(IsNameProperty, value);
}

/// <summary>
/// 장치 편집기의 설정 칸 초안 하나. 모듈이 Value를 바꾸면 미적용 표시 · [되돌리기] · [변경 적용]이 셸의 기존 초안 경로를 탄다.
/// 셸이 칸을 새로 만들면(되돌리기 · 적용 뒤) 새 칸으로 다시 연결한다.
/// </summary>
public interface IStudioTextDraft : System.ComponentModel.INotifyPropertyChanged
{
    string Value { get; set; }
}

/// <summary>위치 티칭 표를 만들 대상: 고른 축 스테이지 부품과 그 축. CanEdit이 거짓이면 표는 행을 바꾸지 않는다.</summary>
public sealed record StudioAxisTeachingTarget(MachineProjectDocument Project, VirtualAxisDefinition Axis, string ComponentId, Func<bool> CanEdit);

/// <summary>
/// 축 스테이지 설정의 위치 티칭 표. 셸은 기여가 없으면 표를 만들지 않고 "teach" 설정 칸도 만들지 않는다(저장된 위치는 그대로 둔다).
/// </summary>
public interface IStudioAxisTeachingContribution
{
    /// <summary>축 스테이지 부품을 고를 때마다 UI 스레드에서 부른다. 이 대상에 표가 없으면 null.</summary>
    IStudioAxisTeachingEditor? Create(IStudioHost host, StudioAxisTeachingTarget target);
}

/// <summary>선택한 축의 이동 전 목표 위치를 조회하고 조정한다.</summary>
public interface IStudioAxisTargetPreview : System.ComponentModel.INotifyPropertyChanged
{
    string AxisId { get; }
    string AxisTargetPositionText { get; }
    double? TargetFraction { get; }

    /// <summary>정지한 축의 유효한 목표값을 입력 칸에 반영한다.</summary>
    bool TrySetTargetText(string text);

    /// <summary>정지한 축의 목표값을 지정한 양만큼 조정하되 소프트 리밋에서 멈춘다.</summary>
    bool TryNudgeTarget(double delta);
}

public sealed record StudioTeachingMovePreview(string AxisId, double Before, double After);

/// <summary>
/// 위치 티칭 표 하나. 표는 "teach" 칸 값("이름=값; 이름=값")을 행으로 펼쳐 보이고, 행을 고치면 같은 칸 값을 다시 쓴다.
/// IsRangeMode가 바뀌면 PropertyChanged를 올린다(셸은 이때 범위 · 속도 칸을 보이거나 숨긴다).
/// </summary>
public interface IStudioAxisTeachingEditor : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>참이면 셸은 위치 표 대신 범위 · 속도(소프트 리밋 · 원점 · 속도) 칸을 보인다.</summary>
    bool IsRangeMode { get; }

    /// <summary>머리의 표 도구 줄(검색 · 연속 입력 · + 위치 · 범위·속도). 처음 읽을 때 UI 스레드에서 만든다.</summary>
    FrameworkElement ToolbarView { get; }

    /// <summary>표 본문(행 · 안내 · 쪽 넘김 · 범위 보기 안내). 처음 읽을 때 UI 스레드에서 만든다.</summary>
    FrameworkElement BodyView { get; }

    IStudioAxisTargetPreview? TargetPreview => null;

    /// <summary>검토에서 선택한 이동의 전후 좌표. 실제 축 위치와 수동 이동 목표는 변경하지 않는다.</summary>
    StudioTeachingMovePreview? MovePreview => null;

    void Attach(IStudioTextDraft draft);

    /// <summary>정지한 축에서 읽은 값을 기존 위치 행의 초안에만 기록한다. 지원하지 않는 모듈은 거부한다.</summary>
    bool TryStageRecordedPosition(string name, double position) => false;

    bool TrySelectPosition(string name) => false;

    void ReviewStep(SequenceDefinition sequence, string stepId, Func<bool> isCurrent) { }

    TeachingStepTarget? PendingStepTarget => null;
    TeachingCaptureOffsetChange? PendingCaptureOffset => null;
    IReadOnlyList<(TeachingStepTarget Target, string? NewName)> PendingLinks => [];

    bool IsBatchReview => false;
    bool CanApplySelection => true;
    bool TryApplyBatch() => false;

    void Detach();

    /// <summary>
    /// [변경 적용] 직전 검사. 이름 1~60자 · 중복 불가 · 숫자 · min~max 안. 첫 오류 행을 표에 표시하고 거짓을 돌려준다.
    /// 참이면 positions가 저장 순서대로의 위치다.
    /// </summary>
    bool Validate(double min, double max, out IReadOnlyDictionary<string, double> positions, out string error);

    /// <summary>편집 가능 여부(실행 시작 · 끝 등)가 바뀌었을 때 단추 상태를 다시 읽는다.</summary>
    void RefreshEditability();
}
