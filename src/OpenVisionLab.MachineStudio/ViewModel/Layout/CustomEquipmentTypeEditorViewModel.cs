using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Layouts;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record CustomEquipmentOption(string Id, string Text);
public sealed record RegisteredCustomEquipmentType(CustomEquipmentTypeDefinition Definition, string Category, string Action);

public sealed class CustomEquipmentSignalDraft(string label, string fallback)
{
    public string Label { get; } = label;
    public string Fallback { get; } = fallback;
    public string Text { get; set; } = fallback;
}

public sealed class CustomEquipmentTypeEditorViewModel : ViewModelBase
{
    private static readonly (string Id, string Korean)[] Categories =
    [
        ("drive", "축"), ("act", "액추에이터"), ("sens", "센서"), ("conv", "이송"),
        ("vis", "비전"), ("out", "표시·출력"), ("gen", "범용")
    ];
    private readonly Func<IReadOnlyList<CustomEquipmentTypeDefinition>> _types;
    private readonly Action<CustomEquipmentTypeDefinition> _register;
    private readonly Action<CustomEquipmentTypeDefinition> _remove;
    private readonly Func<bool> _canEdit;
    private bool _isOpen;
    private string _name = string.Empty;
    private string _category = "gen";
    private CustomEquipmentAction _action;
    private string _description = string.Empty;
    private string _motionText = "1";
    private string _pointsText = string.Empty;
    private string _errorText = string.Empty;
    private IReadOnlyList<CustomEquipmentSignalDraft> _signals = [];

    public CustomEquipmentTypeEditorViewModel(
        Func<IReadOnlyList<CustomEquipmentTypeDefinition>> types,
        Action<CustomEquipmentTypeDefinition> register,
        Action<CustomEquipmentTypeDefinition> remove,
        Func<bool> canEdit)
    {
        _types = types;
        _register = register;
        _remove = remove;
        _canEdit = canEdit;
        OpenCommand = new RelayCommand(_ => Open(), _ => _canEdit());
        SaveCommand = new RelayCommand(_ => Save(), _ => IsOpen && _canEdit());
        CloseCommand = new RelayCommand(_ => Close());
        RemoveCommand = new RelayCommand(parameter =>
        {
            if (parameter is CustomEquipmentTypeDefinition type && IsOpen && _canEdit())
            {
                _remove(type);
                OnPropertyChanged(nameof(RegisteredTypes));
            }
        });
    }

    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand RemoveCommand { get; }
    public bool IsOpen
    {
        get => _isOpen;
        private set { if (SetProperty(ref _isOpen, value)) ((RelayCommand)SaveCommand).RaiseCanExecuteChanged(); }
    }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Category { get => _category; set => SetProperty(ref _category, value); }
    public string Description { get => _description; set => SetProperty(ref _description, value); }
    public string MotionText { get => _motionText; set => SetProperty(ref _motionText, value); }
    public string PointsText { get => _pointsText; set => SetProperty(ref _pointsText, value); }
    public string ErrorText { get => _errorText; private set => SetProperty(ref _errorText, value); }
    public CustomEquipmentAction Action
    {
        get => _action;
        set { if (SetProperty(ref _action, value)) RefreshActionFields(); }
    }

    public IReadOnlyList<CustomEquipmentOption> CategoryChoices =>
        Categories.Select(category => new CustomEquipmentOption(category.Id, OpenVisionLanguageService.Tr(category.Korean))).ToArray();
    public IReadOnlyList<KeyValuePair<CustomEquipmentAction, string>> ActionChoices =>
        Enum.GetValues<CustomEquipmentAction>().Select(action => KeyValuePair.Create(action, T("Action." + action))).ToArray();
    public IReadOnlyList<CustomEquipmentSignalDraft> Signals => _signals;
    public bool ShowsMotion => Action == CustomEquipmentAction.Actuator;
    public bool ShowsPoints => Action == CustomEquipmentAction.IoBlock;
    public bool ShowsNoSignals => Action is CustomEquipmentAction.Camera2D or CustomEquipmentAction.HeightSensor3D;
    public IReadOnlyList<RegisteredCustomEquipmentType> RegisteredTypes => _types().Select(type => new RegisteredCustomEquipmentType(
        type, OpenVisionLanguageService.Tr(CategoryName(type.Category)), ActionName(type.Action))).ToArray();

