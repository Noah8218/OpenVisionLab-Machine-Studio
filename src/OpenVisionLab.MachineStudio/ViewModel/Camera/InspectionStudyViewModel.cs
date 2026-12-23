using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Dialog-local settings. Preview uses isolated camera instances. Only Apply changes the recipe.</summary>
internal sealed class InspectionStudyViewModel : ViewModelBase, IDisposable
{
    public sealed record CameraChoice(DeviceDefinition Device, string Label);
    public sealed record PositionChoice(string Label, double Value, string? TeachingName);
    public sealed record CaptureChoice(RunCaptureRecord Capture, string Label, string Source, string Trace, bool Mismatch);
    public sealed record FieldMap(Rect Frame, Rect Product, double Angle);
    private sealed record Trial(NumericalCameraSettings Input, int Exposure, int Feed);
    private sealed record Shot(BitmapSource Image, string? Truth, string? Actual, double Coverage);

    private readonly MainViewModel _main;
    private CameraChoice? _camera;
    private PositionChoice? _position;
    private VirtualAxisDefinition? _axis;
    private SequenceStepDefinition? _move;
    private SequenceDefinition? _sequence;
    private string _feed = "1";
    private int _kind;
    private CancellationTokenSource? _shooting;
    private bool _disposed;
    private string _name = "";
    private int _expected = 0;
    private string _ok = "95";
    private string _scratch = "3";
    private string _missing = "2";
    private string _contamination = "0";
    private string _seed = "42";
    private string _light = "1";
    private string _offset = "0";
    private string _yaw = "0";
    private string _exposure = "";
    private string _noise = "";
    private RunHistoryEntry? _run;
    private CaptureChoice? _capture;
    private bool _mismatch;
    private CaptureChoice[] _rows = [];

    public InspectionStudyViewModel(MainViewModel main)
    {
        _main = main;
        Cameras = main.ProjectDevices.Where(d => d.Camera is { NumericalInput: not null, IndustrialSample: null, PixelInspection: null })
            .Select(d => new CameraChoice(d, ScreenNames.Device(main.CurrentProject, d.Id))).ToArray();
        PreviewCommand = new AsyncRelayCommand(_ => PreviewAsync(), _ => CanEdit && Camera is not null,
            _ => { Status = T("Failed"); OnPropertyChanged(nameof(Status)); });
        ApplyCommand = new RelayCommand(_ => Apply(false), _ => CanEdit && Camera is not null);
        DisableCommand = new RelayCommand(_ => Apply(true), _ => CanEdit && Definition?.NumericalInput?.Specimens is not null);
        ResetCommand = new RelayCommand(_ => { _shooting?.Cancel(); Restore(); }, _ => Camera is not null);
        _camera = Cameras.FirstOrDefault();
        Restore();
        Run = Runs.FirstOrDefault(item => item.Record.Captures.Count > 0) ?? Runs.FirstOrDefault();
    }

    private VirtualCameraDefinition? Definition => Camera?.Device.Camera;
    public CameraChoice[] Cameras { get; }
    public CameraChoice? Camera
    {
        get => _camera;
        set
        {
            if (value is null || !CanEdit || !SetProperty(ref _camera, value)) return;
            _feed = "1";
            Restore();
        }
    }

    public IReadOnlyList<PositionChoice> Positions { get; private set; } = [];
    public PositionChoice? Position
    {
        get => _position;
        set
        {
            if (value is null || !CanEdit || !SetProperty(ref _position, value)) return;
            OnPropertyChanged(nameof(Link));
            UpdateField();
            PreviewCommand.Execute(null);
        }
    }
    public string Link => _axis is null ? string.Empty : _move is null ? T("PreviewOnly")
        : Position?.TeachingName is null ? ScreenNames.AxisName(_main.CurrentProject, _axis.Id)
        : F("Link", ScreenNames.AxisName(_main.CurrentProject, _axis.Id), ScreenNames.Step(_sequence!, _move.Id));

