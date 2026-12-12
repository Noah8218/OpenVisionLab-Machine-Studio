using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Extensibility;

// 1-c4 실행 세션 참여 계약(설계: studio-host-window-design-20261209.md §11).
// 속성 칸 기여와 달리 셸과 수명을 같이한다: 셸이 시작할 때 만들고, 레시피를 열 때 · 저장할 때 · 종료할 때 같은 순서로 부른다.

/// <summary>셸과 함께 시작하고 끝나는 모듈 작업(반복 검증처럼 시간이 걸리는 일)을 실행 세션에 넣는다.</summary>
public interface IStudioSessionParticipantContribution
{
    /// <summary>셸마다 한 번, 레시피 화면을 채우기 전에 부른다. 이때 화면 요소를 만들지 않는다(UI 스레드가 아닐 수 있다).</summary>
    IStudioSessionParticipant Create(IStudioHost host, IStudioSessionContext session);
}

/// <summary>
/// 실행 세션 참여자. 셸은 종료할 때 Cancel → ObserveAsync(끝날 때까지 제한 시간 안에서 기다림) → 엔진 종료 → Dispose 순서로 부른다.
/// Cancel은 취소 요청일 뿐이고 끝났다는 뜻이 아니다. CurrentTask가 끝나기 전에는 Dispose를 부르지 않는다.
/// </summary>
public interface IStudioSessionParticipant : IDisposable
{
    /// <summary>작업 중이면 참. 셸은 이 동안 레시피 열기 · 편집 · 실행 · 수동 조작을 막는다. 바뀌면 IStudioSessionContext.NotifyChanged를 부른다.</summary>
    bool IsBusy { get; }

    /// <summary>진행 중이거나 마지막으로 끝난 작업. 없으면 null.</summary>
    Task? CurrentTask { get; }

    Task<StudioSessionParticipantResult> ObserveAsync(TimeSpan timeout);

    void Cancel();

    /// <summary>보내는 중인 엔진 명령 묶음을 무효로 한다(모드 전환 · 초기화 · 레시피 교체 · 종료 요청 때). 이미 받아들여진 명령은 되돌리지 않는다.</summary>
    void InvalidatePendingCommands();

    /// <summary>레시피 화면을 새 레시피로 채울 때.</summary>
    void LoadProject(MachineProjectDocument project);

    /// <summary>레시피를 바꾸기 시작할 때: 이전 레시피의 결과를 버린다.</summary>
    void ResetEvidence();

    /// <summary>레시피를 연 뒤: 레시피 파일 옆에 저장된 결과를 읽는다. 실행은 하지 않는다.</summary>
    void RestoreEvidence();

    /// <summary>레시피를 저장한 뒤: 결과를 그 경로 옆에 저장한다.</summary>
    void PersistForProjectPath(string projectPath);

    /// <summary>축 정의가 바뀌어 이전 결과가 지금 레시피와 맞지 않게 되었을 때. snapshot은 화면에 보이는 마지막 상태다.</summary>
    void NotifyDefinitionChanged(SimulationSnapshot snapshot);

    /// <summary>셸이 엔진 스냅숏을 화면에 반영할 때마다. 바뀐 값만 갱신하고 오래 걸리는 일을 하지 않는다.</summary>
    void ApplySnapshot(SimulationSnapshot snapshot);

    /// <summary>실행 상태 · 모드가 바뀌어 단추와 상태 글을 다시 판정할 때.</summary>
    void Refresh(bool invalidateCommands);

    /// <summary>단추의 CanExecute만 다시 판정할 때.</summary>
    void RefreshCommands();

    void RefreshLocalization();
}

public enum StudioSessionParticipantOutcome
{
    Idle,
    Completed,
    Cancelled,
    Failed,
    TimedOut
}

/// <summary>종료 흐름이 참여자를 기다린 결과. TimedOut이면 셸은 종료를 멈추고 다시 시도할 수 있게 한다.</summary>
public sealed record StudioSessionParticipantResult(StudioSessionParticipantOutcome Outcome, Exception? Exception = null)
{
    public bool IsTimedOut => Outcome == StudioSessionParticipantOutcome.TimedOut;
}

