using System.ComponentModel;
using System.Reflection;
using System.Windows;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Events;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Extensibility;

// 1-f 검사 연동 계약. 모듈이 없으면 모든 카메라는 내장 판정으로 동작하고, 셸은 연동 메뉴 · 설정 · 요청 화면을 만들지 않는다.

/// <summary>외부 검사 프로그램 연동. 여럿이면 먼저 올라온 것을 쓴다.</summary>
public interface IStudioInspectionLinkContribution
{
    /// <summary>셸마다 한 번 부른다. 이때 화면 요소를 만들지 않는다(UI 스레드가 아닐 수 있다).</summary>
    IStudioInspectionLink Create(IStudioHost host, IStudioInspectionContext context);
}

/// <summary>Checks an explicitly managed LOT before submitting its automatic start.</summary>
public interface IStudioLineStartQualification
{
    public const string ProjectMarker = "lineStartQualification";

    /// <returns>Qualification report path on hold, or null when the start was submitted.</returns>
    Task<string?> StartAsync(string recipePath, string loadedRecipe,
        Func<CancellationToken, Task> submitStart, CancellationToken cancellationToken);
}

[Flags]
public enum StudioInspectionRefresh
{
    /// <summary>응답 조건이 바뀌었다.</summary>
    Conditions = 1,
    /// <summary>마지막 시퀀스 오류 · 판정 방식처럼 상태 글이 읽는 값이 바뀌었다.</summary>
    Status = 2,
    /// <summary>실행 기록 목록이 바뀌었다.</summary>
    RunHistory = 4,
    /// <summary>레시피 · 카메라 원본이 바뀌었다.</summary>
    Source = 8,
    /// <summary>엔진 상태가 바뀌어 명령을 다시 판단한다.</summary>
    Runtime = 16,
    SelectedCamera = 32,
    /// <summary>화면에 보이는 촬영이 바뀌었다.</summary>
    DisplayedCapture = 64
}

public interface IStudioInspectionLink : IDisposable
{
    /// <summary>셸 화면이 이름으로 묶는 화면 모델.</summary>
    INotifyPropertyChanged Screen { get; }

    /// <summary>상태가 바뀌었다. 값이 참이면 마지막 요청도 바뀌었다.</summary>
    event Action<bool>? Changed;

    /// <summary>실행 방식 설정(외부 결과를 기다릴지)이 바뀌었다.</summary>
    event EventHandler? ModeChanged;

    /// <summary>자동 실행이 외부 검사 결과를 기다리도록 설정했으면 참.</summary>
    bool WaitsForResult { get; }

    /// <summary>3D 높이 맵을 외부 검사로 보내도록 설정했으면 참.</summary>
    bool UsesHeightMap { get; }

    bool HasPendingRequest { get; }

    /// <summary>레시피가 외부 검사를 요구할 때 지금 설정으로 시작할 수 있는지.</summary>
    StudioInspectionReadiness CheckReadiness(string sequenceId, string stepId, string cameraId, bool isHeightMap, bool isSupported);

    /// <summary>자동 실행 시작 전에 외부 검사 원본을 엔진에 준비한다. 준비하지 못하면 이유를 기록하고 거짓.</summary>
    Task<bool> PrepareAsync(CancellationToken cancellationToken);

    /// <summary>실행 확인 창 · 저장 이미지 재검사에서 쓰는 검사 요청 명령.</summary>
    bool CanInspectAgain(CameraCaptureSelection? capture);

    void InspectAgain(CameraCaptureSelection? capture);

    void CancelAutomaticRequest();

    void ObserveEvent(SimulationEvent runtimeEvent);

    /// <summary>응답 제한 시간을 넘겨 시퀀스가 멈췄다.</summary>
    void ObserveTimeout(string projectId, string? cameraId);

    /// <summary>지금 기다리는 응답. 없으면 null.</summary>
    StudioResponseWait? CurrentWait { get; }

    VisionChipRequest? LatestRequest(string cameraId);

