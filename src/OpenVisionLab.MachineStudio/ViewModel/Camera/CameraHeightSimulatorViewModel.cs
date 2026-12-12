using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record HeightSimPreset(string Key, string Label, double Dz, double TiltDeg, double ExtraInvalidPercent);

/// <summary>
/// 역할: 3D 카메라의 "높이맵 편차 · 판정 시뮬레이터"(spec5 3D 컨트롤) 상태 · 입력 검증 · 계산 결과를 화면에 낸다.
/// 상태: 값은 모두 미리보기다. 레시피에 쓰는 것은 [레시피에 적용]의 판정 기준 3값(Nominal · Tol · 최대 무효 비율)뿐이고 슬라이더 값은 저장하지 않는다. 입력이 바뀌면 판정 · 그림 · 눈금이 바로 다시 계산된다. 판정 기준 입력이 틀리면 마지막 유효 값으로 계산을 유지한다. 미적용 기준 편집이 있으면 레시피가 바뀌어도 덮어쓰지 않는다.
/// 연관 클래스: HeightSimulatorModel(순수 계산), CameraCommissioningViewModel(HeightSimulator 속성으로 만들고 카메라 · 프레임이 바뀔 때 Refresh 호출).
/// </summary>
public sealed class CameraHeightSimulatorViewModel : ViewModelBase
{
    public const double DzMin = -2, DzMax = 2, DzStep = 0.1;
    public const double TiltMin = -5, TiltMax = 5, TiltStep = 0.5;
    public const double InvalidMin = 0, InvalidMax = 50, InvalidStep = 5;
    private const double DefaultNominal = 5, DefaultTol = 1, DefaultMaxInvalid = CameraImageJudgmentDefinition.DefaultMaxInvalidRatio;
    private const string HeightPixelFormat = "HeightMapFloat32LE";

    private readonly Func<bool> _isSelectedCamera3D;
    private readonly Func<NumericalCameraInput?> _capturedInput;
    private readonly Func<double?> _pitchMm;
    private readonly Func<DeviceDefinition?> _selectedCamera;
    private readonly Func<Action, bool>? _applyDefinitionChange;
    private readonly Func<bool> _canEdit;
    private readonly Action<string> _notify;
    private readonly Action _markProjectChanged;
    private string? _syncedCameraId;
    private (double Nominal, double Tol, double MaxInvalid) _syncedRecipe = (DefaultNominal, DefaultTol, DefaultMaxInvalid);
    private NumericalCameraInput? _lastInput;
    private double? _lastPitch;
    private bool _lastAvailable;
    private HeightSimSource _source = HeightSimulatorModel.ReferencePlane();
    private bool _isReferencePlane, _usesExample, _topRange = true, _showDeviationView = true, _batching;
    private double _dz, _tilt, _invalid;
    private double _nominal = DefaultNominal, _tol = DefaultTol, _maxInvalid = DefaultMaxInvalid;
    private string _nominalText = "10", _tolText = "0.5", _maxInvalidText = "0.4";
    private string _nominalError = string.Empty, _tolError = string.Empty, _maxInvalidError = string.Empty;
    private HeightSimResult? _result;
    private BitmapSource? _preview;
    private string _scaleText = string.Empty;

