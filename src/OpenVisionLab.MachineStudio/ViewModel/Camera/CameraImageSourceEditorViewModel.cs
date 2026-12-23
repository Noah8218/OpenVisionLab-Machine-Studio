using System.IO;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.MachineStudio.View.Dialogs;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class CameraImageSourceEditorViewModel : ViewModelBase, IDisposable
{
    private readonly Action<CameraImageSourceApplicationResult> _sourceApplied;
    private readonly Func<string, string?> _selectSourceFile;
    private readonly Dictionary<string, (string Path, int Width, int Height, string PixelFormat)> _drafts =
        new(StringComparer.Ordinal);
    private MachineProjectDocument _project = new();
    private string? _projectPath;
    private string? _cameraId;
    private string _pathText = string.Empty;
    private int _width = 1;
    private int _height = 1;
    private string _pixelFormatText = string.Empty;
    private string _validationErrorKey = "Camera.SourceFileRequired";
    private string _normalizedPath = string.Empty;
    private bool _needsProjectSave;
    private CameraImageSourceKind? _draftKind;
    private int _disposed;

    public CameraImageSourceEditorViewModel(Action<string, string> sourceApplied)
        : this(AdaptLegacySourceApplied(sourceApplied), CameraImageSourceFileDialogHost.SelectSourceFile)
    {
    }

    internal CameraImageSourceEditorViewModel(Action<CameraImageSourceApplicationResult> sourceApplied)
        : this(sourceApplied, CameraImageSourceFileDialogHost.SelectSourceFile)
    {
    }

    internal CameraImageSourceEditorViewModel(
        Action<CameraImageSourceApplicationResult> sourceApplied,
        Func<string, string?> selectSourceFile)
    {
        _sourceApplied = sourceApplied ?? throw new ArgumentNullException(nameof(sourceApplied));
        _selectSourceFile = selectSourceFile ?? throw new ArgumentNullException(nameof(selectSourceFile));
        BrowseCommand = new RelayCommand(_ => Browse(), _ => CanBrowse);
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanApply);
        RevertCommand = new RelayCommand(_ => Synchronize(), _ => CanRevert);
    }

    internal CameraImageSourceEditorViewModel(
        Action<string, string> sourceApplied,
        Func<string, string?> selectSourceFile)
        : this(AdaptLegacySourceApplied(sourceApplied), selectSourceFile)
    {
    }

    public ICommand BrowseCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand RevertCommand { get; }

    /// <summary>라디오에서 종류를 고르면 알린다. 합성 · 파일은 편집 초안을, 이미지 세트는 가장 새 세트 적용을 연결한 쪽이 처리한다.</summary>
    internal event EventHandler<CameraImageSourceKind>? KindRequested;

    /// <summary>카메라에 적용된 소스 종류(저장 필드에서 도출).</summary>
    public CameraImageSourceKind SourceKind => CameraImageSourceKindResolver.From(Definition?.Camera);

    public bool IsAppliedFileMissing
    {
        get
        {
            if (SourceKind != CameraImageSourceKind.FileExample || _projectPath is null ||
                Definition?.Camera?.SingleImageSource?.SourceRelativePath is not { Length: > 0 } relativePath) return false;
            try
            {
                new ProjectAssetPathResolver(Path.GetDirectoryName(_projectPath)!).ResolveExistingFile(relativePath);
                return false;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }

    /// <summary>라디오 선택. 적용 전에는 고른 초안 종류를, 아니면 적용된 종류를 보인다. 적용 · 카메라 바꿈 · 되돌리기에서 초안이 사라진다.</summary>
    public CameraImageSourceKind SelectedKind
    {
        get => _draftKind ?? SourceKind;
        set
        {
            if (value is CameraImageSourceKind.ImageSet or CameraImageSourceKind.PerCaptureGeneration
                && !OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable) return;
            if (!IsDisposed && value != SelectedKind)
            {
                _draftKind = value == SourceKind ? null : value;
                KindRequested?.Invoke(this, value);
            }

            OnPropertyChanged();
        }
    }

    internal Func<bool> HasApprovedHeightSet { get; set; } = () => false;

    /// <summary>높이맵 카메라는 자체 승인 Float32 세트가 있을 때 이미지 세트 입력을 고를 수 있다.</summary>
    public bool IsImageSetAvailable => OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable
        && (Definition?.Camera?.NumericalInput?.InputKind != NumericalCameraInputKind.HeightMap3D || HasApprovedHeightSet());
    public string ImageSetTagText => OpenVisionLanguageService.T(IsImageSetAvailable ? "Camera.SourceKind.ImageSet.Tag" : "Camera.SourceKind.ImageSet.NotTarget");

    // 접근성 이름에 비활성 사유(꼬리표)를 함께 넣는다.
    public string ReplayAutomationName => Named("Camera.SourceKind.Replay", "Camera.SourceKind.Replay.Tag");
    public string ImageSetAutomationName => Named("Camera.SourceKind.ImageSet", IsImageSetAvailable ? "Camera.SourceKind.ImageSet.Tag" : "Camera.SourceKind.ImageSet.NotTarget");
    public string PerCaptureAutomationName => Named("Camera.SourceKind.PerCapture", "Camera.SourceKind.PerCapture.Tag");
    private static string Named(string nameKey, string tagKey) => OpenVisionLanguageService.T(nameKey) + " · " + OpenVisionLanguageService.T(tagKey);

    /// <summary>적용된 소스가 바뀌었을 수 있는 곳(다른 편집기의 적용)에서 부른다.</summary>
    internal void RefreshSourceKind()
    {
        OnPropertyChanged(nameof(IsAppliedFileMissing));
        _draftKind = null;
        OnPropertyChanged(nameof(SelectedKind));
        OnPropertyChanged(nameof(IsImageSetAvailable));
        OnPropertyChanged(nameof(ImageSetTagText));
        OnPropertyChanged(nameof(ImageSetAutomationName));
    }

    public string PathText
    {
        get => _pathText;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _pathText, value ?? string.Empty))
            {
                RefreshValidation();
            }
        }
    }

    public int Width
    {
        get => _width;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _width, value))
            {
                RefreshValidation();
            }
        }
    }

    public int Height
    {
        get => _height;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _height, value))
            {
                RefreshValidation();
            }
        }
    }

    public string PixelFormatText
    {
        get => _pixelFormatText;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _pixelFormatText, value ?? string.Empty))
            {
                RefreshValidation();
            }
        }
    }

    // 안내 줄: 이 편집기는 2D 단일 이미지 소스 전용이므로 Mono8일 때만 표시한다.
    public bool IsPixelFormatNoteVisible => _pixelFormatText == "Mono8";

    // 화면 → 저장 경로의 유일한 정규화 지점: 목록 밖 값(옛 레시피)은 Mono8로 저장한다.
    internal static string NormalizePixelFormat(string? value) =>
        value is "Mono8" or "RGB8" or "BayerRG8" ? value : "Mono8";

    public bool IsDirty
    {
        get
        {
            if (Definition?.Camera?.SingleImageSource is not { } source)
            {
                return !string.IsNullOrEmpty(_pathText)
                    || _width != 1
                    || _height != 1
                    || !string.IsNullOrEmpty(_pixelFormatText);
            }

            return !string.Equals(source.SourceRelativePath, _pathText, StringComparison.Ordinal)
                || source.Width != _width
                || source.Height != _height
                || !string.Equals(source.PixelFormat, _pixelFormatText, StringComparison.Ordinal);
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_validationErrorKey);
    public bool CanBrowse => !IsDisposed && Definition is not null && !string.IsNullOrWhiteSpace(_projectPath);
    public bool CanApply => !IsDisposed && CanBrowse && IsDirty && !HasError;
    public bool CanRevert => !IsDisposed && Definition is not null && IsDirty;
    public string ValidationText => HasError
        ? OpenVisionLanguageService.T(_validationErrorKey)
        : IsDirty
            ? OpenVisionLanguageService.T("Camera.SourceDraftReady")
            : OpenVisionLanguageService.T(_needsProjectSave
                ? "Camera.SourceAppliedSave"
                : "Camera.SourceConfigured");

    private DeviceDefinition? Definition => _project.Devices.FirstOrDefault(device =>
        device.Kind == DeviceKind.Camera
        && string.Equals(device.Id, _cameraId, StringComparison.Ordinal));

    public void Load(MachineProjectDocument project, string? projectPath, string? cameraId)
    {
        if (IsDisposed)
        {
            return;
        }

        _drafts.Clear();
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _projectPath = string.IsNullOrWhiteSpace(projectPath) ? null : Path.GetFullPath(projectPath);
        _cameraId = cameraId;
        _needsProjectSave = false;
        Synchronize();
    }

    public void SelectCamera(string? cameraId)
    {
        if (IsDisposed)
        {
            return;
        }

        if (string.Equals(_cameraId, cameraId, StringComparison.Ordinal))
        {
            return;
        }

        PreserveCurrentDraft();
        _cameraId = cameraId;
        if (!TryRestoreDraft(cameraId))
        {
            Synchronize();
        }
    }

    public void SetProjectPath(string? projectPath, bool isSaved)
    {
        if (IsDisposed)
        {
            return;
        }

        _projectPath = string.IsNullOrWhiteSpace(projectPath) ? null : Path.GetFullPath(projectPath);
        if (isSaved)
        {
            _needsProjectSave = false;
        }
        OnPropertyChanged(nameof(IsAppliedFileMissing));
        RefreshValidation();
    }

    public void RefreshLocalization()
    {
        if (!IsDisposed)
        {
            OnPropertyChanged(nameof(ValidationText));
        }
    }

    private void Browse()
    {
        if (!CanBrowse || string.IsNullOrWhiteSpace(_projectPath))
        {
            return;
        }

        var projectRoot = Path.GetDirectoryName(_projectPath)!;
        var selectedPath = _selectSourceFile(projectRoot);
        if (selectedPath is null)
        {
            return;
        }

        try
        {
            var relativePath = Path.GetRelativePath(projectRoot, Path.GetFullPath(selectedPath));
            PathText = new ProjectAssetPathResolver(projectRoot)
                .ResolveExistingFile(relativePath)
                .RelativePath;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            _sourceApplied(new(
                CameraImageSourceApplicationOutcome.Rejected,
                null,
                exception.Message));
        }
    }

    internal Func<Action, bool>? ApplyDefinitionChange { get; set; }

    private void Apply()
    {
        RefreshValidation();
        if (!CanApply || Definition is not { Camera: { } camera } definition)
        {
            return;
        }

        var input = new VirtualSingleImageSourceDefinition
        {
            SourceRelativePath = _normalizedPath,
            Width = _width,
            Height = _height,
            PixelFormat = NormalizePixelFormat(_pixelFormatText)
        };
        if (ApplyDefinitionChange is { } apply)
        {
            if (!apply(() => camera.SingleImageSource = input)) return;
        }
        else camera.SingleImageSource = input;
        _drafts.Remove(definition.Id);
        _pixelFormatText = input.PixelFormat;
        OnPropertyChanged(nameof(PixelFormatText));
        _pathText = _normalizedPath;
        _needsProjectSave = true;
        RefreshValidation();
        _sourceApplied(new(
            CameraImageSourceApplicationOutcome.Applied,
            definition.Id,
            _normalizedPath, DefinitionChangeRecorded: ApplyDefinitionChange is not null));
    }

    internal void RefreshAppliedSource()
    {
        if (IsDirty) Synchronize();
        else RefreshSourceKind();
    }

    private void Synchronize()
    {
        if (IsDisposed)
        {
            return;
        }

        if (_cameraId is not null)
        {
            _drafts.Remove(_cameraId);
        }

        var source = Definition?.Camera?.SingleImageSource;
        _pathText = source?.SourceRelativePath ?? string.Empty;
        _width = source?.Width ?? 1;
        _height = source?.Height ?? 1;
        _pixelFormatText = source?.PixelFormat ?? string.Empty;
        OnPropertyChanged(nameof(PathText));
        OnPropertyChanged(nameof(Width));
        OnPropertyChanged(nameof(Height));
        OnPropertyChanged(nameof(PixelFormatText));
        RefreshSourceKind();
        RefreshValidation();
    }

    internal bool HasDraftFor(string cameraId) =>
        cameraId == _cameraId ? IsDirty : _drafts.ContainsKey(cameraId);

    private void PreserveCurrentDraft()
    {
        if (_cameraId is null)
        {
            return;
        }

        if (!IsDirty)
        {
            _drafts.Remove(_cameraId);
            return;
        }

        _drafts[_cameraId] = (_pathText, _width, _height, _pixelFormatText);
    }

    private bool TryRestoreDraft(string? cameraId)
    {
        if (cameraId is null || !_drafts.TryGetValue(cameraId, out var draft))
        {
            return false;
        }

        _pathText = draft.Path;
        _width = draft.Width;
        _height = draft.Height;
        _pixelFormatText = draft.PixelFormat;
        OnPropertyChanged(nameof(PathText));
        OnPropertyChanged(nameof(Width));
        OnPropertyChanged(nameof(Height));
        OnPropertyChanged(nameof(PixelFormatText));
        RefreshValidation();
        return true;
    }

    private void RefreshValidation()
    {
        if (IsDisposed)
        {
            return;
        }

        if (TryValidate(out var errorKey, out var normalizedPath))
        {
            _validationErrorKey = string.Empty;
            _normalizedPath = normalizedPath;
        }
        else
        {
            _validationErrorKey = errorKey;
            _normalizedPath = string.Empty;
        }

        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsPixelFormatNoteVisible));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanBrowse));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRevert));
        OnPropertyChanged(nameof(ValidationText));
    }

    private bool TryValidate(out string errorKey, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (Definition is null)
        {
            errorKey = "Camera.NoCameraHint";
            return false;
        }
        if (string.IsNullOrWhiteSpace(_projectPath))
        {
            errorKey = "Camera.SaveProjectBeforeSource";
            return false;
        }
        if (string.IsNullOrWhiteSpace(_pathText))
        {
            errorKey = "Camera.SourceFileRequired";
            return false;
        }
        if (_width <= 0 || _height <= 0)
        {
            errorKey = "Camera.SourceDimensionsInvalid";
            return false;
        }
        if (string.IsNullOrWhiteSpace(_pixelFormatText)
            || !string.Equals(_pixelFormatText, _pixelFormatText.Trim(), StringComparison.Ordinal))
        {
            errorKey = "Camera.SourcePixelFormatInvalid";
            return false;
        }

        try
        {
            var asset = new ProjectAssetPathResolver(Path.GetDirectoryName(_projectPath)!)
                .ResolveExistingFile(_pathText, out var length);
            if (length == 0)
            {
                errorKey = "Camera.SourceFileEmpty";
                return false;
            }
            normalizedPath = asset.RelativePath;
            errorKey = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            errorKey = "Camera.SourceFileInvalid";
            return false;
        }
    }

    private static Action<CameraImageSourceApplicationResult> AdaptLegacySourceApplied(
        Action<string, string> sourceApplied)
    {
        ArgumentNullException.ThrowIfNull(sourceApplied);
        return result => sourceApplied(result.CameraId ?? string.Empty, result.Detail);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _drafts.Clear();
        (BrowseCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ApplyCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RevertCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
}
