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
    private readonly Func<Action, bool> _apply;
    private MachineProjectDocument _project = new();
    private DeviceDefinition? _device;
    private string _mode = "", _expectedText = "", _coordinateFrame = "", _xAxisId = "", _thetaAxisId = "", _statusKey = "";

    internal CameraPixelInspectionEditorViewModel(Func<bool> canEdit, Func<Action, bool> apply)
    {
        _canEdit = canEdit;
        _apply = apply;
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanEdit);
    }

    public bool CanEdit => IsAvailable && _canEdit() && _device is not null;
    public bool IsAvailable => AcquisitionRuntime.IsAvailable && CameraPixelReader.Current is not null;
    public string AvailabilityText => IsAvailable ? T("Camera.Pixel.Scope") : T("Camera.Pixel.Unavailable");
    public string Mode { get => _mode; set { if (SetProperty(ref _mode, value ?? "")) { OnPropertyChanged(nameof(IsPose)); OnPropertyChanged(nameof(IsText)); } } }
    public bool IsPose => Mode == "pose";
    public bool IsText => Mode == "text";
    public string ExpectedText { get => _expectedText; set => SetProperty(ref _expectedText, value ?? ""); }
    public string CoordinateFrame { get => _coordinateFrame; set => SetProperty(ref _coordinateFrame, value ?? ""); }
    public string XAxisId { get => _xAxisId; set => SetProperty(ref _xAxisId, value ?? ""); }
    public string ThetaAxisId { get => _thetaAxisId; set => SetProperty(ref _thetaAxisId, value ?? ""); }
    public string Status => _statusKey.Length == 0 ? "" : T(_statusKey);
    public IReadOnlyList<InspectionOption<string>> Modes => IsAvailable
        ? [new("", T("Camera.Pixel.Off")), new("pose", T("Camera.Pixel.Pose")), new("text", T("Camera.Pixel.Text"))]
        : [];
    public IReadOnlyList<SequenceAuthoringTarget> Axes => _project.Axes.Select(axis => new SequenceAuthoringTarget(axis.Id, axis.Name, SequenceAuthoringTargetKind.Axis)).ToArray();
    public IReadOnlyList<CaptureParameterEditor> Parameters { get; private set; } = [];
    public ICommand ApplyCommand { get; }

    internal void Load(MachineProjectDocument project, DeviceDefinition? device)
    {
        _project = project;
        _device = device;
        var recipe = device?.Camera?.PixelInspection ?? new();
        Mode = device?.Camera?.PixelInspection is null ? "" : recipe.Kind == CameraPixelInspectionKind.Pose ? "pose" : "text";
        ExpectedText = recipe.ExpectedText;
        CoordinateFrame = recipe.CoordinateFrame;
        XAxisId = recipe.XAxisId;
        ThetaAxisId = recipe.ThetaAxisId;
        string[] keys = ["XTolerance", "ThetaTolerance", "MaxX", "MaxTheta", "MaxAge", "XDirection", "ThetaDirection"];
        string[] units = ["mm", "deg", "mm", "deg", "s", "±1", "±1"];
        double[] values = [recipe.XToleranceMillimeters, recipe.ThetaToleranceDegrees, recipe.MaxAbsXMillimeters,
            recipe.MaxAbsThetaDegrees, recipe.MaxAgeSeconds, recipe.XDirection, recipe.ThetaDirection];
        Parameters = keys.Select((key, index) => new CaptureParameterEditor("Camera.Pixel." + key,
            values[index].ToString("G", CultureInfo.InvariantCulture), units[index])).ToArray();
        SetStatus("");
        Refresh();
    }

    internal void Refresh()
    {
        foreach (var parameter in Parameters) parameter.RefreshLocalization();
        foreach (string property in new[] { nameof(CanEdit), nameof(IsAvailable), nameof(AvailabilityText), nameof(Modes), nameof(Axes), nameof(Parameters), nameof(Status) }) OnPropertyChanged(property);
        CommandManager.InvalidateRequerySuggested();
    }

    private void Apply()
    {
        if (!CanEdit || _device is null) return;
        CameraPixelInspectionDefinition? recipe = null;
        if (Mode.Length != 0)
        {
            if (!IsAvailable) { SetStatus("Camera.Pixel.Unavailable"); return; }
            if (!IsPose && !IsText) { SetStatus("Camera.Pixel.Invalid"); return; }
            var definition = _device.Camera;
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
        if (_apply(() => (_device.Camera ??= new()).PixelInspection = recipe)) SetStatus("Camera.Pixel.Applied");
    }

    private void SetStatus(string key) { _statusKey = key; OnPropertyChanged(nameof(Status)); }
    private static string T(string key) => OpenVisionLanguageService.T(key);
}
