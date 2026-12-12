namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class SimulationOverlayCardFoldsViewModel : ViewModelBase
{
    private readonly StudioUiPreferenceStore _preferences;
    private SimulationCardFolds _folds = new(false, false, false, false, false);
    private bool _initialized;
    private bool _followWindowWidth;

    internal SimulationOverlayCardFoldsViewModel() : this(StudioUiPreferenceStore.CreateDefault())
    {
    }

    internal SimulationOverlayCardFoldsViewModel(StudioUiPreferenceStore preferences) => _preferences = preferences;

    public bool Summary { get => _folds.Summary; set => Save(_folds with { Summary = value }); }
    public bool Progress { get => _folds.Progress; set => Save(_folds with { Progress = value }); }
    public bool SelectedDevice { get => _folds.SelectedDevice; set => Save(_folds with { SelectedDevice = value }); }
    public bool DeviceList { get => _folds.DeviceList; set => Save(_folds with { DeviceList = value }); }
    public bool RecentCapture { get => _folds.RecentCapture; set => Save(_folds with { RecentCapture = value }); }

    internal void Initialize(bool compact)
    {
        if (_initialized) return;
        var saved = _preferences.Read().SimulationFolds;
        _folds = saved ?? new(false, false, compact, compact, false);
        _followWindowWidth = saved is null;
        _initialized = true;
        RaiseAllPropertiesChanged();
    }

    internal void UpdateWindowWidth(bool compact)
    {
        if (!_initialized || !_followWindowWidth || _folds.SelectedDevice == compact) return;
        _folds = _folds with { SelectedDevice = compact, DeviceList = compact };
        OnPropertyChanged(nameof(SelectedDevice));
        OnPropertyChanged(nameof(DeviceList));
    }

    private void Save(SimulationCardFolds folds)
    {
        if (!_initialized || _folds == folds) return;
        _folds = folds;
        _followWindowWidth = false;
        _preferences.Update(current => current with { SimulationFolds = folds });
        RaiseAllPropertiesChanged();
    }
}
