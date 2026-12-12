using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Extensibility;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Layouts;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Owns the stopped-recipe material-settings draft. Applying settings never starts a run.</summary>
public sealed class MaterialFlowSettingsViewModel : ViewModelBase
{
    private readonly IMaterialHandlingShellModule? _materialHandling;
    private readonly Func<MachineProjectDocument> _projectProvider;
    private readonly Func<string?> _unitIdProvider;
    private readonly Func<bool> _canEdit;
    private readonly Action _definitionChanged;
    private readonly Func<Action, bool> _applyChange;
    private readonly Dictionary<string, string> _slotDrafts = new(StringComparer.Ordinal);
    private readonly ProjectDocumentStore _store = new();
    private bool _useTotalFeedCount;
    private string _totalFeedCount = string.Empty;
    private string _okRoute = string.Empty;
    private string _ngRoute = string.Empty;
    private string _baselineJson = string.Empty;
    private bool _isOpen;
    private bool _openedByRunSettings;
    private bool _enabled;
    private string _workpieceName = string.Empty;
    private string _slotName = string.Empty;
    private string _repeatCount = "1";
    private string _validationKey = string.Empty;
    private MachineUnitDefinition? _selectedUnit;
    private MaterialPositionSettingsViewModel? _selectedPosition;
    private string? _projectId;
    private MachineProjectDocument? _openedProject;

    public MaterialFlowSettingsViewModel(Func<MachineProjectDocument> projectProvider, Func<string?> unitIdProvider,
        Func<bool> canEdit, Action definitionChanged, Func<Action, bool>? applyChange = null)
    {
        _materialHandling = MaterialFlowRuntimeProviders.IsAvailable ? MachineModules.Current.Get<IMaterialHandlingShellModule>() : null;
        _projectProvider = projectProvider;
        _unitIdProvider = unitIdProvider;
        _canEdit = canEdit;
        _definitionChanged = definitionChanged;
        _applyChange = applyChange ?? (change => { change(); return true; });
        // 촬영 조건 편집은 조건 모듈이 있을 때만 있다(공개판 없음).
        CaptureConditionEditor = OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<IConditionsShellModule>()?.CreateCaptureConditions(projectProvider, canEdit, _applyChange, definitionChanged);
        OpenCommand = new RelayCommand(_ => Open(), _ => _canEdit());
        ApplyCommand = new RelayCommand(_ => Apply(), _ => IsOpen && _canEdit());
        CancelCommand = new RelayCommand(_ => IsOpen = false);
        EditReceivingTargetsCommand = new RelayCommand(parameter =>
        {
            if (parameter is not MaterialPositionSettingsViewModel { IsBuffer: true } position || !Positions.Contains(position)) return;
            SelectedPosition = position;
            ReceivingTargetsRequested?.Invoke(position);
        });
        OpenRunSettingsCommand = new RelayCommand(_ => OpenRunSettings(), _ => RunSettingsPrompt is not null && _canEdit());
        ResetCommand = new RelayCommand(_ =>
        {
            Enabled = false;
            WorkpieceName = OpenVisionLanguageService.T("MaterialFlow.SampleProduct");
            RepeatCount = "1";
            UseTotalFeedCount = false;
            TotalFeedCount = string.Empty;
            OkRoute = new MaterialFlowDefinition().OkRoute;
            NgRoute = new MaterialFlowDefinition().NgRoute;
            SlotName = DefaultSlotName(SelectedUnit);
            SetValidation(string.Empty);
        });
    }