    public string Feed
    {
        get => _feed;
        set
        {
            if (!SetProperty(ref _feed, value)) return;
            LoadReference();
            InvalidatePreview();
        }
    }
    public string Name { get => _name; set => Edit(ref _name, value); }
    public string[] Kinds { get; } = [T("Mix"), T("Normal"), T("Scratch"), T("Missing"), T("Contamination")];
    public int Kind
    {
        get => _kind;
        set
        {
            if (value < 0 || !SetProperty(ref _kind, value)) return;
            Expected = value > 1 ? 1 : 0;
            InvalidatePreview();
            OnPropertyChanged(nameof(Expected));
            OnPropertyChanged(nameof(HasReference));
        }
    }
    public bool HasReference => Kind > 0;
    public string[] Verdicts { get; } = ["OK", "NG"];
    public int Expected { get => _expected; set => Edit(ref _expected, value); }
    public string Ok { get => _ok; set => Edit(ref _ok, value); }
    public string Scratch { get => _scratch; set => Edit(ref _scratch, value); }
    public string Missing { get => _missing; set => Edit(ref _missing, value); }
    public string Contamination { get => _contamination; set => Edit(ref _contamination, value); }
    public string Seed { get => _seed; set => Edit(ref _seed, value); }
    public string Light { get => _light; set => Edit(ref _light, value); }
    public string Offset { get => _offset; set => Edit(ref _offset, value); }
    public string Yaw { get => _yaw; set => Edit(ref _yaw, value); }
    public string Exposure { get => _exposure; set => Edit(ref _exposure, value); }
    public string Noise { get => _noise; set => Edit(ref _noise, value); }
    public bool CanEdit => _shooting is null && !_disposed;
    public FieldMap? Diagram { get; private set; }
    public double SliderOffset
    {
        get
        {
            double value = Number(Offset);
            return double.IsFinite(value) ? Math.Clamp(value, -150, 150) : 0;
        }
        set => Offset = N(Math.Round(value, 1));
    }
    public string Status { get; private set; } = "";
    public ImageSource? BaselineImage { get; private set; }
    public ImageSource? TrialImage { get; private set; }
    public bool ShowFirstCaptureHint => CanEdit && Definition?.NumericalInput is not null && Position is not null
        && BaselineImage is null && TrialImage is null && Order.Length == 0;
    public string BaselineResult { get; private set; } = "";
    public string TrialResult { get; private set; } = "";
    public string Field { get; private set; } = "";
    public string Coverage { get; private set; } = "";
    public string Order { get; private set; } = "";

    public IReadOnlyList<RunHistoryEntry> Runs => _main.RunHistory.Runs;
    public RunHistoryEntry? Run
    {
        get => _run;
        set
        {
            if (!SetProperty(ref _run, value)) return;
            LoadHistory();
        }
    }
    public string Counts { get; private set; } = "";
    public bool Mismatch
    {
        get => _mismatch;
        set { if (SetProperty(ref _mismatch, value)) FilterHistory(); }
    }
    public CaptureChoice[] Captures { get; private set; } = [];
    public CaptureChoice? Capture
    {
        get => _capture;
        set
        {
            if (!SetProperty(ref _capture, value)) return;
            CaptureImage = value is null ? null : RunCaptureDisplay.CreateForResult(value.Capture).Image;
            OnPropertyChanged(nameof(CaptureImage));
            OnPropertyChanged(nameof(ImageMessage));
        }
    }
    public ImageSource? CaptureImage { get; private set; }
    public string ImageMessage => Capture is null ? T("None") : CaptureImage is null ? T("MissingImage") : "";
    public ICommand PreviewCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand DisableCommand { get; }
    public ICommand ResetCommand { get; }

    private void Edit<TValue>(ref TValue field, TValue value, [CallerMemberName] string key = "")
    {
        if (!SetProperty(ref field, value, key)) return;
        if (key == nameof(Offset)) OnPropertyChanged(nameof(SliderOffset));
        if (key is nameof(Offset) or nameof(Yaw)) UpdateField();
        InvalidatePreview();
    }

    private void InvalidatePreview()
    {
        if (TrialImage is null && Order.Length == 0) return;
        TrialImage = null;
        TrialResult = Coverage = Order = "";
        Status = T("Updated");
        foreach (var key in new[] { nameof(TrialImage), nameof(TrialResult), nameof(Coverage), nameof(Order), nameof(Status) }) OnPropertyChanged(key);
    }

