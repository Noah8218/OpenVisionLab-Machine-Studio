using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 이미지 세트 모듈(1-g)과의 창구. 모듈이 없으면 이미지 소스는 합성 · 파일 둘뿐이고 세트 · 생성 · 비교 화면이 없다.
public sealed partial class CameraCommissioningViewModel
{
    private ICommand? _openAppliedApprovedHeightSettingsCommand;

    public IStudioImageSets? ImageSets { get; }

    public bool HasImageSets => ImageSets is not null;
    public bool HasCaptureGeneration => HasImageSets && OpenVisionLab.Machine.Extensibility.MachineModules.Current.GetAll<IStudioCaptureGenerationContribution>().Any();

    internal event Action? AppliedApprovedHeightSettingsRequested;

    public ICommand OpenAppliedApprovedHeightSettingsCommand => _openAppliedApprovedHeightSettingsCommand ??= new RelayCommand(_ =>
    {
        if (ImageSets?.SelectAppliedApprovedHeightSet() == true) AppliedApprovedHeightSettingsRequested?.Invoke();
    });

    /// <summary>화면이 이름으로 묶는 모듈 화면 모델.</summary>
    public object? ImageSetEditor => ImageSets?.Editor;
    public object? GenerationInput => ImageSets?.GenerationInput;

    /// <summary>촬영 고르기 상자가 쓰는 명령. 매개변수는 촬영 키다.</summary>
    public ICommand BrowseCaptureCommand => ImageSets?.BrowseCaptureCommand ?? Frames.SelectFrameCommand;

    /// <summary>실행 입력 팝업마다 별도 안내를 만든다. 안내 내용은 모듈이 적용한 세트에 바인딩한다.</summary>
    public FrameworkElement? RunInputShortfallView => ImageSets?.CreateView(StudioImageSetView.RunInputShortfall);

    /// <summary>MainViewModel이 채운다.</summary>
    internal Func<bool>? BuiltInJudgment { get; set; }

    /// <summary>셸 창이 채운다(모듈 창의 소유 창과 배율).</summary>
    internal Func<(Window Owner, double Scale)>? Shell { get; set; }

    // 모듈이 없을 때도 실행 입력 줄은 지금 소스를 보인다. 전체판 레시피의 이미지 세트는 저장된 세트 이름으로 보인다.
    private string RunInputSourceName => ImageSets is { } sets ? sets.RunInputSourceName
        : SelectedVirtualCamera?.Camera is not { } camera ? string.Empty
        : CameraImageSourceKindResolver.From(camera) switch
        {
            CameraImageSourceKind.FileExample => Path.GetFileName(camera.SingleImageSource!.SourceRelativePath),
            CameraImageSourceKind.ImageSet => _projectAccessor().ImageSets?.FirstOrDefault(set => set.Id == camera.ImageSetId)?.Name ?? string.Empty,
            CameraImageSourceKind.PerCaptureGeneration => OpenVisionLanguageService.T("Camera.SourceKind.PerCapture"),
            _ => OpenVisionLanguageService.T("Camera.SourceKind.Synthetic")
        };

    private void OnImageSetsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IStudioImageSets.VariationSubtitleText):
                OnPropertyChanged(nameof(VariationSubtitleText));
                break;
            case "HasFixedRunInput" or nameof(IStudioImageSets.RunInputSourceName):
                OnPropertyChanged(nameof(RunInputStatusText));
                OnPropertyChanged(nameof(IsUseAsRunInputVisible));
                InvalidateUseAsRunInput();
                break;
            case "IsBusy":
                // 고정 진행 중에는 [실행 입력으로 사용]을 막는다.
                InvalidateUseAsRunInput();
                break;
        }
    }

    private sealed class ImageSetsContext(CameraCommissioningViewModel camera, Action<CameraImageSourceApplicationResult> sourceApplied,
        Action<string, string?, Action?>? showNotice, Func<bool> canEditSource, Func<string?> fixedInputBlockReason) : IStudioImageSetsContext
    {
        public IStudioCaptureFrames Frames => camera.Frames;
        public IStudioRoiPreview RoiPreview => camera.RoiPreview;
        public (Window Owner, double Scale)? Shell => camera.Shell?.Invoke();
        public string DeviceName(MachineProjectDocument project, string deviceId) => ScreenNames.DeviceName(project, deviceId);
        public void SourceApplied(CameraImageSourceApplicationResult result) => sourceApplied(result);
        public void ShowNotice(string text, string? actionText, Action? action) => showNotice?.Invoke(text, actionText, action);
        public string? ChangeCameraResolution(string cameraId, int width, int height) => camera.ApplyImageSetResolution(cameraId, width, height);
        public bool CanEditSource => canEditSource();
        public string? FixedInputBlockReason => fixedInputBlockReason();
        public Func<Action, bool>? ApplyDefinitionChange => camera._applyDefinitionChange;
        public bool IsBuiltInJudgment => camera.BuiltInJudgment?.Invoke() == true;
        public string VariationSignature => camera.VariationSignature();
        public bool? ApplyPendingVariationDraft() => ApplyPendingVariationForRunInput(camera.CaptureEditor, camera.SelectedVirtualCamera?.Camera, showNotice);
    }
}