    /// <summary>4단계 "촬영 조건" 탭의 편집 화면. 실행 설정 초안(Open)과 별개로 레시피의 조건 목록을 직접 편집한다.</summary>
    /// <summary>화면 바인딩용(모듈 화면이 MaterialFlowSettings.CaptureConditions.* 를 묶는다). 형식은 조건 모듈의 편집 화면 모델이다.</summary>
    public object? CaptureConditions => CaptureConditionEditor;
    internal ICaptureConditions? CaptureConditionEditor { get; }
    public bool HasAdvancedMaterialSettings => _materialHandling is not null;
    public bool HasCaptureConditionSettings => CaptureConditionEditor is not null;
    public ICommand OpenCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand OpenRunSettingsCommand { get; }
    public ICommand EditReceivingTargetsCommand { get; }
    internal event Action<MaterialPositionSettingsViewModel>? ReceivingTargetsRequested;
    /// <summary>"실행 설정" 창을 보여 주고 적용됐는지 돌려받는다. 셸 창(View)이 채우며 뷰모델은 Window를 모른다.</summary>
    public Func<RunSettingsDialogViewModel, bool>? RunSettingsPrompt { get; set; }
    /// <summary>실행 설정 창에서 적용이 끝났을 때 호스트가 토스트를 띄우는 훅.</summary>
    public Action? RunSettingsApplied { get; set; }
    /// <summary>"실행 설정" 창의 [이상 조건 테스트 열기]가 창을 닫은 뒤 실행할 동작. 없으면 그 단추는 꺼진다.</summary>
    public Action? OpenFaultTestAction { get; set; }
    /// <summary>NG 샘플 투입 규칙 초안. 레시피 값이 비어 있으면 null.</summary>
    public NgSampleRule? NgSampleRule { get; set; }
    /// <summary>NG를 낼 카메라 초안(null · 빈 문자열 = 모든 카메라, "@each" = 카메라마다 차례로, 그 밖은 카메라 id). 레시피 값 그대로 읽고 쓴다.</summary>
    public string? NgCameraId { get; set; }
    /// <summary>"실행 설정" 창의 NG 카메라 콤보 후보: 촬영 스텝 대상 카메라(스텝 순서, 검사 안 함 카메라 제외). Open()에서 채운다.</summary>
    public IReadOnlyList<RunStartCameraOption> NgCameras { get; private set; } = [];
    public bool IsOpen
    {
        get => _isOpen;
        private set { if (SetProperty(ref _isOpen, value)) { OnPropertyChanged(nameof(IsPanelOpen)); InvalidateCommands(); } }
    }
    /// <summary>장면의 설정 패널을 보일지 여부. "실행 설정" 창이 연 초안(IsOpen)에서는 패널을 띄우지 않는다.</summary>
    public bool IsPanelOpen => _isOpen && !_openedByRunSettings;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public string WorkpieceName { get => _workpieceName; set => SetProperty(ref _workpieceName, value ?? ""); }
    public string SlotName { get => _slotName; set => SetProperty(ref _slotName, value ?? ""); }
    public string RepeatCount { get => _repeatCount; set => SetProperty(ref _repeatCount, value ?? ""); }
    public bool UseTotalFeedCount { get => _useTotalFeedCount; set { if (SetProperty(ref _useTotalFeedCount, value)) OnPropertyChanged(nameof(UsesLegacyRepeats)); } }
    public bool UsesLegacyRepeats => !UseTotalFeedCount;
    public bool CanEdit => _canEdit();
    public string TotalFeedCount { get => _totalFeedCount; set => SetProperty(ref _totalFeedCount, value ?? ""); }
    public string OkRoute { get => _okRoute; set => SetProperty(ref _okRoute, value ?? ""); }
    public string NgRoute { get => _ngRoute; set => SetProperty(ref _ngRoute, value ?? ""); }
    /// <summary>실행에 쓸 촬영 조건 ID 초안. null이면 목록의 첫 조건이라는 뜻이다.</summary>
    public string? CondId { get; set; }
    /// <summary>레시피의 촬영 조건 목록(없으면 기준 조건 1개)을 (ID, 이름)으로 읽기 전용 노출한다.</summary>
    public IReadOnlyList<(string Id, string Name, string Description)> ConditionChoices { get; private set; } = [];
    public IReadOnlyList<MaterialPositionSettingsViewModel> Positions { get; private set; } = [];
    public MaterialPositionSettingsViewModel? SelectedPosition
    {
        get => _selectedPosition;
        set
        {
            if (value is null || Positions.Contains(value)) SetProperty(ref _selectedPosition, value);
        }
    }
    public string ValidationText => string.IsNullOrEmpty(_validationKey) ? string.Empty : OpenVisionLanguageService.T(_validationKey);
    public IReadOnlyList<MachineUnitDefinition> Units { get; private set; } = [];
    public MachineUnitDefinition? SelectedUnit
    {
        get => _selectedUnit;
        set
        {
            if (ReferenceEquals(_selectedUnit, value)) return;
            if (_selectedUnit is not null) _slotDrafts[_selectedUnit.Id] = SlotName;
            SetProperty(ref _selectedUnit, value);
            SlotName = value is not null && _slotDrafts.TryGetValue(value.Id, out var draft) ? draft
                : string.IsNullOrWhiteSpace(value?.SlotName) ? DefaultSlotName(value) : value.SlotName;
            RepeatCount = (value?.RepeatCount ?? 1).ToString(CultureInfo.InvariantCulture);
        }
    }

