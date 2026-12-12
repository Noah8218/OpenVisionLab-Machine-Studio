using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>카메라의 이미지 세트 편집 · 이미지 생성 · 영상 비교를 등록한다. 없으면 셸은 그 소스 종류와 화면 칸을 만들지 않는다.</summary>
public interface IStudioImageSetsContribution
{
    IStudioImageSets Create(IStudioImageSetsContext context);
}

/// <summary>카메라 하나를 고른 상태에서 쓰는 이미지 세트 기능. 모든 멤버는 UI 스레드에서 쓴다.</summary>
public interface IStudioImageSets : INotifyPropertyChanged, IDisposable
{
    /// <summary>화면이 이름으로 묶는 이미지 세트 화면 모델.</summary>
    object Editor { get; }

    /// <summary>화면이 이름으로 묶는 생성 입력 화면 모델.</summary>
    object GenerationInput { get; }

    ICommand OpenImportDialogCommand { get; }
    ICommand OpenCreateDialogCommand { get; }

    /// <summary>촬영 고르기 상자가 쓰는 명령(매개변수는 촬영 키). 보이던 생성 그림을 내리고 그 촬영을 보인다.</summary>
    ICommand BrowseCaptureCommand { get; }

    bool HasApprovedHeightSet { get; }
    string VariationSubtitleText { get; }
    int? FixedRunNumber { get; }
    string RunInputSourceName { get; }

    /// <summary>생성 입력으로 쓸 촬영을 고르는 중. 바뀌면 PropertyChanged로 알린다.</summary>
    bool IsChoosingInput { get; }

    void Load(MachineProjectDocument project, string? projectPath, string? cameraId);
    void SelectCamera(string? cameraId);
    void SetProjectPath(string? projectPath);
    void RefreshSourceState();

    /// <summary>촬영 목록 · 고른 카메라가 바뀌었을 때 생성 입력 목록을 다시 읽는다.</summary>
    void RefreshFrames();

    bool UseLatestSet();
    bool UsePerCaptureGeneration();
    bool SelectAppliedApprovedHeightSet();
    bool CanUseFrameAsRunInput(string? cameraId);
    Task<bool> UseFrameAsRunInputAsync(byte[]? pgm, Func<bool>? isSelectionCurrent);
    void RestorePreviousSource();

    /// <summary>[Esc]: 고르거나 읽던 생성 입력을 그만둔다. 그만둘 것이 없으면 null, 있으면 고르는 중이었는지.</summary>
    bool? CancelInput();

    /// <summary>영상 메뉴에 보일 생성 입력 지정 항목. isDifference는 높이 편차 그림을 보이는 중인지.</summary>
    StudioFrameAssignment ReadDisplayedFrame(bool isDifference);

    /// <summary>화면 조각. 부를 때마다 새로 만든다. DataContext는 놓인 자리의 것을 물려받는다.</summary>
    FrameworkElement CreateView(StudioImageSetView view);
}

/// <summary>이미지 세트 모듈이 채우는 셸 자리.</summary>
public enum StudioImageSetView
{
    /// <summary>비전 영상 아래 촬영 목록과 영상 비교. 공개 속성 IsComparisonOpen으로 비교를 펼쳤는지 알린다.</summary>
    Comparison,
    /// <summary>비전 설정의 생성 입력 · 조건.</summary>
    GenerationInput,
    /// <summary>이미지 소스 종류가 이미지 세트일 때의 칸(DataContext는 카메라 화면 모델).</summary>
    Source,
    /// <summary>실행 입력 줄 아래의 장수 부족 안내(DataContext는 카메라 화면 모델).</summary>
    RunInputShortfall,
    /// <summary>실험 화면의 로컬 이미지 세트 목록.</summary>
    Experiment
}

/// <summary>지금 보이는 영상을 생성 입력으로 정할 수 있는지와 정하는 동작. Reason은 정할 수 없는 이유다.</summary>
public sealed record StudioFrameAssignment(string? Label, string? Reason, bool CanAssign, Action Assign);

