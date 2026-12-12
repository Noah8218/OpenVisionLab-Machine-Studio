using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Vision.Contracts;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal readonly record struct CameraRoiPixelPoint(double X, double Y);

internal readonly record struct CameraPixelRoi(int X, int Y, int Width, int Height)
{
    internal static CameraPixelRoi? FromDrag(CameraRoiPixelPoint from, CameraRoiPixelPoint to, int width, int height)
    {
        double left = Math.Clamp(Math.Min(from.X, to.X), 0, width), top = Math.Clamp(Math.Min(from.Y, to.Y), 0, height);
        double right = Math.Clamp(Math.Max(from.X, to.X), 0, width), bottom = Math.Clamp(Math.Max(from.Y, to.Y), 0, height);
        var roi = new CameraPixelRoi((int)Math.Floor(left), (int)Math.Floor(top),
            (int)Math.Ceiling(right - left), (int)Math.Ceiling(bottom - top));
        return roi.IsValid(width, height) ? roi : null;
    }

    internal bool IsValid(int frameWidth, int frameHeight) =>
        X >= 0 && Y >= 0 && Width >= 2 && Height >= 2 &&
        (long)X + Width <= frameWidth && (long)Y + Height <= frameHeight;

    internal byte[] Extract(ReadOnlySpan<byte> pixels, int frameWidth, int frameHeight)
    {
        if (!IsValid(frameWidth, frameHeight) || pixels.Length != (long)frameWidth * frameHeight)
            throw new ArgumentException("Invalid ROI or Gray8 buffer.");
        var result = new byte[checked(Width * Height)];
        for (int row = 0; row < Height; row++)
            pixels.Slice((Y + row) * frameWidth + X, Width).CopyTo(result.AsSpan(row * Width, Width));
        return result;
    }
}

internal sealed record CameraRoiInput(CameraCaptureFrameKey Key, string SessionId, long DocumentRevision,
    long RuntimeGeneration, long SelectionRevision, NumericalCameraInput Image, double PitchX, double PitchY);

/// <summary>ROI edits for the displayed frame and preview of the current camera's recipe ROI.</summary>
public sealed class CameraRoiPreviewViewModel : ViewModelBase, IDisposable, OpenVisionLab.MachineStudio.Extensibility.IStudioRoiPreview
{
    private readonly CameraCommissioningViewModel? _camera;
    private readonly Func<CameraRoiInput?> _getInput;
    private readonly Func<double> _getAreaLimit;
    private readonly Action? _showLive;
    private readonly CameraJudgeRuleViewModel? _judgeRule;
    private CameraRoiInput? _input;
    private CameraRoiPixelPoint? _dragStart;
    private CameraImageRoi? _roi;
    private (DeviceDefinition Device, CameraRoiInput? Source, CameraImageRoi? Roi)? _pendingRecipeRoi;
    private Gray8AreaJudgment? _measurement;
    private bool _disposed;
    private bool _badBounds;
    private string _left = "", _top = "", _width = "", _height = "";

    internal CameraRoiPreviewViewModel(CameraCommissioningViewModel camera)
        : this(() => ReadLive(camera), () => camera.JudgeRule.PreviewAreaMm2, () => camera.HeightSimulator.Show2DConditionPreview = true)
    {
        _camera = camera;
        _judgeRule = camera.JudgeRule;
        _judgeRule.ReadRoiDraft = GetDraft;
        camera.Frames.PropertyChanged += OnFrameChanged;
        camera.PropertyChanged += OnCameraChanged;
        _judgeRule.PropertyChanged += OnJudgeChanged;
        _judgeRule.RoiDraftApplied += OnRoiDraftApplied;
        Synchronize();
    }

    internal CameraRoiPreviewViewModel(Func<CameraRoiInput?> getInput, Func<double> getAreaLimit, Action? showLive = null)
    {
        _getInput = getInput;
        _getAreaLimit = getAreaLimit;
        _showLive = showLive;
        ToggleDragCommand = new RelayCommand(ToggleDrag, parameter => CanEdit &&
            (parameter is not ShellNavigationViewModel navigation || navigation.OpenInspectionWorkspaceCommand.CanExecute(null)), false);
        OpenNumericCommand = new RelayCommand(_ => OpenNumeric(), _ => CanEdit, false);
        ApplyNumericCommand = new RelayCommand(_ => ApplyNumeric(), _ => CanEdit && IsNumericOpen, false);
        CancelCommand = new RelayCommand(_ => CancelInteraction(), _ => IsDragMode || IsNumericOpen, false);
        ClearCommand = new RelayCommand(_ => Clear(), _ => CanClear, false);
    }

