using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Edits the persisted scalar initial value of one authored analog channel.
/// Runtime analog state remains owned by the Core/IO/Simulation boundary.
/// </summary>
public sealed class AnalogIoAuthoringViewModel : ViewModelBase, IDisposable
{
    private readonly ChannelDefinition _channel;
    private readonly Action _definitionChanged;
    // 화면에 보일 채널 이름(ScreenNames.ChannelName). 없으면 저장 이름이다. 저장 이름은 Name에 그대로 둔다.
    private readonly string? _shownName;
    private string _initialValueText;
    private string _engineeringUnitText;
    private bool _hasValidationErrors;
    private string _validationMessage = string.Empty;
    private int _disposed;

    public AnalogIoAuthoringViewModel(
        ChannelDefinition channel,
        Action definitionChanged,
        string? shownName = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _shownName = shownName;
        if (channel.Kind is not (ChannelKind.AnalogInput or ChannelKind.AnalogOutput))
        {
            throw new ArgumentException(
                "An analog input or output channel is required.",
                nameof(channel));
        }

        _definitionChanged = definitionChanged ?? throw new ArgumentNullException(nameof(definitionChanged));
        _initialValueText = FormatValue(channel.InitialValue);
        _engineeringUnitText = channel.EngineeringUnit ?? string.Empty;
        Validate();
    }

    public string Id => _channel.Id;
    public string Name => _channel.Name;
    public string DisplayName => !string.IsNullOrWhiteSpace(_shownName) ? _shownName : string.IsNullOrWhiteSpace(Name) ? Id : Name;
    public bool IsInput => _channel.Kind == ChannelKind.AnalogInput;
    public string KindText => OpenVisionLanguageService.T(
        IsInput ? "Io.AnalogInput" : "Io.AnalogOutput",
        IsInput ? "AI" : "AO",
        IsInput ? "AI" : "AO");

    public string InitialValueText
    {
        get => _initialValueText;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            value ??= string.Empty;
            if (string.Equals(_initialValueText, value, StringComparison.Ordinal))
            {
                return;
            }

            _initialValueText = value;
            OnPropertyChanged();
            Validate();
            if (!TryParse(value, out var parsedValue)) return;
            if (_channel.InitialValue == parsedValue)
            {
                return;
            }

            _channel.InitialValue = parsedValue;
            OnPropertyChanged(nameof(InitialValue));
            _definitionChanged();
        }
    }

    public string EngineeringUnitText
    {
        get => _engineeringUnitText;
        set
        {
            if (IsDisposed || !SetProperty(ref _engineeringUnitText, value ?? string.Empty)) return;
            Validate();
            if (!ValidUnit(_engineeringUnitText)) return;
            string? unit = string.IsNullOrWhiteSpace(_engineeringUnitText) ? null : _engineeringUnitText.Trim();
            if (_channel.EngineeringUnit == unit) return;
            _channel.EngineeringUnit = unit;
            _definitionChanged();
        }
    }

    public double InitialValue
    {
        get => _channel.InitialValue;
        set => InitialValueText = FormatValue(value);
    }

    public bool HasValidationErrors
    {
        get => _hasValidationErrors;
        private set => SetProperty(ref _hasValidationErrors, value);
    }

    public string ValidationMessage
    {
        get => _validationMessage;
        private set => SetProperty(ref _validationMessage, value);
    }

    public void RefreshLocalization()
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(KindText));
        Validate();
    }

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    private void Validate()
    {
        if (!TryParse(_initialValueText, out _))
        {
            HasValidationErrors = true;
            ValidationMessage = OpenVisionLanguageService.T("Io.AnalogValueInvalid");
            return;
        }

        if (!ValidUnit(_engineeringUnitText))
        {
            HasValidationErrors = true;
            ValidationMessage = OpenVisionLanguageService.T("Io.EngineeringUnitInvalid");
            return;
        }

        HasValidationErrors = false;
        ValidationMessage = OpenVisionLanguageService.T("Io.AnalogValueValid");
    }

    private static bool ValidUnit(string unit) => unit.Length <= 24 && !unit.Any(character => char.IsControl(character) || character == ';');

    private static bool TryParse(string text, out double value)
    {
        bool parsed = double.TryParse(
                         text,
                         NumberStyles.Float,
                         CultureInfo.CurrentCulture,
                         out value)
                     || double.TryParse(
                         text,
                         NumberStyles.Float,
                         CultureInfo.InvariantCulture,
                         out value);
        return parsed && double.IsFinite(value);
    }

    private static string FormatValue(double value) =>
        value.ToString("R", CultureInfo.CurrentCulture);

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
}
