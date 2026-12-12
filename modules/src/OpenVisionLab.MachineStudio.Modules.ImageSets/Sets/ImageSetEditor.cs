using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.ImageSets;

internal sealed class ImageSetEditor : ViewModelBase, IDisposable
{
    private readonly IStudioImageSetsContext _context;
    private MachineProjectDocument _project = new();
    private string? _root;
    private string? _cameraId;
    private ImageSetDefinition? _selectedSet;
    private ImageSetItemDefinition? _selectedItem;
    private ImageSource? _preview;
    private bool _previewFailed;
    private CancellationTokenSource? _import;
    private string? _errorKey;
    private bool _disposed;

    internal event Action? ImportSucceeded;

    internal ImageSetEditor(IStudioImageSetsContext context, Action showImport, Func<string, string?> folder, Func<string, string[]> files)
    {
        _context = context;
        OpenImportDialogCommand = new RelayCommand(_ =>
        {
            if (BlockReason is { } key) Notice(key);
            else
            {
                SetError(null);
                showImport();
            }
        }, _ => !_disposed && !IsBusy);
        ImportFolderCommand = new AsyncRelayCommand(async _ =>
        {
            if (folder(_root!) is { } path) await ImportAsync(path, []);
        }, _ => BlockReason is null, _ => SetError("ImageSets.Local.Failed"));
        ImportFilesCommand = new AsyncRelayCommand(async _ =>
        {
            if (files(_root!) is { Length: > 0 } selection) await ImportAsync(null, selection);
        }, _ => BlockReason is null, _ => SetError("ImageSets.Local.Failed"));
        ApplyCommand = new RelayCommand(_ => Apply(SelectedSet), _ => CanApply);
        ClearCommand = new RelayCommand(_ => Clear(), _ => CanClear);
        SetTruthCommand = new RelayCommand(SetTruth, CanSetTruth);
        OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
    }

    public ICommand OpenImportDialogCommand { get; }
    public ICommand ImportFolderCommand { get; }
    public ICommand ImportFilesCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand SetTruthCommand { get; }
    public ICommand OpenCreateDialogCommand { get; } = new RelayCommand(_ => { }, _ => false);
    public ICommand OpenJobsDialogCommand => OpenCreateDialogCommand;
    public bool HasAppliedApprovedHeight => false;
    public string AppliedApprovedHeightText => string.Empty;
    public bool HasFixedRunRecord => false;

    public bool IsBusy => _import is not null;
    public bool CanChoose => !IsBusy && !_disposed && _context.CanEditSource;
    public string ImportErrorText => _errorKey is null ? string.Empty : OpenVisionLanguageService.T(_errorKey);
    public string ImportDialogBodyText => Format("Camera.ImageSet.ImportDialog.Body", CameraName);
    public string AppliedSetLineText => AppliedSet is { } set
        ? Format("Camera.ImageSet.Applied", CameraName, set.Name, set.Items.Count(item => item.Excluded != true))
        : OpenVisionLanguageService.T("ImageSets.Local.NotApplied");
    public string RunInputSourceName => Camera is not { } camera ? string.Empty
        : camera.ImageSetId is { Length: > 0 } id ? _project.ImageSets?.FirstOrDefault(set => set.Id == id)?.Name ?? string.Empty
        : camera.SingleImageSource is { } file ? Path.GetFileName(file.SourceRelativePath)
        : camera.Generator is null ? OpenVisionLanguageService.T("Camera.SourceKind.Synthetic") : string.Empty;
    public IReadOnlyList<ImageSetDefinition> Sets { get; private set; } = [];