    public RelayCommand ToggleDragCommand { get; }
    public RelayCommand OpenNumericCommand { get; }
    public RelayCommand ApplyNumericCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ClearCommand { get; }
    public bool CanEdit => _input is not null;
    public bool IsDragMode { get; private set; }
    public bool IsNumericOpen { get; private set; }
    public bool HasRoi => _roi is not null;
    private bool HasCurrentBuiltInDraft =>
        _pendingRecipeRoi is { Source: { } source } pending && source == _getInput()
        && ReferenceEquals(pending.Device, _camera?.SelectedVirtualCamera) && pending.Roi != SavedRoi
        && pending.Device.Camera is { } camera
        && (camera.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) == CameraInspectionProvider.BuiltIn;

    internal bool HasCurrentBuiltInDraftFor(string projectId, long runtimeGeneration) =>
        HasCurrentBuiltInDraft && _pendingRecipeRoi?.Source is { } source
        && source.Key.ProjectId == projectId && source.RuntimeGeneration == runtimeGeneration;
    public bool HasValidationError => _badBounds;
    public string DragButtonText => T(IsDragMode ? "Finish" : "Select");
    public string Left { get => _left; set => SetProperty(ref _left, value); }
    public string Top { get => _top; set => SetProperty(ref _top, value); }
    public string Width { get => _width; set => SetProperty(ref _width, value); }
    public string Height { get => _height; set => SetProperty(ref _height, value); }
    public string ResultText => _roi is null ? string.Empty
        : _measurement is not { Outcome: Gray8AreaJudgmentOutcome.Pass or Gray8AreaJudgmentOutcome.Fail } measured ? NotMeasuredText()
        : string.Format(CultureInfo.CurrentCulture, T("Estimate"),
            OpenVisionLanguageService.T(measured.Outcome == Gray8AreaJudgmentOutcome.Pass ? "Shell.ResultPass" : "Shell.ResultFail"),
            measured.DefectPixels, measured.DefectAreaSquareMillimeters);

    internal CameraPixelRoi? Roi => _roi is { } roi && roi.FrameWidth == SourceWidth && roi.FrameHeight == SourceHeight
        ? new CameraPixelRoi(roi.X, roi.Y, roi.Width, roi.Height) : null;
    internal CameraPixelRoi? DragRoi { get; private set; }
    System.Windows.Rect? OpenVisionLab.MachineStudio.Extensibility.IStudioRoiPreview.DisplayedRoi =>
        (DragRoi ?? Roi) is { } roi ? new(roi.X, roi.Y, roi.Width, roi.Height) : null;
    internal int SourceWidth => _input?.Image.Frame.Width ?? 0;
    internal int SourceHeight => _input?.Image.Frame.Height ?? 0;
    internal Gray8AreaJudgment? Measurement => _measurement;

    private static CameraRoiInput? ReadLive(CameraCommissioningViewModel camera)
    {
        var selection = camera.Frames.InspectionInput;
        var visible = camera.Frames.NumericalInput;
        if (camera.SelectedVirtualCamera is not { Camera.NumericalInput.InputKind: NumericalCameraInputKind.Image2D } device
            || camera.IsHeightDataView || camera.Frames.IsDisplayedArchived
            || selection is not { IsPayloadValidated: true, Capture: { ImageError: null, Pixels.Length: > 0 } }
            || camera.CurrentNumericalInput is not { } live || visible?.Frame != live.Frame
            || live.Frame is not { PixelFormat: "Gray8", Width: >= 2 and <= 4096, Height: >= 2 and <= 4096 } frame
            || device.Id != selection.Key.CameraId || selection.Key.FrameId != frame.FrameId || selection.Key.Hash != frame.ContentSha256)
            return null;

        double x = live.MillimetersPerPixelX, y = live.MillimetersPerPixelY;
        if ((!IsPositive(x) || !IsPositive(y)) && device.Camera is { Geometry: { } geometry, ScanLength: null } &&
            (geometry.ResolutionWidth, geometry.ResolutionHeight) == (frame.Width, frame.Height))
        {
            // The runtime camera compiler uses this geometry for this live numerical frame.
            x = geometry.FieldOfViewWidth / frame.Width;
            y = geometry.FieldOfViewHeight / frame.Height;
        }
        return new CameraRoiInput(selection.Key, selection.SessionId, selection.DocumentRevision, selection.RuntimeGeneration,
            selection.SelectionRevision, live, x, y);
    }