/// <summary>참여자가 셸 실행 세션에서 쓰는 것. 엔진은 직접 주지 않고 명령 보내기만 준다. 셸이 닫힌 뒤의 호출은 화면을 바꾸지 않는다.</summary>
public interface IStudioSessionContext
{
    /// <summary>셸 엔진의 고정 틱 간격. 따로 돌리는 검증도 같은 값을 쓴다.</summary>
    TimeSpan FixedStep { get; }

    /// <summary>종료 요청을 받았거나 셸이 닫혔으면 참.</summary>
    bool IsCloseRequested { get; }

    bool IsApplyingProject { get; }

    /// <summary>레시피가 바뀌었지만 엔진에 아직 적용하지 않았으면 참.</summary>
    bool IsRuntimeDefinitionDirty { get; }

    /// <summary>셸의 일괄 실행이 진행 중이면 참.</summary>
    bool IsBatchRunning { get; }

    bool IsConditionScenarioActive { get; }

    /// <summary>
    /// 편집 중인 레시피를 엔진에 적용하고 실행 모드로 바꾼다. 적용하지 않은 입력이 있으면 먼저 사용자에게 묻는다.
    /// 다른 실행이 있거나, 사용자가 취소했거나, 적용하는 사이 레시피가 바뀌었으면 거짓이고 편집 모드에 남는다.
    /// </summary>
    Task<bool> PrepareRunAsync();

    /// <summary>멈춘 수동 이동을 초기화하고 편집 모드로 돌아갈 수 있는지.</summary>
    bool CanReturnToEditing { get; }

    /// <summary>엔진을 처음 위치로 초기화하고 편집 모드로 돌아간다. 초기화가 거부되면 셸이 상태 줄에 알리고 실행 모드에 남는다.</summary>
    void ReturnToEditing();

    /// <summary>지금 레시피 · 개정 · 엔진 세대 · 실행 모드를 붙잡고, 그 조건이 그대로인지 묻는 함수를 돌려준다. 명령을 기다린 뒤마다 부른다.</summary>
    Func<bool> CaptureRunContext();

    /// <summary>증거 해시에 쓰는 레시피 JSON(저장 형식과 같다).</summary>
    string SerializeProject();

    /// <summary>실행 입력(레시피 JSON과 실행 설정)의 SHA-256. producer는 증거 종류 이름이다.</summary>
    string ComputeRunInput(string producer, string projectJson);

    /// <summary>지금 레시피를 엔진 구성으로 바꾼다. 레시피가 잘못되었으면 InvalidDataException · ArgumentException이 난다.</summary>
    SimulationRuntimeConfiguration BuildRuntime();

    Task DispatchAsync(Action action);

    /// <summary>명령을 상태 줄 · 기록 없이 보낸다(준비 단계의 멈춤).</summary>
    Task<SimulationCommandResult> EnqueueAsync(SimulationCommand command);

    /// <summary>축 명령을 보내고 결과를 상태 줄 · 기록에 남긴다. shouldPresent가 거짓이면 늦게 온 결과를 보이지 않는다.</summary>
    Task<SimulationCommandResult> SendAxisAsync(SimulationCommand command, string actionKey, Func<bool>? shouldPresent = null);

    /// <summary>명령이 받아들여진 뒤 셸의 실행 중 표시를 바로 맞춘다(다음 스냅숏을 기다리지 않는다).</summary>
    void SetRunning(bool isRunning);

    void SetStatus(string text);

    void Log(string category, string message);

    /// <summary>엔진을 다시 구성하지 않아도 되는 레시피 값을 모듈이 바꿨을 때 변경 표시를 한다. 셸이 닫혔으면 거짓.</summary>
    bool MarkProjectChanged();

    /// <summary>장비 배치에서 그 부품(부품 ID 또는 연결된 축 · 장치 ID)을 고르고 장비 배치 화면으로 간다. 셸이 닫혔으면 거짓.</summary>
    bool ShowDevice(string targetId);

    /// <summary>결과 작업면의 검증 기록 탭을 연다.</summary>
    void ShowValidationRecords();

    /// <summary>IsBusy나 결과가 바뀌었을 때. 셸이 막아 둔 단추를 다시 판정한다.</summary>
    void NotifyChanged(bool invalidateCommands);
}