    // 선택 인자(selectedCamera 이하)가 없으면 선택 카메라가 없는 것과 같아 [레시피에 적용]은 실행할 수 없다.
    internal CameraHeightSimulatorViewModel(Func<bool> isSelectedCamera3D, Func<NumericalCameraInput?> capturedInput, Func<double?> pitchMm,
        Func<DeviceDefinition?>? selectedCamera = null, Func<Action, bool>? applyDefinitionChange = null, Func<bool>? canEdit = null,
        Action<string>? notify = null, Action? markProjectChanged = null)
    {
        _isSelectedCamera3D = isSelectedCamera3D ?? throw new ArgumentNullException(nameof(isSelectedCamera3D));
        _capturedInput = capturedInput ?? throw new ArgumentNullException(nameof(capturedInput));
        _pitchMm = pitchMm ?? throw new ArgumentNullException(nameof(pitchMm));
        _selectedCamera = selectedCamera ?? (() => null);
        _applyDefinitionChange = applyDefinitionChange;
        _canEdit = canEdit ?? (() => true);
        _notify = notify ?? (_ => { });
        _markProjectChanged = markProjectChanged ?? (() => { });
        Presets = BuildPresets();
        // 시안 r50HeightPreset: [정상 평탄면]은 촬영 원본의 결함을 빼고 보도록 기준 평면(10 mm)도 함께 고른다. [촬영 원본으로 보기]로 돌아가면 원본 결함이 다시 보인다.
        ApplyPresetCommand = new RelayCommand(value =>
        {
            if (value is not HeightSimPreset preset) return;
            SelectedPreset = preset;
            if (preset.Key == "Normal") IsReferencePlane = true;
        });
        ShowCaptureOriginalCommand = new RelayCommand(_ => IsReferencePlane = false, _ => IsReferencePlane);
        ShowDeviationViewCommand = new RelayCommand(_ => ShowDeviationView = true);
        ShowOriginalViewCommand = new RelayCommand(_ => ShowDeviationView = false);
        RestoreCommand = new RelayCommand(_ => Restore());
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanApply);
        _syncedCameraId = _selectedCamera()?.Id;
        _syncedRecipe = RecipeCriteria;
        (_nominalText, _tolText, _maxInvalidText) = (Format(_syncedRecipe.Nominal), Format(_syncedRecipe.Tol), Format(_syncedRecipe.MaxInvalid));
        (_nominal, _tol, _maxInvalid) = _syncedRecipe;
        Recompute(readSource: true);
    }

    public IReadOnlyList<HeightSimPreset> Presets { get; private set; }
    public ICommand ApplyPresetCommand { get; }
    public ICommand ShowCaptureOriginalCommand { get; }
    public ICommand ShowDeviationViewCommand { get; }
    public ICommand ShowOriginalViewCommand { get; }
    public ICommand RestoreCommand { get; }
    /// <summary>현재 판정 기준 3값을 선택 3D 카메라의 레시피(ImageJudgment)에 쓴다. 실행할 수 없는 이유는 ApplyDisabledReason.</summary>
    public ICommand ApplyCommand { get; }

    public bool IsAvailable => _isSelectedCamera3D() && _capturedInput()?.Frame.RawRaster is null;
    private DeviceDefinition? Target => IsAvailable ? _selectedCamera() : null;
    private bool CanApply => Target?.Camera is not null && _canEdit() && !HasCriteriaError;
    private (double Nominal, double Tol, double MaxInvalid) RecipeCriteria => _selectedCamera()?.Camera?.ImageJudgment is { } judgment
        ? (judgment.HeightNominalMillimeters ?? DefaultNominal, judgment.HeightToleranceMillimeters ?? DefaultTol, judgment.MaxInvalidRatio ?? DefaultMaxInvalid)
        : (DefaultNominal, DefaultTol, DefaultMaxInvalid);
    private bool IsSyncedWithRecipe => !HasCriteriaError && (_nominal, _tol, _maxInvalid) == RecipeCriteria;
    public string ApplyDisabledReason => Target?.Camera is null ? OpenVisionLanguageService.T("S1Z.HeightSim.ApplyBlockedNot3D")
        : !_canEdit() ? OpenVisionLanguageService.T("S1Z.HeightSim.ApplyBlockedLocked")
        : HasCriteriaError ? OpenVisionLanguageService.T("S1Z.HeightSim.ApplyBlockedInput") : string.Empty;
    public string SyncText => OpenVisionLanguageService.T(IsSyncedWithRecipe ? "Vision.SyncedWithRecipe" : "S1Z.HeightSim.SyncPending");

    // 기준 선택
    public bool IsReferencePlane
    {
        get => _isReferencePlane;
        set
        {
            if (_isReferencePlane == value) return;
            _isReferencePlane = value;
            OnPropertyChanged(nameof(IsReferencePlane));
            OnPropertyChanged(nameof(IsCaptureOriginal));
            Recompute(readSource: true);
            ((RelayCommand)ShowCaptureOriginalCommand).RaiseCanExecuteChanged();
        }
    }

    public bool IsCaptureOriginal { get => !_isReferencePlane; set => IsReferencePlane = !value; }
    /// <summary>촬영 원본을 골랐지만 높이맵이 없어 10 mm 평탄면 예시로 대신하는 중.</summary>
    public bool UsesExample => _usesExample;
    public string ExampleNote => _usesExample ? OpenVisionLanguageService.T("S1W.HeightSim.ExampleNote") : string.Empty;
    public string ReferenceNote => _isReferencePlane ? OpenVisionLanguageService.T("S1W.HeightSim.ReferenceNote") : string.Empty;

    // 프리셋
    public HeightSimPreset? SelectedPreset
    {
        get => Presets.FirstOrDefault(p => Same(p.Dz, _dz) && Same(p.TiltDeg, _tilt) && Same(p.ExtraInvalidPercent, _invalid));
        set
        {
            if (value is null) return;
            _batching = true;
            try { Dz = value.Dz; TiltDeg = value.TiltDeg; ExtraInvalidPercent = value.ExtraInvalidPercent; }
            finally { _batching = false; }
            Recompute(readSource: false);
        }
    }

    /// <summary>
    /// 비전 설정 [예시] 콤보가 양방향으로 묶는 값(사용자 결정 2026-12-05: 예시 단추 4개 → 콤보 하나).
    /// 읽으면 지금 값과 같은 예시(SelectedPreset, 직접 바꾼 값이면 null)이고, 콤보에서 고르면 예전 단추와 같은 ApplyPresetCommand를 실행한다.
    /// 콤보는 사용자가 고를 때만 값을 쓰고, 목록을 새로 만들 때 콤보가 쓰는 null은 무시한다.
    /// </summary>
    public HeightSimPreset? PresetChoice
    {
        get => SelectedPreset;
        set { if (value is not null) ApplyPresetCommand.Execute(value); }
    }

    // 슬라이더(범위 밖은 클램프)
    public double Dz { get => _dz; set => SetSlider(ref _dz, value, DzMin, DzMax, nameof(Dz), nameof(DzText)); }
    public double TiltDeg { get => _tilt; set => SetSlider(ref _tilt, value, TiltMin, TiltMax, nameof(TiltDeg), nameof(TiltText)); }
    public double ExtraInvalidPercent { get => _invalid; set => SetSlider(ref _invalid, value, InvalidMin, InvalidMax, nameof(ExtraInvalidPercent), nameof(InvalidText)); }
    public string DzText => HeightSimulatorModel.Short(_dz) + " mm";
    public string TiltText => HeightSimulatorModel.Short(_tilt) + " °";
    public string InvalidText => HeightSimulatorModel.Short(_invalid) + " %";
    public double DzMinimum => DzMin;
    public double DzMaximum => DzMax;
    public double DzSmallChange => DzStep;
    public double TiltMinimum => TiltMin;
    public double TiltMaximum => TiltMax;
    public double TiltSmallChange => TiltStep;
    public double InvalidMinimum => InvalidMin;
    public double InvalidMaximum => InvalidMax;
    public double InvalidSmallChange => InvalidStep;

    // 내장 높이 판정 기준(문자열 입력)
    public string NominalText { get => _nominalText; set => SetCriteria(ref _nominalText, value, 0); }
    public string TolText { get => _tolText; set => SetCriteria(ref _tolText, value, 1); }
    public string MaxInvalidText { get => _maxInvalidText; set => SetCriteria(ref _maxInvalidText, value, 2); }
    public string NominalError => _nominalError;
    public string TolError => _tolError;
    public string MaxInvalidError => _maxInvalidError;
    public bool HasCriteriaError => _nominalError.Length + _tolError.Length + _maxInvalidError.Length > 0;

    // 판정
    public HeightVerdictKind VerdictKind => _result?.Verdict ?? HeightVerdictKind.Unmeasurable;
    public string VerdictText => !IsAvailable ? string.Empty : OpenVisionLanguageService.T(VerdictKind switch
    {
        HeightVerdictKind.Ok => "S1W.HeightSim.VerdictOk",
        HeightVerdictKind.Ng => "S1W.HeightSim.VerdictNg",
        _ => "S1W.HeightSim.VerdictUnmeasurable"
    });
    public string VerdictSubtitle => !IsAvailable ? string.Empty : string.Format(OpenVisionLanguageService.T("S1W.HeightSim.VerdictSubtitle"), G(_nominal), G(_tol));
    public string UnmeasurableNote => IsAvailable && VerdictKind == HeightVerdictKind.Unmeasurable ? OpenVisionLanguageService.T("S1W.HeightSim.UnmeasurableNote") : string.Empty;
    public double MaxDeviationMm => _result?.MaxDeviation ?? double.NaN;
    public double MeanHeightMm => _result?.MeanHeight ?? double.NaN;
    public double InvalidRatio => _result?.InvalidRatio ?? 0;
    public int InvalidCount => _result?.InvalidCount ?? 0;
    public string MetricsText => _result is null ? string.Empty : string.Format(OpenVisionLanguageService.T("S1W.HeightSim.Metrics"),
        HeightSimulatorModel.Short(_result.MaxDeviation), HeightSimulatorModel.Short(_result.MeanHeight),
        HeightSimulatorModel.Short(_result.InvalidRatio * 100), _result.InvalidCount);

    // 색 범위 · 그림 · 보기
    public bool IsTopRange { get => _topRange; set { if (_topRange == value) return; _topRange = value; OnPropertyChanged(nameof(IsTopRange)); OnPropertyChanged(nameof(IsFullRange)); Recompute(readSource: false); } }
    public bool IsFullRange { get => !_topRange; set => IsTopRange = !value; }
    public string ScaleText => _scaleText;
    public BitmapSource? Preview => _preview;
    public bool ShowDeviationView { get => _showDeviationView; set { if (_showDeviationView == value) return; _showDeviationView = value; OnPropertyChanged(nameof(ShowDeviationView)); Recompute(readSource: false); } }
    // 2D 카메라 영상 도구줄(시안 24 r50-image-toolbar) 표시 상태. 저장하지 않으며 영상 처리에는 아직 연결하지 않았다.
    private bool _show2DCaptureOriginal;
    // 시안 23: 결과 오버레이 체크는 처음부터 켜져 있다. 화면 기본값일 뿐 저장하지 않는다.
    private bool _showResultOverlay = true;
    public bool Show2DCaptureOriginal { get => _show2DCaptureOriginal; set { if (_show2DCaptureOriginal == value) return; _show2DCaptureOriginal = value; OnPropertyChanged(nameof(Show2DCaptureOriginal)); OnPropertyChanged(nameof(Show2DConditionPreview)); } }
    public bool Show2DConditionPreview { get => !_show2DCaptureOriginal; set => Show2DCaptureOriginal = !value; }
    public bool ShowResultOverlay { get => _showResultOverlay; set { if (_showResultOverlay == value) return; _showResultOverlay = value; OnPropertyChanged(nameof(ShowResultOverlay)); } }

    /// <summary>선택 카메라 · 레시피 · 프레임이 바뀌었을 때 CameraCommissioningViewModel이 부른다. 기준 입력을 레시피에 맞추고, 입력(원본 높이)이 그대로면 다시 읽지 않는다.</summary>
    internal void Refresh()
    {
        var criteriaChanged = SyncRecipe();
        var available = IsAvailable;
        var input = available ? _capturedInput() : null;
        var pitch = available ? _pitchMm() : null;
        if (available == _lastAvailable && ReferenceEquals(input, _lastInput) && pitch == _lastPitch)
        {
            if (criteriaChanged) Recompute(readSource: false);
            else RaiseApplyState();
            return;
        }
        Recompute(readSource: true);
    }

    // 카메라가 바뀌면 기준 입력을 그 카메라의 레시피 값으로 맞추고, 같은 카메라의 레시피가 바뀌면 미적용 편집이 없을 때만 따라간다. 입력을 바꿨으면 true.
    private bool SyncRecipe()
    {
        var cameraId = _selectedCamera()?.Id;
        var recipe = RecipeCriteria;
        var cameraChanged = cameraId != _syncedCameraId;
        var follow = cameraChanged || recipe != _syncedRecipe && !HasCriteriaError && (_nominal, _tol, _maxInvalid) == _syncedRecipe;
        _syncedCameraId = cameraId;
        _syncedRecipe = recipe;
        if (!follow) return false;
        SetCriteriaTexts(recipe);
        return true;
    }

    private void SetCriteriaTexts((double Nominal, double Tol, double MaxInvalid) values)
    {
        var batching = _batching;
        _batching = true;
        try { NominalText = Format(values.Nominal); TolText = Format(values.Tol); MaxInvalidText = Format(values.MaxInvalid); }
        finally { _batching = batching; }
    }

    private void RaiseApplyState()
    {
        OnPropertyChanged(nameof(SyncText));
        OnPropertyChanged(nameof(ApplyDisabledReason));
        ((RelayCommand)ApplyCommand).RaiseCanExecuteChanged();
    }

    private void Apply()
    {
        if (!CanApply || Target?.Camera is not { } camera) return;
        var (nominal, tol, maxInvalid) = (_nominal, _tol, _maxInvalid);
        if (IsSyncedWithRecipe)
        {
            _notify(OpenVisionLanguageService.T("R234.SameCriteria"));
            return;
        }
        void Change()
        {
            var judgment = camera.ImageJudgment ??= new CameraImageJudgmentDefinition();
            judgment.HeightNominalMillimeters = nominal;
            judgment.HeightToleranceMillimeters = tol;
            judgment.MaxInvalidRatio = maxInvalid;
        }
        if (_applyDefinitionChange is { } apply)
        {
            if (!apply(Change)) return;
        }
        else
        {
            Change();
            _markProjectChanged();
        }
        Refresh();
    }

    private static string Format(double value) => value.ToString("R", System.Globalization.CultureInfo.CurrentCulture);

    internal void RefreshLocalization()
    {
        Presets = BuildPresets();
        foreach (var name in new[]
        {
            nameof(Presets), nameof(SelectedPreset), nameof(PresetChoice), nameof(ApplyDisabledReason), nameof(SyncText), nameof(ExampleNote), nameof(ReferenceNote),
            nameof(VerdictText), nameof(VerdictSubtitle), nameof(UnmeasurableNote), nameof(MetricsText), nameof(ScaleText),
            nameof(NominalError), nameof(TolError), nameof(MaxInvalidError)
        }) OnPropertyChanged(name);
        Recompute(readSource: false);
    }

    private void SetSlider(ref double field, double value, double min, double max, string name, string textName)
    {
        var clamped = double.IsNaN(value) ? 0 : Math.Round(Math.Clamp(value, min, max), 6);
        if (field == clamped) return;
        field = clamped;
        OnPropertyChanged(name);
        OnPropertyChanged(textName);
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(PresetChoice));
        Recompute(readSource: false);
    }

    // index 0 Nominal · 1 Tol · 2 최대 무효 비율. 틀린 입력은 오류 문구만 내고 마지막 유효 값으로 계산을 유지한다.
    private void SetCriteria(ref string field, string? value, int index)
    {
        field = value ?? string.Empty;
        string error = string.Empty;
        if (!NumericExpression.TryEvaluate(field, out var number) || !double.IsFinite(number)) error = T("NotNumber");
        else if (index == 1 && number <= 0) error = T("TolRange");
        else if (index == 2 && number is < 0 or > 1) error = T("RatioRange");
        else if (index == 0) _nominal = number;
        else if (index == 1) _tol = number;
        else _maxInvalid = number;
        switch (index)
        {
            case 0: _nominalError = error; OnPropertyChanged(nameof(NominalText)); OnPropertyChanged(nameof(NominalError)); break;
            case 1: _tolError = error; OnPropertyChanged(nameof(TolText)); OnPropertyChanged(nameof(TolError)); break;
            default: _maxInvalidError = error; OnPropertyChanged(nameof(MaxInvalidText)); OnPropertyChanged(nameof(MaxInvalidError)); break;
        }
        OnPropertyChanged(nameof(HasCriteriaError));
        if (error.Length == 0) Recompute(readSource: false);
        if (!_batching) RaiseApplyState();
    }

    private void Restore()
    {
        _batching = true;
        try
        {
            Dz = 0; TiltDeg = 0; ExtraInvalidPercent = 0;
            _isReferencePlane = false;
            OnPropertyChanged(nameof(IsReferencePlane)); OnPropertyChanged(nameof(IsCaptureOriginal));
            SetCriteriaTexts(RecipeCriteria);
        }
        finally { _batching = false; }
        Recompute(readSource: true);
        ((RelayCommand)ShowCaptureOriginalCommand).RaiseCanExecuteChanged();
    }

    private void Recompute(bool readSource)
    {
        if (_batching) return;
        if (readSource) ReadSource();
        if (!IsAvailable)
        {
            _result = null; _preview = null; _scaleText = string.Empty;
        }
        else
        {
            var modified = HeightSimulatorModel.Transform(_source, _dz, _tilt, _invalid);
            _result = HeightSimulatorModel.Judge(modified, _nominal, _tol, _maxInvalid);
            // 촬영 원본 보기는 그림만 변형 전 높이를 보이고 판정은 변형 결과 그대로다.
            var shown = _showDeviationView ? modified : HeightSimulatorModel.Transform(_source, 0, 0, 0);
            var (low, high) = HeightSimulatorModel.ColorRange(shown, _nominal, _topRange);
            var bitmap = BitmapSource.Create(_source.Width, _source.Height, 96, 96, PixelFormats.Bgra32, null,
                HeightSimulatorModel.RenderBgra(shown, _source.Width, low, high), _source.Width * 4);
            bitmap.Freeze();
            _preview = bitmap;
            _scaleText = $"{low.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} — {high.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} mm · "
                + string.Format(OpenVisionLanguageService.T("S1G.InvalidPixelCount"), shown.Count(static h => !double.IsFinite(h)));
        }
        foreach (var name in new[]
        {
            nameof(IsAvailable), nameof(UsesExample), nameof(ExampleNote), nameof(ReferenceNote), nameof(VerdictKind), nameof(VerdictText),
            nameof(VerdictSubtitle), nameof(UnmeasurableNote), nameof(MaxDeviationMm), nameof(MeanHeightMm), nameof(InvalidRatio), nameof(InvalidCount),
            nameof(MetricsText), nameof(ScaleText), nameof(Preview), nameof(SelectedPreset), nameof(PresetChoice)
        }) OnPropertyChanged(name);
        RaiseApplyState();
    }

    private void ReadSource()
    {
        _lastAvailable = IsAvailable;
        _lastInput = _lastAvailable ? _capturedInput() : null;
        _lastPitch = _lastAvailable ? _pitchMm() : null;
        if (!_isReferencePlane && _lastInput is { Frame.PixelFormat: HeightPixelFormat } input && input.Samples.Count == input.Frame.Width * input.Frame.Height && input.Frame.Width > 0)
        {
            var pitch = _lastPitch is { } p && double.IsFinite(p) && p > 0 ? p : HeightSimulatorModel.PlanePitchMm;
            _source = new([.. input.Samples], input.Frame.Width, input.Frame.Height, pitch);
            _usesExample = false;
            return;
        }
        _source = HeightSimulatorModel.ReferencePlane();
        _usesExample = !_isReferencePlane;
    }

    private static HeightSimPreset[] BuildPresets() =>
    [
        new("Normal", OpenVisionLanguageService.T("S1W.HeightSim.PresetNormal"), 0, 0, 0),
        new("Lift", OpenVisionLanguageService.T("S1W.HeightSim.PresetLift"), 0.8, 0, 0),
        new("Tilt", OpenVisionLanguageService.T("S1W.HeightSim.PresetTilt"), 0, 2.5, 0),
        new("Invalid", OpenVisionLanguageService.T("S1W.HeightSim.PresetInvalid"), 0, 0, 50)
    ];

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-9;
    private static string G(double value) => value.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
    private static string T(string key) => OpenVisionLanguageService.T("S1W.HeightSim.Err" + key);
}
