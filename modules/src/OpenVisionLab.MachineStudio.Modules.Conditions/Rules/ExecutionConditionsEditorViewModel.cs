using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record ExecutionConditionOption<T>(T Value, string Name);

public sealed record AppliedExecutionCondition(SimulationExecutionCondition Rule, string Device, string Effect, bool Enabled);

public sealed record ExecutionConditionDeviceChoice(LayoutItem Item, string Tag)
{
    public string Caption => string.IsNullOrEmpty(Tag) ? Item.CurrentName : $"{Item.CurrentName} · {Tag}";
}

/// <summary>Owns one recipe's pending edit and the immutable conditions captured by a new run.</summary>
/// <summary>실행 조건을 고르고 저장하는 화면 모델. 본체는 IExecutionConditionsEditor로 접근한다.</summary>
public sealed class ExecutionConditionsEditorViewModel : ViewModelBase, IExecutionConditionsEditor
{
    private readonly IExecutionConditionCatalog? _catalog = MachineModules.Current.Get<IExecutionConditionCatalog>();
    private readonly MachineLayoutViewModel _layout;
    private readonly Func<MachineProjectDocument> _getProject;
    private readonly Func<long> _getRevision;
    private readonly Func<MachineProjectDocument, long, bool, (SimulationRuntimeConfiguration? Configuration, string Error)> _compile;
    private readonly Func<bool> _canEdit;
    private readonly StudioUiPreferenceStore _preferences;
    private readonly ObservableCollection<AppliedExecutionCondition> _applied = [];
    private IReadOnlyList<LayoutItem> _devices = [];
    private IReadOnlyList<ExecutionConditionDeviceChoice> _deviceChoices = [];
    private string _deviceSearchText = string.Empty;
    private string _deviceCategory = EquipmentOutlineKindChip.AllKey;
    private bool _refreshingDeviceChoices;
    private IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionTarget>> _targets = [];
    private SimulationRuntimeConfiguration? _configuration;
    private IReadOnlyList<SimulationExecutionConditionTarget> _available = [];
    private long _revision = -1;
    private string? _projectId;
    private string? _unitId;
    private LayoutItem? _selectedDevice;
    private ExecutionConditionDraft? _draft;
    private AppliedExecutionCondition? _selectedRule;
    private string _error = string.Empty;
    private string _errorDetail = string.Empty;
    private string _configurationError = string.Empty;
    private int _seed = 1001;
    private string _bundleName = string.Empty;
    private string _notice = string.Empty;
    private SimulationConditionBundle? _selectedBundle;
    private IReadOnlyList<SimulationConditionBundle> _bundles = [];

    internal ExecutionConditionsEditorViewModel(MachineLayoutViewModel layout, Func<MachineProjectDocument> getProject,
        Func<long> getRevision, Func<MachineProjectDocument, long, bool, (SimulationRuntimeConfiguration? Configuration, string Error)> compile, Func<bool> canEdit,
        StudioUiPreferenceStore preferences, Action appliedChanged)
    {
        _layout = layout;
        _getProject = getProject;
        _getRevision = getRevision;
        _compile = compile;
        _canEdit = canEdit;
        _preferences = preferences;
        Applied = new(_applied);
        _applied.CollectionChanged += (_, _) => appliedChanged();
        AddCommand = new RelayCommand(_ => BeginEdit(null), _ => _canEdit() && Draft is null && _targets.Count > 0);
        EditCommand = new RelayCommand(_ => BeginEdit(SelectedRule), _ => _canEdit() && HasValidDefinition && Draft is null && SelectedRule is not null);
        RemoveCommand = new RelayCommand(_ => { _applied.Remove(SelectedRule!); SaveCurrent(); }, _ => _canEdit() && Draft is null && SelectedRule is not null);
        ToggleCommand = new RelayCommand(parameter => Toggle((AppliedExecutionCondition)parameter!),
            parameter => _canEdit() && Draft is null && parameter is AppliedExecutionCondition item && _applied.Contains(item));
        ApplyCommand = new RelayCommand(_ => Apply(), _ => _canEdit() && HasValidDefinition && Draft is not null);
        CancelCommand = new RelayCommand(_ => CloseDraft(), _ => Draft is not null);
        SaveBundleCommand = new RelayCommand(_ => SaveBundle(), _ => _canEdit() && Draft is null && _applied.Count > 0);
        LoadBundleCommand = new RelayCommand(_ => LoadBundle(), _ => _canEdit() && Draft is null && SelectedBundle is not null);
    }