    /// <summary>가장 최근 실행에서 이 카메라가 보낸 마지막 요청. 시간을 넘긴 요청은 실패로 바꿔 돌려준다.</summary>
    VisionChipRequest? LatestRequestOfRun(string cameraId);

    IReadOnlyList<RunInspectionRecord> CaptureRun(MachineRunRecord record);

    /// <summary>응답을 기다리다 끝난 실행의 기록에 그 대기를 붙인다.</summary>
    MachineRunRecord AttachWaits(MachineRunRecord record, InspectionResponseMode? modeAtStart, SequenceExecutionErrorCode? error);

    void Refresh(StudioInspectionRefresh changes);

    void RefreshLocalization();

    Task<StudioSessionParticipantResult> ObserveAsync(TimeSpan timeout);

    void SetCloseRequested(bool isRequested);

    /// <summary>연동 마법사를 연다. present가 있으면 창을 띄우는 대신 부른다(시험용).</summary>
    void OpenWizard(DependencyObject anchor, Action<Window, Window?>? present = null);

    /// <summary>화면으로 잠시 나간 마법사를 버린다.</summary>
    void CancelSuspendedWizard();

    /// <summary>비전 설정의 연동 묶음. 셸 화면 모델을 DataContext로 물려받는다. 비전 설정 화면마다 한 번 부른다.</summary>
    FrameworkElement CreateConnectionView();

    /// <summary>속성 열의 연동 설정.</summary>
    FrameworkElement CreateSetupView();

    /// <summary>보이는 연동 묶음에서 응답 제한 칸으로 옮겨 강조한다.</summary>
    void FocusResponseLimit();

    StudioInspectionDiagnostics CaptureDiagnostics();

    StudioSettingsFile InspectSettingsFile();

    /// <summary>첫 연동 체험 안내와 따라 하기의 외부 검사 과제.</summary>
    IStudioInspectionTrials Trials { get; }
}

/// <summary>외부 검사 시작 준비 결과. BlockReason이 null이면 시작할 수 있다. 값은 준비와 시작 사이에 설정이 바뀌었는지 비교하는 데도 쓴다.</summary>
public sealed record StudioInspectionReadiness(bool IsFileDrop, string Directory, string? BlockReason);

/// <summary>RequestId는 도움말에만 보인다.</summary>
public readonly record struct StudioResponseWait(string Caption, string Tooltip);

/// <summary>가장 최근 요청 한 건. Tone은 "ok" | "warn" | "bad". DisconnectKind는 "disconnectDuring" | "sendFailed" | null(끊김 아님).</summary>
public sealed record VisionChipRequest(string Id, string StatusText, string Tone, double? ResponseMs, string? ErrorDetail = null, string? CameraId = null, string? RunId = null, string? DisconnectKind = null);

public sealed record CameraCaptureFrameKey(string ProjectId, string ScopeId, string CameraId, string AcquisitionId, string? FrameId, string? Hash);

public sealed record CameraCaptureSelection(CameraCaptureFrameKey Key, RunCaptureRecord Capture, string? ProjectPath,
    string SessionId, long DocumentRevision, long RuntimeGeneration, long SelectionRevision, bool IsReference, bool IsPayloadValidated = false);

/// <summary>지원 묶음에 넣을 연동 상태.</summary>
public sealed record StudioInspectionDiagnostics(string? LatestRunId, bool IsBusy, IReadOnlyList<(string Name, string Message)> Errors,
    IReadOnlyList<StudioInspectionQueueItem> Queue, IReadOnlyList<string> Artifacts, IReadOnlyList<string> SensitivePaths);

public sealed record StudioInspectionQueueItem(string Id, string State, bool IsTimedOut, string Detail);

public enum StudioSettingsFileState { File, Missing, Directory, Unavailable }

public sealed record StudioSettingsFile(string? FullPath, StudioSettingsFileState State, DateTimeOffset ObservedAtUtc, string? ErrorMessage = null);