    public ImageSetDefinition? SelectedSet
    {
        get => _selectedSet;
        set
        {
            if (!SetProperty(ref _selectedSet, value)) return;
            OnPropertyChanged(nameof(Items));
            OnPropertyChanged(nameof(HasImages));
            SelectedItem = Items.FirstOrDefault();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public IReadOnlyList<ImageSetItemDefinition> Items => SelectedSet?.Items ?? [];
    public bool HasImages => Items.Count > 0;

    public ImageSetItemDefinition? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!SetProperty(ref _selectedItem, value)) return;
            OnPropertyChanged(nameof(TruthText));
            _ = UpdatePreviewAsync(value);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public ImageSource? Preview { get => _preview; private set => SetProperty(ref _preview, value); }
    public bool PreviewFailed { get => _previewFailed; private set => SetProperty(ref _previewFailed, value); }
    public string TruthText => Format("Camera.ImageSet.Viewer.TruthLine",
        SelectedItem?.Truth ?? OpenVisionLanguageService.T("Camera.ImageSet.Viewer.TruthNone"));

    private VirtualCameraDefinition? Camera => _project.Devices.FirstOrDefault(device =>
        device.Kind == DeviceKind.Camera && device.Id == _cameraId)?.Camera;
    private string CameraName => _cameraId is null ? string.Empty : _context.DeviceName(_project, _cameraId);
    private ImageSetDefinition? AppliedSet => Sets.FirstOrDefault(set => set.Id == Camera?.ImageSetId);
    private string? BlockReason => _disposed || IsBusy ? "Camera.ImageSet.BlockedBusy"
        : Camera is not { } camera ? "Camera.ImageSet.BlockedNoCamera"
        : _root is null ? "Camera.ImageSet.BlockedUnsaved"
        : !SupportsLocalImages(camera) ? "ImageSets.Local.CameraRequired"
        : !_context.CanEditSource ? "ImageSets.Local.Locked" : null;
    private bool CanApply => BlockReason is null && SelectedSet is { } set && Sets.Contains(set) && set != AppliedSet;
    private bool CanClear => BlockReason is null && AppliedSet is not null;

    internal void Load(MachineProjectDocument project, string? path, string? cameraId)
    {
        _project = project;
        _cameraId = cameraId;
        SetProjectPath(path);
    }

    internal void SetProjectPath(string? path)
    {
        string? root = string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path));
        if (_root != root)
        {
            _root = root;
            SelectedSet = null;
        }
        SelectCamera(_cameraId);
    }

    internal void SelectCamera(string? cameraId)
    {
        CancelImport();
        _cameraId = cameraId;
        SetError(null);
        RefreshSets();
    }

    private void RefreshSets()
    {
        Sets = _project.ImageSets?.Where(set => set is { Origin: ImageSetOrigin.Imported, Generation: null }).ToArray() ?? [];
        OnPropertyChanged(nameof(Sets));
        SelectedSet = AppliedSet ?? Sets.LastOrDefault();
        RefreshSourceState();
    }

    internal void RefreshSourceState()
    {
        OnPropertyChanged(nameof(AppliedSetLineText));
        OnPropertyChanged(nameof(RunInputSourceName));
        OnPropertyChanged(nameof(ImportDialogBodyText));
        OnPropertyChanged(nameof(CanChoose));
        OnPropertyChanged(nameof(IsBusy));
        CommandManager.InvalidateRequerySuggested();
    }

    internal bool UseLatestSet()
    {
        if (BlockReason is not null || Sets.LastOrDefault() is not { } latest) return false;
        SelectedSet = latest;
        return latest == AppliedSet || Apply(latest);
    }

    internal void CancelImport() => _import?.Cancel();

    internal async Task ImportAsync(string? folder, IReadOnlyList<string> files)
    {
        if (BlockReason is not null || _root is not { } root || Camera is not { } camera) return;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder ?? Path.GetDirectoryName(files[0])!));
        if (string.IsNullOrWhiteSpace(name)) name = OpenVisionLanguageService.T("ImageSets.Local.Name");
        name = UniqueName(name);
        string id = "set-" + Guid.NewGuid().ToString("N");
        using var cancellation = new CancellationTokenSource();
        _import = cancellation;
        SetError(null);
        RefreshSourceState();
        try
        {
            var result = await Task.Run(() => folder is null
                ? ImageSetImporter.ImportFilesAsync(root, files, id, name, cancellation.Token)
                : ImageSetImporter.ImportFolderAsync(root, folder, id, name, cancellation.Token), cancellation.Token);
            if (result.Set is not { } imported)
            {
                if (!cancellation.IsCancellationRequested) SetError(result.Failure switch
                {
                    ImageSetImportFailure.ManifestInvalid or ImageSetImportFailure.ManifestTooLarge => "ImageSets.Local.ManifestError",
                    ImageSetImportFailure.NoUsableImages => "ImageSets.Local.NoImages",
                    _ => "ImageSets.Local.Failed"
                });
                return;
            }

            var set = ImportedImageSetFiles.ToDefinition(imported);
            if (cancellation.IsCancellationRequested || Camera != camera || !_context.CanEditSource
                || !SupportsLocalImages(camera) || !Apply(set, importing: true))
            {
                await Task.Run(() => ImportedImageSetFiles.Discard(root, imported));
                if (!cancellation.IsCancellationRequested) SetError("ImageSets.Local.Locked");
                return;
            }

            int skipped = result.Notices.Sum(notice => notice.Kind switch
            {
                ImageSetImportNoticeKind.ItemLimitReached => notice.Count,
                ImageSetImportNoticeKind.FileSkipped => 1,
                _ => 0
            });
            string message = AppliedSetLineText;
            if (skipped > 0) message += " " + Format("Camera.ImageSet.Skipped", skipped);
            _context.ShowNotice(message, null, null);
            ImportSucceeded?.Invoke();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            if (!cancellation.IsCancellationRequested) SetError("ImageSets.Local.Failed");
        }
        finally
        {
            _import = null;
            if (!_disposed) RefreshSourceState();
        }
    }

    private bool Apply(ImageSetDefinition? set, bool importing = false)
    {
        if (set is null || Camera is not { } camera || (!importing && !CanApply)) return false;
        if (!Commit(() =>
        {
            if (importing) (_project.ImageSets ??= []).Add(set);
            camera.SingleImageSource = null;
            camera.NumericalInput = null;
            camera.ImageSetId = set.Id;
            camera.ImageSetRunInput = null;
        }, set.Folder)) return false;

        if (importing) RefreshSets();
        return true;
    }

    private void Clear()
    {
        if (!CanClear || Camera is not { } camera) return;
        Commit(() =>
        {
            camera.ImageSetId = null;
            camera.ImageSetRunInput = null;
        }, string.Empty);
    }

    private bool CanSetTruth(object? value) => BlockReason is null && SelectedItem is { } item && Items.Contains(item)
        && Preview is not null && value is (null or "OK" or "NG") && item.Truth != (string?)value;

    private void SetTruth(object? value)
    {
        if (!CanSetTruth(value) || SelectedItem is not { } item) return;
        if (Commit(() => item.Truth = (string?)value, item.File)) OnPropertyChanged(nameof(TruthText));
    }

    private bool Commit(Action change, string detail)
    {
        var record = _context.ApplyDefinitionChange;
        if (record is null) change();
        else if (!record(change)) return false;
        _context.SourceApplied(new(CameraImageSourceApplicationOutcome.Applied, _cameraId, detail, record is not null));
        RefreshSourceState();
        return true;
    }

    private async Task UpdatePreviewAsync(ImageSetItemDefinition? item)
    {
        Preview = null;
        PreviewFailed = false;
        if (item is null || SelectedSet is not { } set || _root is not { } root) return;
        var preview = await Task.Run(() => ImportedImageSetFiles.Preview(root, set.Folder, item.File));
        if (_disposed || _root != root || SelectedItem != item) return;
        Preview = preview;
        PreviewFailed = preview is null;
        CommandManager.InvalidateRequerySuggested();
    }

    private bool SupportsLocalImages(VirtualCameraDefinition camera) =>
        camera.NumericalInput?.InputKind != NumericalCameraInputKind.HeightMap3D
        && camera.Generator is null && camera.ProductSampleViews is null && camera.PixelInspection is null
        && camera.ApprovedHeightDeviationLimitMillimeters is null
        && (string.IsNullOrEmpty(camera.ImageSetId) || AppliedSet is not null);

    private string UniqueName(string name)
    {
        name = name.Length > 80 ? name[..80] : name;
        string candidate = name;
        for (int number = 2; _project.ImageSets?.Any(set => set.Name == candidate) == true; number++)
        {
            string suffix = $" ({number})";
            candidate = name[..Math.Min(name.Length, 80 - suffix.Length)] + suffix;
        }
        return candidate;
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => RaiseAllPropertiesChanged();
    private void SetError(string? key)
    {
        _errorKey = key;
        OnPropertyChanged(nameof(ImportErrorText));
    }

    private void Notice(string key) => _context.ShowNotice(OpenVisionLanguageService.T(key), null, null);
    private static string Format(string key, params object[] values) => string.Format(OpenVisionLanguageService.T(key), values);

    public void Dispose()
    {
        _disposed = true;
        OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
        CancelImport();
        Preview = null;
    }
}
