using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>같은 종류의 선택에 한 가지 설정을 미리 보고 적용한다. 다른 필드는 각 장치의 값을 보존한다.</summary>
public sealed class LayoutBatchEditViewModel : ViewModelBase
{
    private readonly MachineLayoutViewModel _layout;
    private readonly MachineProjectDocument _project;
    private readonly (LayoutItem Item, DeviceDefinition Device)[] _targets;
    private readonly bool _sensor;
    private double[] _before = [];
    private string _value = string.Empty;
    private int _field;

    private LayoutBatchEditViewModel(MachineLayoutViewModel layout, MachineProjectDocument project,
        (LayoutItem Item, DeviceDefinition Device)[] targets, bool sensor)
    {
        _layout = layout;
        _project = project;
        _targets = targets;
        _sensor = sensor;
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanApply);
        CancelCommand = new RelayCommand(_ => Reset());
        Reset();
    }

    public RelayCommand ApplyCommand { get; }
    public RelayCommand CancelCommand { get; }
    public string[] Fields => _sensor
        ? [OpenVisionLanguageService.T("R24.Field.onDelay"), OpenVisionLanguageService.T("R24.Field.offDelay")]
        : [OpenVisionLanguageService.T("R24.Field.speed")];

    public int Field
    {
        get => _field;
        set
        {
            if (value >= 0 && value < Fields.Length && SetProperty(ref _field, value)) Reset();
        }
    }

    public string Value
    {
        get => _value;
        set { if (SetProperty(ref _value, value ?? string.Empty)) Refresh(); }
    }

    public string Current => Format("Current", _before.All(v => v == _before[0])
        ? _before[0].ToString(CultureInfo.CurrentCulture) : Format("Mixed"));

    public string Error
    {
        get
        {
            if (_layout.SelectedComponentEditor?.HasPendingInspectorDraft == true) return Format("Conflict");
            if (_value.Length == 0 || TryRead(out _)) return string.Empty;
            return _sensor ? Format("Integer") : Format("Number", 1, 3000);
        }
    }

    public string[] Preview
    {
        get
        {
            var valid = TryRead(out var next);
            return _targets.Select((row, index) =>
                $"{LayoutPlacementImpact.Name(_layout, row.Item)}   {_before[index]}" +
                (valid ? $" → {next}" : string.Empty) + (_sensor ? " ms" : " mm/s")).ToArray();
        }
    }

    public bool CanApply => _layout.CanApplyBatchSettings && ReferenceEquals(this, _layout.BatchEdit) &&
        Error.Length == 0 && TryRead(out var value) && _before.Any(before => before != value);

    internal static LayoutBatchEditViewModel? Create(MachineLayoutViewModel layout, MachineProjectDocument? project, IReadOnlyList<LayoutItem> selection)
    {
        if (project is null || selection.Count < 2) return null;
        var kind = selection[0].Component?.Kind;
        if (kind is not (LayoutComponentKind.DigitalSensor or LayoutComponentKind.Conveyor)) return null;
        var sensor = kind == LayoutComponentKind.DigitalSensor;
        var targets = new List<(LayoutItem, DeviceDefinition)>();
        var bindings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selection)
        {
            if (item.Component?.Kind != kind || item.BehaviorBindingId is not { Length: > 0 } binding || !bindings.Add(binding) ||
                project.Devices.Where(device => device.Id == binding).Take(2).ToArray() is not [var device] ||
                (sensor ? device.Sensor is null : device.Conveyor is null)) return null;
            targets.Add((item, device));
        }
        return new(layout, project, targets.ToArray(), sensor);
    }

    private double Read(DeviceDefinition device) => !_sensor ? device.Conveyor!.SpeedUnitsPerSecond
        : _field == 0 ? device.Sensor!.OnDelayMilliseconds : device.Sensor!.OffDelayMilliseconds;

    private bool TryRead(out double value) =>
        double.TryParse(Value, NumberStyles.Float, CultureInfo.CurrentCulture, out value) &&
        (_sensor ? value is >= 0 and <= 2000 && value == Math.Truncate(value) : value is >= 1 and <= 3000);

    private void Reset()
    {
        _before = _targets.Select(row => Read(row.Device)).ToArray();
        _value = string.Empty;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Current));
        Refresh();
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(Preview));
        ApplyCommand.RaiseCanExecuteChanged();
    }

    private void Apply()
    {
        if (!CanApply || !TryRead(out var value)) return;
        if (!_layout.SelectedItems.SequenceEqual(_targets.Select(row => row.Item)) ||
            _targets.Where((row, index) => row.Item.BehaviorBindingId != row.Device.Id ||
                !_project.Devices.Contains(row.Device) || (_sensor ? row.Device.Sensor is null : row.Device.Conveyor is null) ||
                Read(row.Device) != _before[index]).Any())
        {
            _layout.StatusNotice?.Invoke(Format("Stale"));
            return;
        }
        var changed = _before.Count(old => old != value);
        _layout.ApplyBatchSettings(() =>
        {
            foreach (var (_, device) in _targets)
            {
                if (Read(device) == value) continue;
                if (!_sensor) device.Conveyor!.SpeedUnitsPerSecond = value;
                else
                {
                    if (_field == 0) device.Sensor!.OnDelayMilliseconds = (int)value;
                    else device.Sensor!.OffDelayMilliseconds = (int)value;
                    device.Sensor.UseMillisecondDelays = true;
                }
            }
        });
        _layout.StatusNotice?.Invoke(Format("Saved", changed));
    }

    private static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Batch." + key), args);
}