    private void Restore()
    {
        if (Definition is not { NumericalInput: { } input } camera)
        {
            Status = T("Unavailable");
            return;
        }
        var plan = input.Specimens;
        (Ok, Scratch, Missing, Contamination) = plan is null ? ("95", "3", "2", "0")
            : (N(plan.Ok), N(plan.Scratch), N(plan.Missing), N(plan.Contamination));
        Seed = N(plan?.Seed ?? input.Seed);
        Exposure = N(CurrentExposure(camera));
        Light = N(input.Light);
        Offset = N(input.OffsetX);
        Yaw = N(input.Yaw);
        Noise = input.NoiseSigma is { } sigma ? N(sigma) : "";
        LoadReference();
        LoadPositions(camera);
        TrialImage = BaselineImage = null;
        TrialResult = BaselineResult = Coverage = Order = Status = "";
        UpdateField();
        RaiseAllPropertiesChanged();
        CommandManager.InvalidateRequerySuggested();
    }

    private void LoadReference()
    {
        var reference = Definition?.NumericalInput?.Specimens?.References.FirstOrDefault(item => item.Feed == Integer(Feed));
        Name = reference?.Name ?? T("Default");
        _kind = reference is null ? 0 : (int)reference.Kind + 1;
        Expected = reference?.Expected == "NG" ? 1 : 0;
        foreach (var key in new[] { nameof(Name), nameof(Kind), nameof(Expected), nameof(HasReference) }) OnPropertyChanged(key);
    }

    private void LoadPositions(VirtualCameraDefinition camera)
    {
        var project = _main.CurrentProject;
        string? axisId = camera.Geometry?.AxisId ?? camera.NumericalInput?.AxisId;
        _axis = project.Axes.FirstOrDefault(item => item.Id == axisId);
        _move = null;
        _sequence = null;
        if (_axis is null)
        {
            _position = new(T("Fixed"), 0, null);
            Positions = [_position];
            return;
        }

        var items = new List<PositionChoice>();
        foreach (var sequence in project.Sequences)
        {
            var index = sequence.Steps.FindIndex(item => item.Action == SequenceStepAction.TriggerCamera && item.TargetId == Camera!.Device.Id);
            if (index < 1) continue;
            var move = sequence.Steps.Take(index).LastOrDefault(item => item.Action == SequenceStepAction.MoveAxis && item.TargetId == axisId);
            if (move is null || !double.TryParse(move.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double goal)) continue;
            (_move, _sequence) = (move, sequence);
            items.Add(new(F("Move", T("Baseline"), ScreenNames.Step(sequence, move.Id), N(goal)), goal, null));
            break;
        }
        if (items.Count == 0) items.Add(new(F("PositionName", ScreenNames.AxisName(project, _axis.Id), N(_axis.HomePosition)), _axis.HomePosition, null));
        foreach (var (name, value) in _axis.TeachingPositions ?? [])
            if (double.IsFinite(value) && !(_axis.SoftLimitMin > value || _axis.SoftLimitMax < value))
                items.Add(new(F("PositionName", name, N(value)), value, name));
        Positions = items;
        _position = items[0];
    }

