using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class CaptureParameterEditor : ViewModelBase
{
    private readonly string _name;
    private readonly string _unit;
    private string _value;
    private readonly string? _captionKey;
    public CaptureParameterEditor(string name, string value, string unit, string? captionKey = null, double? minimum = null, double? maximum = null, double? step = null)
    { _name = name; _value = value; _unit = unit; _captionKey = captionKey; Minimum = minimum; Maximum = maximum; Step = step; }
    public string Name => OpenVisionLanguageService.T(_name);
    public string AutomationName => _unit == "%" ? Name + " (%)" : Name;
    // 변동 슬라이더 전용 표시 이름: Name은 레거시 편집 화면과 자동화 이름이 그대로 쓴다.
    public string Caption => OpenVisionLanguageService.T(_captionKey ?? _name);
    public double? Minimum { get; }
    public double? Maximum { get; }
    public double? Step { get; }
    public bool HasRange => Minimum is not null && Maximum is not null;
    public double SliderValue
    {
        get => double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed) ? Math.Clamp(parsed, Minimum ?? parsed, Maximum ?? parsed) : Minimum is > 0 ? Minimum.Value : 0;
        set { Value = Math.Round(value, 6).ToString("G", CultureInfo.InvariantCulture); OnPropertyChanged(nameof(SliderValue)); }
    }
    public string Unit => _unit switch
    {
        "배" => OpenVisionLanguageService.T("Camera.Capture.Unit.Multiplier"),
        "초" => OpenVisionLanguageService.T("Camera.Capture.Unit.Second"),
        _ => _unit
    };
    public string Value { get => _value; set { if (SetProperty(ref _value, value ?? "")) OnPropertyChanged(nameof(SliderValue)); } }
    /// <summary>
    /// 시안 v26 V11: 슬라이더 줄에 마우스 · 포커스가 가면 상태 줄에 보일 한 줄 설명. 슬라이더 아래 늘 보이던 설명 문단(Camera.VariationSliderHint)에서
    /// 이 칸 이름의 첫 낱말로 시작하는 조각만 고른다. 맞는 조각이 없으면 칸 이름을 그대로 쓴다.
    /// </summary>
    public string Hint
    {
        get
        {
            var head = Caption.Split(' ', '(')[0];
            foreach (var part in OpenVisionLanguageService.T("Camera.VariationSliderHint").Split('·'))
            {
                var text = part.Trim();
                if (head.Length > 0 && text.StartsWith(head, StringComparison.OrdinalIgnoreCase)) return text;
            }
            return Caption;
        }
    }
    public override string ToString() => Name;
    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(Unit));
    }
}

public sealed record InspectionOption<T>(T Value, string Label);

/// <summary>Owns camera-scoped capture drafts; Apply changes the recipe without starting acquisition.</summary>
public sealed class CameraCaptureEditorViewModel : ViewModelBase
{
    private const string AppliedNeedsSave = "Camera.Capture.AppliedNeedsSave";
    private readonly Func<bool> _canEdit;
    private readonly Action<CameraImageSourceApplicationResult> _applied;
    private readonly Dictionary<string, Draft> _drafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InspectionDraft> _inspDrafts = new(StringComparer.Ordinal);
    private InspectionDraft _insp = new();
    private MachineProjectDocument _project = new();
    private string? _cameraId;
    private Draft _draft = new();
    private string _statusKey = "Camera.Capture.IndependentHint";
    private object[] _statusArguments = [];