    internal void Synchronize()
    {
        var input = _disposed ? null : _getInput();
        if (_pendingRecipeRoi is { } pending && (_disposed || IsStale(pending.Device, pending.Source, input)))
            _pendingRecipeRoi = null;
        if (input == _input) return;
        _input = input;
        _roi = input is null ? null : SavedRoi;
        Measure();
        CancelInteraction();
    }

    private void ToggleDrag(object? parameter)
    {
        Synchronize();
        if (!CanEdit) return;
        if (IsDragMode) { CancelInteraction(); return; }
        if (parameter is ShellNavigationViewModel navigation)
        {
            if (!navigation.OpenInspectionWorkspaceCommand.CanExecute(null)) return;
            navigation.OpenInspectionWorkspaceCommand.Execute(null);
            if (!navigation.IsInspectionWorkspace) return;
            Synchronize();
            if (!CanEdit) return;
        }
        _showLive?.Invoke();
        IsNumericOpen = false;
        _badBounds = false;
        IsDragMode = true;
        NotifyState();
    }

    internal bool BeginDrag(CameraRoiPixelPoint point)
    {
        Synchronize();
        if (!IsDragMode || !CanEdit) return false;
        _dragStart = point;
        DragRoi = null;
        OnPropertyChanged(nameof(DragRoi));
        return true;
    }

    internal void MoveDrag(CameraRoiPixelPoint point)
    {
        Synchronize();
        if (_dragStart is not { } start) return;
        DragRoi = CameraPixelRoi.FromDrag(start, point, SourceWidth, SourceHeight);
        OnPropertyChanged(nameof(DragRoi));
    }

    internal void EndDrag(CameraRoiPixelPoint point)
    {
        MoveDrag(point);
        var roi = DragRoi;
        CancelInteraction();
        if (roi is { } valid) SetRoi(valid);
    }

    internal void CancelInteraction()
    {
        IsDragMode = false;
        IsNumericOpen = false;
        _badBounds = false;
        _dragStart = null;
        DragRoi = null;
        NotifyState();
    }

    private void OpenNumeric()
    {
        Synchronize();
        if (!CanEdit) return;
        CancelInteraction();
        var current = Roi ?? new CameraPixelRoi(0, 0, SourceWidth, SourceHeight);
        Left = current.X.ToString(CultureInfo.CurrentCulture);
        Top = current.Y.ToString(CultureInfo.CurrentCulture);
        Width = current.Width.ToString(CultureInfo.CurrentCulture);
        Height = current.Height.ToString(CultureInfo.CurrentCulture);
        IsNumericOpen = true;
        NotifyState();
    }

    private void ApplyNumeric()
    {
        Synchronize();
        if (!IsNumericOpen || !CanEdit) return;
        if (!int.TryParse(Left, out int x) || !int.TryParse(Top, out int y) || !int.TryParse(Width, out int w) ||
            !int.TryParse(Height, out int h) || !new CameraPixelRoi(x, y, w, h).IsValid(SourceWidth, SourceHeight))
        {
            _badBounds = true;
            OnPropertyChanged(nameof(HasValidationError));
            return;
        }

        _showLive?.Invoke();
        CancelInteraction();
        SetRoi(new CameraPixelRoi(x, y, w, h));
    }

    private void SetRoi(CameraPixelRoi? roi)
    {
        _roi = roi is { } value
            ? new CameraImageRoi(value.X, value.Y, value.Width, value.Height, SourceWidth, SourceHeight, "Gray8") : null;
        if (_camera?.SelectedVirtualCamera is { } device && _input is { } source)
            _pendingRecipeRoi = (device, source, _roi);
        Measure();
        NotifyState();
    }