    private Trial? ReadTrial()
    {
        var camera = Definition!;
        var input = camera.NumericalInput!;
        int feed = Integer(Feed);
        var references = input.Specimens?.References.Where(item => item.Feed != feed).ToList() ?? [];
        if (HasReference)
        {
            if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 80 || Expected is < 0 or > 1)
            {
                Status = T("NameNeeded");
                return null;
            }
            references.Add(new(feed, Name.Trim(), (SpecimenKind)(Kind - 1), Verdicts[Expected]));
        }
        var plan = new CameraSpecimenPlan(Integer(Ok), Integer(Scratch), Integer(Missing), Integer(Contamination), Integer(Seed),
            input.Specimens?.ReferenceExposureUs ?? CurrentExposure(camera), references.OrderBy(item => item.Feed).ToArray());
        if (feed < 1 || !plan.IsValid())
        {
            Status = T("Invalid");
            return null;
        }
        int exposure = Integer(Exposure);
        var trial = input with
        {
            Specimens = plan, Light = Number(Light), OffsetX = Number(Offset), Yaw = Number(Yaw),
            NoiseSigma = string.IsNullOrWhiteSpace(Noise) ? null : Number(Noise)
        };
        if (!VirtualCameraDefinition.IsValidExposure(exposure) || Math.Abs(trial.Yaw) > 360 || trial.Validate() is not null)
        {
            Status = T("InvalidCapture");
            return null;
        }
        return new(trial, exposure, feed);
    }

    private void Apply(bool disable)
    {
        if (!CanEdit || Definition is not { NumericalInput: { } input } camera) return;
        var trial = disable ? null : ReadTrial();
        if (!disable && trial is null) { OnPropertyChanged(nameof(Status)); return; }
        var project = _main.CurrentProject;
        if (_main.IsEditLockedByRun || !_main._layoutAuthoring.CanApplyDefinitionChange || !project.Devices.Contains(Camera!.Device)
            || _move is not null && (!project.Sequences.Contains(_sequence!) || !_sequence!.Steps.Contains(_move))
            || !_main._layoutAuthoring.TryApplyStationChangeWithoutGeneration(() =>
            {
                camera.NumericalInput = trial?.Input ?? input with { Specimens = null };
                if (trial is null) return;
                camera.ExposureMicroseconds = trial.Exposure;
                if (_move is not null && Position is { TeachingName: { } name } chosen)
                {
                    _move.Parameter = chosen.Value.ToString("R", CultureInfo.InvariantCulture);
                    _move.TeachingPositionName = name;
                }
            })) Status = T("EditBlocked");
        else
        {
            Restore();
            Status = T("Saved");
        }
        RaiseAllPropertiesChanged();
    }

    internal async Task PreviewAsync()
    {
        if (!CanEdit || Definition is not { NumericalInput: { } input } camera || Position is null) return;
        TrialImage = BaselineImage = null;
        TrialResult = BaselineResult = Coverage = Order = "";
        if (ReadTrial() is not { } trial) { RaiseAllPropertiesChanged(); return; }
        var settings = trial.Input.ForCapture(camera.Geometry, trial.Exposure);
        var baseline = input.ForCapture(camera.Geometry, camera.ExposureMicroseconds);
        var plan = trial.Input.Specimens!;
        var specimen = plan.ForFeed(trial.Feed);
        var chosen = FieldAt(Position.Value);
        var previous = FieldAt(Positions[0].Value);
        var id = Camera!.Device.Id;
        var judgment = camera.ImageJudgment;
        using var shooting = _shooting = new CancellationTokenSource();
        Status = T("Busy");
        RaiseAllPropertiesChanged();
        try
        {
            var (before, after) = await Task.Run(() =>
            {
                var original = Shoot(id, baseline, previous, trial.Feed, judgment);
                shooting.Token.ThrowIfCancellationRequested();
                return (original, Shoot(id, settings, chosen, trial.Feed, judgment));
            }, shooting.Token);
            if (shooting.IsCancellationRequested) return;
            BaselineImage = before.Image;
            TrialImage = after.Image;
            BaselineResult = F("Result", trial.Feed, T("Baseline"), before.Truth ?? "—", before.Actual ?? T("Unmeasurable"));
            TrialResult = F("Result", trial.Feed, T(specimen.Kind.ToString()), after.Truth ?? "—", after.Actual ?? T("Unmeasurable"));
            Coverage = F("Coverage", chosen.CameraX + chosen.RelativeX + settings.OffsetX,
                chosen.CameraY + chosen.RelativeY + settings.OffsetY, after.Coverage);
            int start = Math.Min(trial.Feed, int.MaxValue - 9);
            Order = string.Join("  ·  ", Enumerable.Range(start, 10).Select(n => $"{n} {T(plan.ForFeed(n).Kind.ToString())}"));
            Status = T("Practice");
        }
        finally
        {
            _shooting = null;
            RaiseAllPropertiesChanged();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void UpdateField()
    {
        if (Position is null || Definition is not { NumericalInput: { } input } camera) return;
        var settings = input.ForCapture(camera.Geometry, camera.ExposureMicroseconds);
        var pose = FieldAt(Position.Value);
        double width = settings.FieldOfView, height = settings.FieldOfViewHeight ?? width;
        Field = F("Fov", T(pose.Mode == VirtualCameraCaptureMode.Scene ? "Station" : "Sample"), width, height, pose.CameraX, pose.CameraY);
        double x = pose.RelativeX + Number(Offset), y = pose.RelativeY + settings.OffsetY, angle = Number(Yaw);
        double length = pose.ProductLength ?? UnitCarrierAnchorRuntimeConfiguration.PieceLength;
        double depth = pose.ProductWidth ?? UnitCarrierAnchorRuntimeConfiguration.PieceWidth;
        Diagram = null;
        if (double.IsFinite(x) && Math.Abs(x) < 1e8 && double.IsFinite(y) && Math.Abs(y) < 1e8
            && double.IsFinite(angle) && width > 0 && height > 0 && length > 0 && depth > 0)
        {
            // A single mm-to-view transform keeps the product visible even when it leaves the camera field.
            double radius = Math.Sqrt(length * length + depth * depth) / 2;
            double scale = Math.Min(210 / Math.Max(width / 2, Math.Abs(x) + radius), 56 / Math.Max(height / 2, Math.Abs(y) + radius));
            Rect Box(double cx, double cy, double w, double h) =>
                new(220 + (cx - w / 2) * scale, 63 + (cy - h / 2) * scale, w * scale, h * scale);
            Diagram = new(Box(0, 0, width, height), Box(x, y, length, depth), angle);
        }
        OnPropertyChanged(nameof(Field));
        OnPropertyChanged(nameof(Diagram));
    }

    private VirtualCameraCaptureInput FieldAt(double axisValue)
    {
        var project = _main.CurrentProject;
        var layout = ScreenNames.ActiveLayout(project);
        var part = layout?.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == Camera!.Device.Id);
        if (layout is null || part is null)
            return new(VirtualCameraCaptureMode.Sample, Positions[0].Value - axisValue, 0, CameraX: axisValue, CameraY: 0);
        double? At(string id) => id == _axis?.Id ? axisValue : project.Axes.FirstOrDefault(item => item.Id == id)?.HomePosition;
        var center = LayoutMountResolver.ResolveCameraPosition(layout.Components, At, part, Definition!, part.Transform.X);
        var jig = CameraSideDiagramModel.FindJig(layout, part);
        var unit = _main.ProjectUnits.FirstOrDefault(item => item.Id == part.UnitId);
        // The stop estimator needs only the unit. A moving camera still observes the same conveyor stop.
        var station = new LayoutComponentDefinition { UnitId = part.UnitId };
        var stop = jig?.Transform.X ?? unit?.FixedProductX ?? LibraryAutoPlacement.CameraStopX(project, layout, station)
            ?? LibraryAutoPlacement.CameraSensorStopX(layout, station);
        var productX = stop ?? part.Transform.X;
        var conveyor = layout.Components.FirstOrDefault(item => item.UnitId == part.UnitId && item.Kind == LayoutComponentKind.Conveyor);
        var productY = jig?.Transform.Y ?? unit?.FixedProductY ?? conveyor?.Transform.Y ?? center.Y;
        var dimensions = project.Devices.FirstOrDefault(item => item.Id == conveyor?.BehaviorBindingId)?.Properties;
        double? Dimension(string key) => double.TryParse(dimensions?.GetValueOrDefault(key), NumberStyles.Float,
            CultureInfo.InvariantCulture, out double size) && double.IsFinite(size) && size > 0 ? size : null;
        return new(stop.HasValue ? VirtualCameraCaptureMode.Scene : VirtualCameraCaptureMode.Sample,
            productX - center.X, productY - center.Y, ProductLength: jig?.Size.Width ?? Dimension("materialProductLengthMm"),
            ProductWidth: jig?.Size.Height ?? Dimension("materialProductWidthMm"), CameraX: center.X, CameraY: center.Y);
    }

    private static Shot Shoot(string id, NumericalCameraSettings settings, VirtualCameraCaptureInput pose, int feed,
        CameraImageJudgmentDefinition? judgment)
    {
        var camera = new DeterministicVirtualCamera(new VirtualCameraConfiguration(id, id, 1, 1, PlaceholderInspectionDecision.Pass,
            settings, imageJudgment: judgment));
        if (!camera.Trigger(settings.RecipeName, captureInput: pose, productFeedOrdinal: feed).IsAccepted)
            throw new InvalidOperationException();
        camera.Tick();
        var snapshot = camera.Tick().Snapshot;
        var frame = snapshot.NumericalInput ?? throw new InvalidOperationException();
        var image = BitmapSource.Create(frame.Frame.Width, frame.Frame.Height, 96, 96, PixelFormats.Gray8, null,
            frame.CopyPreview(), frame.Frame.Width);
        image.Freeze();
        return new(image, frame.Frame.Truth, snapshot.Result is null ? null :
            snapshot.Result.Decision == PlaceholderInspectionDecision.Pass ? "OK" : "NG", frame.ProductCoverage);
    }

    private void LoadHistory()
    {
        _rows = [];
        Counts = "";
        if (Run is { } entry)
        {
            var record = entry.Record;
            var recipe = entry.AppliedRecipe;
            var counts = GroundTruthComparison.From(record);
            Counts = F("Counts", counts.Overkill, counts.Missed, counts.WithoutTruth, counts.WithoutVerdict);
            var outcome = new RunOutcomePresentation(record, recipe);
            _rows = RunCaptureDisplay.InRecordedOrder(record.Captures).Select(capture =>
            {
                var product = record.Products.FirstOrDefault(item => item.Id == capture.ProductId);
                var truth = product is null ? capture.Truth : RunResultSummaryViewModel.Truth(record, product);
                var actual = product is null ? capture.Verdict : product.Verdict;
                var error = (truth, actual) switch { ("OK", "NG") => T("Overkill"), ("NG", "OK") => T("Miss"), _ => "" };
                var number = product is null ? ScreenNames.Capture(capture.AcquisitionId) : ScreenNames.Product(record, product.Id, entry.Number, recipe);
                var label = F("ProductResult", number, truth ?? "—", actual ?? "—") + (error.Length == 0 ? "" : " · " + error);
                var source = capture.VerdictSource switch
                {
                    "forced" => T(capture.Verdict == "NG" ? "ForcedNg" : "ForcedOk"),
                    "external" => T("External"), "builtIn" => T("BuiltIn"), "placeholder" => T("Preset"),
                    _ => OpenVisionLanguageService.T("RunHistory.Missing")
                };
                var step = capture.SequenceLocation is { } at ? ScreenNames.Step(recipe, at.SequenceId, at.StepId) : "—";
                var destination = product is null ? "—" : outcome.ProductDisposition(product.Id, recipe);
                var detail = F("Source", ScreenNames.Device(recipe, capture.CameraId), source, capture.Verdict ?? "—");
                if (capture.ProductSample is { } specimen && recipe?.Devices.FirstOrDefault(item => item.Id == capture.CameraId)?.Camera?.NumericalInput?.Specimens is { } plan
                    && specimen.FeedOrdinal > 0)
                {
                    var observed = plan.ForFeed(specimen.FeedOrdinal);
                    detail += " · " + T(observed.Kind.ToString()) + (observed.Name.Length > 0 ? " · " + observed.Name : "");
                }
                return new CaptureChoice(capture, label + " · " + ScreenNames.Capture(capture.AcquisitionId), detail, F("Trace", step, destination), error.Length > 0);
            }).ToArray();
        }
        OnPropertyChanged(nameof(Counts));
        FilterHistory();
    }

    private void FilterHistory()
    {
        Captures = Mismatch ? _rows.Where(row => row.Mismatch).ToArray() : _rows;
        OnPropertyChanged(nameof(Captures));
        Capture = Captures.FirstOrDefault();
    }

    public void Dispose()
    {
        _disposed = true;
        _shooting?.Cancel();
    }

    private static int CurrentExposure(VirtualCameraDefinition camera) =>
        (int)Math.Clamp(camera.EffectiveExposureUs, VirtualCameraDefinition.MinExposureUs, VirtualCameraDefinition.MaxExposureUs);
    private static int Integer(string text) => int.TryParse(text, out var value) ? value : -1;
    private static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ? value : double.NaN;
    private static string N(double number) => number.ToString("R", CultureInfo.CurrentCulture);
    private static string T(string key) => OpenVisionLanguageService.T("Study." + key);
    private static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
