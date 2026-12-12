using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Channels;
using System.Globalization;
using System.Collections.ObjectModel;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>One position's setup draft; the containing material settings owner commits it.</summary>
internal sealed class MaterialHandlingPositionDraft : MaterialPositionSettingsViewModel
{
    private string? _slotKind;
    private readonly MachineProjectDocument? _project;
    private string _initialCountText = "";
    private bool _useSamplePlan;

    internal MaterialHandlingPositionDraft(MachineLayoutDefinition layout, LayoutComponentDefinition component, IReadOnlyList<MachineUnitDefinition> units, MachineProjectDocument project)
        : base(layout, component, units, project)
    {
        _project = project;
        Slots = component.MaterialSlots?.Copy() ?? new MaterialSlotDefinition();
        _slotKind = component.MaterialSlots?.Kind.ToString();
        RowsText = Slots.Rows.ToString(CultureInfo.CurrentCulture);
        ColumnsText = Slots.Columns.ToString(CultureInfo.CurrentCulture);
        InitialCountText = Slots.InitialCount.ToString(CultureInfo.CurrentCulture);
        UseSamplePlan = Slots.SampleCameraIds is not null;
        PitchXText = Slots.PitchX.ToString(CultureInfo.CurrentCulture);
        PitchYText = Slots.PitchY.ToString(CultureInfo.CurrentCulture);
        FirstHeightText = Slots.FirstHeight.ToString(CultureInfo.CurrentCulture);
        SlotPitchText = Slots.SlotPitch.ToString(CultureInfo.CurrentCulture);
        Axes = [new("", OpenVisionLanguageService.T("MaterialSlots.None")), .. (project?.Axes ?? []).Select(axis => new LayoutPropertyOption(axis.Id, axis.Name))];
        Inputs = [new("", OpenVisionLanguageService.T("MaterialSlots.None")), .. (project?.Channels ?? []).Where(channel => channel.Kind == ChannelKind.DigitalInput).Select(channel => new LayoutPropertyOption(channel.Id, channel.Name))];
        Robots = [new("", OpenVisionLanguageService.T("MaterialSlots.None")), .. (project?.Devices ?? []).Where(device => device.Robot is not null).Select(device => new LayoutPropertyOption(device.Id, device.Name))];
    }