    public void InvalidateCommands()
    {
        ((RelayCommand)OpenCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ApplyCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenRunSettingsCommand).RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanEdit));
        CaptureConditionEditor?.InvalidateCommands();
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ValidationText));
        foreach (var position in Positions) position.RefreshReceivingNames();
        CaptureConditionEditor?.RefreshLocalization();
    }

    private static string DefaultSlotName(MachineUnitDefinition? unit) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unit?.Name);

    private void SetValidation(string key)
    {
        _validationKey = key;
        OnPropertyChanged(nameof(ValidationText));
    }

    private void Open()
    {
        if (!_canEdit()) return;
        var project = _projectProvider();
        _projectId = project.Id;
        _openedProject = project;
        _baselineJson = _store.Serialize(project);
        _slotDrafts.Clear();
        Units = project.Stations.SelectMany(station => station.Units).ToArray();
        OnPropertyChanged(nameof(Units));
        _selectedUnit = null;
        SelectedUnit = Units.FirstOrDefault(unit => unit.Id == _unitIdProvider()) ?? Units.FirstOrDefault();
        Enabled = project.MaterialFlow.Enabled;
        WorkpieceName = project.MaterialFlow.WorkpieceName;
        UseTotalFeedCount = project.MaterialFlow.TotalFeedCount is not null;
        TotalFeedCount = project.MaterialFlow.TotalFeedCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        OkRoute = project.MaterialFlow.OkRoute;
        NgRoute = project.MaterialFlow.NgRoute;
        NgSampleRule = project.MaterialFlow.NgSampleRule;
        NgCameraId = project.MaterialFlow.NgCameraId;
        NgCameras = RunStartEachNoteBuilder.CameraIds(project)
            .Select(id => new RunStartCameraOption(id, ScreenNames.Device(project, id))).ToArray();
        CondId = project.MaterialFlow.CondId;
        ConditionChoices = (project.Conditions is { Count: > 0 } conditions ? conditions : [CaptureConditionDefinition.CreateBaseline()])
            .Select(condition => (condition.Id, condition.Name, CaptureConditionText.DescribeDeviation(condition.V))).ToArray();
        OnPropertyChanged(nameof(ConditionChoices));
        Positions =project.Layouts.SelectMany(layout => layout.Components
            .Where(component => component.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition)
            .Select(component => _materialHandling?.CreatePositionDraft(layout, component, Units, project)
                ?? new MaterialPositionSettingsViewModel(layout, component, Units, project))).ToArray();
        OnPropertyChanged(nameof(Positions));
        SelectedPosition = Positions.FirstOrDefault();
        SetValidation(string.Empty);
        IsOpen = true;
    }

    // 기존 초안(Open)을 그대로 쓰고 창은 값만 고친다. 적용되지 않았으면 초안을 닫아 장면의 설정 패널이 남지 않게 한다.
    private void OpenRunSettings() => ShowRunSettings();

    internal bool CanOpenRunSettingsFromConfirmation =>
        RunSettingsPrompt is not null && !_openedByRunSettings && !IsOpen && _canEdit();

    internal bool? OpenRunSettingsFromConfirmation(Func<bool> canContinue) =>
        CanOpenRunSettingsFromConfirmation && canContinue() ? ShowRunSettings(canContinue) : null;

    private bool ShowRunSettings(Func<bool>? canContinue = null)
    {
        if (RunSettingsPrompt is not { } prompt || !_canEdit()) return false;
        _openedByRunSettings = true;
        try
        {
            Open();
            var dialog = new RunSettingsDialogViewModel(this, canContinue);
            bool applied = prompt(dialog) && !IsOpen;
            if (applied) RunSettingsApplied?.Invoke();
            IsOpen = false;
            if (dialog.FaultTestRequested) OpenFaultTestAction?.Invoke();
            return applied;
        }
        finally
        {
            _openedByRunSettings = false;
            OnPropertyChanged(nameof(IsPanelOpen));
        }
    }

    internal bool ApplyRunSettings(int? total, NgSampleRule? rule, string? cameraId, string? conditionId)
    {
        if (!IsOpen || !_canEdit()) return false;
        var project = _projectProvider();
        if (project.Id != _projectId || !ReferenceEquals(project, _openedProject) || _store.Serialize(project) != _baselineJson
            || !_applyChange(() =>
            {
                project.MaterialFlow.TotalFeedCount = total;
                if (HasAdvancedMaterialSettings)
                {
                    project.MaterialFlow.NgSampleRule = rule;
                    project.MaterialFlow.NgCameraId = cameraId;
                }
                if (HasCaptureConditionSettings) project.MaterialFlow.CondId = conditionId;
            }))
        {
            SetValidation("MaterialFlow.RecipeChanged");
            return false;
        }
        _definitionChanged();
        IsOpen = false;
        return true;
    }

    private void Apply()
    {
        if (!IsOpen || !_canEdit()) return;
        var project = _projectProvider();
        if (project.Id != _projectId || !ReferenceEquals(project, _openedProject) || _store.Serialize(project) != _baselineJson)
        {
            SetValidation("MaterialFlow.RecipeChanged");
            return;
        }
        int count = 0, total = 0;
        if (string.IsNullOrWhiteSpace(WorkpieceName) || WorkpieceName.Trim().Length > 60
            || !UseTotalFeedCount && (!int.TryParse(RepeatCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count is < 1 or > 100)
            || UseTotalFeedCount && (!int.TryParse(TotalFeedCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out total) || total is < 1 or > 100)
            || SelectedUnit is not null && string.IsNullOrWhiteSpace(SlotName) || SlotName.Trim().Length > 60
            || string.IsNullOrWhiteSpace(OkRoute) || OkRoute.Trim().Length > 60 || string.IsNullOrWhiteSpace(NgRoute) || NgRoute.Trim().Length > 60
            || _slotDrafts.Values.Any(name => string.IsNullOrWhiteSpace(name) || name.Trim().Length > 60))
        {
            SetValidation(UseTotalFeedCount ? "MaterialFlow.InvalidTotalSettings" : "MaterialFlow.InvalidSettings");
            return;
        }
        if (Enabled && Units.Count == 0)
        {
            SetValidation("MaterialFlow.UnitRequired");
            return;
        }
        if (HasAdvancedMaterialSettings && Positions.Any(position => position.BuildSlots()?.Validate() is not null))
        {
            SetValidation("MaterialSlots.Invalid");
            return;
        }
        if (Enabled && (Positions.Any(position => !Units.Any(unit => unit.Id == position.UnitId)
            || position.BuildSlots() is null && !position.Conveyors.Any(conveyor => conveyor.Id == position.ConveyorId)
            || position.IsExit && position.Route is not ("auto" or "COMMON" or "OK" or "NG"))
            || Positions.GroupBy(position => (position.UnitId, position.IsExit, Route: position.IsExit ? position.Route : null))
                .Any(group => group.Count() > 1 && group.Any(position => position.BuildSlots() is null) && (group.Key.IsExit || group.Any(position => !project.Layouts
                    .SelectMany(layout => layout.Components).Any(part => part.Id == position.ConveyorId
                        && part.Kind == LayoutComponentKind.Conveyor && part.UnitId == position.UnitId))))))
        {
            SetValidation("MaterialFlow.InvalidPositions");
            return;
        }
        if (SelectedUnit is not null) _slotDrafts[SelectedUnit.Id] = SlotName;
        if (!_applyChange(() =>
        {
            project.MaterialFlow.Enabled = Enabled;
            project.MaterialFlow.WorkpieceName = WorkpieceName.Trim();
            project.MaterialFlow.TotalFeedCount = UseTotalFeedCount ? total : null;
            project.MaterialFlow.OkRoute = OkRoute.Trim();
            project.MaterialFlow.NgRoute = NgRoute.Trim();
            foreach (var unit in project.Stations.SelectMany(station => station.Units))
            {
                if (!UseTotalFeedCount) unit.RepeatCount = count;
                if (_slotDrafts.TryGetValue(unit.Id, out var name)) unit.SlotName = name.Trim();
            }
            foreach (var position in Positions)
            {
                var component = project.Layouts.SelectMany(layout => layout.Components).Single(component => component.Id == position.Id);
                component.UnitId = position.UnitId;
                component.MaterialConveyorId = position.ConveyorId;
                component.MaterialRoute = position.IsExit ? position.StoredRoute : null;
                if (HasAdvancedMaterialSettings) component.MaterialSlots = position.BuildSlots();
            }
        }))
        {
            SetValidation("MaterialFlow.RecipeChanged");
            return;
        }
        _definitionChanged();
        IsOpen = false;
    }
}