    private bool CanClear => CanEdit && _roi is not null
        || _judgeRule?.CanApplyToRecipe == true && SavedRoi is not null && _pendingRecipeRoi is not { Roi: null };

    private void Clear()
    {
        Synchronize();
        if (!CanClear) return;
        if (CanEdit)
        {
            SetRoi(null);
        }
        else if (_camera?.SelectedVirtualCamera is { } device)
        {
            _pendingRecipeRoi = (device, null, null);
            NotifyState();
        }
    }

    private void Measure()
    {
        _measurement = null;
        if (_roi is not { } roi || _input is not { } input) return;
        double area = _getAreaLimit();
        if (!IsPositive(input.PitchX) || !IsPositive(input.PitchY) || !IsPositive(area)) return;
        _measurement = Gray8AreaJudge.Judge(input.Image.CopyBytes(), SourceWidth, SourceHeight, input.PitchX, input.PitchY, area, roi);
    }

    private CameraImageRoi? SavedRoi => _camera?.SelectedVirtualCamera?.Camera?.ImageJudgment?.Roi2D;

    private (bool Changed, CameraImageRoi? Value) GetDraft()
    {
        // Entering design mode resets the runtime frame. A completed draft belongs
        // to the selected recipe camera, and remains usable for explicit apply.
        if (_pendingRecipeRoi is not { } pending || IsStale(pending.Device, pending.Source, _getInput()))
            return (false, null);
        return (pending.Roi != SavedRoi, pending.Roi);
    }

    private bool IsStale(DeviceDefinition device, CameraRoiInput? source, CameraRoiInput? current) =>
        !ReferenceEquals(device, _camera?.SelectedVirtualCamera) ||
        current is not null && (source is null || current.Key != source.Key ||
            current.SessionId != source.SessionId || current.DocumentRevision != source.DocumentRevision ||
            current.RuntimeGeneration != source.RuntimeGeneration);

    private string NotMeasuredText() => _measurement?.Outcome switch
    {
        Gray8AreaJudgmentOutcome.RoiDimensionsMismatch or Gray8AreaJudgmentOutcome.RoiFormatMismatch => T("InputMismatch"),
        _ => T("NotMeasured")
    };

    private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;
    private static string T(string key) => OpenVisionLanguageService.T("Camera.Roi." + key);

    private void NotifyState()
    {
        OnPropertyChanged(string.Empty);
        ToggleDragCommand.RaiseCanExecuteChanged();
        OpenNumericCommand.RaiseCanExecuteChanged();
        ApplyNumericCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
        _judgeRule?.NotifyRoiDraftChanged();
    }

    private void OnFrameChanged(object? sender, PropertyChangedEventArgs e) => Synchronize();
    private void OnCameraChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(CameraCommissioningViewModel.SelectedVirtualCamera)
            or nameof(CameraCommissioningViewModel.CurrentNumericalInput) or nameof(CameraCommissioningViewModel.IsHeightDataView))
            Synchronize();
    }

    private void OnJudgeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CameraJudgeRuleViewModel.CanApplyToRecipe) or nameof(CameraJudgeRuleViewModel.StatusText))
            ClearCommand.RaiseCanExecuteChanged();
        if (_roi is null || !(string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(CameraJudgeRuleViewModel.PreviewAreaMm2))) return;
        Synchronize();
        Measure();
        OnPropertyChanged(nameof(ResultText));
    }

    private void OnRoiDraftApplied()
    {
        _pendingRecipeRoi = null;
        _judgeRule?.NotifyRoiDraftChanged();
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DragButtonText));
        OnPropertyChanged(nameof(ResultText));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_camera is not null)
        {
            _camera.Frames.PropertyChanged -= OnFrameChanged;
            _camera.PropertyChanged -= OnCameraChanged;
        }
        if (_judgeRule is not null)
        {
            _judgeRule.PropertyChanged -= OnJudgeChanged;
            _judgeRule.RoiDraftApplied -= OnRoiDraftApplied;
            _judgeRule.ReadRoiDraft = null;
        }
        Synchronize();
    }
}
