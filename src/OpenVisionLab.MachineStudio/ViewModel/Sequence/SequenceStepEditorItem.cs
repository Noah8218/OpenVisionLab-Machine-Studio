using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Extensions;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class SequenceStepEditorItem : ViewModelBase
{
    private readonly SequenceStepDefinition _definition;
    private readonly string _sequenceId;
    private readonly IReadOnlyList<SequenceStepAction> _availableActions;
    private readonly SequenceStepTemplateCatalog _templateCatalog;
    private readonly IReadOnlyList<SequenceAuthoringTarget> _authoringTargets;
    private readonly IReadOnlyList<SequenceAuthoringTarget> _destinationUnits;
    private IReadOnlyList<SequenceAuthoringTarget> _workpieceTargets;
    private readonly IReadOnlyList<SequenceExpectedStateTarget> _expectedStateTargets;
    private readonly bool _isTerminal;
    private IReadOnlyList<SequenceCompilationError> _validationErrors = Array.Empty<SequenceCompilationError>();
    private string _validationText = "Valid";
    private bool _isExecuting;
    private bool _isSearchMatch;
    private bool _isEditingSelection;
    private readonly HashSet<string> _invalidRoutes = [];

    public SequenceStepEditorItem(
        SequenceStepDefinition definition,
        string sequenceId,
        int order,
        IReadOnlyList<SequenceStepAction> nonTerminalActions,
        SequenceStepTemplateCatalog templateCatalog,
        IReadOnlyList<SequenceAuthoringTarget> authoringTargets,
        IReadOnlyList<SequenceAuthoringTarget> workpieceTargets,
        IReadOnlyList<SequenceExpectedStateTarget> expectedStateTargets,
        IReadOnlyList<SequenceAuthoringTarget>? destinationUnits = null)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _sequenceId = sequenceId ?? string.Empty;
        ArgumentNullException.ThrowIfNull(nonTerminalActions);
        _templateCatalog = templateCatalog ?? throw new ArgumentNullException(nameof(templateCatalog));
        _authoringTargets = authoringTargets ?? throw new ArgumentNullException(nameof(authoringTargets));
        _destinationUnits = destinationUnits ?? authoringTargets.Where(target => target.Kind == SequenceAuthoringTargetKind.Unit).ToArray();
        _workpieceTargets = workpieceTargets ?? throw new ArgumentNullException(nameof(workpieceTargets));
        _expectedStateTargets = expectedStateTargets ?? throw new ArgumentNullException(nameof(expectedStateTargets));
        Order = order;
        _isTerminal = definition.Action is SequenceStepAction.Complete or SequenceStepAction.None;
        if (_isTerminal)
        {
            _availableActions = new[] { definition.Action };
        }
        else
        {
            SequenceStepAction[] targetBackedActions = nonTerminalActions
                .Where(SequenceStepTemplateCatalog.IsActionAvailable)
                .Where(action => action == SequenceStepAction.Delay || _templateCatalog.GetTargets(action, _authoringTargets).Count != 0)
                .ToArray();
            _availableActions = targetBackedActions.Contains(definition.Action)
                ? targetBackedActions
                : new[] { definition.Action }.Concat(targetBackedActions).ToArray();
        }
    }

    internal string DefinitionSnapshot => JsonSerializer.Serialize(_definition);

    internal string? TeachingPositionName { get => _definition.TeachingPositionName; set => _definition.TeachingPositionName = value; }

    internal SequenceStepDefinition CopyDefinition() => JsonSerializer.Deserialize<SequenceStepDefinition>(DefinitionSnapshot)!;

    internal SequenceStepEditorItem CreateDraft() => new(CopyDefinition(), _sequenceId, Order, _availableActions,
        _templateCatalog, _authoringTargets, _workpieceTargets, _expectedStateTargets, _destinationUnits) { ExampleSource = ExampleSource, AxisDefinitions = AxisDefinitions, StepOrder = StepOrder, StepLabel = StepLabel, CameraLookup = CameraLookup, SequenceSteps = SequenceSteps, MaterialTargets = MaterialTargets };

    internal void ApplyDraft(SequenceStepDefinition draft)
    {
        if (!string.Equals(draft.Id, Id, StringComparison.Ordinal)) throw new ArgumentException("Step identity changed.", nameof(draft));
        // 자동 생성이 만든 축 이동 스텝(nameMode 없음, 이름이 생성기 고정 이름 그대로)의 목표를 사용자가 바꾸면 이름이 낡는다
        // (역할 검증 2회차 파우치: "셔틀 축 원점으로 복귀"인데 목표 300 mm). 이때 자동 이름으로 넘겨 아래에서 목표에 맞는 이름을 다시 만든다.
        // 같은 초안에서 이름을 직접 고쳤으면 nameMode가 custom이라 해당하지 않는다.
        bool generatedMoveGoalChanged = _definition.Action == SequenceStepAction.MoveAxis && draft.Action == SequenceStepAction.MoveAxis
            && draft.NameMode is null && string.Equals(draft.Name, _definition.Name, StringComparison.Ordinal)
            && (!string.Equals(draft.Parameter, _definition.Parameter, StringComparison.Ordinal)
                || !string.Equals(draft.TeachingPositionName, _definition.TeachingPositionName, StringComparison.Ordinal))
            && SequenceStepNameBuilder.IsGeneratedMoveName(_definition.Name);
        _definition.Name = draft.Name;
        _definition.NameMode = generatedMoveGoalChanged ? SequenceStepNameMode.Auto : draft.NameMode;
        _definition.Action = draft.Action;
        _definition.AdditionalSignals = draft.AdditionalSignals?.ToList();
        _definition.AnySignal = draft.AnySignal;
        _definition.ArrayMove = draft.ArrayMove;
        _definition.TargetId = draft.TargetId;
        _definition.Parameter = draft.Parameter;
        _analogMinimumText = _analogMaximumText = null;
        _definition.TeachingPositionName = draft.TeachingPositionName;
        _definition.TimeoutMs = draft.TimeoutMs;
        _definition.NextStepId = draft.NextStepId;
        _definition.ErrorStepId = draft.ErrorStepId;
        _definition.FailureStepId = draft.FailureStepId;
        _definition.ExpectedTargetId = draft.ExpectedTargetId;
        _definition.ExpectedState = draft.ExpectedState;
        _definition.WorkpieceComponentId = draft.WorkpieceComponentId;
        _definition.WaitForAxisCompletion = draft.WaitForAxisCompletion;
        _definition.WaitForHandoffAcknowledgement = draft.WaitForHandoffAcknowledgement;
        _definition.EjectionDelayMilliseconds = draft.EjectionDelayMilliseconds;
        _definition.DestinationUnitId = draft.DestinationUnitId;
        _definition.MaterialPositionId = draft.MaterialPositionId;
        _definition.ExtensionData = draft.ExtensionData is null ? null : new(draft.ExtensionData);
        _definition.MarkText = draft.MarkText;
        _definition.CorrectionCaptureStepId = draft.CorrectionCaptureStepId;
        _definition.MaxCorrections = draft.MaxCorrections;
        // spec5 7.10: 자동 이름 스텝은 적용할 때마다 대상 · 동작으로 이름을 다시 만든다(직접 고친 이름은 custom이라 건드리지 않는다).
        if (NameMode == SequenceStepNameMode.Auto && SequenceStepNameBuilder.Build(_definition, _authoringTargets, _workpieceTargets, AxisDefinitions) is { } autoName) _definition.Name = autoName;
        OnPropertyChanged(string.Empty);
        NotifyInspectorPresentation();
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal Func<string, int>? StepOrder { get; init; }
    /// <summary>다음 · 오류 · 실패 경로를 사용자가 아는 "순번 이름"으로 보인다(스텝 ID는 화면에 쓰지 않는다, 2026-12-03 사용자 지시).</summary>
    internal Func<string, string?>? StepLabel { get; init; }
    public int Order { get; }
    public string SequenceId => _sequenceId;
    internal IReadOnlyList<VirtualAxisDefinition> AxisDefinitions { get; init; } = Array.Empty<VirtualAxisDefinition>();
    internal IReadOnlyList<SequenceStepDefinition> SequenceSteps { get; init; } = Array.Empty<SequenceStepDefinition>();
    internal IReadOnlyList<SequenceAuthoringTarget> MaterialTargets { get; init; } = Array.Empty<SequenceAuthoringTarget>();
    internal Func<string, VirtualCameraDefinition?>? CameraLookup { get; init; }
    public string StepTimingText
    {
        get
        {
            if (Action == SequenceStepAction.Delay)
                return Timing("Seq.StepTiming.Delay", Parameter);
            if (Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult
                && CameraLookup?.Invoke(TargetId) is { } camera)
            {
                if (camera.Inspection is { Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D, Mode: CameraInspectionResultMode.Block } external)
                    return Timing("Seq.StepTiming.External", external.EffectiveTimeoutSeconds);
                if (camera.Generator is { } generator && Action == SequenceStepAction.TriggerCamera)
                    return Timing("Seq.StepTiming.Generation", generator.TimeoutSeconds);
                if (Action == SequenceStepAction.TriggerCamera)
                {
                    int milliseconds = camera.ExposureDelayMilliseconds + camera.TransferDelayMilliseconds
                        + (camera.NumericalInput?.GenerationDelayMilliseconds ?? 0) + (camera.NumericalInput?.ResponseDelayMilliseconds ?? 0);
                    return Timing("Seq.StepTiming.Acquisition", milliseconds / 1000m);
                }
            }
            return TimeoutMs > 0 ? Timing("Seq.StepTiming.Wait", TimeoutMs / 1000m) : string.Empty;
        }
    }

    private static string Timing(string key, object value) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), value);
    private bool? SignalValue => bool.TryParse(Parameter?.Trim(), out bool value) ? value : Parameter?.Trim() == "1" ? true : Parameter?.Trim() == "0" ? false : null;
    private string StepListTimeoutText => TimeoutMs == 0 ? OpenVisionLanguageService.T("R24.NoTimeout") : string.Format(CultureInfo.InvariantCulture, OpenVisionLanguageService.T("R24.StepTimeout"), (TimeoutMs / 1000m).ToString("0.###", CultureInfo.InvariantCulture));
    // 시안 v26 E23: 1. 장비 배치 [스텝] 모드 속성 머리의 동작 아이콘(흐름도 카드 SequenceTaskGroupViewModel.KindIconKey와 같은 키).
    public string ActionIconKey => Action switch
    {
        SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone or SequenceStepAction.Wait or SequenceStepAction.WaitAnalogRange => "r44.wait",
        SequenceStepAction.TriggerCamera => "r44.camera",
        SequenceStepAction.WaitVisionResult => "r44.inspect",
        SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange => "r44.branch",
        _ => "r44.target"
    };
    public string StepListActionText => Action == SequenceStepAction.SetSignal && SignalValue is { } value ? OpenVisionLanguageService.T(value ? "R24.OutputOn" : "R24.OutputOff") : OpenVisionLanguageService.T(Action is SequenceStepAction.MoveAxis or SequenceStepAction.TriggerCamera or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.Loop ? $"Seq.Kind.{Action}" : $"Sequence.Action.{Action}", Action.ToString(), Action.ToString());
    public bool HasTableNumber => Action is SequenceStepAction.MoveAxis or SequenceStepAction.Delay || RequiresPositiveTimeout(Action);
    public string TableNumber => RequiresPositiveTimeout(Action)
        ? (TimeoutMs / 1000m).ToString("0.###", CultureInfo.InvariantCulture) : Parameter;
    public string TableNumberRole => OpenVisionLanguageService.T(RequiresPositiveTimeout(Action) ? "Seq.Table.Timeout"
        : Action == SequenceStepAction.Delay ? "Seq.Table.Delay" : "R24.AxisTargetPosition");
    public string TableNumberUnit => RequiresPositiveTimeout(Action) || Action == SequenceStepAction.Delay ? "s"
        : AxisDefinitions.FirstOrDefault(axis => axis.Id == TargetId)?.ResolveUnit() ?? string.Empty;

    public string StepListParameterText
    {
        get
        {
            if (HasMaterialPosition && MaterialPositionId.Length > 0)
                return MaterialPositionOptions.FirstOrDefault(option => option.Id == MaterialPositionId)?.Name ?? OpenVisionLanguageService.T("Sequence.TargetMissing");
            if (HasMarkText) return MarkText;
            if (HasPoseCorrection) return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Sequence.CorrectionCountSummary"), MaxCorrections);
            if (Action == SequenceStepAction.Delay) return $"{Parameter} s";
            if (Action == SequenceStepAction.SetSignal && SignalValue is not null) return string.Empty;
            // 되돌아갈 스텝은 스텝 ID 대신 전이 요약(TransitionSummary)과 같은 "순번 이름"으로 보인다(사용자 지시 2026-12-03).
            if (Action == SequenceStepAction.Loop) return string.IsNullOrEmpty(FailureStepId) ? $"×{Parameter}"
                : $"×{Parameter} → {StepLabel?.Invoke(FailureStepId) ?? OpenVisionLanguageService.T("Seq.Route.MissingStep", "없는 스텝", "Missing step")}";
            // 조건 분기는 기다리지 않아 제한 시간이 없다.
            if (Action == SequenceStepAction.IfSignal) return SignalValue is { } expected ? expected ? "ON" : "OFF" : Parameter ?? string.Empty;
            if (HasAnalogRange) return AnalogSequenceRange.TryParse(Parameter, out var range)
                ? $"{range.Minimum:R}–{range.Maximum:R} {AnalogRangeUnit}".TrimEnd() : string.Empty;
            if (Action == SequenceStepAction.WaitSignal) return $"{(SignalValue is { } value ? value ? "ON" : "OFF" : Parameter)} · {StepListTimeoutText}";
            if (Action == SequenceStepAction.WaitAxisDone && (string.IsNullOrWhiteSpace(Parameter) || string.Equals(Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase))) return StepListTimeoutText;
            // 팝업 QA P2-24: 촬영 스텝의 값 "default"는 검사 레시피를 따로 정하지 않았다는 내부 기본값이라 화면에 쓰지 않는다(카드는 "대상 · 촬영"으로 보인다).
            if (Action == SequenceStepAction.TriggerCamera && string.Equals(Parameter?.Trim(), "default", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            string? unit = Action == SequenceStepAction.MoveAxis ? AxisDefinitions.FirstOrDefault(axis => axis.Id == TargetId)?.ResolveUnit() : null;
            return string.IsNullOrEmpty(unit) ? Parameter ?? string.Empty : $"{Parameter} {unit}";
        }
    }
    public string StepListNextText => _isTerminal ? OpenVisionLanguageService.T("R24.CycleEnd") : string.IsNullOrEmpty(TransitionSummary) ? OpenVisionLanguageService.T("Sequence.Next") : TransitionSummary;
    public string Id => _definition.Id;
    public string TransitionSummary => Action is SequenceStepAction.Complete
        ? OpenVisionLanguageService.T("Sequence.Complete", "완료", "Complete")
        : string.Join("  |  ", new[]
        {
            FormatTransition(Action == SequenceStepAction.BranchAnalogRange ? "Sequence.AnalogInRange" : "Sequence.Next", NextStepId),
            FormatTransition("Sequence.Error", ErrorStepId),
            FormatTransition(Action == SequenceStepAction.BranchAnalogRange ? "Sequence.AnalogOutsideRange" : "Sequence.Failure", FailureStepId)
        }.Where(transition => transition.Length != 0));
    public bool IsSearchMatch
    {
        get => _isSearchMatch;
        internal set => SetProperty(ref _isSearchMatch, value);
    }

    public bool IsExecuting
    {
        get => _isExecuting;
        internal set { if (SetProperty(ref _isExecuting, value)) OnPropertyChanged(nameof(StepListStatusText)); }
    }
    private bool _isVisited;
    /// <summary>지금 보이는 실행(진행 중이거나 마지막으로 끝난 실행)에서 이 스텝을 지났는가. 흐름도 카드의 지나간 경로 표시(옅은 바탕 · ✓, 시안 v21) 기준이다.</summary>
    public bool IsVisited { get => _isVisited; internal set => SetProperty(ref _isVisited, value); }
    private bool _isAlarm;
    /// <summary>실행 중 시퀀스가 알람(Faulted) 상태이고 이 스텝이 그 현재 스텝인가. 흐름도 카드의 알람 테두리 · 흔들림 기준이다.</summary>
    public bool IsAlarm { get => _isAlarm; internal set => SetProperty(ref _isAlarm, value); }
    public bool IsEditingSelection { get => _isEditingSelection; internal set => SetProperty(ref _isEditingSelection, value); }
    private bool _isListExpanded;
    /// <summary>왼쪽 스텝 목록에서 이 줄 아래 입력이 펼쳐졌는가. 선택과 별개다(직접 접어도 선택은 유지). 한 번에 하나는 SequenceEditorViewModel이 보장한다.</summary>
    public bool IsListExpanded { get => _isListExpanded; internal set => SetProperty(ref _isListExpanded, value); }
    internal string? ExampleSource { get; init; }
    public string DisplayName => OpenVisionLanguageService.TUserText(
        "sequence",
        $"{_sequenceId}.step.{Id}.name",
        string.IsNullOrWhiteSpace(Name) ? StepListActionText : ExampleSource is null ? Name
            : OpenVisionLanguageService.DefaultLabel($"Example.Step.{ExampleSource}.{_sequenceId}.{Id}", Name));
    public string TargetDisplayName
    {
        get
        {
            if (Action is SequenceStepAction.None or SequenceStepAction.Complete or SequenceStepAction.Delay) return "—";
            string name = UsesWorkpieceAsTarget
                ? string.IsNullOrWhiteSpace(WorkpieceComponentId)
                    ? OpenVisionLanguageService.T("Sequence.NoWorkpieceAssociation", "작업물 연결 안 함", "No workpiece association")
                    : ResolveTargetName(WorkpieceComponentId, _workpieceTargets)
                : ResolveTargetName(TargetId, AvailableTargets);
            return HasDestinationUnit ? $"{name} → {ResolveTargetName(DestinationUnitId, _destinationUnits)}" : name;
        }
    }
    public string TargetIdentityText => Action is SequenceStepAction.None or SequenceStepAction.Complete or SequenceStepAction.Delay
        ? string.Empty
        : HasDestinationUnit ? $"{TargetId} → {DestinationUnitId}" : UsesWorkpieceAsTarget ? WorkpieceComponentId : TargetId;
    // 내부 키(TargetIdentityText)는 도움말에만 둔다. 화면 태그가 있으면 이름 뒤에 붙인다(예: 상면 카메라 · CAM-01).
    // 시안 v26 R04: 신호 꼬리표 "CV-01.run"의 ".run" 같은 신호 키는 보이지 않고 장치 태그(CV-01)만 붙인다.
    public string StepListTargetText => !HasDestinationUnit && !UsesWorkpieceAsTarget
        && AvailableTargets.FirstOrDefault(target => string.Equals(target.Id, TargetId, StringComparison.Ordinal)) is { DisplayTag.Length: > 0 } tagged
        && !TargetDisplayName.Contains(ScreenTag(tagged.DisplayTag), StringComparison.Ordinal)
            ? $"{TargetDisplayName} · {ScreenTag(tagged.DisplayTag)}" : TargetDisplayName;
    /// <summary>"CV-01.run" → "CV-01". 신호 끝말(.run · .det …)은 내부 키라 화면에서 뺀다.</summary>
    internal static string ScreenTag(string displayTag) => displayTag.IndexOf('.') is var dot and > 0 ? displayTag[..dot] : displayTag;
    // 카드 부제: 시안 v26 R04 "검사 컨베이어 · 실행"(장치 이름 · 동작). 예전 "CV-01.run (…)"의 신호 키는 CardTargetKeyText로 도움말에만.
    public string CardTargetText => !HasDestinationUnit && !UsesWorkpieceAsTarget
        && AvailableTargets.FirstOrDefault(target => string.Equals(target.Id, TargetId, StringComparison.Ordinal)) is { DisplayTag.Length: > 0, SignalName.Length: > 0 } signal
            ? signal.SignalName
            : !HasDestinationUnit && !UsesWorkpieceAsTarget
              && AvailableTargets.FirstOrDefault(target => string.Equals(target.Id, TargetId, StringComparison.Ordinal)) is { Kind: SequenceAuthoringTargetKind.Axis or SequenceAuthoringTargetKind.Camera, DisplayTag.Length: > 0 } part
                ? $"{part.Name} {part.DisplayTag}"
                : StepListTargetText;
    /// <summary>카드 도움말에만 쓰는 신호 꼬리표("CV-01.run"). 신호가 아니면 빈 문자열.</summary>
    public string CardTargetKeyText => !HasDestinationUnit && !UsesWorkpieceAsTarget
        && AvailableTargets.FirstOrDefault(target => string.Equals(target.Id, TargetId, StringComparison.Ordinal)) is { DisplayTag.Length: > 0, SignalName.Length: > 0 } signal
            ? signal.DisplayTag : string.Empty;
    public bool IsTerminal => _isTerminal;
    public IReadOnlyList<SequenceStepAction> AvailableActions => _availableActions;
    public IReadOnlyList<SequenceAuthoringTarget> AvailableTargets =>
        _definition.Action is SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece
            ? Array.Empty<SequenceAuthoringTarget>()
            : _templateCatalog.GetTargets(_definition.Action, _authoringTargets);
    public IReadOnlyList<SequenceAuthoringTarget> AvailableWorkpieceTargets => _workpieceTargets;
    public IReadOnlyList<SequenceAuthoringTarget> AvailableDestinationUnits => _destinationUnits;
    public bool HasDestinationUnit => Action == SequenceStepAction.TransferUnitWorkpiece;
    public bool WaitForHandoffAcknowledgement
    {
        get => _definition.WaitForHandoffAcknowledgement;
        set
        {
            if (_definition.WaitForHandoffAcknowledgement == value) return;
            _definition.WaitForHandoffAcknowledgement = value;
            OnPropertyChanged();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool HasAxisCompletionOption => Action == SequenceStepAction.MoveAxis;
    public bool WaitForAxisCompletion
    {
        get => _definition.WaitForAxisCompletion;
        set
        {
            if (_definition.WaitForAxisCompletion == value) return;
            _definition.WaitForAxisCompletion = value;
            OnPropertyChanged();
            NotifyInspectorPresentation();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public int EjectionDelayMilliseconds
    {
        get => _definition.EjectionDelayMilliseconds;
        set { if (_definition.EjectionDelayMilliseconds == value) return; _definition.EjectionDelayMilliseconds = value; OnPropertyChanged(); DefinitionChanged?.Invoke(this, EventArgs.Empty); }
    }
    public bool HasEjectionDelay => Action == SequenceStepAction.EjectUnitWorkpiece;
    public bool HasMaterialPosition => Action is SequenceStepAction.MoveAxis or SequenceStepAction.TransferUnitWorkpiece
        or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece;
    public bool HasExtendedInputs => Action == SequenceStepAction.WaitSignal && SequenceStepHandlers.WaitSignal is not null;
    public object? ExtendedInputs => HasExtendedInputs ? SequenceStepHandlers.WaitSignal?.CreateEditor(_definition, OnExtendedInputChanged) : null;
    public bool HasMarkText => Action == SequenceStepAction.MarkWorkpiece && SequenceStepTemplateCatalog.IsActionAvailable(Action);
    public bool HasPoseCorrection => Action == SequenceStepAction.CorrectPose && SequenceStepTemplateCatalog.IsActionAvailable(Action);
    public string MarkText
    {
        get => _definition.MarkText ?? string.Empty;
        set => SetNullable(_definition.MarkText, value, current => _definition.MarkText = current);
    }
    public string CorrectionCaptureStepId
    {
        get => _definition.CorrectionCaptureStepId ?? string.Empty;
        set => SetNullable(_definition.CorrectionCaptureStepId, value, current => _definition.CorrectionCaptureStepId = current);
    }
    public int MaxCorrections
    {
        get => _definition.MaxCorrections ?? 2;
        set { if (value == MaxCorrections) return; _definition.MaxCorrections = value; OnPropertyChanged(); NotifyTargetPresentation(); DefinitionChanged?.Invoke(this, EventArgs.Empty); }
    }
    public IReadOnlyList<SequenceAuthoringTarget> CorrectionCaptureOptions => SequenceSteps.Take(Order - 1)
        .Where(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == TargetId)
        .Select(step => new SequenceAuthoringTarget(step.Id, StepLabel?.Invoke(step.Id) ?? step.Name, SequenceAuthoringTargetKind.Camera)).ToArray();
    public string MaterialPositionId
    {
        get => _definition.MaterialPositionId ?? string.Empty;
        set => SetNullable(_definition.MaterialPositionId, value, current => _definition.MaterialPositionId = current);
    }
    public IReadOnlyList<SequenceAuthoringTarget> MaterialPositionOptions => new[] { new SequenceAuthoringTarget(string.Empty, OpenVisionLanguageService.T("R24.None"), SequenceAuthoringTargetKind.FeedPosition) }
        .Concat(MaterialTargets.Count > 0 ? MaterialTargets : _authoringTargets.Where(target => target.Kind is SequenceAuthoringTargetKind.FeedPosition or SequenceAuthoringTargetKind.ExitPosition)).ToArray();
    public IReadOnlyList<SequenceAuthoringTarget> DigitalInputOptions => new[] { new SequenceAuthoringTarget(string.Empty, OpenVisionLanguageService.T("R24.None"), SequenceAuthoringTargetKind.DigitalInput) }
        .Concat(_authoringTargets.Where(target => target.Kind == SequenceAuthoringTargetKind.DigitalInput)).ToArray();
    public string DestinationUnitId
    {
        get => _definition.DestinationUnitId ?? string.Empty;
        set => SetNullable(_definition.DestinationUnitId, value, current => _definition.DestinationUnitId = current);
    }
    public IReadOnlyList<string> AvailableParameterOptions =>
        _templateCatalog.GetParameterOptions(_definition.Action);
    public bool HasTargetOptions => AvailableTargets.Count != 0;
    public bool UsesWorkpieceAsTarget => _definition.Action is
        SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece;
    public bool HasWorkpieceTargetOptions => _definition.Action is
        SequenceStepAction.TriggerCamera or SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece;
    public bool UsesParameterChoices => AvailableParameterOptions.Count != 0;
    public bool HasAnalogRange => Action is SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange
        && SequenceStepTemplateCatalog.IsActionAvailable(Action);
    public string AnalogRangeUnit => AvailableTargets.FirstOrDefault(target => target.Id == TargetId)?.EngineeringUnit ?? string.Empty;
    private string? _analogMinimumText;
    private string? _analogMaximumText;
    public string AnalogMinimum { get => _analogMinimumText ?? LimitText(0); set => SetAnalogLimit(ref _analogMinimumText, value); }
    public string AnalogMaximum { get => _analogMaximumText ?? LimitText(1); set => SetAnalogLimit(ref _analogMaximumText, value); }
    internal bool HasUncommittedAnalogText => HasAnalogRange &&
        (AnalogMinimum != LimitText(0) || AnalogMaximum != LimitText(1));
    public string? AnalogRangeError => HasAnalogRange && !AnalogSequenceRange.TryParse(Parameter, out _)
        ? OpenVisionLanguageService.T("Sequence.AnalogRangeInvalid") : null;
    public bool HasInspectorParameter => SequenceStepTemplateCatalog.IsActionAvailable(Action) && !HasAnalogRange && !(MaterialPositionId.Length > 0 && Action is SequenceStepAction.MoveAxis or SequenceStepAction.TransferUnitWorkpiece) && (Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
        or SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal or SequenceStepAction.Loop or SequenceStepAction.MoveAxis or SequenceStepAction.Delay
        or SequenceStepAction.TriggerCamera or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece
        || !string.IsNullOrWhiteSpace(Parameter) && !((Action is SequenceStepAction.Wait or SequenceStepAction.WaitAxisDone)
            && string.Equals(Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase)));
    public bool SupportsInspectorTimeout => Action is SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal or SequenceStepAction.WaitAxisDone or SequenceStepAction.Wait
        or SequenceStepAction.WaitVisionResult or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece
        or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.CorrectPose or SequenceStepAction.WaitAnalogRange || HasAxisCompletionOption && WaitForAxisCompletion;
    public bool HasInspectorTimeout => SupportsInspectorTimeout || TimeoutMs != 0;
    public bool HasFailureRoute => Action is SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.CorrectPose or SequenceStepAction.BranchAnalogRange;
    // 반복은 FailureStepId에 되돌아갈 스텝을 저장하지만 OK/NG 경로가 아니므로 HasFailureRoute와 따로 둔다.
    public bool HasLoopRoute => Action == SequenceStepAction.Loop;
    public bool HasFailureField => HasFailureRoute || HasLoopRoute;
    public bool HasInvalidFailureRoute => !HasFailureRoute && !HasLoopRoute && !string.IsNullOrEmpty(FailureStepId);
    public bool HasAdditionalSettings => !string.IsNullOrEmpty(ErrorStepId) || HasExpectedState || HasInvalidFailureRoute;
    public IReadOnlyList<SequenceAuthoringTarget> InspectorTargets => PreserveInspectorTarget(AvailableTargets, TargetId);
    public IReadOnlyList<SequenceAuthoringTarget> InspectorWorkpieceTargets => PreserveInspectorTarget(AvailableWorkpieceTargets, WorkpieceComponentId);
    public IReadOnlyList<SequenceAuthoringTarget> InspectorDestinationUnits => PreserveInspectorTarget(AvailableDestinationUnits, DestinationUnitId);
    public IReadOnlyList<string> InspectorParameterOptions => UsesParameterChoices && ParameterChoice is { } value && !AvailableParameterOptions.Contains(value)
        ? new[] { value }.Concat(AvailableParameterOptions).ToArray() : AvailableParameterOptions;
    public IReadOnlyList<SequenceExpectedStateTarget> InspectorExpectedTargets => ExpectedTargetId.Length > 0 && _expectedStateTargets.All(target => target.Id != ExpectedTargetId)
        ? new[] { new SequenceExpectedStateTarget(ExpectedTargetId, ExpectedTargetId, Array.Empty<string>()) }.Concat(_expectedStateTargets).ToArray() : _expectedStateTargets;
    public IReadOnlyList<string> InspectorExpectedStates => ExpectedState.Length > 0 && !AvailableExpectedStates.Contains(ExpectedState)
        ? new[] { ExpectedState }.Concat(AvailableExpectedStates).ToArray() : AvailableExpectedStates;
    public bool CanEditExpectedState => CanSetExpectedState || HasExpectedState;
    public bool IsParameterEditable => !_isTerminal;
    public bool IsTimeoutEditable => !_isTerminal;
    public IReadOnlyList<SequenceExpectedStateTarget> AvailableExpectedStateTargets =>
        _expectedStateTargets;
    public IReadOnlyList<string> AvailableExpectedStates =>
        _expectedStateTargets.FirstOrDefault(target =>
            string.Equals(target.Id, _definition.ExpectedTargetId, StringComparison.Ordinal))?.States
        ?? Array.Empty<string>();
    public bool CanSetExpectedState => _expectedStateTargets.Count != 0;
    public bool HasExpectedState
    {
        get => !string.IsNullOrWhiteSpace(_definition.ExpectedTargetId)
            || !string.IsNullOrWhiteSpace(_definition.ExpectedState);
        set
        {
            if (value == HasExpectedState)
            {
                return;
            }

            if (value && _expectedStateTargets.FirstOrDefault() is { } target)
            {
                _definition.ExpectedTargetId = target.Id;
                _definition.ExpectedState = target.States.FirstOrDefault();
            }
            else
            {
                _definition.ExpectedTargetId = null;
                _definition.ExpectedState = null;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExpectedTargetId));
            OnPropertyChanged(nameof(ExpectedState));
            OnPropertyChanged(nameof(AvailableExpectedStates));
            NotifyInspectorPresentation();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string Name
    {
        get => _definition.Name;
        // 사용자가 이름을 직접 바꾸면 nameMode가 custom이 되어 자동 이름이 되돌리지 않는다(spec5 7.10). 프로그램이 정하는 이름은 정의에 직접 쓴다.
        set => SetString(_definition.Name, value, current => { _definition.Name = current; _definition.NameMode = SequenceStepNameMode.Custom; });
    }

    public string? NameMode => _definition.NameMode;
    public string NameModeText => OpenVisionLanguageService.T(NameMode switch
    {
        SequenceStepNameMode.Auto => "Seq.NameMode.Auto",
        SequenceStepNameMode.Custom => "Seq.NameMode.Custom",
        _ => "Seq.NameMode.Generated"
    });

    /// <summary>"자동 이름으로": nameMode를 auto로 되돌리고 이름을 다시 만든다(규칙에 없는 동작은 이름을 그대로 둔다).</summary>
    internal void UseAutoName()
    {
        _definition.NameMode = SequenceStepNameMode.Auto;
        if (SequenceStepNameBuilder.Build(_definition, _authoringTargets, _workpieceTargets, AxisDefinitions) is { } autoName) _definition.Name = autoName;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(NameModeText));
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
    }

    public SequenceStepAction Action
    {
        get => _definition.Action;
        set
        {
            if (_definition.Action == value
                || (_isTerminal && value != SequenceStepAction.Complete)
                || (!_isTerminal && value == SequenceStepAction.Complete))
            {
                return;
            }

            _definition.Action = value;
            _definition.AdditionalSignals = null;
            _definition.ArrayMove = null;
            _definition.AnySignal = false;
            _analogMinimumText = _analogMaximumText = null;
            _invalidRoutes.Clear();
            SetInputError(timeout: false, delay: false);
            SequenceDefinitionEditor.NormalizeStep(
                _definition,
                _templateCatalog,
                _authoringTargets);
            if (RequiresPositiveTimeout(value) && !IsAuthoringTimeoutValid(value, _definition.TimeoutMs))
                _definition.TimeoutMs = 1000;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AvailableTargets));
            OnPropertyChanged(nameof(AvailableWorkpieceTargets));
            OnPropertyChanged(nameof(HasWorkpieceTargetOptions));
            OnPropertyChanged(nameof(UsesWorkpieceAsTarget));
            OnPropertyChanged(nameof(AvailableParameterOptions));
            OnPropertyChanged(nameof(HasTargetOptions));
            OnPropertyChanged(nameof(HasDestinationUnit));
            OnPropertyChanged(nameof(WaitForHandoffAcknowledgement));
            OnPropertyChanged(nameof(HasAxisCompletionOption));
            OnPropertyChanged(nameof(HasEjectionDelay));
            OnPropertyChanged(nameof(HasMaterialPosition));
            OnPropertyChanged(nameof(HasExtendedInputs));
            OnPropertyChanged(nameof(ExtendedInputs));
            OnPropertyChanged(nameof(HasMarkText));
            OnPropertyChanged(nameof(HasPoseCorrection));
            OnPropertyChanged(nameof(CorrectionCaptureOptions));
            OnPropertyChanged(nameof(DestinationUnitId));
            OnPropertyChanged(nameof(UsesParameterChoices));
            OnPropertyChanged(nameof(IsParameterEditable));
            OnPropertyChanged(nameof(IsTimeoutEditable));
            NotifyAllEditableFields();
            NotifyInspectorPresentation();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string TargetId
    {
        get => _definition.TargetId;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_definition.TargetId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            bool moveWasAtTargetDefault = _definition.Action == SequenceStepAction.MoveAxis
                && string.Equals(
                    _definition.Parameter,
                    SequenceDefinitionEditor.FindDefaultParameter(_definition.TargetId, _authoringTargets)
                        ?? string.Empty,
                    StringComparison.Ordinal);
            _definition.TargetId = normalized;
            OnPropertyChanged(nameof(CorrectionCaptureOptions));
            if (moveWasAtTargetDefault)
            {
                _definition.Parameter = SequenceDefinitionEditor.FindDefaultParameter(
                    normalized,
                    _authoringTargets) ?? string.Empty;
                OnPropertyChanged(nameof(Parameter));
            }

            OnPropertyChanged();
            NotifyTargetPresentation();
            NotifyInspectorPresentation();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string Parameter
    {
        get => _definition.Parameter;
        set
        {
            bool outOfRange = Action == SequenceStepAction.Delay
                && !string.Equals(_definition.Parameter, value, StringComparison.Ordinal)
                && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && !IsAuthoringDelayValid(value);
            SetInputError(timeout: _timeoutInvalid, delay: outOfRange);
            if (outOfRange)
            {
                return;
            }

            SetString(_definition.Parameter, value, current =>
            {
                _definition.Parameter = current;
                _analogMinimumText = _analogMaximumText = null;
                if (HasAnalogRange)
                {
                    OnPropertyChanged(nameof(AnalogMinimum));
                    OnPropertyChanged(nameof(AnalogMaximum));
                }
            });
        }
    }

    private const int MaxInputSeconds = 120;

    private string LimitText(int index)
    {
        var text = Parameter?.Split(';', 2).ElementAtOrDefault(index) ?? string.Empty;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value.ToString("R", CultureInfo.CurrentCulture) : text;
    }

    private void SetAnalogLimit(ref string? text, string value, [CallerMemberName] string propertyName = "")
    {
        if (text == value) return;
        text = value;
        var parameter = $"{SerializeAnalogLimit(AnalogMinimum)};{SerializeAnalogLimit(AnalogMaximum)}";
        if (parameter == _definition.Parameter)
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        else
            SetString(_definition.Parameter, parameter, current => _definition.Parameter = current, nameof(Parameter));
        OnPropertyChanged(propertyName);
    }

    internal static string SerializeAnalogLimit(string text) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value)
            ? value.ToString("R", CultureInfo.InvariantCulture) : string.Empty;

    internal static bool RequiresPositiveTimeout(SequenceStepAction action) =>
        action is SequenceStepAction.Wait or SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.CorrectPose or SequenceStepAction.WaitAnalogRange;

    internal static bool IsAuthoringTimeoutValid(SequenceStepAction action, int value) =>
        value >= (RequiresPositiveTimeout(action) ? 1 : 0) && value <= MaxInputSeconds * 1000;

    internal static bool IsAuthoringDelayValid(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
        && seconds is >= 0 and <= MaxInputSeconds;

    internal static bool IsAuthoringRouteValid(SequenceStepAction action, bool failure, int order, int destinationOrder) =>
        destinationOrder == 0 || (failure && action == SequenceStepAction.Loop ? destinationOrder < order : destinationOrder > order);

    internal static string AuthoringTimeoutError => OpenVisionLanguageService.T("Sequence.InputError.Timeout");
    internal static string AuthoringDelayError => OpenVisionLanguageService.T("Sequence.InputError.Delay");
    internal static string AuthoringRouteError(SequenceStepAction action, bool failure) =>
        OpenVisionLanguageService.T(failure && action == SequenceStepAction.Loop ? "Seq.Loop.SelectEarlier" : "Seq.RouteBand.RejectEarlier");
    private bool _timeoutInvalid;
    private bool _delayInvalid;

    /// <summary>저장하지 않은 입력 오류 문구. 없으면 빈 문자열(타임아웃 오류가 지연 오류보다 앞선다).</summary>
    public string InputErrorText => _timeoutInvalid
        ? AuthoringTimeoutError
        : _delayInvalid ? AuthoringDelayError
        : _invalidRoutes.Count > 0 ? AuthoringRouteError(Action, _invalidRoutes.Contains(nameof(FailureStepId)))
        : string.Empty;

    internal string? InputErrorField => _timeoutInvalid ? nameof(TimeoutMs)
        : _delayInvalid ? nameof(Parameter)
        : _invalidRoutes.Contains(nameof(FailureStepId)) ? nameof(FailureStepId)
        : _invalidRoutes.Contains(nameof(NextStepId)) ? nameof(NextStepId)
        : _invalidRoutes.Contains(nameof(ErrorStepId)) ? nameof(ErrorStepId) : null;

    public bool HasInputError => InputErrorText.Length != 0;

    private void SetInputError(bool timeout, bool delay)
    {
        if (_timeoutInvalid == timeout && _delayInvalid == delay)
        {
            return;
        }

        _timeoutInvalid = timeout;
        _delayInvalid = delay;
        RefreshInputError();
    }

    private void RefreshInputError()
    {
        OnPropertyChanged(nameof(InputErrorText));
        OnPropertyChanged(nameof(HasInputError));
        RefreshValidationText();
        OnPropertyChanged(nameof(StepListStatusText));
    }

    public string? ParameterChoice
    {
        get => UsesParameterChoices && SignalValue is { } value ? value ? "true" : "false" : Parameter;
        set { if (value is not null && AvailableParameterOptions.Contains(value)) Parameter = value; }
    }

    public string WorkpieceComponentId
    {
        get => _definition.WorkpieceComponentId ?? string.Empty;
        set => SetNullable(
            _definition.WorkpieceComponentId,
            value,
            current => _definition.WorkpieceComponentId = current);
    }

    public int TimeoutMs
    {
        get => _definition.TimeoutMs;
        set
        {
            bool invalid = _definition.TimeoutMs != value && !IsAuthoringTimeoutValid(Action, value);
            SetInputError(timeout: invalid, delay: _delayInvalid);
            if (invalid || _definition.TimeoutMs == value) return;

            _definition.TimeoutMs = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StepListParameterText));
            OnPropertyChanged(nameof(HasTableNumber));
            OnPropertyChanged(nameof(TableNumber));
            OnPropertyChanged(nameof(TableNumberRole));
            OnPropertyChanged(nameof(TableNumberUnit));
            NotifyInspectorPresentation();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string NextStepId
    {
        get => _definition.NextStepId ?? string.Empty;
        set => SetAuthoringRoute(_definition.NextStepId, value, current => _definition.NextStepId = current);
    }

    public string ErrorStepId
    {
        get => _definition.ErrorStepId ?? string.Empty;
        set => SetNullable(_definition.ErrorStepId, value, current => _definition.ErrorStepId = current);
    }

    public string FailureStepId
    {
        get => _definition.FailureStepId ?? string.Empty;
        set => SetAuthoringRoute(_definition.FailureStepId, value, current => _definition.FailureStepId = current);
    }

    private void SetAuthoringRoute(string? original, string value, Action<string?> assign, [CallerMemberName] string property = "")
    {
        bool failure = property == nameof(FailureStepId);
        string? target = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        int destinationOrder = target == Id ? Order : target is null ? 0 : StepOrder?.Invoke(target) ?? 0;
        bool invalid = target != original?.Trim() && !IsAuthoringRouteValid(Action, failure, Order, destinationOrder);
        if (invalid ? _invalidRoutes.Add(property) : _invalidRoutes.Remove(property)) RefreshInputError();
        if (!invalid) SetNullable(original, value, assign, property);
    }

    public string ExpectedTargetId
    {
        get => _definition.ExpectedTargetId ?? string.Empty;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (string.Equals(_definition.ExpectedTargetId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _definition.ExpectedTargetId = normalized;
            IReadOnlyList<string> states = AvailableExpectedStates;
            if (!states.Contains(_definition.ExpectedState ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                _definition.ExpectedState = states.FirstOrDefault();
                OnPropertyChanged(nameof(ExpectedState));
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(AvailableExpectedStates));
            OnPropertyChanged(nameof(HasExpectedState));
            NotifyInspectorPresentation();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string ExpectedState
    {
        get => _definition.ExpectedState ?? string.Empty;
        set
        {
            SetNullable(_definition.ExpectedState, value, current => _definition.ExpectedState = current);
            OnPropertyChanged(nameof(HasExpectedState));
        }
    }

    public string StepListStatusText => IsExecuting ? OpenVisionLanguageService.T("R24.StepExecuting") : HasInputError ? InputErrorText : _validationErrors.Count != 0 ? ValidationText : IsUnreachable ? UnreachableWarningText : string.Empty;

    /// <summary>시작 스텝에서 다음·실패·알람 연결을 따라 닿지 않는 스텝(spec5:1049 경고).</summary>
    public bool IsUnreachable { get; private set; }
    public string StepRowIssueText
    {
        get
        {
            int count = _validationErrors.Count + (IsUnreachable ? 1 : 0);
            return count > 0 ? "△ " + count.ToString(CultureInfo.CurrentCulture) : string.Empty;
        }
    }

    public string UnreachableWarningText => OpenVisionLanguageService.T(
        "Sequence.StepUnreachableWarning",
        "실행되지 않는 스텝입니다(분기·다음 스텝 연결을 확인하세요).",
        "This step will not run (check the branch and next-step links).");

    public void SetUnreachable(bool value)
    {
        if (IsUnreachable == value) return;
        IsUnreachable = value;
        OnPropertyChanged(nameof(IsUnreachable));
        OnPropertyChanged(nameof(StepListStatusText));
        OnPropertyChanged(nameof(StepRowIssueText));
    }

    public string ValidationText
    {
        get => _validationText;
        private set { if (SetProperty(ref _validationText, value)) OnPropertyChanged(nameof(StepListStatusText)); }
    }

    public event EventHandler? DefinitionChanged;

    internal void RefreshInspectorTargetSelection() => OnPropertyChanged(nameof(TargetId));

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Action));
        OnPropertyChanged(nameof(StepListActionText));
        OnPropertyChanged(nameof(ActionIconKey));
        OnPropertyChanged(nameof(TransitionSummary));
        OnPropertyChanged(nameof(StepListNextText));
        OnPropertyChanged(nameof(AvailableActions));
        _workpieceTargets = _workpieceTargets
            .Select(target => string.IsNullOrEmpty(target.Id)
                ? target with
                {
                    Name = OpenVisionLanguageService.T(
                        "Sequence.NoWorkpieceAssociation",
                        "작업물 연결 안 함",
                        "No workpiece association")
                }
                : target)
            .ToArray();
        OnPropertyChanged(nameof(AvailableWorkpieceTargets));
        NotifyTargetPresentation();
        RefreshValidationText();
        NotifyInspectorPresentation();
        OnPropertyChanged(nameof(StepListStatusText));
    }

    public void SetValidation(IEnumerable<SequenceCompilationError> errors)
    {
        _validationErrors = errors.ToArray();
        RefreshValidationText();
        OnPropertyChanged(nameof(StepListStatusText));
        OnPropertyChanged(nameof(StepRowIssueText));
    }

    /// <summary>스텝 오류 문구(spec5:1048). 명세와 대응되는 코드만 바꾸고 나머지는 컴파일러 원문을 쓴다.</summary>
    internal static string IssueText(SequenceCompilationError error) => error.UserMessageKey is { } key ? OpenVisionLanguageService.T(key) : error.Code switch
    {
        SequenceCompilationErrorCode.MissingSuccessor or SequenceCompilationErrorCode.NextStepNotFound => OpenVisionLanguageService.T(
            "Sequence.StepIssue.MissingSuccessor", "다음 스텝 연결이 없습니다.", "No next step is connected."),
        SequenceCompilationErrorCode.TargetIdRequired => OpenVisionLanguageService.T(
            "Sequence.StepIssue.TargetIdRequired", "대상 장치를 지정하세요.", "Choose a target device."),
        _ => error.Message
    };

    private void RefreshValidationText()
    {
        string[] messages = _validationErrors.Select(IssueText).ToArray();
        ValidationText = HasInputError ? InputErrorText : messages.Length == 0
            ? HasExpectedState
                ? string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T(
                        "Sequence.ExpectedStateFormat",
                        "기대 상태: {0} = {1}",
                        "Expected: {0} = {1}"),
                    ExpectedTargetId,
                    ExpectedState)
                : OpenVisionLanguageService.T("Sequence.StepValid", "유효", "Valid")
            : string.Join(" ", messages);
    }

    private void SetString(
        string current,
        string? value,
        Action<string> apply,
        [CallerMemberName] string propertyName = "")
    {
        string normalized = value ?? string.Empty;
        if (string.Equals(current, normalized, StringComparison.Ordinal))
        {
            return;
        }

        apply(normalized);
        OnPropertyChanged(propertyName);
        if (propertyName == nameof(Name))
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(NameModeText));
        }
        if (propertyName == nameof(Parameter))
        {
            OnPropertyChanged(nameof(ParameterChoice));
            OnPropertyChanged(nameof(StepListParameterText));
            OnPropertyChanged(nameof(HasTableNumber));
            OnPropertyChanged(nameof(TableNumber));
            OnPropertyChanged(nameof(TableNumberRole));
            OnPropertyChanged(nameof(TableNumberUnit));
            OnPropertyChanged(nameof(StepListActionText));
            OnPropertyChanged(nameof(ActionIconKey));
        }
        NotifyInspectorPresentation(propertyName);
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnExtendedInputChanged()
    {
        NotifyInspectorPresentation();
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetNullable(
        string? current,
        string? value,
        Action<string?> apply,
        [CallerMemberName] string propertyName = "")
    {
        string? normalized = string.IsNullOrWhiteSpace(value) ? null : value;
        if (string.Equals(current, normalized, StringComparison.Ordinal))
        {
            return;
        }

        apply(normalized);
        OnPropertyChanged(propertyName);
        if (propertyName is nameof(NextStepId) or nameof(ErrorStepId) or nameof(FailureStepId))
        {
            OnPropertyChanged(nameof(TransitionSummary));
            OnPropertyChanged(nameof(StepListNextText));
        }
        if (propertyName is nameof(WorkpieceComponentId) or nameof(DestinationUnitId) or nameof(MaterialPositionId) or nameof(MarkText) or nameof(MaxCorrections)) NotifyTargetPresentation();
        NotifyInspectorPresentation(propertyName);
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IReadOnlyList<SequenceAuthoringTarget> PreserveInspectorTarget(IReadOnlyList<SequenceAuthoringTarget> targets, string id) =>
        id.Length > 0 && targets.All(target => target.Id != id)
            ? new[] { new SequenceAuthoringTarget(id, id, targets.FirstOrDefault()?.Kind ?? SequenceAuthoringTargetKind.DigitalInput) }.Concat(targets).ToArray() : targets;

    private void NotifyInspectorPresentation([CallerMemberName] string propertyName = "")
    {
        OnPropertyChanged(nameof(HasInspectorParameter));
        OnPropertyChanged(nameof(HasAnalogRange));
        OnPropertyChanged(nameof(AnalogRangeUnit));
        OnPropertyChanged(nameof(AnalogRangeError));
        OnPropertyChanged(nameof(HasInspectorTimeout));
        OnPropertyChanged(nameof(SupportsInspectorTimeout));
        OnPropertyChanged(nameof(HasFailureRoute));
        OnPropertyChanged(nameof(HasLoopRoute));
        OnPropertyChanged(nameof(HasFailureField));
        OnPropertyChanged(nameof(HasInvalidFailureRoute));
        OnPropertyChanged(nameof(HasAdditionalSettings));
        if (propertyName is nameof(ApplyDraft) or nameof(Action) or nameof(TargetId)) OnPropertyChanged(nameof(InspectorTargets));
        OnPropertyChanged(nameof(TargetId));
        if (propertyName is nameof(ApplyDraft) or nameof(Action) or nameof(WorkpieceComponentId) or nameof(RefreshLocalization)) OnPropertyChanged(nameof(InspectorWorkpieceTargets));
        OnPropertyChanged(nameof(WorkpieceComponentId));
        if (propertyName is nameof(ApplyDraft) or nameof(Action) or nameof(DestinationUnitId)) OnPropertyChanged(nameof(InspectorDestinationUnits));
        OnPropertyChanged(nameof(DestinationUnitId));
        if (propertyName is nameof(ApplyDraft) or nameof(Action) or nameof(Parameter)) OnPropertyChanged(nameof(InspectorParameterOptions));
        if (propertyName is nameof(ApplyDraft) or nameof(HasExpectedState) or nameof(ExpectedTargetId)) OnPropertyChanged(nameof(InspectorExpectedTargets));
        OnPropertyChanged(nameof(ExpectedTargetId));
        if (propertyName is nameof(ApplyDraft) or nameof(HasExpectedState) or nameof(ExpectedTargetId) or nameof(ExpectedState)) OnPropertyChanged(nameof(InspectorExpectedStates));
        OnPropertyChanged(nameof(ExpectedState));
        OnPropertyChanged(nameof(CanEditExpectedState));
    }

    private string ResolveTargetName(string id, IReadOnlyList<SequenceAuthoringTarget> targets)
    {
        if (string.IsNullOrWhiteSpace(id)) return OpenVisionLanguageService.T("Sequence.TargetUnassigned", "대상 미설정", "No target selected");
        var target = targets.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        return target is not null ? SequenceAuthoringTargetCatalog.GetName(target)
            : $"{OpenVisionLanguageService.T("Sequence.TargetMissing", "미연결 대상", "Missing target")} · {id}";
    }

    private void NotifyTargetPresentation()
    {
        OnPropertyChanged(nameof(TargetDisplayName));
        OnPropertyChanged(nameof(TargetIdentityText));
        OnPropertyChanged(nameof(StepListTargetText));
        OnPropertyChanged(nameof(StepListParameterText));
        OnPropertyChanged(nameof(HasTableNumber));
        OnPropertyChanged(nameof(TableNumber));
        OnPropertyChanged(nameof(TableNumberRole));
        OnPropertyChanged(nameof(TableNumberUnit));
    }

    private string FormatTransition(string labelKey, string? targetId) =>
        string.IsNullOrWhiteSpace(targetId)
            ? string.Empty
            : $"{OpenVisionLanguageService.T(labelKey)} → {StepLabel?.Invoke(targetId) ?? OpenVisionLanguageService.T("Seq.Route.MissingStep", "없는 스텝", "Missing step")}";

    private void NotifyAllEditableFields()
    {
        NotifyTargetPresentation();
        OnPropertyChanged(nameof(StepListActionText));
        OnPropertyChanged(nameof(ActionIconKey));
        OnPropertyChanged(nameof(TargetId));
        OnPropertyChanged(nameof(Parameter));
        OnPropertyChanged(nameof(AnalogMinimum));
        OnPropertyChanged(nameof(AnalogMaximum));
        OnPropertyChanged(nameof(ParameterChoice));
        OnPropertyChanged(nameof(WorkpieceComponentId));
        OnPropertyChanged(nameof(TimeoutMs));
        OnPropertyChanged(nameof(NextStepId));
        OnPropertyChanged(nameof(ErrorStepId));
        OnPropertyChanged(nameof(FailureStepId));
        OnPropertyChanged(nameof(TransitionSummary));
        OnPropertyChanged(nameof(StepListNextText));
        OnPropertyChanged(nameof(HasExpectedState));
        OnPropertyChanged(nameof(ExpectedTargetId));
        OnPropertyChanged(nameof(ExpectedState));
        OnPropertyChanged(nameof(AvailableExpectedStates));
    }
}