    internal static string CategoryName(string id) => Categories.FirstOrDefault(option => option.Id == id).Korean ?? "범용";
    internal static string ActionName(CustomEquipmentAction action) => T("Action." + action);
    internal void Close() => IsOpen = false;

    private void Open()
    {
        if (!_canEdit()) return;
        Name = Description = string.Empty;
        Category = "gen";
        MotionText = "1";
        PointsText = T("DefaultPoints").Replace("\\n", Environment.NewLine, StringComparison.Ordinal);
        Action = CustomEquipmentAction.Actuator;
        RefreshActionFields();
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(CategoryChoices));
        OnPropertyChanged(nameof(ActionChoices));
        OnPropertyChanged(nameof(RegisteredTypes));
        IsOpen = true;
    }

    private void Save()
    {
        if (!IsOpen || !_canEdit()) return;
        var name = Name.Trim();
        if (name.Length == 0) { ErrorText = T("NameRequired"); return; }
        double? seconds = null;
        if (ShowsMotion)
        {
            if (!TryReadNumber(MotionText.Length == 0 ? "1" : MotionText, out var value) || value > int.MaxValue / 1000.0 - 1)
            {
                ErrorText = T("MotionInvalid");
                return;
            }
            seconds = Math.Max(0.1, value);
        }

        CustomEquipmentIoPoint[]? points = null;
        if (ShowsPoints && !TryReadPoints(PointsText, out points))
        {
            ErrorText = T("PointsInvalid");
            return;
        }

        var signals = Signals.Select(signal => string.IsNullOrWhiteSpace(signal.Text) ? signal.Fallback : signal.Text.Trim()).ToArray();
        _register(new("user-" + Guid.NewGuid().ToString("n"), name, Category, Action, Description.Trim(), signals, seconds, points));
        Close();
    }

    private void RefreshActionFields()
    {
        string[] roles = Action switch
        {
            CustomEquipmentAction.Actuator => ["Command", "Extended", "Retracted", "Return"],
            CustomEquipmentAction.Sensor => ["Detected"],
            CustomEquipmentAction.DigitalOutput => ["Output"],
            CustomEquipmentAction.DigitalInput => ["Input"],
            CustomEquipmentAction.Conveyor => ["Run"],
            CustomEquipmentAction.Axis => ["Servo", "InPosition", "Alarm", "Homed"],
            _ => []
        };
        _signals = roles.Select(role => T("Signal." + role)).Select(name =>
            new CustomEquipmentSignalDraft(string.Format(CultureInfo.CurrentCulture, T("SignalFormat"), name), name)).ToArray();
        OnPropertyChanged(nameof(Signals));
        OnPropertyChanged(nameof(ShowsMotion));
        OnPropertyChanged(nameof(ShowsPoints));
        OnPropertyChanged(nameof(ShowsNoSignals));
    }

    private static bool TryReadPoints(string text, out CustomEquipmentIoPoint[] points)
    {
        var parsed = new List<CustomEquipmentIoPoint>();
        points = [];
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) return false;
            var kind = words[0].ToLowerInvariant() switch
            {
                "출력" or "output" => ChannelKind.DigitalOutput,
                "입력" or "input" => ChannelKind.DigitalInput,
                "아날로그" or "analog" => ChannelKind.AnalogInput,
                _ => (ChannelKind?)null
            };
            if (kind is null) return false;
            if (kind != ChannelKind.AnalogInput)
            {
                parsed.Add(new(string.Join(' ', words[1..]), kind.Value));
                continue;
            }
            if (words.Length < 6 || !TryReadNumber(words[^3], out var minimum) || !TryReadNumber(words[^2], out var maximum)
                || !TryReadNumber(words[^1], out var threshold) || minimum > maximum || threshold < minimum || threshold > maximum)
                return false;
            parsed.Add(new(string.Join(' ', words[1..^4]), kind.Value, words[^4], minimum, maximum, threshold));
        }
        points = parsed.Count == 0 ? [new(T("DefaultOutput"), ChannelKind.DigitalOutput)] : parsed.ToArray();
        return true;
    }

    private static bool TryReadNumber(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);

    private static string T(string key) => OpenVisionLanguageService.T("Equipment.CustomType." + key);
}