    public MaterialSlotDefinition Slots { get; }
    public string RowsText { get; set; }
    public string ColumnsText { get; set; }
    public string InitialCountText
    {
        get => _initialCountText;
        set
        {
            if (!SetProperty(ref _initialCountText, value)) return;
            if (!int.TryParse(value, out int count) || count is < 0 or > 100) return;
            while (Samples.Count > count) Samples.RemoveAt(Samples.Count - 1);
            while (Samples.Count < count)
                Samples.Add(new(Samples.Count + 1, Slots.SampleCameraIds?.ElementAtOrDefault(Samples.Count) ?? "", SampleChoices));
        }
    }
    public bool UseSamplePlan { get => _useSamplePlan; set => SetProperty(ref _useSamplePlan, value); }
    public ObservableCollection<MaterialSampleDraft> Samples { get; } = [];
    private IReadOnlyList<LayoutPropertyOption> SampleChoices => [new("", OpenVisionLanguageService.T("MaterialSlots.NormalSample")), new("*", OpenVisionLanguageService.T("MaterialSlots.AllNg")),
        .. (_project?.Devices ?? []).Where(device => device.Camera is not null).Select(device => new LayoutPropertyOption(device.Id, device.Name))];
    public string PitchXText { get; set; }
    public string PitchYText { get; set; }
    public string FirstHeightText { get; set; }
    public string SlotPitchText { get; set; }
    public string? SlotKind
    {
        get => _slotKind;
        set
        {
            if (!SetProperty(ref _slotKind, string.IsNullOrEmpty(value) ? null : value)) return;
            OnPropertyChanged(nameof(HasSlots));
            OnPropertyChanged(nameof(IsBuffer));
            OnPropertyChanged(nameof(IsOtherPosition));
        }
    }
    public override bool HasSlots => SlotKind is not null;
    public override bool IsBuffer => SlotKind == nameof(MaterialSlotKind.Buffer);
    public bool IsOtherPosition => !IsBuffer;
    public IReadOnlyList<LayoutPropertyOption> SlotKinds => [new("", OpenVisionLanguageService.T("MaterialSlots.Legacy")),
        .. Enum.GetValues<MaterialSlotKind>().Select(kind => new LayoutPropertyOption(kind.ToString(), OpenVisionLanguageService.T("MaterialSlots." + kind)))];
    public IReadOnlyList<LayoutPropertyOption> Axes { get; }
    public IReadOnlyList<LayoutPropertyOption> Inputs { get; }
    public IReadOnlyList<LayoutPropertyOption> Robots { get; }
    public string? ReceivingUnitId
    {
        get => Slots.ReceivingUnitId;
        set
        {
            if (Slots.ReceivingUnitId == value) return;
            Slots.ReceivingUnitId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ReceivingUnitName));
        }
    }
    public string? ReceivingRobotId
    {
        get => Slots.ReceivingRobotId;
        set
        {
            if (Slots.ReceivingRobotId == value) return;
            Slots.ReceivingRobotId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ReceivingRobotName));
        }
    }
    public override string ReceivingUnitName => DisplayOrNone(Units.FirstOrDefault(unit => unit.Id == ReceivingUnitId)?.Name);
    public override string ReceivingRobotName => DisplayOrNone(Robots.FirstOrDefault(robot => robot.Id.Length > 0 && robot.Id == ReceivingRobotId)?.DisplayName);

    private static string DisplayOrNone(string? name) => string.IsNullOrWhiteSpace(name) ? OpenVisionLanguageService.T("MaterialSlots.None") : name;

    internal override void RefreshReceivingNames()
    {
        OnPropertyChanged(nameof(ReceivingUnitName));
        OnPropertyChanged(nameof(ReceivingRobotName));
    }

    public override MaterialSlotDefinition? BuildSlots()
    {
        if (SlotKind is null) return null;
        Slots.Kind = Enum.Parse<MaterialSlotKind>(SlotKind);
        Slots.Rows = IsBuffer ? 1 : int.TryParse(RowsText, out int rows) ? rows : -1;
        Slots.Columns = int.TryParse(ColumnsText, out int columns) ? columns : -1;
        Slots.InitialCount = IsBuffer && Slots.Columns > 1 ? 0 : int.TryParse(InitialCountText, out int count) ? count : -1;
        Slots.PitchX = double.TryParse(PitchXText, out double px) ? px : double.NaN;
        Slots.PitchY = double.TryParse(PitchYText, out double py) ? py : double.NaN;
        Slots.FirstHeight = double.TryParse(FirstHeightText, out double first) ? first : double.NaN;
        Slots.SlotPitch = double.TryParse(SlotPitchText, out double pitch) ? pitch : double.NaN;
        Slots.SampleCameraIds = UseSamplePlan && !IsBuffer ? Samples.Select(sample => sample.CameraId).ToArray() : null;
        Slots.AxisId = EmptyToNull(Slots.AxisId);
        Slots.PresentInputId = EmptyToNull(Slots.PresentInputId);
        Slots.TransferInputId = EmptyToNull(Slots.TransferInputId);
        Slots.RetractedInputId = EmptyToNull(Slots.RetractedInputId);
        Slots.ConfirmationInputId = EmptyToNull(Slots.ConfirmationInputId);
        Slots.ReceivingRobotId = EmptyToNull(Slots.ReceivingRobotId);
        Slots.ReceivingUnitId = EmptyToNull(Slots.ReceivingUnitId);
        return Slots;
    }
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

public sealed class MaterialSampleDraft(int ordinal, string cameraId, IReadOnlyList<LayoutPropertyOption> choices)
{
    public string Name => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialSlots.SampleFormat"), ordinal);
    public string CameraId { get; set; } = cameraId;
    public IReadOnlyList<LayoutPropertyOption> Choices { get; } = choices;
}
