using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Camera-scoped local pose/text recipe draft. Applying never marks, captures or moves a product.</summary>
public sealed class CameraPixelInspectionEditorViewModel : ViewModelBase
{
    private readonly Func<bool> _canEdit;
    private readonly Func<DeviceDefinition?> _definition;
    private readonly Func<DeviceDefinition, CameraPixelInspectionDefinition?, bool> _apply;
    private readonly Dictionary<string, Draft> _drafts = new(StringComparer.Ordinal);
    private MachineProjectDocument _project = new();
    private string? _cameraId;
    private Draft _draft = new(null);
    private string _statusKey = "";

    internal CameraPixelInspectionEditorViewModel(Func<bool> canEdit, Func<DeviceDefinition?> definition, Func<DeviceDefinition, CameraPixelInspectionDefinition?, bool> apply)
    {
        _canEdit = canEdit;
        _definition = definition;
        _apply = apply;
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanEdit);
    }

    public bool CanEdit => IsAvailable && _canEdit() && _cameraId is not null;
    public bool IsAvailable => AcquisitionRuntime.IsAvailable && CameraPixelReader.Current is not null;
    public string AvailabilityText => IsAvailable ? T("Camera.Pixel.Scope") : T("Camera.Pixel.Unavailable");
    public string Mode { get => _draft.Mode; set { if (SetProperty(ref _draft.Mode, value ?? "")) { OnPropertyChanged(nameof(IsPose)); OnPropertyChanged(nameof(IsText)); } } }
    public bool IsPose => Mode == "pose";
    public bool IsText => Mode == "text";
    public string ExpectedText { get => _draft.ExpectedText; set => SetProperty(ref _draft.ExpectedText, value ?? ""); }
    public string CoordinateFrame { get => _draft.CoordinateFrame; set => SetProperty(ref _draft.CoordinateFrame, value ?? ""); }
    public string XAxisId { get => _draft.XAxisId; set => SetProperty(ref _draft.XAxisId, value ?? ""); }
    public string ThetaAxisId { get => _draft.ThetaAxisId; set => SetProperty(ref _draft.ThetaAxisId, value ?? ""); }
    public string Status => _statusKey.Length == 0 ? "" : T(_statusKey);
    public IReadOnlyList<InspectionOption<string>> Modes => IsAvailable
        ? [new("", T("Camera.Pixel.Off")), new("pose", T("Camera.Pixel.Pose")), new("text", T("Camera.Pixel.Text"))]
        : [];
    public IReadOnlyList<SequenceAuthoringTarget> Axes => _project.Axes.Select(axis => new SequenceAuthoringTarget(axis.Id, axis.Name, SequenceAuthoringTargetKind.Axis)).ToArray();
    public IReadOnlyList<CaptureParameterEditor> Parameters => _draft.Parameters;
    public ICommand ApplyCommand { get; }

    internal void Load(MachineProjectDocument project)
    {
        _project = project;
        _drafts.Clear();
        _cameraId = null;
    }

    internal void SelectCamera(string? cameraId, bool reload)
    {
        if (_cameraId != cameraId && _cameraId is { } previous && _draft.IsDirty) _drafts[previous] = _draft;
        _cameraId = cameraId;
        var saved = _definition()?.Camera?.PixelInspection;
        _draft = !reload && cameraId is not null && _drafts.Remove(cameraId, out var draft) ? draft : new(saved);
        _draft.Saved = saved;
        NotifyDraft();
        Refresh();
    }

    internal void RefreshAppliedSettings()
    {
        var saved = _definition()?.Camera?.PixelInspection;
        if (saved == _draft.Saved) return;
        if (_draft.IsDirty) _draft.Saved = saved;
        else
        {
            _draft = new(saved);
            NotifyDraft();
        }
    }

    internal bool HasDraftFor(string id) => (id == _cameraId ? _draft : _drafts.GetValueOrDefault(id))?.IsDirty == true;

    internal void DiscardDraft()
    {
        _draft = new(_definition()?.Camera?.PixelInspection);
        NotifyDraft();
    }

    private void NotifyDraft()
    {
        foreach (string property in new[] { nameof(Mode), nameof(IsPose), nameof(IsText), nameof(ExpectedText), nameof(CoordinateFrame), nameof(XAxisId), nameof(ThetaAxisId), nameof(Parameters) }) OnPropertyChanged(property);
        SetStatus(!IsAvailable && _draft.Saved is not null ? "Camera.Pixel.Unavailable" : "");
    }

    internal void Refresh()
    {
        foreach (var parameter in Parameters) parameter.RefreshLocalization();
        foreach (string property in new[] { nameof(CanEdit), nameof(IsAvailable), nameof(AvailabilityText), nameof(Modes), nameof(Axes), nameof(Parameters), nameof(Status) }) OnPropertyChanged(property);
        CommandManager.InvalidateRequerySuggested();
    }

    private void Apply()
    {
        if (!CanEdit || _definition() is not { } device || device.Id != _cameraId) return;
        var project = _project;
        CameraPixelInspectionDefinition? recipe = null;
        if (Mode.Length != 0)
        {
            if (!IsPose && !IsText) { SetStatus("Camera.Pixel.Invalid"); return; }
            var definition = device.Camera;
            if (definition?.NumericalInput is not { InputKind: NumericalCameraInputKind.Image2D }
                || definition.Inspection is { Provider: not CameraInspectionProvider.BuiltIn }
                || definition.ImageSetId is not null || definition.SingleImageSource is not null || definition.Generator is not null || definition.ScanLength is not null)
            { SetStatus("Camera.Pixel.SourceRequired"); return; }
            var numbers = new double[Parameters.Count];
            for (int index = 0; index < numbers.Length; index++)
                if (!double.TryParse(Parameters[index].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[index]) || !double.IsFinite(numbers[index]))
                { SetStatus("Camera.Pixel.Invalid"); return; }
            if (numbers[5] is not (1 or -1) || numbers[6] is not (1 or -1)) { SetStatus("Camera.Pixel.Invalid"); return; }
            recipe = new()
            {
                Kind = IsPose ? CameraPixelInspectionKind.Pose : CameraPixelInspectionKind.Text,
                ExpectedText = ExpectedText, CoordinateFrame = CoordinateFrame.Trim(), XAxisId = XAxisId, ThetaAxisId = ThetaAxisId,
                XToleranceMillimeters = numbers[0], ThetaToleranceDegrees = numbers[1], MaxAbsXMillimeters = numbers[2],
                MaxAbsThetaDegrees = numbers[3], MaxAgeSeconds = numbers[4], XDirection = (int)numbers[5], ThetaDirection = (int)numbers[6]
            };
            if (recipe.Validate() is not null || IsPose && (!_project.Axes.Any(axis => axis.Id == XAxisId && axis.Kind == AxisKind.Linear && axis.Unit == "mm")
                || !_project.Axes.Any(axis => axis.Id == ThetaAxisId && axis.Kind == AxisKind.Rotary && axis.Unit == "deg")))
            { SetStatus("Camera.Pixel.Invalid"); return; }
        }
        if (_statusKey == "Camera.Pixel.Applied") SetStatus("");
        if (!_apply(device, recipe) || !ReferenceEquals(project, _project)) return;
        if (device.Id != _cameraId)
        {
            _drafts.Remove(device.Id);
            return;
        }
        _draft = new(recipe);
        NotifyDraft();
        SetStatus("Camera.Pixel.Applied");
    }

    private void SetStatus(string key) { _statusKey = key; OnPropertyChanged(nameof(Status)); }
    private static string T(string key) => OpenVisionLanguageService.T(key);

    private sealed class Draft(CameraPixelInspectionDefinition? saved)
    {
        private static readonly CameraPixelInspectionDefinition Defaults = new();
        private static readonly (string Key, string Unit)[] ParameterLabels =
            [("XTolerance", "mm"), ("ThetaTolerance", "deg"), ("MaxX", "mm"), ("MaxTheta", "deg"),
             ("MaxAge", "s"), ("XDirection", "±1"), ("ThetaDirection", "±1")];

        public CameraPixelInspectionDefinition? Saved = saved;
        public string Mode = GetMode(saved);
        public string ExpectedText = saved?.ExpectedText ?? "";
        public string CoordinateFrame = saved?.CoordinateFrame ?? "";
        public string XAxisId = saved?.XAxisId ?? "";
        public string ThetaAxisId = saved?.ThetaAxisId ?? "";
        public IReadOnlyList<CaptureParameterEditor> Parameters { get; } = GetParameterValues(saved)
            .Select((value, index) => new CaptureParameterEditor("Camera.Pixel." + ParameterLabels[index].Key, value, ParameterLabels[index].Unit)).ToArray();

        public bool IsDirty => Mode != GetMode(Saved) || ExpectedText != (Saved?.ExpectedText ?? "")
            || CoordinateFrame != (Saved?.CoordinateFrame ?? "") || XAxisId != (Saved?.XAxisId ?? "")
            || ThetaAxisId != (Saved?.ThetaAxisId ?? "") || !Parameters.Select(parameter => parameter.Value).SequenceEqual(GetParameterValues(Saved));

        private static string GetMode(CameraPixelInspectionDefinition? recipe) => recipe is null ? "" : recipe.Kind == CameraPixelInspectionKind.Pose ? "pose" : "text";

        private static IEnumerable<string> GetParameterValues(CameraPixelInspectionDefinition? recipe)
        {
            recipe ??= Defaults;
            double[] values = [recipe.XToleranceMillimeters, recipe.ThetaToleranceDegrees, recipe.MaxAbsXMillimeters,
                recipe.MaxAbsThetaDegrees, recipe.MaxAgeSeconds, recipe.XDirection, recipe.ThetaDirection];
            return values.Select(value => value.ToString("G", CultureInfo.InvariantCulture));
        }
    }
}