    internal CameraCaptureEditorViewModel(Func<bool> canEdit, Action<CameraImageSourceApplicationResult> applied)
    {
        _canEdit = canEdit;
        _applied = applied;
        PixelInspectionEditor = new CameraPixelInspectionEditorViewModel(() => CanEdit, () => Definition, ApplyPixelInspection);
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanEdit);
        ApplyInspectionCommand = new RelayCommand(_ => ApplyInspection(), _ => CanEdit);
        UseExternalTwoDCommand = new RelayCommand(_ => UseExternalTwoD(), _ => CanEdit && MainViewModel.InspectionLinkAvailable && SavedProviderIsBuiltIn);
        ResetCommand = new RelayCommand(_ => { _draft = CreateDraft(new NumericalCameraSettings { InputKind = InputKind, NoiseSigma = NumericalCameraSettings.DefaultNoiseSigma, GenerationDelayMilliseconds = NumericalCameraSettings.DefaultGenerationDelayMilliseconds, ResponseDelayMilliseconds = NumericalCameraSettings.DefaultResponseDelayMilliseconds }); SetStatus("Camera.Capture.DefaultsLoaded"); NotifyDraft(); }, _ => CanEdit);
        RevertCommand = new RelayCommand(_ => { _drafts.Remove(_cameraId ?? ""); _inspDrafts.Remove(_cameraId ?? ""); SelectCamera(_cameraId, true); }, _ => CanEdit);
        ConfirmVersionCommand = new RelayCommand(_ => ConfirmVersion(), _ => CanEdit);
        ChooseIndustrialSampleCommand = new RelayCommand(_ => PickIndustrialSample(), _ => CanChooseIndustrialSample && ChooseIndustrialSample is not null);
        ClearIndustrialSampleCommand = new RelayCommand(_ => ApplyIndustrialSample(null), _ => CanEdit && HasIndustrialSample);
        ApplyVariationPresetCommand = new RelayCommand(value => ApplyVariationPreset(value as string), _ => CanEdit && Enabled);
    }

    // 시안 r44 영상 불량 주입 프리셋: 변동 슬라이더 6개(밝기 Gain · 노이즈 σ · Blur · X/Y 이동 · 회전)와 NG 이미지 생성(Defect)의 목표값.
    // 스크래치 · 코너 찍힘은 같은 값이다. 수치 촬영 생성기가 결함 모양을 하나만 그려서 두 단추가 같은 NG 이미지를 만든다.
    private static readonly (string Key, double Gain, double X, double Yaw, bool Defect)[] VariationPresets =
        [("normal", 1, 0, 0, false), ("scratch", 1, 0, 0, true), ("chip", 1, 0, 0, true), ("exposure", 1.8, 0, 0, false), ("pose", 1, 8, 3, false)];

    /// <summary>프리셋 단추. 값은 슬라이더와 같은 초안에만 들어가고, 저장 · 실행 취소 기록은 [레시피에 적용](ApplyCommand)이 한다.</summary>
    public ICommand ApplyVariationPresetCommand { get; }

    /// <summary>지금 초안 값과 같은 프리셋 키. 스크래치 · 코너 찍힘은 값이 같아 이 초안에서 마지막으로 누른 쪽만 눌린 것으로 본다.</summary>
    public string? SelectedVariationPreset
    {
        get
        {
            var sliders = VariationParameters;
            if (sliders.Count != 6) return null;
            foreach (var preset in VariationPresets)
            {
                if (preset.Defect != _draft.Defect || preset.Defect && _draft.Preset != preset.Key) continue;
                double[] target = [preset.Gain, 0, 0, preset.X, 0, preset.Yaw];
                if (sliders.Select((slider, i) => Math.Abs(slider.SliderValue - target[i]) < 1e-9).All(static same => same)) return preset.Key;
            }
            return null;
        }
    }

    private void ApplyVariationPreset(string? key)
    {
        int index = Array.FindIndex(VariationPresets, p => p.Key == key);
        if (!CanEdit || !Enabled || index < 0) return;
        var preset = VariationPresets[index];
        var sliders = VariationParameters;
        if (sliders.Count != 6) return;
        _draft.Preset = preset.Key;
        _draft.Defect = preset.Defect;
        double[] target = [preset.Gain, 0, 0, preset.X, 0, preset.Yaw];
        // 보이는 값이 이미 같으면 그대로 둔다(예: 비어 있는 노이즈 σ는 슬라이더에 0으로 보이므로 "0"으로 바꾸지 않는다).
        for (int i = 0; i < sliders.Count; i++)
            if (Math.Abs(sliders[i].SliderValue - target[i]) >= 1e-9) sliders[i].SliderValue = target[i];
        foreach (string property in new[] { nameof(Defect), nameof(SelectedVariationPreset), nameof(Status) }) OnPropertyChanged(property);
    }

    public bool CanEdit => _canEdit() && Definition is not null
        && (MainViewModel.InspectionLinkAvailable || SavedProvider is not (CameraInspectionProvider.External2D or CameraInspectionProvider.External3D));
    internal Func<IndustrialSamplePickerViewModel, (string Key, string Fingerprint)?>? ChooseIndustrialSample { get; set; }
    public ICommand ChooseIndustrialSampleCommand { get; }
    public ICommand ClearIndustrialSampleCommand { get; }
    public string? IndustrialSampleKey => Definition?.Camera?.IndustrialSample;
    public bool HasIndustrialSample => IndustrialSampleKey is not null;
    public bool UsesHeightSample => Definition?.Camera is { } camera &&
        (camera.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ||
         camera.NumericalInput is null && camera.SampleAppearance == "carrier-height");
    private bool HasProtectedInput => Definition?.Camera is { } camera &&
        (camera.SingleImageSource is not null || camera.Generator is not null || camera.ImageSetId is not null ||
         camera.PixelInspection is not null || camera.NumericalInput is null &&
         camera.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D);
    public bool CanChooseIndustrialSample => CanEdit && !HasProtectedInput;
    public string IndustrialSampleText => HasProtectedInput ? OpenVisionLanguageService.T("Camera.Industry.ReplaceBlocked")
        : IndustrialSampleKey is { } key ? string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Camera.Industry.Current"), IndustrialSamplePickerViewModel.FormatSelection(key))
        : string.Empty;

    private void PickIndustrialSample()
    {
        if (!CanChooseIndustrialSample || ChooseIndustrialSample is not { } choose) return;
        var cameraId = _cameraId;
        var camera = Definition?.Camera;
        var project = _project;
        bool CanCommit() => CanChooseIndustrialSample && _cameraId == cameraId &&
            ReferenceEquals(project, _project) && ReferenceEquals(camera, Definition?.Camera);
        using var picker = new IndustrialSamplePickerViewModel(camera?.IndustrialSample, UsesHeightSample,
            camera?.IndustrialSampleFingerprint, IndustrialSampleRequirement.Capture(project, cameraId)) { CanCommit = CanCommit };
        if (choose(picker) is { } selection && CanCommit())
            ApplyIndustrialSample(selection.Key, selection.Fingerprint);
    }

    internal void ApplyIndustrialSample(string? key, string? fingerprint = null)
    {
        if (!CanEdit || Definition is not { } device ||
            key == IndustrialSampleKey && fingerprint == device.Camera?.IndustrialSampleFingerprint ||
            key is not null && !CanChooseIndustrialSample) return;

        void Commit()
        {
            var camera = device.Camera ??= new();
            camera.IndustrialSample = key;
            camera.IndustrialSampleFingerprint = key is null ? null : fingerprint;
        }
        if (ApplyDefinitionChange is { } apply)
        {
            if (!apply(Commit)) return;
        }
        else Commit();
        NotifyIndustrialSample();
        _applied(new(CameraImageSourceApplicationOutcome.Applied, device.Id,
            key is null ? OpenVisionLanguageService.T("Camera.Industry.Cleared") : IndustrialSampleText,
            ApplyDefinitionChange is not null));
    }

    private void NotifyIndustrialSample()
    {
        OnPropertyChanged(nameof(IndustrialSampleText));
        OnPropertyChanged(nameof(HasIndustrialSample));
        OnPropertyChanged(nameof(CanChooseIndustrialSample));
        CommandManager.InvalidateRequerySuggested();
    }

    public bool Enabled { get => _draft.Enabled; set { _draft.Enabled = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasCaptureSettingsToApply)); } }
    public bool HasCaptureSettingsToApply => Enabled || Definition?.Camera?.NumericalInput is not null;
    public IReadOnlyList<NumericalCameraInputKind> InputKinds { get; } = Enum.GetValues<NumericalCameraInputKind>();
    public NumericalCameraInputKind InputKind { get => _draft.Kind; set { _draft.Kind = value; _draft.ConfirmedVersion = 0; OnPropertyChanged(); OnPropertyChanged(nameof(ConfirmationText)); OnPropertyChanged(nameof(InspectionProviders)); OnPropertyChanged(nameof(GenerationParameters)); } }

    // 검사 연동(카메라별): 수치 입력 초안과 따로 보관한다. 저장 대상은 definition.Camera.Inspection.
    public IReadOnlyList<InspectionOption<CameraInspectionProvider>> InspectionProviders
    {
        get
        {
            var list = new List<InspectionOption<CameraInspectionProvider>> { new(CameraInspectionProvider.BuiltIn, OpenVisionLanguageService.T("Camera.Inspection.Provider.BuiltIn")) };
            // 저장된 값이 반대쪽 외부 종류여도 선택지를 남겨 값이 사라지지 않게 한다.
            bool canLink = MainViewModel.InspectionLinkAvailable;
            if (canLink && (InputKind != NumericalCameraInputKind.HeightMap3D || _insp.Provider == CameraInspectionProvider.External2D))
                list.Add(new(CameraInspectionProvider.External2D, OpenVisionLanguageService.T("Camera.Inspection.Provider.External2D")));
            if (canLink && (InputKind == NumericalCameraInputKind.HeightMap3D || _insp.Provider == CameraInspectionProvider.External3D))
                list.Add(new(CameraInspectionProvider.External3D, OpenVisionLanguageService.T("Camera.Inspection.Provider.External3D")));
            list.Add(new(CameraInspectionProvider.None, OpenVisionLanguageService.T("Camera.Inspection.Provider.None")));
            return list;
        }
    }
    public IReadOnlyList<InspectionOption<CameraInspectionResultMode>> InspectionModes => new InspectionOption<CameraInspectionResultMode>[]
    {
        new(CameraInspectionResultMode.Block, OpenVisionLanguageService.T("Camera.Inspection.Mode.Block")),
        new(CameraInspectionResultMode.Record, OpenVisionLanguageService.T("Camera.Inspection.Mode.Record"))
    };
    public CameraInspectionProvider InspectionProvider
    {
        get => _insp.Provider;
        set
        {
            if (!MainViewModel.InspectionLinkAvailable && value is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D) return;
            _insp.Provider = value;
            if (IsExternal && string.IsNullOrWhiteSpace(_insp.Timeout)) _insp.Timeout = CameraInspectionDefinition.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            OnPropertyChanged(); OnPropertyChanged(nameof(IsExternal)); OnPropertyChanged(nameof(InspectionTimeout));
        }
    }
    public CameraInspectionResultMode InspectionMode { get => _insp.Mode; set { _insp.Mode = value; OnPropertyChanged(); } }
    public string InspectionTimeout { get => _insp.Timeout; set { _insp.Timeout = value ?? ""; OnPropertyChanged(); } }
    public bool IsExternal => _insp.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D;
    public string RecipeName { get => _draft.Recipe; set { _draft.Recipe = value ?? ""; _draft.ConfirmedVersion = 0; OnPropertyChanged(); OnPropertyChanged(nameof(ConfirmationText)); } }
    public string Version { get => _draft.Version; set { _draft.Version = value ?? ""; _draft.ConfirmedVersion = 0; OnPropertyChanged(); OnPropertyChanged(nameof(ConfirmationText)); } }
    public bool Defect { get => _draft.Defect; set { _draft.Defect = value; OnPropertyChanged(); OnPropertyChanged(nameof(SelectedVariationPreset)); } }
    public IReadOnlyList<SequenceAuthoringTarget> Axes => new[] { new SequenceAuthoringTarget("", OpenVisionLanguageService.T("Camera.Capture.NoReferenceAxis"), SequenceAuthoringTargetKind.Axis) }
        .Concat(_project.Axes.Select(axis => new SequenceAuthoringTarget(axis.Id, axis.Name, SequenceAuthoringTargetKind.Axis))).ToArray();
    public string AxisId { get => _draft.AxisId; set { _draft.AxisId = value ?? ""; OnPropertyChanged(); } }
    public IReadOnlyList<CaptureParameterEditor> Parameters => _draft.Parameters;
    // 카메라를 고르기 전(초안이 비어 있는 생성자 시점)에는 슬라이더 항목이 없다.
    public IReadOnlyList<CaptureParameterEditor> VariationParameters => _draft.Parameters.Length == 0 ? [] : new[] { 6, 10, 11, 1, 2, 3 }.Select(i => _draft.Parameters[i]).ToArray();
    private bool ShowsInvalidSamplePercent => InputKind == NumericalCameraInputKind.HeightMap3D && SavedProviderIsBuiltIn;
    public IReadOnlyList<CaptureParameterEditor> GenerationParameters
    {
        get
        {
            if (_draft.Parameters.Length == 0) return [];
            CaptureParameterEditor[] fields = [_draft.Parameters[4], _draft.Parameters[5], _draft.Parameters[7], _draft.Parameters[8]];
            return ShowsInvalidSamplePercent ? [.. fields, _draft.InvalidSamplePercent] : fields;
        }
    }
    public string ConfirmationText => _draft.ConfirmedVersion > 0 ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Camera.Capture.VersionConfirmed"), _draft.ConfirmedVersion) : OpenVisionLanguageService.T("Camera.Capture.VersionRequired");
    public string Status => !HasError && !IsCurrentDraftClean() ? OpenVisionLanguageService.T("S1Z.HeightSim.SyncPending")
        : _statusKey == "Camera.Capture.Loaded" ? string.Empty : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(_statusKey), _statusArguments);
    public bool HasError => _statusKey.StartsWith("Camera.Capture.Error.", StringComparison.Ordinal);
    public ICommand ApplyCommand { get; }
    internal Func<Action, bool>? ApplyDefinitionChange { get; set; }
    public ICommand ApplyInspectionCommand { get; }
    public CameraPixelInspectionEditorViewModel PixelInspectionEditor { get; }
    public ICommand UseExternalTwoDCommand { get; }

    // 촬영 단추 줄 요약: 초안이 아니라 저장된 camera.Inspection 기준.
    private CameraInspectionDefinition? SavedInspection => Definition?.Camera?.Inspection;
    private CameraInspectionProvider SavedProvider => SavedInspection?.Provider ?? CameraInspectionProvider.BuiltIn;
    public bool SavedProviderIsBuiltIn => SavedProvider == CameraInspectionProvider.BuiltIn;
    public bool SavedProviderIsNone => SavedProvider == CameraInspectionProvider.None;
    public string InspectionSummaryText
    {
        get
        {
            string name = OpenVisionLanguageService.T(SavedProvider switch
            {
                CameraInspectionProvider.None => "Camera.InspectionSummary.None",
                CameraInspectionProvider.External2D => "IntegrationWizard.JudgeExternal2D",
                CameraInspectionProvider.External3D => "Camera.InspectionSummary.External3D",
                _ => "IntegrationWizard.JudgeBuiltIn"
            });
            string tail = SavedProvider switch
            {
                CameraInspectionProvider.None => OpenVisionLanguageService.T("Camera.InspectionSummary.NoneTail"),
                CameraInspectionProvider.External2D or CameraInspectionProvider.External3D => OpenVisionLanguageService.T(
                    SavedInspection?.Mode == CameraInspectionResultMode.Record ? "Camera.InspectionSummary.RecordTail" : "Camera.InspectionSummary.BlockTail"),
                _ => ""
            };
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Camera.InspectionSummary.Format"), name) + (tail.Length == 0 ? "" : " " + tail.TrimStart()); // 카탈로그 값은 로드 시 Trim되어 꼬리말 앞 공백이 사라지므로 여기서 붙인다.
        }
    }
    public ICommand ResetCommand { get; }
    public ICommand RevertCommand { get; }
    public ICommand ConfirmVersionCommand { get; }
    private DeviceDefinition? Definition => GetDefinition(_cameraId);
    private DeviceDefinition? GetDefinition(string? cameraId) => _project.Devices.FirstOrDefault(device => device.Id == cameraId && device.Kind == DeviceKind.Camera);

    internal void Load(MachineProjectDocument project, string? cameraId)
    {
        _project = project;
        _drafts.Clear();
        _inspDrafts.Clear();
        PixelInspectionEditor.Load(project);
        SelectCamera(cameraId, true);
        OnPropertyChanged(nameof(Axes));
    }

    internal void NotifyProjectSaved()
    {
        if (_statusKey == AppliedNeedsSave) SetStatus("Camera.Capture.AppliedSaved");
    }

    internal void RefreshAuthoringTargets() { OnPropertyChanged(nameof(Axes)); PixelInspectionEditor.Refresh(); }

    internal void RefreshAppliedSettings()
    {
        PixelInspectionEditor.RefreshAppliedSettings();
        NotifyIndustrialSample();
        if (Definition is not { Camera: { } camera }) return;
        if (!_insp.IsDirty && !_insp.Matches(camera.Inspection))
        {
            _insp = InspectionDraft.From(camera.Inspection);
            NotifyInspectionSettings();
        }
        if (Equals(_draft.AppliedInput, camera.NumericalInput)) return;
        bool clean = IsCurrentDraftClean();
        if (clean)
        {
            string? preset = _draft.Preset;
            _draft = CreateDraft(camera.NumericalInput);
            _draft.Preset = preset;
            if (_cameraId is not null) _drafts.Remove(_cameraId);
            SetStatus("Camera.Capture.Loaded");
            NotifyDraft();
        }
        else
        {
            // [레시피에 적용] 직후: Applied의 상태 문구는 저장값이 바뀌기 전 기준으로 계산돼 "미리보기 변경됨 (미적용)"으로 남는다. 새 기준으로 다시 읽게 한다.
            _draft.AppliedInput = camera.NumericalInput;
            OnPropertyChanged(nameof(Status));
        }
    }

    private bool IsCurrentDraftClean() => _cameraId is null || Definition is null || IsClean(_draft);

    internal bool HasCaptureDraft(string id) =>
        (id == _cameraId ? _draft : _drafts.GetValueOrDefault(id)) is { } draft &&
        (draft.Enabled || draft.AppliedInput is not null) && !IsClean(draft);

    internal bool HasInspectionDraft(string id) =>
        (id == _cameraId ? _insp : _inspDrafts.GetValueOrDefault(id))?.IsDirty == true;

    internal void DiscardCaptureDraft()
    {
        if (_cameraId is not null) _drafts.Remove(_cameraId);
        _draft = CreateDraft(Definition?.Camera?.NumericalInput);
        NotifyDraft();
    }

    internal void DiscardInspectionDraft()
    {
        if (_cameraId is not null) _inspDrafts.Remove(_cameraId);
        _insp = InspectionDraft.From(SavedInspection);
        NotifyInspectionSettings();
    }

    private static bool IsClean(Draft draft)
    {
        var previous = CreateDraft(draft.AppliedInput);
        return draft.Enabled == previous.Enabled && draft.Kind == previous.Kind && draft.Recipe == previous.Recipe
            && draft.Version == previous.Version && draft.ConfirmedVersion == previous.ConfirmedVersion
            && draft.Defect == previous.Defect && draft.AxisId == previous.AxisId
            && draft.InvalidSamplePercent.Value == previous.InvalidSamplePercent.Value
            && draft.Parameters.Select(parameter => parameter.Value).SequenceEqual(previous.Parameters.Select(parameter => parameter.Value));
    }

    // 역할 실습 R1(웨이퍼, 2026-12-06): CanEdit는 편집 허용(실행 중이 아님) 판단을 함수로 읽어 값이 바뀌어도 알림이 없었다.
    // 실행 중에 뜬 "카메라를 선택하고 편집 가능한 상태인지 확인하세요" 안내가 실행이 끝나고 카메라를 다시 골라도 남았다. 편집 허용이 바뀔 때 호출자가 부른다.
    internal void RefreshEditState()
    {
        PixelInspectionEditor.Refresh();
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanChooseIndustrialSample));
        CommandManager.InvalidateRequerySuggested();
    }

    internal void NotifyVariationDraftChanged()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(SelectedVariationPreset));
    }

    internal void RefreshLocalization()
    {
        PixelInspectionEditor.Refresh();
        OnPropertyChanged(nameof(IndustrialSampleText));
        foreach (var parameter in Parameters) parameter.RefreshLocalization();
        _draft.InvalidSamplePercent.RefreshLocalization();
        foreach (string property in new[] { nameof(Axes), nameof(ConfirmationText), nameof(Status), nameof(InspectionProviders), nameof(InspectionModes), nameof(InspectionSummaryText) }) OnPropertyChanged(property);
    }

    internal void SelectCamera(string? cameraId, bool reload = false)
    {
        if (!reload && _cameraId == cameraId) { PixelInspectionEditor.RefreshAppliedSettings(); return; }
        if (!reload && _cameraId is not null) { _drafts[_cameraId] = _draft; _inspDrafts[_cameraId] = _insp; }
        _cameraId = cameraId;
        _draft = cameraId is not null && _drafts.TryGetValue(cameraId, out var existing) ? existing : CreateDraft(Definition?.Camera?.NumericalInput);
        _insp = cameraId is not null && _inspDrafts.TryGetValue(cameraId, out var existingInsp) ? existingInsp : InspectionDraft.From(Definition?.Camera?.Inspection);
        PixelInspectionEditor.SelectCamera(cameraId, reload);
        SetStatus("Camera.Capture.Loaded");
        NotifyDraft();
    }

    private bool ApplyPixelInspection(DeviceDefinition device, CameraPixelInspectionDefinition? recipe)
    {
        var project = _project;
        bool committed = false;
        void Commit()
        {
            if (!ReferenceEquals(project, _project) || !ReferenceEquals(device, Definition)) return;
            (device.Camera ??= new()).PixelInspection = recipe;
            committed = true;
        }

        var apply = ApplyDefinitionChange;
        if (apply is null) Commit();
        else if (!apply(Commit)) return false;
        if (!committed || !ReferenceEquals(project, _project) || GetDefinition(device.Id) is not { } current || current.Camera?.PixelInspection != recipe) return false;
        Applied(device.Id, apply is not null);
        return true;
    }

    private void ConfirmVersion()
    {
        if (!CanEdit) return;
        if (!int.TryParse(Version, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version is < 1 or > 100000) { SetStatus("Camera.Capture.Error.Version"); return; }
        _draft.ConfirmedVersion = version;
        OnPropertyChanged(nameof(ConfirmationText));
        SetStatus("Camera.Capture.Confirmed", RecipeName, version);
    }

    private void Apply()
    {
        if (!CanEdit || Definition is not { } definition) return;
        if (definition.Camera?.PixelInspection is not null && (!Enabled || InputKind != NumericalCameraInputKind.Image2D))
        { SetStatus("Camera.Capture.Error.PixelSource"); return; }
        if (!Enabled)
        {
            void Remove() => (definition.Camera ??= new()).NumericalInput = null;
            if (ApplyDefinitionChange is { } apply) { if (!apply(Remove)) return; }
            else Remove();
            Applied(definition.Id, ApplyDefinitionChange is not null);
            return;
        }
        var values = new double[Parameters.Count];
        for (int i = 0; i < values.Length; i++)
        {
            if (i == 10 && string.IsNullOrWhiteSpace(Parameters[i].Value)) continue;
            if (!double.TryParse(Parameters[i].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]) || i == 11 && Math.Truncate(values[i]) != values[i])
            { SetStatus("Camera.Capture.Error.Finite", Parameters[i]); return; }
        }
        if (!int.TryParse(Version, out int version) || values[7] < 0 || values[7] > int.MaxValue || Math.Truncate(values[7]) != values[7]
            || values[8] is < 0 or > 60 || values[9] is < 0 or > 60 || values[8] * 1000 != Math.Truncate(values[8] * 1000) || values[9] * 1000 != Math.Truncate(values[9] * 1000))
        { SetStatus("Camera.Capture.Error.Timing"); return; }
        var savedInput = InputKind == NumericalCameraInputKind.HeightMap3D ? definition.Camera?.NumericalInput : null;
        double invalidSamplePercent = savedInput?.InvalidSamplePercent ?? 0;
        if (ShowsInvalidSamplePercent && !double.TryParse(_draft.InvalidSamplePercent.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out invalidSamplePercent))
        {
            SetStatus("Camera.Capture.Error.InvalidSamplePercent");
            return;
        }
        var settings = (savedInput ?? new NumericalCameraSettings()) with
        {
            SampleAppearance = definition.Camera?.NumericalInput?.SampleAppearance,
            InvalidSamplePercent = invalidSamplePercent, InputKind = InputKind, RecipeName = RecipeName.Trim(), Version = version, ConfirmedVersion = _draft.ConfirmedVersion, Defect = Defect,
            FieldOfView = values[0], OffsetX = values[1], OffsetY = values[2], Yaw = values[3], Tilt = values[4], Shake = values[5], Light = values[6], Seed = (int)values[7],
            GenerationDelayMilliseconds = (int)(values[8] * 1000), ResponseDelayMilliseconds = (int)(values[9] * 1000),
            NoiseSigma = string.IsNullOrWhiteSpace(Parameters[10].Value) ? null : values[10], BlurRadius = (int)values[11], AxisId = string.IsNullOrEmpty(AxisId) ? null : AxisId
        };
        if (settings.Validate() is { } error)
        {
            SetStatus(error switch
            {
                "2D 또는 3D 입력 종류를 선택하세요." => "Camera.Capture.Error.InputKind",
                "3D 높이맵 무효 표본 생성률은 0–100% 범위의 유한한 값이어야 합니다." => "Camera.Capture.Error.InvalidSamplePercent",
                "레시피 이름과 버전을 확인하세요." => "Camera.Capture.Error.Recipe",
                "시야는 10–10000 범위의 유한한 값이어야 합니다." => "Camera.Capture.Error.FieldOfView",
                "위치와 회전 편차를 확인하세요." => "Camera.Capture.Error.Position",
                "기울기와 흔들림 범위를 확인하세요." => "Camera.Capture.Error.Variation",
                "조명은 0–4, 시드는 0 이상의 정수여야 합니다." => "Camera.Capture.Error.LightSeed",
                "생성·응답 지연은 0–60000ms 범위여야 합니다." => "Camera.Capture.Error.Delay",
                "노이즈 σ는 0–30, Blur 반경은 0–4 범위여야 합니다." => "Camera.Capture.Error.NoiseBlur",
                _ => error
            });
            return;
        }
        if (settings.ConfirmedVersion != settings.Version) { SetStatus("Camera.Capture.Error.ConfirmVersion"); return; }
        if (settings.AxisId is { } axis && !_project.Axes.Any(candidate => candidate.Id == axis)) { SetStatus("Camera.Capture.Error.MissingAxis"); return; }
        int fixedStep = _project.Simulation.FixedStepMilliseconds;
        if (fixedStep > 0 && (settings.GenerationDelayMilliseconds % fixedStep != 0 || settings.ResponseDelayMilliseconds % fixedStep != 0))
        { SetStatus("Camera.Capture.Error.FixedStep", fixedStep); return; }
        var camera = definition.Camera ?? new VirtualCameraDefinition();
        long captureDelay = (long)camera.ExposureDelayMilliseconds + camera.TransferDelayMilliseconds + settings.GenerationDelayMilliseconds + settings.ResponseDelayMilliseconds;
        foreach (var sequence in _project.Sequences)
        foreach (var trigger in sequence.Steps.Where(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == definition.Id))
        {
            var wait = sequence.Steps.FirstOrDefault(step => step.Id == trigger.NextStepId && step.Action == SequenceStepAction.WaitVisionResult && step.TargetId == definition.Id);
            if (wait is { TimeoutMs: > 0 } && captureDelay > wait.TimeoutMs)
            { SetStatus("Camera.Capture.Error.SequenceTimeout", captureDelay, sequence.Name, wait.Name, wait.TimeoutMs); return; }
        }
        void Commit()
        {
            (definition.Camera ??= new()).NumericalInput = settings;
            definition.Camera.SingleImageSource = null;
            foreach (var step in _project.Sequences.SelectMany(sequence => sequence.Steps).Where(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == definition.Id))
                step.Parameter = settings.RecipeName;
        }
        if (ApplyDefinitionChange is { } applyDefinition) { if (!applyDefinition(Commit)) return; }
        else Commit();
        Applied(definition.Id, ApplyDefinitionChange is not null);
    }

    private void ApplyInspection()
    {
        if (!CanEdit || Definition is not { } definition) return;
        if (definition.Camera?.PixelInspection is not null && _insp.Provider != CameraInspectionProvider.BuiltIn)
        { SetStatus("Camera.Capture.Error.PixelProvider"); return; }
        int? timeout = null;
        if (IsExternal)
        {
            if (!int.TryParse(InspectionTimeout.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) || seconds is < 1 or > 120)
            { SetStatus("Camera.Capture.Error.InspectionTimeout"); return; }
            timeout = seconds;
        }
        // 내장 판정 + Block + 기본 타임아웃은 옛 레시피와 같은 JSON을 위해 null로 둔다.
        CommitInspection(definition, _insp.Provider == CameraInspectionProvider.BuiltIn && _insp.Mode == CameraInspectionResultMode.Block
            ? null
            : new CameraInspectionDefinition { Provider = _insp.Provider, Mode = _insp.Mode, TimeoutSeconds = timeout });
    }

    // 단추 줄의 [외부 2D 프로그램으로]: 입력 칸 초안을 거치지 않고 저장값을 바꾸며, 저장 · 실행 취소 기록은 ApplyInspection과 같은 Applied 경로다.
    private void UseExternalTwoD()
    {
        if (!CanEdit || !MainViewModel.InspectionLinkAvailable || !SavedProviderIsBuiltIn || Definition is not { } definition) return;
        if (definition.Camera?.PixelInspection is not null) { SetStatus("Camera.Capture.Error.PixelProvider"); return; }
        var saved = definition.Camera?.Inspection;
        var mode = saved?.Mode == CameraInspectionResultMode.Record ? CameraInspectionResultMode.Record : CameraInspectionResultMode.Block;
        CommitInspection(definition, new CameraInspectionDefinition { Provider = CameraInspectionProvider.External2D, Mode = mode, TimeoutSeconds = saved?.TimeoutSeconds ?? CameraInspectionDefinition.DefaultTimeoutSeconds });
    }

    private void CommitInspection(DeviceDefinition definition, CameraInspectionDefinition? inspection)
    {
        void Commit() => (definition.Camera ??= new()).Inspection = inspection;
        if (ApplyDefinitionChange is { } apply) { if (!apply(Commit)) return; }
        else Commit();
        DiscardInspectionDraft();
        Applied(definition.Id, ApplyDefinitionChange is not null);
    }

    private void NotifyInspectionSettings()
    {
        foreach (string property in new[] { nameof(InspectionProvider), nameof(InspectionMode), nameof(InspectionTimeout), nameof(IsExternal), nameof(InspectionProviders) }) OnPropertyChanged(property);
    }

    private void Applied(string cameraId, bool definitionChangeRecorded = false)
    {
        NotifyIndustrialSample();
        _drafts.Remove(cameraId);
        _inspDrafts.Remove(cameraId);
        foreach (string property in new[] { nameof(InspectionSummaryText), nameof(SavedProviderIsBuiltIn), nameof(SavedProviderIsNone), nameof(GenerationParameters) }) OnPropertyChanged(property);
        CommandManager.InvalidateRequerySuggested();
        OnPropertyChanged(nameof(HasCaptureSettingsToApply));
        SetStatus(AppliedNeedsSave);
        _applied(new(CameraImageSourceApplicationOutcome.Applied, cameraId, "수치 모의 촬영 설정", definitionChangeRecorded));
    }

    private void SetStatus(string key, params object[] arguments)
    {
        _statusKey = key;
        _statusArguments = arguments;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(HasError));
    }

    private void NotifyDraft()
    {
        NotifyIndustrialSample();
        foreach (string property in new[] { nameof(CanEdit), nameof(Enabled), nameof(HasCaptureSettingsToApply), nameof(InputKind), nameof(RecipeName), nameof(Version), nameof(Defect), nameof(AxisId), nameof(Parameters), nameof(VariationParameters), nameof(SelectedVariationPreset), nameof(GenerationParameters), nameof(ConfirmationText), nameof(InspectionProviders), nameof(InspectionProvider), nameof(InspectionMode), nameof(InspectionTimeout), nameof(IsExternal), nameof(InspectionSummaryText), nameof(SavedProviderIsBuiltIn), nameof(SavedProviderIsNone) }) OnPropertyChanged(property);
        CommandManager.InvalidateRequerySuggested();
    }

    private static Draft CreateDraft(NumericalCameraSettings? saved)
    {
        var settings = saved ?? new NumericalCameraSettings();
        string[] names = ["Camera.Capture.Parameter.FieldOfView", "Camera.Capture.Parameter.OffsetX", "Camera.Capture.Parameter.OffsetY", "Camera.Capture.Parameter.Yaw", "Camera.Capture.Parameter.Tilt", "Camera.Capture.Parameter.Shake", "Camera.Capture.Parameter.Light", "Camera.Capture.Parameter.Seed", "Camera.Capture.Parameter.GenerationDelay", "Camera.Capture.Parameter.ResponseDelay", "Camera.Capture.Parameter.NoiseSigma", "Camera.Capture.Parameter.BlurRadius"];
        string[] units = ["LU", "LU", "LU", "°", "°", "LU", "배", "", "초", "초", "gray", "px"];
        string[] values = new double[] { settings.FieldOfView, settings.OffsetX, settings.OffsetY, settings.Yaw, settings.Tilt, settings.Shake, settings.Light, settings.Seed, settings.GenerationDelayMilliseconds / 1000d, settings.ResponseDelayMilliseconds / 1000d }
            .Select(value => value.ToString("G", CultureInfo.InvariantCulture)).Append(settings.NoiseSigma?.ToString("G", CultureInfo.InvariantCulture) ?? "").Append(settings.BlurRadius.ToString(CultureInfo.InvariantCulture)).ToArray();
        // 변동 슬라이더 범위(시안): 밝기 Gain, 노이즈 σ, Blur, X/Y 이동, 회전. 키 없는 항목은 범위 없는 텍스트 입력이다.
        var ranges = new Dictionary<int, (string Key, double Min, double Max, double Step)> { [6] = ("Camera.Capture.Caption.Light", 0.3, 2, 0.05), [10] = ("Camera.Capture.Parameter.NoiseSigma", 0, 30, 1), [11] = ("Camera.Capture.Parameter.BlurRadius", 0, 4, 1),
            [1] = ("Camera.Capture.Caption.OffsetX", -40, 40, 1), [2] = ("Camera.Capture.Caption.OffsetY", -30, 30, 1), [3] = ("Camera.Capture.Caption.Yaw", -30, 30, 1) };
        return new Draft { AppliedInput = saved, Enabled = saved is not null, Kind = settings.InputKind, Recipe = settings.RecipeName, Version = settings.Version.ToString(CultureInfo.InvariantCulture),
            ConfirmedVersion = settings.ConfirmedVersion, Defect = settings.Defect, AxisId = settings.AxisId ?? "",
            InvalidSamplePercent = new("Camera.Capture.Parameter.InvalidSamplePercent", settings.InvalidSamplePercent.ToString("G", CultureInfo.InvariantCulture), "%"),
            Parameters = names.Select((name, i) => ranges.TryGetValue(i, out var range) ? new CaptureParameterEditor(name, values[i], units[i], range.Key, range.Min, range.Max, range.Step) : new CaptureParameterEditor(name, values[i], units[i])).ToArray() };
    }

    private sealed class InspectionDraft
    {
        public CameraInspectionProvider Provider;
        public CameraInspectionResultMode Mode;
        public string Timeout = "";
        private (CameraInspectionProvider Provider, CameraInspectionResultMode Mode, string Timeout) _original;
        public bool IsDirty => Provider != _original.Provider || Mode != _original.Mode ||
            (Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D && Timeout != _original.Timeout);

        public bool Matches(CameraInspectionDefinition? saved) =>
            _original.Provider == (saved?.Provider ?? CameraInspectionProvider.BuiltIn)
            && _original.Mode == (saved?.Mode ?? CameraInspectionResultMode.Block)
            && _original.Timeout == (saved?.TimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? "");

        public static InspectionDraft From(CameraInspectionDefinition? saved)
        {
            var draft = saved is null ? new InspectionDraft() : new InspectionDraft
            {
                Provider = saved.Provider, Mode = saved.Mode, Timeout = saved.TimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? ""
            };
            draft._original = (draft.Provider, draft.Mode, draft.Timeout);
            return draft;
        }
    }

    private sealed class Draft
    {
        public NumericalCameraSettings? AppliedInput;
        public bool Enabled;
        public NumericalCameraInputKind Kind;
        public string Recipe = "", Version = "1", AxisId = "";
        public int ConfirmedVersion;
        public bool Defect;
        // 마지막으로 누른 프리셋 키(메모리 전용 · 저장 안 함). 값이 같은 스크래치 · 코너 찍힘 중 어느 쪽이 눌렸는지 가린다.
        public string? Preset;
        public CaptureParameterEditor[] Parameters = [];
        public CaptureParameterEditor InvalidSamplePercent = new("Camera.Capture.Parameter.InvalidSamplePercent", "0", "%");
    }
}
