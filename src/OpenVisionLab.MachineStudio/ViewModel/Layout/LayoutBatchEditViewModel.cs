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
    private readonly LayoutComponentKind _kind;
    private double[] _before = [];
    private string _value = string.Empty;
    private int _field;

    private LayoutBatchEditViewModel(MachineLayoutViewModel layout, MachineProjectDocument project,
        (LayoutItem Item, DeviceDefinition Device)[] targets, LayoutComponentKind kind)
    {
        _layout = layout;
        _project = project;
        _targets = targets;
        _kind = kind;
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanApply);
        CancelCommand = new RelayCommand(_ => Reset());
        Reset();
    }

    public RelayCommand ApplyCommand { get; }
    public RelayCommand CancelCommand { get; }
    public string[] Fields => _kind switch
    {
        LayoutComponentKind.DigitalSensor => [OpenVisionLanguageService.T("R24.Field.onDelay"), OpenVisionLanguageService.T("R24.Field.offDelay")],
        LayoutComponentKind.Camera => [OpenVisionLanguageService.T("Vision.CardLabelExposure"), OpenVisionLanguageService.T("Vision.CardLabelGain")],
        LayoutComponentKind.PneumaticCylinder => [OpenVisionLanguageService.T("Properties.ExtendDuration") + " (ms)", OpenVisionLanguageService.T("Properties.RetractDuration") + " (ms)"],
        _ => [OpenVisionLanguageService.T("R24.Field.speed")]
    };
    public string Unit => _kind switch
    {
        LayoutComponentKind.Camera => _field == 0 ? "µs" : "dB",
        LayoutComponentKind.Conveyor => "mm/s",
        _ => "ms"
    };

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
            return _kind switch
            {
                LayoutComponentKind.DigitalSensor => Format("Integer"),
                LayoutComponentKind.PneumaticCylinder => Format("Travel", _project.Simulation.FixedStepMilliseconds),
                LayoutComponentKind.Camera => _field == 0 ? Format("Exposure") : Format("Number", VirtualCameraDefinition.MinGainDb, VirtualCameraDefinition.MaxGainDb),
                _ => Format("Number", 1, 3000)
            };
        }
    }

    public string[] Preview
    {
        get
        {
            var valid = TryRead(out var next);
            return _targets.Select((row, index) =>
                $"{LayoutPlacementImpact.Name(_layout, row.Item)}   {_before[index]}" +
                (valid ? $" → {next}" : string.Empty) + " " + Unit).ToArray();
        }
    }

    public bool CanApply => _layout.CanApplyBatchSettings && ReferenceEquals(this, _layout.BatchEdit) &&
        Error.Length == 0 && TryRead(out var value) && _before.Any(before => before != value);

    internal static LayoutBatchEditViewModel? Create(MachineLayoutViewModel layout, MachineProjectDocument? project, IReadOnlyList<LayoutItem> selection)
    {
        if (project is null || selection.Count < 2) return null;
        var kind = selection[0].Component?.Kind;
        if (kind is null) return null;
        var targets = new List<(LayoutItem, DeviceDefinition)>();
        var bindings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selection)
        {
            if (item.Component?.Kind != kind || item.BehaviorBindingId is not { Length: > 0 } binding || !bindings.Add(binding) ||
                project.Devices.Where(device => device.Id == binding).Take(2).ToArray() is not [var device] ||
                !Supports(kind.Value, device)) return null;
            targets.Add((item, device));
        }
        return new(layout, project, targets.ToArray(), kind.Value);
    }

    private static bool Supports(LayoutComponentKind kind, DeviceDefinition device) => kind switch
    {
        LayoutComponentKind.DigitalSensor => device.Sensor is not null,
        LayoutComponentKind.Conveyor => device.Conveyor is not null,
        LayoutComponentKind.Camera => device.Camera is not null,
        LayoutComponentKind.PneumaticCylinder => device.Cylinder is not null,
        _ => false
    };

    private double Read(DeviceDefinition device) => _kind switch
    {
        LayoutComponentKind.DigitalSensor => _field == 0 ? device.Sensor!.OnDelayMilliseconds : device.Sensor!.OffDelayMilliseconds,
        LayoutComponentKind.Camera => _field == 0 ? device.Camera!.EffectiveExposureUs : device.Camera!.GainDb ?? 0,
        LayoutComponentKind.PneumaticCylinder => _field == 0 ? device.Cylinder!.ExtendDurationMilliseconds : device.Cylinder!.RetractDurationMilliseconds,
        _ => device.Conveyor!.SpeedUnitsPerSecond
    };

    private bool TryRead(out double value)
    {
        if (!double.TryParse(Value, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) return false;
        return _kind switch
        {
            LayoutComponentKind.DigitalSensor => value is >= 0 and <= 2000 && value == Math.Truncate(value),
            LayoutComponentKind.Camera => _field == 0 ? VirtualCameraDefinition.IsValidExposure(value) : VirtualCameraDefinition.IsValidGain(value),
            LayoutComponentKind.PneumaticCylinder => value is > 0 and <= 600000 && value % _project.Simulation.FixedStepMilliseconds == 0,
            _ => value is >= 1 and <= 3000
        };
    }

    private void Reset()
    {
        _before = _targets.Select(row => Read(row.Device)).ToArray();
        _value = string.Empty;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Unit));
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
                !_project.Devices.Contains(row.Device) || row.Item.Component?.Kind != _kind || !Supports(_kind, row.Device) ||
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
                switch (_kind)
                {
                    case LayoutComponentKind.Camera:
                        if (_field == 0) device.Camera!.ExposureMicroseconds = (int)value;
                        else device.Camera!.GainDb = value;
                        break;
                    case LayoutComponentKind.PneumaticCylinder:
                        if (_field == 0) device.Cylinder!.ExtendDurationMilliseconds = (int)value;
                        else device.Cylinder!.RetractDurationMilliseconds = (int)value;
                        break;
                    case LayoutComponentKind.DigitalSensor:
                        if (_field == 0) device.Sensor!.OnDelayMilliseconds = (int)value;
                        else device.Sensor!.OffDelayMilliseconds = (int)value;
                        device.Sensor.UseMillisecondDelays = true;
                        break;
                    case LayoutComponentKind.Conveyor:
                        device.Conveyor!.SpeedUnitsPerSecond = value;
                        break;
                }
            }
        });
        _layout.StatusNotice?.Invoke(Format("Saved", changed));
    }

    private static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Batch." + key), args);
}
