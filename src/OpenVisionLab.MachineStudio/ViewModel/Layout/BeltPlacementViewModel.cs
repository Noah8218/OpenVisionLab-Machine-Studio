using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Sequence.Authoring;
using static OpenVisionLab.OpenVisionLanguageService;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class BeltPlacementViewModel : ViewModelBase
{
    internal sealed record Outline(double X, double Y, double Width, double Depth, double Bottom, double Top,
        double CenterY, double FieldWidth, double FieldDepth);
    internal Outline? PreviewOutline { get; private set; }

    internal sealed record Choice(LayoutComponentDefinition Belt, string Label);

    private readonly ProjectDocumentStore _store = new();
    private readonly string _before;
    private readonly bool _autoConnect = LibraryDefaultSteps.AutoConnect;
    private readonly DeviceCardItem _card;
    private readonly string _unit;
    private readonly string _deviceName;
    private Choice? _selected;

    internal BeltPlacementViewModel(MachineProjectDocument project, MachineLayoutDefinition layout, string unit, DeviceCardItem card)
    {
        _before = _store.Serialize(project);
        _unit = unit;
        _card = card;
        _deviceName = card.Spec.NewNameFor(layout, unit);
        var tags = DeviceDisplayTag.ForLayout(project, layout);
        Choices = layout.Components.Where(c => c.UnitId == unit && c.Kind == LayoutComponentKind.Conveyor)
            .Select(c => new Choice(c, $"{tags.GetValueOrDefault(c.Id)} · {c.Name}")).ToArray();
    }

    public string Title => _card.Name + " · " + T("Layout.Belt.Title");
    public IReadOnlyList<Choice> Choices { get; }
    public bool CanApply { get; private set; }
    public string Position { get; private set; } = string.Empty;
    public string Clearance { get; private set; } = string.Empty;
    public string Detail { get; private set; } = string.Empty;
    public string Steps { get; private set; } = string.Empty;

    public Choice? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            Position = Clearance = Steps = Detail = string.Empty;
            PreviewOutline = null;
            CanApply = value is not null && Choices.Contains(value) && Preview(value.Belt);
            OnPropertyChanged(nameof(PreviewOutline));
            OnPropertyChanged(nameof(Position));
            OnPropertyChanged(nameof(Clearance));
            OnPropertyChanged(nameof(Detail));
            OnPropertyChanged(nameof(Steps));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    internal bool IsCurrent(MachineProjectDocument project) =>
        _autoConnect == LibraryDefaultSteps.AutoConnect && _before == _store.Serialize(project);

    private bool Preview(LayoutComponentDefinition belt)
    {
        var item = _card.Item!;
        bool sensor = item.Kind == LayoutComponentKind.DigitalSensor;
        double x = belt.Transform.X, y = belt.Transform.Y;
        double mountY = sensor ? y + belt.Size.Height / 2 + 12 : y;
        Position = T("Layout.Belt.Unavailable");
        if (belt.Transform.RotationDegrees != 0 || !(Math.Abs(x) <= 5000 && Math.Abs(y) <= 5000 &&
            Math.Abs(mountY) <= 5000 && belt.Size.Height > 0 && belt.Size.Width > 0)) return false;

        var copy = _store.Load(_before);
        int deviceCount = copy.Devices.Count;
        var result = new LayoutComponentAuthoringService().TryAdd(copy, item.Kind, belt.Id, x, y, _unit, item.CameraInputKind, item.PresetId);
        if (!result.IsSuccess || result.Layout is not { } layout || result.Component is not { } part) return false;
        var sourceLayout = layout.Components.Single(c => c.Id == belt.Id);
        part.Name = _deviceName;
        LayoutAuthoringMutationWorkflow.NameNewDevicesAfterComponent(copy, part, deviceCount);
        LayoutAuthoringMutationWorkflow.PlaceInspectionDevice(copy, layout, part, sourceLayout);
        var device = copy.Devices.First(d => d.Id == part.BehaviorBindingId);
        if (!sensor) CameraJudgeRuleViewModel.ApplyDetectableDefaultLimit(device);
        double width = sensor ? part.Size.Width : device.Camera!.Geometry!.FieldOfViewWidth;
        double height = sensor ? part.Size.Height : device.Camera!.Geometry!.FieldOfViewHeight;
        Position = string.Format(CultureInfo.CurrentCulture, T(sensor ? "Layout.Belt.Sensor" : "Layout.Belt.Camera"),
            part.Transform.X, part.Transform.Y, y, width, height);
        if (width > belt.Size.Width || height > belt.Size.Height)
            Position += Environment.NewLine + T("Layout.Belt.Outside");
        var report = LayoutClearance.Check(copy, layout, part);
        PreviewOutline = new(part.Transform.X, part.Transform.Y, part.Size.Width, part.Size.Height,
            report.Selected.Bottom, report.Selected.Top, y, width, height);
        var tags = DeviceDisplayTag.ForLayout(copy, layout);
        var hits = report.Comparisons.Where(hit => hit.Other.Part.Id != belt.Id && hit.Contact != LayoutClearance.Plane.Separate)
            .Select(hit => $"{tags.GetValueOrDefault(hit.Other.Part.Id)} · {hit.Other.Part.Name}").ToArray();
        Clearance = hits.Length == 0 ? T("Layout.Belt.NoOther") :
            string.Format(CultureInfo.CurrentCulture, T("V4Pick.Overlap"), hits.Length, string.Join(", ", hits));
        if (report.Selected.Unknown != LayoutClearance.Limit.None || report.Comparisons.Any(hit => hit.Other.Unknown != LayoutClearance.Limit.None))
            Clearance += Environment.NewLine + T("V4Pick.Unverified");
        Detail = LayoutClearanceText.Describe(report, tags);
        if (!CanGenerate(copy, layout, belt))
        {
            Steps = T("Layout.Belt.DeviceOnly");
            return true;
        }
        var steps = StepPreview(copy);
        Steps = steps ?? T("Seq.GenPreviewFailed");
        return steps is not null;
    }

    internal static bool CanGenerate(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition belt) =>
        UnitSequenceGenerator.FeedConveyor(layout.Components.Where(p => p.UnitId == belt.UnitId),
            p => project.Devices.Any(d => d.Id == p.BehaviorBindingId && d.Conveyor is not null))?.Id == belt.Id;

    private string? StepPreview(MachineProjectDocument copy)
    {
        if (!_autoConnect) return T("Layout.Belt.Unchanged");
        bool automatic = copy.Stations.SelectMany(s => s.Units).First(u => u.Id == _unit).SequenceGeneration?.Enabled == true;
        if (!automatic && copy.Sequences.Any(s => s.UnitId == _unit && s.Steps.Any(step => step.Action != SequenceStepAction.Complete)))
            return T("Layout.Belt.Manual");

        var preview = UnitSequenceGenerationWorkflow.Preview(copy, automatic ? null : _unit);
        if (preview is null) return null;
        if (preview.RejectionNotice is { } rejection) return rejection;
        var lines = preview.RemovedStepNames.Concat(preview.DuplicateStepNames).Select(name => "− " + name)
            .Concat(preview.ChangedStepNames.Select(name => T("Layout.Belt.Changed") + " · " + name))
            .Concat(preview.AddedStepNames.Select(name => "+ " + name))
            .Concat(preview.RouteChanges).ToArray();
        return lines.Length == 0 ? T("Layout.Belt.Unchanged") : string.Join(Environment.NewLine, lines);
    }
}