    public ReadOnlyObservableCollection<AppliedExecutionCondition> Applied { get; }
    public IReadOnlyList<LayoutItem> Devices => _devices;
    public IReadOnlyList<ExecutionConditionDeviceChoice> DeviceChoices => _deviceChoices;
    public IReadOnlyList<EquipmentOutlineKindChip> DeviceCategories => _layout.EquipmentOutlineKindChips;
    public bool HasNoDeviceChoices => _deviceChoices.Count == 0;

    public string DeviceSearchText
    {
        get => _deviceSearchText;
        set { if (SetProperty(ref _deviceSearchText, value ?? string.Empty)) RefreshDeviceChoices(); }
    }

    public string DeviceCategory
    {
        get => _deviceCategory;
        set { if (value is not null && SetProperty(ref _deviceCategory, value)) RefreshDeviceChoices(); }
    }

    public string SelectedDeviceFilterNotice => _selectedDevice is { } selected && !DeviceChoices.Any(choice => ReferenceEquals(choice.Item, selected))
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.OutsideFilter"),
            new ExecutionConditionDeviceChoice(selected, _layout.SceneChannelCodeResolver(selected)).Caption)
        : string.Empty;
    public IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionTarget>> Targets => _targets;
    public bool HasNoTargets => _targets.Count == 0;
    public string NoTargetsText => _configurationError.Length > 0
        ? _configurationError : OpenVisionLanguageService.T("Sim.Conditions.NoTargets");
    internal bool HasValidDefinition => _configuration is not null;
    public bool HasLocalResponder { get; private set; }
    public bool RequiresLocalResponder { get; private set; }

    bool IExecutionConditionsEditor.HasValidDefinition => HasValidDefinition;
    void IExecutionConditionsEditor.Refresh(bool refreshDeviceList, bool refreshAssets) => Refresh(refreshDeviceList, refreshAssets);
    void IExecutionConditionsEditor.RefreshLocalization() => RefreshLocalization();
    object? IExecutionConditionsEditor.Capture() => Capture();
    object IExecutionConditionsEditor.CaptureLocalBaseline() => CaptureLocalBaseline();
    bool IExecutionConditionsEditor.RecipeRequiresLocalResponder() => RecipeRequiresLocalResponder();
    bool IExecutionConditionsEditor.CanUseLocalResponder(object conditions) =>
        conditions is SimulationExecutionConditions options && CanUseLocalResponder(options);
    bool IExecutionConditionsEditor.HasMissingTestTarget(object? options, MachineProjectDocument project) =>
        options is SimulationExecutionConditions { TestExpectation: { } expectation } && !expectation.HasTarget(project);
    bool IExecutionConditionsEditor.RequestsLocalResponder(object? options) =>
        options is SimulationExecutionConditions conditions && _catalog?.RequestsLocalExternalResponder(conditions) == true;
    (string? ComponentId, string? UnitId)? IExecutionConditionsEditor.LocateRecordedTarget(object recorded) =>
        recorded is SimulationExecutionConditionEvent item && FindRecordedTarget(item) is { } target ? (target.ComponentId, target.UnitId) : null;

    IReadOnlyList<string> IExecutionConditionsEditor.Describe(MachineProjectDocument project, object? conditions) =>
        (conditions as SimulationExecutionConditions)?.Conditions.Select(condition =>
            $"{EffectName(condition.Kind)} · {ScreenNames.TryTarget(project, condition.TargetId) ?? OpenVisionLanguageService.T("Inspector.RuntimeTarget")}").ToArray() ?? [];

    public bool HasHandoffSetupNotice { get; private set; }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public string ErrorDetail { get => _errorDetail; private set => SetProperty(ref _errorDetail, value); }
    public ICommand AddCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ToggleCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SaveBundleCommand { get; }
    public ICommand LoadBundleCommand { get; }
    public IReadOnlyList<SimulationConditionBundle> Bundles => _bundles;
    public string BundleName { get => _bundleName; set => SetProperty(ref _bundleName, value); }
    public string Notice { get => _notice; private set => SetProperty(ref _notice, value); }
    public SimulationConditionBundle? SelectedBundle
    {
        get => _selectedBundle;
        set { if (SetProperty(ref _selectedBundle, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public LayoutItem? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!_refreshingDeviceChoices && value is not null && _devices.Contains(value) && !ReferenceEquals(value, _layout.SelectedItem))
                _layout.Select(value.Id, singleDevice: true);
        }
    }

    public AppliedExecutionCondition? SelectedRule
    {
        get => _selectedRule;
        set
        {
            if (SetProperty(ref _selectedRule, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    public ExecutionConditionDraft? Draft
    {
        get => _draft;
        private set
        {
            if (SetProperty(ref _draft, value)) OnPropertyChanged(nameof(IsEditing));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsEditing => Draft is not null;

    internal void RefreshLocalization()
    {
        Refresh();
        OnPropertyChanged(nameof(NoTargetsText));
    }

    internal void Refresh(bool refreshDeviceList = false, bool refreshAssets = false)
    {
        var project = _getProject();
        var revision = _getRevision();
        var changedProject = _projectId != project.Id;
        var saved = changedProject ? _preferences.Read().GetConditionPreferences(project.Id) : null;
        if (changedProject)
        {
            _projectId = project.Id;
            CloseDraft();
            Notice = BundleName = string.Empty;
            _bundles = saved?.Bundles ?? [];
            OnPropertyChanged(nameof(Bundles));
            SelectedBundle = null;
        }
        var (configuration, error) = _compile(project, revision, refreshAssets);
        bool changedInputs = !ReferenceEquals(configuration, _configuration) || _configurationError != error;
        var rebuild = changedProject || refreshDeviceList || _revision != revision || _unitId != _layout.ActiveUnitId;
        if (changedProject || changedInputs)
        {
            _configuration = configuration;
            _configurationError = error;
            _available = _configuration is null ? [] : _catalog?.GetTargets(_configuration) ?? [];
            HasLocalResponder = _configuration is not null
                && _catalog?.CanUseLocalExternalResponder(_configuration, CaptureLocalBaseline()) == true;
            RequiresLocalResponder = _configuration is not null && _catalog?.RequiresLocalExternalResponder(_configuration) == true;
            OnPropertyChanged(nameof(HasLocalResponder));
            OnPropertyChanged(nameof(RequiresLocalResponder));
            OnPropertyChanged(nameof(NoTargetsText));
            CommandManager.InvalidateRequerySuggested();
        }
        _revision = revision;
        if (changedProject) Restore(saved?.Current ?? new(string.Empty, 1001, []));
        if (rebuild)
        {
            _unitId = _layout.ActiveUnitId;
            _devices = _layout.Items.Where(item => item.Component is not null && item.Kind != LayoutItemKind.Workpiece
                && (_unitId is null || item.UnitId == _unitId)).OrderBy(_layout.DefinitionOrder).ToArray();
            OnPropertyChanged(nameof(Devices));
            RefreshDeviceChoices();
        }
        var selected = _layout.SelectedItem is { } item && _devices.Contains(item) ? item : null;
        if (!rebuild && !changedInputs && ReferenceEquals(_selectedDevice, selected)) return;
        _selectedDevice = selected;
        OnPropertyChanged(nameof(SelectedDevice));
        OnPropertyChanged(nameof(SelectedDeviceFilterNotice));
        _targets = _available.Where(target => selected is not null ? target.ComponentId == selected.Id
                : _unitId is not null && target.ComponentId is null && target.UnitId == _unitId)
            .Select(target => new ExecutionConditionOption<SimulationExecutionConditionTarget>(target,
                $"{EffectName(target.Kind)} · {TargetName(project, target, selected)}")).ToArray();
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(HasNoTargets));
        HasHandoffSetupNotice = HasValidDefinition && !Targets.Any(target => target.Value.Kind == SimulationExecutionConditionKind.HandoffAcknowledgementOmission)
            && project.Sequences.Where(sequence => sequence.UnitId == _unitId).SelectMany(sequence => sequence.Steps)
                .Any(step => step.Action == SequenceStepAction.TransferUnitWorkpiece
                    && (selected is null || (step.MaterialPositionId ?? step.TargetId) == selected.Id
                        || step.MaterialPositionId is null && step.TargetId == selected.Component?.BehaviorBindingId));
        OnPropertyChanged(nameof(HasHandoffSetupNotice));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshDeviceChoices()
    {
        var tagOf = _layout.SceneChannelCodeResolver;
        var query = DeviceSearchText.Trim();
        _deviceChoices = _devices.Where(item => DeviceCategory == EquipmentOutlineKindChip.AllKey
                || EquipmentOutlineKindChip.KeyOf(item.Component!.Kind) == DeviceCategory)
            .Select(item => new ExecutionConditionDeviceChoice(item, tagOf(item)))
            .Where(choice => choice.Item.CurrentName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || choice.Tag.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

        _refreshingDeviceChoices = true;
        try
        {
            OnPropertyChanged(nameof(DeviceChoices));
            OnPropertyChanged(nameof(SelectedDevice));
            OnPropertyChanged(nameof(HasNoDeviceChoices));
            OnPropertyChanged(nameof(SelectedDeviceFilterNotice));
        }
        finally { _refreshingDeviceChoices = false; }
    }

    internal SimulationExecutionConditions? Capture()
    {
        if (_getProject().Id is { } id && id != _projectId)
        {
            var stored = _preferences.Read().GetConditionPreferences(id)?.Current;
            var rules = stored?.Conditions.Where(item => item.Enabled).Select(item => item.Rule).ToArray();
            return stored is not null && rules is { Length: > 0 } ? new(stored.Seed, rules) : null;
        }
        var enabled = _applied.Where(item => item.Enabled).Select(item => item.Rule).ToArray();
        return enabled.Length == 0 ? null : new(_seed, enabled) { UseLocalExternalResponder = RequiresLocalResponder || enabled.Any(rule => IsLocalResponse(rule.Kind)) };
    }

    internal bool RecipeRequiresLocalResponder()
    {
        Refresh();
        return RequiresLocalResponder;
    }

    internal SimulationExecutionConditions CaptureLocalBaseline() => new(_seed, []) { UseLocalExternalResponder = true };

    internal bool CanUseLocalResponder(SimulationExecutionConditions conditions)
    {
        Refresh();
        return _configuration is not null && _catalog?.CanUseLocalExternalResponder(_configuration, conditions) == true;
    }

    internal SimulationExecutionConditionTarget? FindRecordedTarget(SimulationExecutionConditionEvent recorded)
    {
        Refresh();
        return _available.FirstOrDefault(target => target.Kind == recorded.Kind && target.TargetId == recorded.TargetId);
    }

    internal static bool IsLocalResponse(SimulationExecutionConditionKind kind) => kind is
        SimulationExecutionConditionKind.ExternalInspectionResponseDelay or SimulationExecutionConditionKind.ExternalInspectionResponseOmission
        or SimulationExecutionConditionKind.ExternalInspectionResponseRejection or SimulationExecutionConditionKind.ExternalInspectionResponseDuplicate;

    internal static string EffectName(SimulationExecutionConditionKind kind) => OpenVisionLanguageService.T($"Sim.Conditions.Kind.{kind}");

    private void BeginEdit(AppliedExecutionCondition? original)
    {
        Refresh();
        var choices = original is null ? _targets : _available.Where(target => target.Kind == original.Rule.Kind
                && target.TargetId == original.Rule.TargetId)
            .Select(target => new ExecutionConditionOption<SimulationExecutionConditionTarget>(target, $"{original.Effect} · {original.Device}")).ToArray();
        if (choices.Count == 0)
        {
            Error = OpenVisionLanguageService.T("Sim.Conditions.MissingTarget");
            return;
        }
        Draft = new(_getProject(), choices, _seed, original);
        Error = ErrorDetail = string.Empty;
    }

    private void Apply()
    {
        Refresh();
        if (Draft is not { } draft || !draft.TryRead(out var seed, out var condition))
        {
            Error = OpenVisionLanguageService.T("Sim.Conditions.InvalidNumber");
            return;
        }
        var enabled = draft.Original?.Enabled ?? true;
        var plan = _applied.Where(item => item.Enabled && item != draft.Original).Select(item => item.Rule);
        if (!Validate(seed, enabled ? plan.Append(condition) : [condition])) return;
        var row = Describe(new(condition, enabled));
        if (draft.Original is { } original && _applied.IndexOf(original) is var index and >= 0) _applied[index] = row;
        else _applied.Add(row);
        _seed = seed;
        SelectedRule = row;
        CloseDraft();
        SaveCurrent();
    }

    private void Toggle(AppliedExecutionCondition item)
    {
        Refresh();
        var next = item with { Enabled = !item.Enabled };
        var index = _applied.IndexOf(item);
        if (index < 0 || next.Enabled && !Validate(_seed, _applied.Where(row => row.Enabled).Select(row => row.Rule).Append(item.Rule))) return;
        _applied[index] = next;
        SelectedRule = next;
        SaveCurrent();
    }

    private bool Validate(int seed, IEnumerable<SimulationExecutionCondition> conditions)
    {
        IReadOnlyList<string> errors = _configuration is null ? [OpenVisionLanguageService.T("Sim.Conditions.RecipeUnavailable")]
            : _catalog?.Validate(_configuration, new(seed, conditions.ToArray())) ?? [];
        Error = errors.Count == 0 ? string.Empty : OpenVisionLanguageService.T("Sim.Conditions.InvalidCondition");
        ErrorDetail = string.Join(Environment.NewLine, errors);
        return errors.Count == 0;
    }

    private AppliedExecutionCondition Describe(SimulationConditionSetting setting)
    {
        var rule = setting.Rule;
        var target = _available.FirstOrDefault(option => option.TargetId == rule.TargetId && option.Kind == rule.Kind);
        var item = _layout.Items.FirstOrDefault(item => item.Id == target?.ComponentId);
        return new(rule, TargetName(_getProject(), target, item, rule.TargetId), EffectName(rule.Kind), setting.Enabled);
    }

    private static string TargetName(MachineProjectDocument project, SimulationExecutionConditionTarget? target, LayoutItem? item, string? savedTargetId = null) =>
        target is { ComponentId: null, UnitId: { } unit } ? ScreenNames.UnitOrSequence(project, unit, null)
            : ScreenNames.ConditionTarget(project, target?.TargetId ?? savedTargetId) ?? item?.CurrentName ?? OpenVisionLanguageService.T("Inspector.RuntimeTarget");

    private SimulationConditionBundle SnapshotBundle(string name) => new(name, _seed,
        _applied.Select(item => new SimulationConditionSetting(item.Rule, item.Enabled)).ToArray());

    private void Restore(SimulationConditionBundle bundle)
    {
        _seed = bundle.Seed;
        _applied.Clear();
        foreach (var condition in bundle.Conditions) _applied.Add(Describe(condition));
        SelectedRule = null;
    }

    private void SaveCurrent(SimulationConditionBundle? bundle = null)
    {
        if (_projectId is not { } projectId) return;
        var current = SnapshotBundle(string.Empty);
        _preferences.Update(preferences =>
        {
            var bundles = preferences.GetConditionPreferences(projectId)?.Bundles ?? [];
            if (bundle is not null) bundles = bundles.Where(item => !string.Equals(item.Name, bundle.Name, StringComparison.OrdinalIgnoreCase)).Append(bundle).ToArray();
            return preferences.WithConditionPreferences(projectId, new(current, bundles));
        });
        var verified = _preferences.Read().GetConditionPreferences(projectId);
        if (verified?.Current.Seed != current.Seed || !verified.Current.Conditions.SequenceEqual(current.Conditions)
            || bundle is not null && !verified.Bundles.Any(item => item.Name == bundle.Name && item.Seed == bundle.Seed && item.Conditions.SequenceEqual(bundle.Conditions)))
        {
            Notice = OpenVisionLanguageService.T("Sim.Conditions.StoreFailed");
            return;
        }
        if (bundle is null) return;
        _bundles = verified.Bundles;
        OnPropertyChanged(nameof(Bundles));
        SelectedBundle = _bundles.First(item => item.Name == bundle.Name);
        Notice = OpenVisionLanguageService.T("Sim.Conditions.BundleSaved");
    }

    private void SaveBundle()
    {
        var name = BundleName.Trim();
        if (name.Length == 0)
        {
            Notice = OpenVisionLanguageService.T("Sim.Conditions.BundleNameRequired");
            return;
        }
        SaveCurrent(SnapshotBundle(name));
    }

    private void LoadBundle()
    {
        Refresh();
        if (SelectedBundle is not { } bundle || !Validate(bundle.Seed, bundle.Conditions.Where(item => item.Enabled).Select(item => item.Rule))) return;
        Restore(bundle);
        Notice = OpenVisionLanguageService.T("Sim.Conditions.BundleLoaded");
        SaveCurrent();
    }

    private void CloseDraft()
    {
        Draft = null;
        Error = ErrorDetail = string.Empty;
    }
}

public sealed class ExecutionConditionDraft : ViewModelBase
{
    private readonly MachineProjectDocument _project;
    private ExecutionConditionOption<SimulationExecutionConditionTarget> _target;
    private SimulationExecutionConditionOccurrence _occurrence;
    private ExecutionConditionOption<SimulationExecutionConditionStep?>? _selectedStep;

    internal ExecutionConditionDraft(MachineProjectDocument project,
        IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionTarget>> targets, int seed, AppliedExecutionCondition? original)
    {
        _project = project;
        Targets = targets;
        _target = targets[0];
        Original = original;
        var rule = original?.Rule;
        Seed = Format(seed);
        Delay = rule?.DelayRangeMilliseconds is { } range ? Format(range.Minimum) : Format(rule?.DelayMilliseconds ?? 25);
        DelayMaximum = rule?.DelayRangeMilliseconds is { } delayRange ? Format(delayRange.Maximum) : string.Empty;
        Duration = Format(rule?.DurationMilliseconds ?? 25);
        AnalogExcursion = Format(rule?.AnalogValue ?? 0);
        AnalogDrift = Format(rule?.AnalogDelta ?? 0);
        AxisOffset = Format(rule?.AxisOriginOffsetMillimeters ?? 0);
        EventNumber = Format(rule?.EventNumber ?? 1);
        Probability = Format((rule?.Probability ?? 1) * 100);
        StepChoices = ResolveSteps();
        if (rule?.StepId is null) _selectedStep = DefaultStep();
        else
        {
            var matches = StepChoices.Where(choice => choice.Value is { } step && step.StepId == rule.StepId
                && (rule.SequenceId is null || rule.SequenceId == step.SequenceId)).Take(2).ToArray();
            if (matches.Length == 1) _selectedStep = matches[0];
        }
        ForcedValue = rule?.ForcedValue ?? false;
        Occurrence = rule?.Occurrence ?? DefaultOccurrence(Target.Value.Kind);
        SlipStart = Format(rule?.SlipStartMillimeters ?? 0);
        SlipEnd = Format(rule?.SlipEndMillimeters ?? 100);
        SlipPercent = Format(rule?.SlipPercent ?? 2);
        X = Format(rule?.XRange?.Minimum ?? rule?.X ?? 0);
        Y = Format(rule?.YRange?.Minimum ?? rule?.Y ?? 0);
        Rotation = Format(rule?.RotationRange?.Minimum ?? rule?.Rotation ?? 0);
        XMaximum = rule?.XRange is { } x ? Format(x.Maximum) : string.Empty;
        YMaximum = rule?.YRange is { } y ? Format(y.Maximum) : string.Empty;
        RotationMaximum = rule?.RotationRange is { } angle ? Format(angle.Maximum) : string.Empty;
    }

    internal AppliedExecutionCondition? Original { get; }
    public IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionTarget>> Targets { get; }
    public IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionStep?>> StepChoices { get; private set; }
    public ExecutionConditionOption<SimulationExecutionConditionStep?>? SelectedStep
    {
        get => _selectedStep;
        set => SetProperty(ref _selectedStep, value);
    }
    public string Seed { get; set; }
    public string Delay { get; set; }
    public string DelayMaximum { get; set; }
    public string Duration { get; set; }
    public string AnalogExcursion { get; set; }
    public string AnalogDrift { get; set; }
    public string AxisOffset { get; set; }
    public string SlipStart { get; set; }
    public string SlipEnd { get; set; }
    public string SlipPercent { get; set; }
    public string EventNumber { get; set; }
    public string Probability { get; set; }
    public string X { get; set; }
    public string Y { get; set; }
    public string Rotation { get; set; }
    public string XMaximum { get; set; }
    public string YMaximum { get; set; }
    public string RotationMaximum { get; set; }
    public bool ForcedValue { get; set; }
    public bool IsPlacement => Target.Value.Kind == SimulationExecutionConditionKind.WorkpiecePlacement;
    public bool IsVibration => Target.Value.Kind == SimulationExecutionConditionKind.ExposureVibration;
    public bool IsForced => Target.Value.Kind == SimulationExecutionConditionKind.ForcedDigitalInput;
    public bool IsCarryDrop => Target.Value.Kind == SimulationExecutionConditionKind.RobotCarryDrop;
    public bool IsSlip => Target.Value.Kind == SimulationExecutionConditionKind.ConveyorMaterialSlip;
    public bool UsesDelay => Target.Value.Kind is SimulationExecutionConditionKind.DigitalInputDelay or SimulationExecutionConditionKind.AxisMotionDelay
        || UsesDelayRange;
    public bool UsesDelayRange => Target.Value.Kind is SimulationExecutionConditionKind.DigitalOutputDelay
        or SimulationExecutionConditionKind.CameraTriggerDelay or SimulationExecutionConditionKind.ExternalInspectionResponseDelay;
    public bool IsAnalogExcursion => Target.Value.Kind == SimulationExecutionConditionKind.AnalogInputExcursion;
    public bool IsAnalogDrift => Target.Value.Kind == SimulationExecutionConditionKind.AnalogInputDrift;
    public bool IsAxisOffset => Target.Value.Kind == SimulationExecutionConditionKind.AxisOriginOffset;
    public bool UsesDuration => IsForced || IsAnalogExcursion || IsAnalogDrift || Target.Value.Kind is
        SimulationExecutionConditionKind.AxisMotionBlocked or SimulationExecutionConditionKind.AxisFollowingError
        or SimulationExecutionConditionKind.AxisServoAlarm or SimulationExecutionConditionKind.CylinderTravelBlocked
        or SimulationExecutionConditionKind.CylinderExtendedSensorLost;
    public bool UsesLocalResponder => ExecutionConditionsEditorViewModel.IsLocalResponse(Target.Value.Kind);
    public string AnalogValueCaption => AnalogCaption("Sim.Conditions.AnalogValue");
    public string AnalogDeltaCaption => AnalogCaption("Sim.Conditions.AnalogDelta");
    private bool RequiresStep => IsCarryDrop || IsAnalogExcursion || IsAnalogDrift;

    private string AnalogCaption(string key) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), Target.Value.Unit ?? string.Empty);
    public bool IsNth => Occurrence == SimulationExecutionConditionOccurrence.EventNumber;
    public bool IsProbability => Occurrence == SimulationExecutionConditionOccurrence.Probability;
    public IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionOccurrence>> Occurrences =>
        Enum.GetValues<SimulationExecutionConditionOccurrence>().Select(value =>
            new ExecutionConditionOption<SimulationExecutionConditionOccurrence>(value, OpenVisionLanguageService.T($"Sim.Conditions.Occurrence.{value}"))).ToArray();

    public ExecutionConditionOption<SimulationExecutionConditionTarget> Target
    {
        get => _target;
        set
        {
            var previous = _target;
            if (value is null || !SetProperty(ref _target, value)) return;
            StepChoices = ResolveSteps();
            OnPropertyChanged(nameof(StepChoices));
            SelectedStep = DefaultStep();
            if (Original is null && Occurrence == DefaultOccurrence(previous.Value.Kind))
                Occurrence = DefaultOccurrence(value.Value.Kind);
            OnPropertyChanged(nameof(IsPlacement));
            OnPropertyChanged(nameof(IsVibration));
            OnPropertyChanged(nameof(IsForced));
            OnPropertyChanged(nameof(UsesDelay));
            OnPropertyChanged(nameof(UsesDelayRange));
            OnPropertyChanged(nameof(IsCarryDrop));
            OnPropertyChanged(nameof(IsSlip));
            OnPropertyChanged(nameof(IsAnalogExcursion));
            OnPropertyChanged(nameof(IsAnalogDrift));
            OnPropertyChanged(nameof(IsAxisOffset));
            OnPropertyChanged(nameof(UsesDuration));
            OnPropertyChanged(nameof(UsesLocalResponder));
            OnPropertyChanged(nameof(AnalogValueCaption));
            OnPropertyChanged(nameof(AnalogDeltaCaption));
        }
    }

    public SimulationExecutionConditionOccurrence Occurrence
    {
        get => _occurrence;
        set
        {
            if (!SetProperty(ref _occurrence, value)) return;
            OnPropertyChanged(nameof(IsNth));
            OnPropertyChanged(nameof(IsProbability));
        }
    }

    private ExecutionConditionOption<SimulationExecutionConditionStep?>? DefaultStep() =>
        RequiresStep && StepChoices.Count != 1 ? null : StepChoices.FirstOrDefault();

    private static SimulationExecutionConditionOccurrence DefaultOccurrence(SimulationExecutionConditionKind kind) =>
        kind is SimulationExecutionConditionKind.DigitalInputDelay or SimulationExecutionConditionKind.DigitalInputPulseOmission
            or SimulationExecutionConditionKind.ForcedDigitalInput or SimulationExecutionConditionKind.AxisMotionDelay
            or SimulationExecutionConditionKind.WorkpiecePlacement or SimulationExecutionConditionKind.ExposureVibration
            ? SimulationExecutionConditionOccurrence.Every
            : SimulationExecutionConditionOccurrence.EventNumber;

    private IReadOnlyList<ExecutionConditionOption<SimulationExecutionConditionStep?>> ResolveSteps()
    {
        var choices = _project.Sequences
            .SelectMany((sequence, sequenceIndex) => sequence.Steps.Select((step, index) => (sequence, sequenceIndex, step, index)))
            .Where(entry => Target.Value.Steps.Any(target => target.SequenceId == entry.sequence.Id && target.StepId == entry.step.Id))
            .Select(entry =>
            {
                var scope = ScreenNames.UnitOrSequence(_project, entry.sequence.UnitId, entry.sequence.Id);
                if (_project.Sequences.Count(sequence => sequence.UnitId == entry.sequence.UnitId) > 1)
                {
                    var name = string.IsNullOrWhiteSpace(entry.sequence.Name) || entry.sequence.Name == entry.sequence.Id
                        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Sim.Conditions.SequenceNumber"), entry.sequenceIndex + 1)
                        : entry.sequence.Name;
                    if (!string.Equals(scope, name, StringComparison.Ordinal)) scope += $" · {name}";
                }
                var text = Target.Value.Kind is SimulationExecutionConditionKind.RobotCarryDrop or SimulationExecutionConditionKind.RobotPickupFailure
                    ? ScreenNames.RobotConditionStep(_project, Target.Value.TargetId, entry.sequence, entry.step.Id)
                    : entry.step.Name == entry.step.Id ? ScreenNames.Step(entry.sequence, entry.step.Id)
                    : string.IsNullOrWhiteSpace(entry.step.Name) ? (entry.index + 1).ToString(CultureInfo.CurrentCulture) : entry.step.Name;
                return new ExecutionConditionOption<SimulationExecutionConditionStep?>(new(entry.sequence.Id, entry.step.Id), $"{scope} · {text}");
            });
        if (!RequiresStep) choices = choices.Prepend(new(null, OpenVisionLanguageService.T("Sim.Conditions.AnyStep")));
        return choices.ToArray();
    }

    internal bool TryRead(out int seed, out SimulationExecutionCondition condition)
    {
        condition = null!;
        var delay = 0;
        var duration = 0;
        var nth = 1;
        double probability = 100, x = 0, y = 0, rotation = 0;
        double slipStart = 0, slipEnd = 0, slipPercent = 0;
        double analogValue = 0, analogDelta = 0, axisOffset = 0;
        SimulationExecutionConditionRange? xRange = null, yRange = null, rotationRange = null, delayRange = null;
        if (!int.TryParse(Seed, out seed) || SelectedStep is null || ((UsesDelay || IsCarryDrop) && !int.TryParse(Delay, out delay))
            || (UsesDuration && !int.TryParse(Duration, out duration)) || (IsNth && !int.TryParse(EventNumber, out nth))
            || (IsAnalogExcursion && !TryNumber(AnalogExcursion, out analogValue))
            || (IsAnalogDrift && !TryNumber(AnalogDrift, out analogDelta))
            || (IsAxisOffset && !TryNumber(AxisOffset, out axisOffset))
            || (IsProbability && !TryNumber(Probability, out probability))
            || (IsVibration && !TryNumber(X, out x))
            || (IsSlip && (!TryNumber(SlipStart, out slipStart) || !TryNumber(SlipEnd, out slipEnd) || !TryNumber(SlipPercent, out slipPercent)))
            || (IsPlacement && (!TryValue(X, XMaximum, out x, out xRange) || !TryValue(Y, YMaximum, out y, out yRange)
                || !TryValue(Rotation, RotationMaximum, out rotation, out rotationRange)))) return false;

        if (UsesDelayRange && !string.IsNullOrWhiteSpace(DelayMaximum))
        {
            if (!int.TryParse(DelayMaximum, out int maximum)) return false;
            delayRange = new(delay, maximum);
        }

        condition = new(Original?.Rule.Id ?? Guid.NewGuid().ToString("N"), Target.Value.Kind, Target.Value.TargetId,
            DelayMilliseconds: delay, Occurrence: Occurrence, EventNumber: nth, Probability: probability / 100,
            StepId: SelectedStep.Value?.StepId, X: x, Y: y, Rotation: rotation, ForcedValue: IsForced ? ForcedValue : null,
            DurationMilliseconds: duration, XRange: xRange, YRange: yRange, RotationRange: rotationRange)
        {
            SequenceId = SelectedStep.Value?.SequenceId,
            DelayRangeMilliseconds = delayRange,
            AnalogValue = analogValue,
            AnalogDelta = analogDelta,
            AxisOriginOffsetMillimeters = axisOffset,
            SlipStartMillimeters = slipStart,
            SlipEndMillimeters = slipEnd,
            SlipPercent = slipPercent
        };
        return true;
    }

    private static bool TryValue(string first, string maximum, out double value, out SimulationExecutionConditionRange? range)
    {
        range = null;
        if (!TryNumber(first, out value)) return false;
        if (string.IsNullOrWhiteSpace(maximum)) return true;
        if (!TryNumber(maximum, out var end)) return false;
        range = new(value, end);
        return true;
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);

    private static string Format<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.CurrentCulture);
}