/// <summary>이미지 세트 기능이 셸에 묻거나 부탁하는 것.</summary>
public interface IStudioImageSetsContext
{
    IStudioCaptureFrames Frames { get; }
    IStudioRoiPreview RoiPreview { get; }

    /// <summary>창을 띄울 때의 소유 창과 배율. 셸 창이 없으면 null.</summary>
    (Window Owner, double Scale)? Shell { get; }

    string DeviceName(MachineProjectDocument project, string deviceId);
    void SourceApplied(CameraImageSourceApplicationResult result);
    void ShowNotice(string text, string? actionText, Action? action);

    /// <summary>가져온 영상 크기에 맞춰 카메라 해상도를 바꾼다. 바꾸면 알림 글, 바꾸지 않으면 null.</summary>
    string? ChangeCameraResolution(string cameraId, int width, int height);

    bool CanEditSource { get; }

    /// <summary>고정 실행 영상을 정할 수 없는 이유의 문구 키. 없으면 null.</summary>
    string? FixedInputBlockReason { get; }

    /// <summary>정의 변경 한 건으로 적용한다(되돌리기 기록). 셸에 기록 경로가 없으면 null.</summary>
    Func<Action, bool>? ApplyDefinitionChange { get; }

    bool IsBuiltInJudgment { get; }

    /// <summary>지금 2D 변동 값들을 이은 문자열. 고정할 때와 비교한다.</summary>
    string VariationSignature { get; }

    /// <summary>적용 전 변동 초안을 레시피에 적용한다. 초안이 없으면 null.</summary>
    bool? ApplyPendingVariationDraft();
}

/// <summary>고른 카메라의 촬영 목록. 값이 바뀌면 PropertyChanged로 알린다.</summary>
public interface IStudioCaptureFrames : INotifyPropertyChanged
{
    IReadOnlyList<CameraFrameOption> Options { get; }
    CameraFrameScope FrameScope { get; }
    CameraFrameOption? DisplayedOriginalOption { get; }
    ICommand SelectFrame { get; }

    /// <summary>원본 화소까지 읽은 기록. 촬영 목록이 바뀌었거나 원본이 기록과 다르면 null.</summary>
    Task<RunCaptureRecord?> ReadGenerationOriginalAsync(CameraFrameOption option, CancellationToken token);

    /// <summary>보관한 PGM을 통째로 올리지 않고 흘려 읽어 project로 바꾼다.</summary>
    Task<T?> ProjectArchivedPgmAsync<T>(CameraFrameOption option, Func<Stream, int, int, CancellationToken, T?> project, CancellationToken token) where T : class;
}

/// <summary>비전 영상 위 판정 영역. 바뀌면 PropertyChanged로 알린다.</summary>
public interface IStudioRoiPreview : INotifyPropertyChanged
{
    /// <summary>끌고 있는 영역, 없으면 저장한 영역(화소). 둘 다 없으면 null.</summary>
    Rect? DisplayedRoi { get; }
}

/// <summary><see cref="StudioImageSetView.GenerationInput"/> 화면.</summary>
public interface IStudioGenerationInputView
{
    /// <summary>[바꾸기]를 눌렀다. 셸이 촬영 목록의 첫 항목으로 초점을 옮긴다.</summary>
    event EventHandler? ChangeRequested;

    bool FocusChange();
}

/// <summary><see cref="StudioImageSetView.Comparison"/> 화면.</summary>
public interface IStudioComparisonView
{
    bool IsComparisonOpen { get; }

    /// <summary>촬영 목록의 첫 항목으로 초점을 옮긴다.</summary>
    void FocusFirstFrame();
}

/// <summary><see cref="StudioImageSetView.Source"/> 화면.</summary>
public interface IStudioImageSetSourceView
{
    void ShowApprovedHeightSettings();
}