/// <summary>사용자가 켠 검사 응답 조건.</summary>
public interface IStudioResponseConditions
{
    InspectionResponseMode ResponseMode { get; set; }
    double DelaySeconds { get; }
    /// <summary>응답 지연(초) 글. 범위를 벗어난 값은 보정하고, 숫자가 아니면 앞 값을 유지한다.</summary>
    string DelayText { get; set; }
    bool RejectRequest { get; set; }
    bool NeverConnected { get; set; }
    /// <summary>요청마다 사용자가 응답을 만들지 않고 자동으로 응답하면 참.</summary>
    bool ConsumerAuto { get; }
    event EventHandler? Changed;
}

/// <summary>검사 연동이 셸에서 쓰는 것.</summary>
public interface IStudioInspectionContext
{
    /// <summary>앱 빌드 신원을 확인할 어셈블리.</summary>
    Assembly ApplicationAssembly { get; }

    StudioBuildInfo Build { get; }

    /// <summary>설정 파일 경로. null이면 모듈의 기본 위치.</summary>
    string? SettingsPath { get; }

    IStudioResponseConditions Conditions { get; }

    Task DispatchAsync(Func<Task> action);

    Task<SimulationCommandResult> EnqueueAsync(SimulationCommand command, CancellationToken cancellationToken = default);

    Task AbortSequenceAsync();

    /// <summary>엔진을 닫는 중이거나 셸이 닫혔으면 참.</summary>
    bool IsShutdownRequested { get; }

    string? ActiveRunId { get; }

    /// <summary>진행 중인 실행, 없으면 이 세션의 마지막 실행.</summary>
    string? LatestRunId { get; }

    /// <summary>"#3" 꼴의 화면 실행 번호. 모르면 null.</summary>
    string? RunNumberText(string runId);

    /// <summary>"#번호 스텝 이름". 찾지 못하면 null.</summary>
    string? StepLabel(string stepId);

    /// <summary>촬영 ID의 화면 이름("촬영 3").</summary>
    string CaptureName(string? acquisitionId);

    string? SelectedCameraId { get; set; }

    string SelectedCameraRecipe { get; set; }

    /// <summary>비전 설정에서 고른 카메라 장치.</summary>
    DeviceDefinition? SelectedCamera { get; }

    /// <summary><see cref="SelectedCameraState"/>가 보이는 카메라 장치. 엔진이 준비되기 전에는 null.</summary>
    DeviceDefinition? RuntimeCamera { get; }

    VirtualCameraSnapshot? SelectedCameraState { get; }

    CameraCaptureSelection? DisplayedCapture { get; }

    /// <summary>지난 촬영을 고정해 보고 있으면 참.</summary>
    bool IsCapturePinned { get; }

    /// <summary>고정 이미지 카메라의 원본을 읽어 외부 검사 원본으로 돌려준다.</summary>
    Task<VirtualCameraExternalSource> AcquireSourceAsync(string cameraId, string recipe, CancellationToken cancellationToken);

    /// <summary>고른 카메라가 내장 판정으로 저장되어 있으면 참.</summary>
    bool IsSelectedCameraBuiltIn { get; }

    /// <summary>내장 판정 카메라에 검사 요청을 보내려 했다고 알리고, 외부 판정으로 바꾸는 단추를 준다.</summary>
    void NotifyBuiltInJudgement();

    /// <summary>응답 제한을 넘겨 멈춘 카메라. 없으면 null.</summary>
    string? TimedOutCameraId { get; }

    void OpenCameraSettings(string cameraId);

    void ShowConnectionSettings();

    /// <summary>비전 설정에서 응답 지연이 장비 동작에 주는 영향을 장면으로 보인다.</summary>
    void ShowLatencyExample();

    void SaveProject();

    string RecipeTitle { get; }

    StudioCameraAvailability CameraAvailability { get; }

    /// <summary>장치 라이브러리와 같은 방법으로 2D 카메라를 넣는다. 실제로 들어갔으면 참.</summary>
    bool AddTwoDCamera();

    IStudioTrialContext Trials { get; }

    void Log(string category, string message);
}

public enum StudioCameraAvailability { Present, MissingCanAdd, MissingEditLocked }
