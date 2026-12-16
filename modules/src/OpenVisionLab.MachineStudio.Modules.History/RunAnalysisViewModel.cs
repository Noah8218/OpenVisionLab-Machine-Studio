using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Persistence.History;
using System.Windows;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>실행 기록에 비교, 재실행 초안, 삭제, 보관 장면, 실행 조건 검토를 더한 형식. 저장 · 선택 · 이번 세션 결과는 본체의 RunHistoryViewModel이 맡는다.</summary>
public sealed partial class RunAnalysisViewModel : RunHistoryViewModel
{
    private readonly Func<MachineProjectDocument, Task<bool>> _applyDraft;

    internal override Task<IReadOnlyList<string>> ReadRetentionIdsAsync(string recipeId) =>
        _store is IRunRecordRetentionReader reader ? reader.ReadValidIdsAsync(recipeId) : base.ReadRetentionIdsAsync(recipeId);

    public RunAnalysisViewModel(IRunRecordStore store, Func<MachineProjectDocument> project, Func<bool> canApply,
        Func<MachineProjectDocument, Task<bool>> applyDraft, Func<Action, Task> dispatch,
        Func<MachineRunRecord, IReadOnlyList<RunInspectionRecord>>? inspections = null, Action<string>? reportFailure = null,
        Action<RunCaptureRecord>? openCameraSettings = null, Predicate<RunCaptureRecord>? canOpenCameraSettings = null)
        : base(store, project, canApply, dispatch, inspections, reportFailure, openCameraSettings, canOpenCameraSettings)
    {
        _applyDraft = applyDraft;
        SaveRunHtmlCommand = new AsyncRelayCommand(_ => SaveRunHtmlAsync(), _ => !_disposed && !IsBusy && Selected is not null, ReportError);
        OpenStepSceneCommand = new RelayCommand(_ =>
        {
            if (Selected is { } run && SelectedTimingStep is { } step &&
                ArchivedScene.OpenStepScene(run.Record, step.Record)) SelectedEvidenceTabIndex = 6;
        }, _ => TimingScene is not null);
        ShowSceneTimingCommand = new RelayCommand(_ =>
        {
            if (SceneStep is not { } step) return;
            SelectedTimingStep = step;
            SelectedEvidenceTabIndex = 5;
        }, _ => SceneStep is not null);
        ArchivedScene.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName != nameof(ArchivedScene.SelectedEvent)) return;
            OnPropertyChanged(nameof(SceneTimingText));
            OnPropertyChanged(nameof(HasSceneTiming));
            ShowSceneTimingCommand.RaiseCanExecuteChanged();
        };
        OpenProductPathCommand = new RelayCommand(_ =>
        {
            if (Selected is { } run && SelectedProductRow is { } product &&
                ArchivedScene.OpenProductPath(run.Record, product.Record.Id)) SelectedEvidenceTabIndex = 6;
        }, _ => Selected is { } run && SelectedProductRow is { } product &&
            ArchivedScene.TimelineFor(run.Record)?.Observations(product.Record.Id).Count > 0);
        OpenRoutePointCommand = new RelayCommand(OpenRoutePoint, point => !IsBusy && point is ProductRoutePoint { CanOpen: true });
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SelectedProductRow) or nameof(SelectedEvidenceTabIndex)) RefreshRoute();
            if (args.PropertyName == nameof(SelectedEvidenceTabIndex))
            {
                OnPropertyChanged(nameof(FirstDifferenceText));
                OnPropertyChanged(nameof(CycleBreakdownText));
            }
        };
        RecordCameraCommand = RecordNavigation(OpenCameraSettingsCommand);
        PrepareRerunCommand = new RelayCommand(_ => PrepareRerun(), _ => Selected is not null && !IsBusy && _canApply());
        ApplyDraftCommand = new AsyncRelayCommand(_ => ApplyDraftAsync(), _ => HasDraft && !IsBusy && _canApply(), ReportError);
        CancelDraftCommand = new RelayCommand(_ => { _draft = null; ChangedSelection(); }, _ => HasDraft && !IsBusy);
        DeleteCommand = new RelayCommand(_ => { _draft = null; _deleteId = Selected?.Record.Id; ChangedSelection(); },
            _ => Selected is not null && !IsBusy && !_pending.ContainsKey(Selected.Record.Id));
        ConfirmDeleteCommand = new AsyncRelayCommand(_ => DeleteAsync(), _ => IsDeletePending && !IsBusy && !_pending.ContainsKey(_deleteId!), ReportError);
        CancelDeleteCommand = new RelayCommand(_ => { _deleteId = null; ChangedSelection(); }, _ => IsDeletePending && !IsBusy);
        OpenImageWipeCommand = new RelayCommand(_ =>
        {
            if (GetImageWipe() is { } pair) ImageWipePrompt?.Invoke(pair);
        });
    }

    internal override bool HasUnfinishedChange => HasDraft || IsDeletePending;

    public ICommand OpenImageWipeCommand { get; }
    internal Action<ArchivedImageWipe>? ImageWipePrompt { get; set; }

    internal override void OnRunSelecting(RunHistoryEntry? value)
    {
        _selectedWaitDetail = null;
        SelectedTimingStep = null;
        _steps = CreateStepRows(value?.Record.Steps, _appliedRecipe);
        ConditionReview.SelectRun(value);
        ArchivedScene.ProductRunNumber = value?.Number > 0 ? value.Number : null;
        ArchivedScene.Load(_appliedRecipe, value?.Record.SceneEvents, value?.Record.Captures, value?.Record);
        _draft = null;
        _deleteId = null;
    }

    internal override void OnRunSelected()
    {
        CloseRerunCards();
        OnPropertyChanged(nameof(HasSavedCaptures));
        OnPropertyChanged(nameof(HasSampleOrder));
    }

    internal override void OnSelectedCaptureChanged()
    {
        RefreshImageWipe();
        RefreshComparisonPurpose();
        NotifySelectedCaptureReinspect();
    }

    internal override void RefreshAnalysis() => RefreshComparison();

    internal override void OnSelectionNotified()
    {
        foreach (var name in new[] { nameof(SummaryText), nameof(AppliedSettingsText), nameof(AppliedRecipeJson), nameof(Captures), nameof(Inspections),
                     nameof(InspectionItems), nameof(Steps), nameof(CycleBreakdownText), nameof(HasNoSteps), nameof(HasInspections), nameof(HasDraft), nameof(IsDeletePending) }) OnPropertyChanged(name);
        NotifyRecordActions();
        SelectedExecutionCondition = null;
        OnPropertyChanged(nameof(ExecutionConditionRows));
        OnPropertyChanged(nameof(RecordedSignalWaits));
        OnPropertyChanged(nameof(RecordedWaitStatus));
        NotifyRecordedWaitDetail();
    }

    public override void InvalidateCommands()
    {
        base.InvalidateCommands();
        _openRecordedWaitStepCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanOpenImageWipe));
        OnPropertyChanged(nameof(CurrentCameraSettingsTargetText));
        // 본체 생성자가 목록을 준비하는 동안에는 명령이 아직 없다.
        foreach (var command in new[] { PrepareRerunCommand, DeleteCommand, CancelDraftCommand, CancelDeleteCommand }) command?.RaiseCanExecuteChanged();
        ApplyDraftCommand?.RaiseCanExecuteChanged();
        SaveRunHtmlCommand?.RaiseCanExecuteChanged();
        ConfirmDeleteCommand?.RaiseCanExecuteChanged();
        _rerunExecutionConditionsCommand?.RaiseCanExecuteChanged();
        _rerunSampleOrderCommand?.RaiseCanExecuteChanged();
    }

    public override void RefreshLocalization()
    {
        ArchivedScene.RefreshLocalization();
        OnPropertyChanged(nameof(RetryChoiceTitle));
        OnPropertyChanged(nameof(SceneTimingText));
        OnPropertyChanged(nameof(TimingSceneText));
        if (ComparedRun is { } compared)
        {
            var capture = _comparedCaptureThumbnail?.Record;
            _comparedCaptureThumbnails = RelabelCaptureThumbnails(compared, _comparedCaptureThumbnails);
            _comparedCaptureThumbnail = _comparedCaptureThumbnails.FirstOrDefault(item => ReferenceEquals(item.Record, capture));
        }
        base.RefreshLocalization();
        ConditionReview.RefreshTargets();
        RefreshRoute();
        OnPropertyChanged(nameof(FirstDifferenceText));
    }

    public override void Dispose()
    {
        base.Dispose();
        _comparedRun = null;
        _comparisonCaptureOwner = null;
        _comparedCaptureThumbnails = [];
        _comparedCaptureThumbnail = null;
    }

    private RunHistoryEntry? _comparedRun;
    private RunHistoryEntry? _comparisonCaptureOwner;
    private IReadOnlyList<RunCaptureDisplay> _comparedCaptureThumbnails = [];
    private RunCaptureDisplay? _comparedCaptureThumbnail;
    private IReadOnlyList<RunComparisonCapturePair> _comparisonCapturePairs = [];
    private RunComparisonCapturePair? _selectedComparisonCapturePair;
    private bool _comparisonChangedOnly;
    private int _ambiguousComparisonCameraCount;
    private readonly Dictionary<(string Baseline, string Selected), string> _comparisonPurposes = [];
    private ArchivedImageWipe? _imageWipe;
    private string? _imageWipeReasonKey;
    private bool _refreshingComparison;
    private MachineProjectDocument? _draft;
    private IReadOnlyList<RunStepDisplay> _steps = [];
    private string? _deleteId;
    public ArchivedRunSceneViewModel ArchivedScene { get; } = new();
    public RelayCommand OpenProductPathCommand { get; }
    public RelayCommand OpenRoutePointCommand { get; }
    private bool _routeOpen;
    private bool _differenceOpen;
    private bool _cycleSummaryOpen;

    public bool IsProductRouteOpen
    {
        get => _routeOpen;
        set { if (SetProperty(ref _routeOpen, value)) RefreshRoute(); }
    }
    public bool IsFirstDifferenceOpen
    {
        get => _differenceOpen;
        set { if (SetProperty(ref _differenceOpen, value)) OnPropertyChanged(nameof(FirstDifferenceText)); }
    }
    public string FirstDifferenceText => IsFirstDifferenceOpen && SelectedEvidenceTabIndex == 3 && HasComparison
        ? RunHistoryEvidence.FirstDifference(ComparedRun!, Selected!, _comparisonCapturePairs) : string.Empty;
    public IReadOnlyList<ProductRoutePoint> ProductRoute { get; private set; } = [];
    public string ProductRouteHint => T(ProductRoute.Count == 0 ? "RunHistory.Route.Unavailable"
        : Selected?.Record.TimingEvidence is not { Truncated: false } ? "RunHistory.Route.Partial" : "RunHistory.Route.Hint");

    private void RefreshRoute()
    {
        ProductRoute = !_disposed && IsProductRouteOpen && SelectedEvidenceTabIndex == 0 && Selected is { } run
            && SelectedProductRow?.Record is { } product && ArchivedScene.TimelineFor(run.Record) is { } timeline
            ? RunHistoryEvidence.Route(run, product, timeline) : [];
        OnPropertyChanged(nameof(ProductRoute));
        OnPropertyChanged(nameof(ProductRouteHint));
    }

    private void OpenRoutePoint(object? parameter)
    {
        if (_disposed || IsBusy || parameter is not ProductRoutePoint point || !ProductRoute.Any(row => ReferenceEquals(row, point))
            || Selected is not { } run || SelectedProductRow?.Record is not { } product) return;
        if (point.Scene is { } scene && ArchivedScene.OpenProductPath(run.Record, product.Id))
        {
            ArchivedScene.SelectEventCommand.Execute(scene);
            if (ReferenceEquals(ArchivedScene.SelectedEvent, scene)) SelectedEvidenceTabIndex = 6;
        }
        else if (point.Step is { } step && Steps.FirstOrDefault(row => ReferenceEquals(row.Record, step)) is { } matched)
        {
            SelectedTimingStep = matched;
            SelectedEvidenceTabIndex = 5;
        }
        else if (point.Capture is { } capture && CaptureThumbnails.FirstOrDefault(row => ReferenceEquals(row.Record, capture)) is { } image
            && OpenProductTrace([product.Id])) SelectedCaptureThumbnail = image;
    }

    internal override bool TryOpenUnitEventRange(MachineRunRecord record, RunUnitEventRange range)
    {
        var entry = Selected ?? Runs.FirstOrDefault();
        if (_disposed || entry is null || !Runs.Contains(entry) || !ReferenceEquals(entry.Record, record)
            || record.RecipeId != _project().Id || record.UnitEventRanges?.Contains(range) != true) return false;
        Selected = entry;
        ArchivedScene.ProductRunNumber = entry.Number > 0 ? entry.Number : null;
        ArchivedScene.Load(LoadAppliedRecipe(record.AppliedRecipeJson), range.First == range.Last ? [range.First] : [range.First, range.Last], record.Captures, record);
        ArchivedScene.Index = ArchivedScene.LastIndex;
        SelectedEvidenceTabIndex = 6; // Existing archived-scene tab; no live engine or renderer access.
        return true;
    }
    public override IReadOnlyList<RunHistoryEntry> ComparisonRuns => Selected?.Record.RecipeId == _project().Id
        ? Runs.Where(run => run.Record.RecipeId == Selected.Record.RecipeId && run.Record.Id != Selected.Record.Id).ToArray() : [];
    public override RunHistoryEntry? ComparedRun
    {
        get => _comparedRun;
        set
        {
            if (_disposed || _refreshingComparison && value is null || value is not null && !ComparisonRuns.Contains(value)) return;
            if (SetProperty(ref _comparedRun, value)) RefreshComparison();
        }
    }
    internal override bool TrySelectComparison(MachineProjectDocument document, string projectPath, string baselineRunId, string selectedRunId)
    {
        if (_disposed || !ReferenceEquals(_project(), document) || baselineRunId == selectedRunId) return false;
        var matching = Runs.Where(run => run.Record.RecipeId == document.Id
            && string.Equals(run.Record.ProjectPath, projectPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        var baseline = matching.FirstOrDefault(run => run.Record.Id == baselineRunId);
        var selected = matching.FirstOrDefault(run => run.Record.Id == selectedRunId);
        if (baseline is null || selected is null) return false;

        var previousSelected = Selected;
        var previousCompared = ComparedRun;
        Selected = selected;
        ComparedRun = baseline;
        if (HasComparison && ReferenceEquals(Selected, selected) && ReferenceEquals(ComparedRun, baseline)) return true;

        Selected = previousSelected;
        ComparedRun = previousCompared;
        return false;
    }

    public override bool HasComparison => !_disposed && Selected is not null && ComparedRun is not null
        && Runs.Contains(Selected) && ComparisonRuns.Contains(ComparedRun);
    public IReadOnlyList<RunComparisonCapturePair> VisibleComparisonCapturePairs => ComparisonChangedOnly
        ? _comparisonCapturePairs.Where(pair => pair.VerdictChanged).ToArray() : _comparisonCapturePairs;
    public bool ComparisonChangedOnly
    {
        get => _comparisonChangedOnly;
        set
        {
            if (!SetProperty(ref _comparisonChangedOnly, value)) return;
            RefreshVisibleComparisonPairs(selectFirst: true);
        }
    }
    public RunComparisonCapturePair? SelectedComparisonCapturePair
    {
        get => _selectedComparisonCapturePair;
        set
        {
            if (value is null || !VisibleComparisonCapturePairs.Contains(value)) return;
            if (SetProperty(ref _selectedComparisonCapturePair, value)) ShowComparisonPair(value);
        }
    }
    public bool ShowComparedCaptures => !ComparisonChangedOnly || _selectedComparisonCapturePair is not null;
    public string ComparisonCaptureStatus
    {
        get
        {
            if (_ambiguousComparisonCameraCount > 0)
                return string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.Ambiguous"), _ambiguousComparisonCameraCount);
            return ComparisonChangedOnly && VisibleComparisonCapturePairs.Count == 0 && _comparisonCapturePairs.Count > 0
                ? T("RunHistory.Compare.NoChangedPairs") : string.Empty;
        }
    }
    public IReadOnlyList<RunComparisonPurposeOption> ComparisonPurposes =>
    [
        new("recorded", string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.PurposeRecorded"), PurposeName(InferredPurpose))),
        new("regression", PurposeName("regression")),
        new("input", PurposeName("input")),
        new("policy", PurposeName("policy")),
        new("restore", PurposeName("restore")),
    ];
    public string ComparisonPurpose
    {
        get => HasComparison ? _comparisonPurposes.GetValueOrDefault((ComparedRun!.RunId, Selected!.RunId), "recorded") : "recorded";
        set
        {
            if (!HasComparison || value is not ("recorded" or "regression" or "input" or "policy" or "restore") || value == ComparisonPurpose) return;
            _comparisonPurposes[(ComparedRun!.RunId, Selected!.RunId)] = value;
            OnPropertyChanged();
            RefreshComparisonPurpose();
        }
    }
    private string InferredPurpose => (ComparedRun?.Record.FirstUseAttempt?.Kind, Selected?.Record.FirstUseAttempt?.Kind) switch
    {
        ("delay", "policy") => "policy",
        ("normal", "restore") => "restore",
        _ => "regression",
    };
    private static string PurposeName(string purpose) => T($"RunHistory.Compare.Purpose.{purpose}");
    public string ComparisonPurposeSummary { get; private set; } = string.Empty;
    public string ComparisonHint => HasComparison ? T("RunHistory.ComparisonHint")
        : ComparisonRuns.Count == 0 ? T("RunHistory.ComparisonNeedsTwo") : T("RunHistory.SelectComparison");
    public IReadOnlyList<RunComparisonRow> ComparisonRows
    {
        get
        {
            if (!HasComparison) return [];
            var selected = Selected!.Record;
            var compared = ComparedRun!.Record;
            RunComparisonRow Text(string key, string? left, string? right) => new(T(key), left ?? T("RunHistory.Missing"), right ?? T("RunHistory.Missing"),
                left is null || right is null ? T("RunHistory.Missing") : T(left == right ? "RunHistory.Same" : "RunHistory.Different"));
            RunComparisonRow Settings(string key, string? left, string? right) => new(T(key), T(left is null ? "RunHistory.Missing" : "RunHistory.Recorded"),
                T(right is null ? "RunHistory.Missing" : "RunHistory.Recorded"), left is null || right is null ? T("RunHistory.Missing") : T(left == right ? "RunHistory.Same" : "RunHistory.Different"));
            return
            [
                Text("RunHistory.RunOutcome", Selected.Outcome, ComparedRun.Outcome),
                Text("RunHistory.Scope", selected.Scope, compared.Scope),
                CompareNumber("RunHistory.Duration", selected.EndedSimulationSeconds - selected.StartedSimulationSeconds, compared.EndedSimulationSeconds - compared.StartedSimulationSeconds),
                CompareNumber("RunHistory.Target", selected.TargetFeedCount, compared.TargetFeedCount),
                CompareNumber("RunHistory.ActualFeed", selected.ActualFeedCount, compared.ActualFeedCount),
                CompareNumber("RunHistory.Product", selected.Products.Count, compared.Products.Count),
                CompareNumber("RunHistory.Images", selected.Captures.Count, compared.Captures.Count),
                CompareNumber("RunHistory.Inspection", selected.Inspections.Count, compared.Inspections.Count),
                CompareNumber("RunHistory.RecordedAlarms", selected.Faults.Count, compared.Faults.Count),
                Text("RunHistory.AlarmDetails", selected.Faults.Count == 0 ? T("RunHistory.NoRecordedAlarms") : string.Join(Environment.NewLine, selected.Faults),
                    compared.Faults.Count == 0 ? T("RunHistory.NoRecordedAlarms") : string.Join(Environment.NewLine, compared.Faults)),
                Settings("RunHistory.AppliedRecipe", selected.AppliedRecipeJson, compared.AppliedRecipeJson),
                Settings("RunHistory.RuntimeSettings", selected.RuntimeSettingsJson, compared.RuntimeSettingsJson)
            ];
        }
    }
    public override IReadOnlyList<RunCaptureDisplay> ComparedCaptureThumbnails => _comparedCaptureThumbnails;
    public RunCaptureDisplay? ComparedCaptureThumbnail
    {
        get => _comparedCaptureThumbnail;
        set
        {
            if (_disposed || _refreshingComparison && value is null || value is not null && !ComparedCaptureThumbnails.Contains(value)) return;
            if (!SetProperty(ref _comparedCaptureThumbnail, value)) return;
            OnPropertyChanged(nameof(ComparedImage)); OnPropertyChanged(nameof(ComparedCaptureDescription)); OnPropertyChanged(nameof(ComparedCaptureDescriptionTip)); OnPropertyChanged(nameof(ComparedImageStatusText));
            RefreshImageWipe();
            RefreshComparisonPurpose();
        }
    }
    public bool CanOpenImageWipe => !IsBusy && HasComparison && ShowComparedCaptures && _imageWipe is not null;
    public string ImageWipeUnavailableReason => _imageWipeReasonKey is { } key ? T(key) : string.Empty;
    internal ArchivedImageWipe? GetImageWipe() => CanOpenImageWipe ? _imageWipe : null;

    private void RefreshImageWipe()
    {
        _imageWipeReasonKey = null;
        _imageWipe = HasComparison
            ? ArchivedImageWipe.Create(ComparedRun!.RunLabel, ComparedCaptureThumbnail, Selected!.RunLabel, SelectedCaptureThumbnail, out _imageWipeReasonKey)
            : null;
        OnPropertyChanged(nameof(CanOpenImageWipe));
        OnPropertyChanged(nameof(ImageWipeUnavailableReason));
    }
    public ImageSource? ComparedImage => ComparedCaptureThumbnail?.Image;
    public string ComparedCaptureDescription => DescribeCapture(ComparedCaptureThumbnail?.Record);
    public string ComparedImageStatusText => ComparedCaptureThumbnail is null ? T("RunHistory.NoCaptures")
        : ComparedCaptureThumbnail.Record.Pixels is null ? T("RunHistory.ImageMissing") : ComparedImage is null ? T("RunHistory.ImageUnreadable") : string.Empty;
    public bool HasDraft => _draft is not null;
    public bool IsDeletePending => _deleteId is not null;
    // R496e: 선택한 기록에 검증 목표 미달 · 확인 필요가 있으면 요약 끝에 유닛 · 목표 · 이유 줄을 붙인다.
    public string SummaryText => Selected is null ? T("RunHistory.SelectRun") : Selected.Summary + ProcessGoalDisplay.Build(Selected.Record).WhyLine;
    public bool HasInspections => Inspections.Count > 0;
    public string AppliedSettingsText
    {
        get
        {
            if (Selected is null || _appliedRecipe is not { } applied) return T("RunHistory.Missing");
            var flow = applied.MaterialFlow;
            var units = string.Join(Environment.NewLine, applied.Stations.SelectMany(station => station.Units)
                .Select(unit => $"{unit.Name} · {unit.SlotName} · {T("RunHistory.LegacyRepeats")}: {unit.RepeatCount}"));
            return $"{applied.Name}\n{T("RunHistory.Product")}: {flow.WorkpieceName}\n{T("RunHistory.Target")}: {flow.TotalFeedCount?.ToString(CultureInfo.CurrentCulture) ?? T("RunHistory.LegacySupply")}\nOK: {flow.OkRoute} · NG: {flow.NgRoute}\n{units}\n\n{T("RunHistory.RuntimeSettings")}\n{Selected.Record.RuntimeSettingsJson ?? T("RunHistory.Missing")}";
        }
    }
    public string AppliedRecipeJson => Selected?.Record.AppliedRecipeJson is { Length: > 0 } json ? json : T("RunHistory.Missing");
    public string CurrentCameraSettingsTargetText
    {
        get
        {
            if (Selected is null || !Runs.Contains(Selected) || SelectedCapture is null) return T("RunHistory.SelectCaptureForSettings");
            if (Selected.Record.RecipeId != _project().Id) return T("RunHistory.DifferentRecipe");
            if (string.IsNullOrEmpty(SelectedCapture.CameraId)) return T("RunHistory.CameraNotRecorded");
            var camera = _project().Devices.FirstOrDefault(device => device.Kind == OpenVisionLab.Machine.Core.Devices.DeviceKind.Camera && device.Id == SelectedCapture.CameraId);
            // 기록 카메라는 실행 당시 레시피의 이름 · 태그, 현재 카메라는 지금 레시피의 이름 · 태그(장치 ID는 쓰지 않는다).
            var recorded = RecordCameraName(Selected, SelectedCapture.CameraId);
            return camera is null ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.CurrentCameraMissing"), recorded)
                : string.Format(CultureInfo.CurrentCulture, T("RunHistory.CurrentCameraTarget"), recorded, RunResultSummaryViewModel.CameraName(_project(), SelectedCapture.CameraId));
        }
    }
    public IReadOnlyList<RunCaptureRecord> Captures => Selected?.Record.Captures ?? [];
    public IReadOnlyList<RunInspectionRecord> Inspections => Selected?.Record.Inspections ?? [];
    public RunExecutionConditionReview ConditionReview { get; } = new();
    public RunTimingReview TimingReview { get; } = new();
    public IReadOnlyList<RunExecutionConditionRow> ExecutionConditionRows => (Selected?.Record.GetExecutionConditionEvents() ?? []).Select(item =>
    {
        var recipe = _appliedRecipe ?? _project();
        var target = ScreenNames.ConditionTarget(recipe, item.TargetId) ?? T("Inspector.RuntimeTarget");
        var stepSequence = recipe.Sequences.FirstOrDefault(sequence => (item.SequenceId is null || sequence.Id == item.SequenceId)
            && sequence.Steps.Any(step => step.Id == item.StepId));
        var step = stepSequence?.Steps.FirstOrDefault(candidate => candidate.Id == item.StepId);
        var stepName = step is not null && step.Name == step.Id ? ScreenNames.Step(stepSequence!, step.Id) : step?.Name;
        if (item.Kind is SimulationExecutionConditionKind.RobotCarryDrop or SimulationExecutionConditionKind.RobotPickupFailure
            && item.StepId is { } stepId && recipe.Sequences.FirstOrDefault(sequence => sequence.Id == item.SequenceId) is { } robotSequence)
            stepName = ScreenNames.RobotConditionStep(recipe, item.TargetId, robotSequence, stepId);
        var details = Selected is { } run ? RunEquipmentConditionDetails.Format(item, run.Record, run.Number, recipe) : null;
        var effect = OpenVisionLanguageService.T($"Sim.Conditions.Kind.{item.Kind}");
        var status = T(item.Applied ? "Sim.Conditions.EventApplied" : "Sim.Conditions.EventSkipped");
        var text = details is null
            ? string.Format(CultureInfo.CurrentCulture, T("Sim.Conditions.EventLine"), item.SimulationTime.TotalSeconds,
                target, effect, item.EventNumber, status, item.RawValue, item.AppliedValue, item.Seed)
            : string.Format(CultureInfo.CurrentCulture, T("Sim.Conditions.Equipment.EventLine"), item.SimulationTime.TotalSeconds,
                target, effect, item.EventNumber, status, details, item.Seed);
        if (!string.IsNullOrWhiteSpace(stepName)) text += $" · {stepName}";
        return new RunExecutionConditionRow(item, text);
    }).ToArray();

    private RunExecutionConditionRow? _selectedExecutionCondition;
    private string _executionConditionSceneStatus = string.Empty;
    internal Func<MachineRunRecord, SimulationExecutionConditionEvent, bool>? LocateExecutionCondition { get; set; }
    public string ExecutionConditionSceneStatus
    {
        get => _executionConditionSceneStatus;
        private set => SetProperty(ref _executionConditionSceneStatus, value);
    }

    public RunExecutionConditionRow? SelectedExecutionCondition
    {
        get => _selectedExecutionCondition;
        set
        {
            if (!SetProperty(ref _selectedExecutionCondition, value)) return;
            ConditionReview.SelectEvent(value?.Event);
            ExecutionConditionSceneStatus = value is null || Selected is null ? string.Empty
                : LocateExecutionCondition?.Invoke(Selected.Record, value.Event) == true ? T("Sim.Conditions.RecordCurrentScene") : T("Sim.Conditions.RecordTimeOnly");
        }
    }

    internal Func<int?, SimulationExecutionConditions?, Task>? RunWithRecordedConditions { get; set; }
    private AsyncRelayCommand? _rerunExecutionConditionsCommand;
    public ICommand RerunExecutionConditionsCommand => _rerunExecutionConditionsCommand ??= new AsyncRelayCommand(
        _ => RerunRecordedConditionsAsync(),
        _ => CanRerun && RunWithRecordedConditions is not null);

    private Task RerunRecordedConditionsAsync(bool newImages = false)
    {
        if (Selected is not { Record: var record } selected) return Task.CompletedTask;
        var conditions = record.GetExecutionConditions();
        if (conditions?.TestExpectation is { } test)
        {
            var project = _project();
            var reason = !test.HasTarget(project) ? "Sim.RunEvidence.TargetMissing"
                : !RunTimingReview.SameTestRecipe(project, selected.AppliedRecipe) ? "Sim.RunEvidence.RestoreRecipe" : null;
            if (reason is not null)
            {
                TimingReview.RerunNotice = T(reason);
                if (newImages)
                {
                    SetReplayBlocked(null);
                    _retryNoticeKey = reason;
                    IsRetryChoiceOpen = true;
                    OnPropertyChanged(nameof(RetryChoiceTitle));
                }
                return Task.CompletedTask;
            }
        }
        TimingReview.RerunNotice = string.Empty;
        if (newImages) CloseRerunCards();
        return RunWithRecordedConditions?.Invoke(record.TargetFeedCount, conditions)
            ?? RunAgain?.Invoke(record.TargetFeedCount) ?? Task.CompletedTask;
    }
    // 검사 기록 카드 제목: 같은 촬영이 있으면 카메라 "이름 · 태그" · 촬영 N, 브리지 요청 번호(Q-… · TX-…)는 그대로, 그 밖에는 "검사 요청 n".
    public IReadOnlyList<RunInspectionDisplay> InspectionItems => Inspections.Select((inspection, index) =>
        new RunInspectionDisplay(inspection, CaptureThumbnails.FirstOrDefault(capture => capture.Record.AcquisitionId == inspection.Id) is { } capture
            ? capture.CameraLabel + " · " + capture.CaptureText
            : inspection.Id.StartsWith("Q-", StringComparison.Ordinal) || inspection.Id.StartsWith("TX-", StringComparison.Ordinal) ? inspection.Id
            : T("RunHistory.Request") + " " + (index + 1).ToString(CultureInfo.CurrentCulture))).ToArray();
    public bool IsCycleSummaryOpen
    {
        get => _cycleSummaryOpen;
        set { if (SetProperty(ref _cycleSummaryOpen, value)) OnPropertyChanged(nameof(CycleBreakdownText)); }
    }
    public string CycleBreakdownText => IsCycleSummaryOpen && SelectedEvidenceTabIndex == 5
        ? RunCycleBreakdown.Describe(Selected?.Record, Selected?.AppliedRecipe) : string.Empty;

    public IReadOnlyList<RunStepDisplay> Steps => _steps;
    private RunStepDisplay? _selectedTimingStep;
    public RunStepDisplay? SelectedTimingStep
    {
        get => _selectedTimingStep;
        set
        {
            if (value is not null && !_steps.Any(step => ReferenceEquals(value, step))) return;
            if (!SetProperty(ref _selectedTimingStep, value)) return;
            OnPropertyChanged(nameof(TimingSceneText));
            OpenStepSceneCommand.RaiseCanExecuteChanged();
        }
    }

    private RunSceneEvent? TimingScene => Selected is { } run && SelectedTimingStep is { } row
        ? ArchivedScene.TimelineFor(run.Record)?.SceneFor(row.Record) : null;
    private RunStepDisplay? SceneStep => Selected is { } run && ArchivedScene.SelectedEvent is { } scene
        && ArchivedScene.TimelineFor(run.Record)?.StepFor(scene) is { } step
        ? _steps.FirstOrDefault(row => ReferenceEquals(row.Record, step)) : null;
    public RelayCommand OpenStepSceneCommand { get; }
    public RelayCommand ShowSceneTimingCommand { get; }
    public bool HasSceneTiming => SceneStep is not null;
    public string SceneTimingText => SceneStep is { } step
        ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.CommandTime"), step.StepText, step.Record.EndSeconds)
        : string.Empty;
    public string TimingSceneText => TimingScene is { } scene
        ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.ExposureTime"), scene.SimulationSeconds)
        : T(SelectedTimingStep is null ? "RunHistory.Scene.PickStep" : "RunHistory.Scene.NoExposureLink");
    public bool HasNoSteps => Steps.Count == 0;
    public AsyncRelayCommand SaveRunHtmlCommand { get; }
    internal Func<string?>? ChooseRunHtmlPath { get; set; }
    public RelayCommand PrepareRerunCommand { get; }
    public AsyncRelayCommand ApplyDraftCommand { get; }
    public RelayCommand CancelDraftCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public AsyncRelayCommand ConfirmDeleteCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }

    internal async Task SaveRunHtmlAsync()
    {
        if (_disposed || IsBusy || Selected is not { } selected) return;
        var record = selected.Record;
        var number = selected.Number;
        IsBusy = true;
        try
        {
            if (ChooseRunHtmlPath?.Invoke() is not { } path || _disposed) return;
            if (Selected != selected || !ReferenceEquals(record, selected.Record))
            {
                StatusText = T("RunPairReport.SelectionChanged");
                return;
            }
            await Task.Run(() => RunHtmlReport.Save(path, record, number, CancellationToken.None));
            if (!_disposed && Selected == selected) StatusText = T("RunReport.Saved");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!_disposed) StatusText = T("RunReport.SaveFailed");
        }
        finally { IsBusy = false; }
    }

    private void PrepareRerun()
    {
        if (Selected is null || !_canApply()) return;
        _draft = new ProjectDocumentStore().Load(Selected.Record.AppliedRecipeJson);
        _deleteId = null;
        ChangedSelection();
    }

    internal async Task ApplyDraftAsync()
    {
        if (_draft is null || !_canApply() || IsBusy || _draft.Id != _project().Id) return;
        IsBusy = true;
        try
        {
            if (await _applyDraft(_draft)) { _draft = null; StatusText = T("RunHistory.DraftApplied"); ChangedSelection(); }
        }
        catch (Exception exception) { ReportError(exception); }
        finally { IsBusy = false; }
    }

    private async Task DeleteAsync()
    {
        if (_deleteId is null || Selected?.Record.Id != _deleteId || IsBusy || _pending.ContainsKey(_deleteId)) return;
        var selected = Selected;
        IsBusy = true;
        try
        {
            await _storeGate.WaitAsync();
            try { _store.Delete(selected.Record.RecipeId, selected.Record.Id); }
            finally { _storeGate.Release(); }
            Runs.Remove(selected);
            Selected = Runs.FirstOrDefault();
            _deleteId = null;
            StatusText = T("RunHistory.Deleted");
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(LatestRunStatusText));
            ChangedSelection();
        }
        catch (Exception exception) { ReportError(exception); }
        finally { IsBusy = false; }
    }

    private static IReadOnlyList<RunStepDisplay> CreateStepRows(IReadOnlyList<RunStepRecord>? steps, MachineProjectDocument? recipe)
    {
        if (steps is not { Count: > 0 }) return [];
        var names = new Dictionary<(string SequenceId, string StepId), string>();
        if (recipe is not null)
            foreach (var sequence in recipe.Sequences)
            {
                if (sequence?.Steps is not { } definitions) continue;
                foreach (var step in definitions)
                    if (step is not null && !string.IsNullOrWhiteSpace(step.Name))
                        names.TryAdd((sequence.Id, step.Id), step.Name);
            }

        // 시퀀스 칸은 유닛 이름, 스텝 칸은 "#번호 이름"(ScreenNames). 이름이 없는 스텝은 번호만 보인다.
        return steps.Select(step => new RunStepDisplay(step, names.GetValueOrDefault((step.SequenceId, step.StepId)) ?? ScreenNames.Step(recipe, step.SequenceId, step.StepId))
        {
            SequenceText = ScreenNames.Sequence(recipe, step.SequenceId),
            StepText = ScreenNames.Step(recipe, step.SequenceId, step.StepId),
        }).ToArray();
    }

    private static RunComparisonRow CompareNumber(string key, double? selected, double? compared) => new(T(key),
        selected?.ToString("0.###", CultureInfo.CurrentCulture) ?? T("RunHistory.Missing"), compared?.ToString("0.###", CultureInfo.CurrentCulture) ?? T("RunHistory.Missing"),
        selected.HasValue && compared.HasValue ? (compared.Value - selected.Value).ToString("+0.###;-0.###;0", CultureInfo.CurrentCulture) : T("RunHistory.Missing"));

    private void RefreshComparison()
    {
        if (_disposed) return;
        _refreshingComparison = true;
        try
        {
            if (_comparedRun is not null && !ComparisonRuns.Contains(_comparedRun)) _comparedRun = null;
            if (!ReferenceEquals(_comparisonCaptureOwner, _comparedRun))
            {
                _comparisonCaptureOwner = _comparedRun;
                _comparedCaptureThumbnails = _comparedRun is null ? [] : CreateCaptureThumbnails(_comparedRun);
                _comparedCaptureThumbnail = _comparedCaptureThumbnails.FirstOrDefault();
            }
            foreach (var name in new[] { nameof(ComparisonRuns), nameof(ComparedRun), nameof(HasComparison), nameof(ComparisonRows), nameof(ComparisonHint),
                nameof(ComparedCaptureThumbnails), nameof(ComparedCaptureThumbnail), nameof(ComparedImage), nameof(ComparedCaptureDescription), nameof(ComparedCaptureDescriptionTip), nameof(ComparedImageStatusText) }) OnPropertyChanged(name);
        }
        finally { _refreshingComparison = false; }
        TimingReview.SelectRuns(Selected, ComparedRun);
        RefreshComparisonCapturePairs();
        OnPropertyChanged(nameof(FirstDifferenceText));
        OnPropertyChanged(nameof(ComparisonPurposes));
        OnPropertyChanged(nameof(ComparisonPurpose));
        RefreshComparisonPurpose();
    }

    private void RefreshComparisonCapturePairs()
    {
        (_comparisonCapturePairs, _ambiguousComparisonCameraCount) = HasComparison
            ? RunComparisonCaptureMatching.Match(ComparedCaptureThumbnails, CaptureThumbnails) : ([], 0);
        RefreshVisibleComparisonPairs();
    }

    private void RefreshVisibleComparisonPairs(bool selectFirst = false)
    {
        var visible = VisibleComparisonCapturePairs;
        var previous = _selectedComparisonCapturePair;
        _selectedComparisonCapturePair = visible.FirstOrDefault(pair =>
            ReferenceEquals(pair.Baseline?.Record, previous?.Baseline?.Record) && ReferenceEquals(pair.Selected?.Record, previous?.Selected?.Record));
        if (ComparisonChangedOnly || selectFirst)
        {
            _selectedComparisonCapturePair ??= visible.FirstOrDefault();
            if (_selectedComparisonCapturePair is { } current) ShowComparisonPair(current);
        }
        OnPropertyChanged(nameof(VisibleComparisonCapturePairs));
        OnPropertyChanged(nameof(SelectedComparisonCapturePair));
        OnPropertyChanged(nameof(ComparisonCaptureStatus));
        OnPropertyChanged(nameof(ShowComparedCaptures));
        RefreshImageWipe();
        RefreshComparisonPurpose();
    }

    private void ShowComparisonPair(RunComparisonCapturePair pair)
    {
        SelectedCapture = pair.Selected?.Record;
        ComparedCaptureThumbnail = pair.Baseline;
    }

    private void RefreshComparisonPurpose()
    {
        ComparisonPurposeSummary = !HasComparison ? string.Empty : RunComparisonPurposeEvidence.Summarize(
            ComparisonPurpose == "recorded" ? InferredPurpose : ComparisonPurpose, ComparedRun!.Record, Selected!.Record,
            ShowComparedCaptures ? ComparedCaptureThumbnail?.Record : null, ShowComparedCaptures ? SelectedCapture : null);
        OnPropertyChanged(nameof(ComparisonPurposeSummary));
    }
    public string? ComparedCaptureDescriptionTip => DescribeCaptureTip(ComparedCaptureThumbnail?.Record);
}

public sealed record RunComparisonCapturePair(string CameraId, RunCaptureDisplay? Baseline, RunCaptureDisplay? Selected)
{
    public bool VerdictChanged => Baseline is null || Selected is null || Baseline.Record.Verdict != Selected.Record.Verdict;
    public string Caption
    {
        get
        {
            // 카메라 "이름 · 태그"와 "유닛 / #번호 스텝 · 사이클.회차"(RunHistoryViewModel.CreateCaptureThumbnails가 만든 글). 장치 · 시퀀스 · 스텝 ID는 쓰지 않는다.
            var shown = Selected ?? Baseline;
            var camera = shown?.CameraLabel ?? OpenVisionLanguageService.T("RunHistory.Missing");
            var location = shown?.LocationText ?? Baseline?.LocationText;
            var position = location is null ? camera : $"{camera} · {location}";
            return $"{position} · {Label(Baseline)} → {Label(Selected)}";
        }
    }
    private static string Label(RunCaptureDisplay? capture) => capture?.Record.Verdict ?? OpenVisionLanguageService.T("RunHistory.Missing");
}

public sealed record RunComparisonPurposeOption(string Key, string Caption);

public sealed record RunComparisonRow(string Label, string SelectedValue, string ComparedValue, string Difference);

/// <summary>검사 기록 카드 한 장. Title은 화면 이름, IdTip은 원래 요청 · 프레임 ID(도움말).</summary>
public sealed record RunInspectionDisplay(RunInspectionRecord Record, string Title)
{
    public string? IdTip => string.Join("\n", new[] { Record.Id, Record.FrameId }.Where(value => !string.IsNullOrEmpty(value))) is { Length: > 0 } tip ? tip : null;
}

public sealed record RunStepDisplay(RunStepRecord Record, string Name)
{
    /// <summary>시퀀스 칸(유닛 이름, ScreenNames.Sequence). 지정하지 않으면 "미기록".</summary>
    public string SequenceText { get; init; } = OpenVisionLanguageService.T("RunHistory.Missing");
    /// <summary>스텝 칸("#번호 이름", ScreenNames.Step). 지정하지 않으면 스텝 이름.</summary>
    public string StepText { get; init; } = Name;
}

internal sealed record ArchivedImageWipe(string BaselineRun, RunCaptureRecord BaselineRecord, BitmapSource BaselineImage,
    string SelectedRun, RunCaptureRecord SelectedRecord, BitmapSource SelectedImage)
{
    internal static ArchivedImageWipe? Create(string baselineRun, RunCaptureDisplay? baseline,
        string selectedRun, RunCaptureDisplay? selected, out string? reasonKey)
    {
        var left = ReadMono8(baseline);
        var right = ReadMono8(selected);
        if (left is null || right is null)
        {
            reasonKey = "RunHistory.Wipe.NeedOriginals";
            return null;
        }

        var leftRecord = baseline!.Record;
        var rightRecord = selected!.Record;
        if (!HasPitch(leftRecord) || !HasPitch(rightRecord))
        {
            reasonKey = "RunHistory.Wipe.MissingPitch";
            return null;
        }
        if (left.PixelWidth != right.PixelWidth || left.PixelHeight != right.PixelHeight
            || leftRecord.MillimetersPerPixelX != rightRecord.MillimetersPerPixelX
            || leftRecord.MillimetersPerPixelY != rightRecord.MillimetersPerPixelY)
        {
            reasonKey = "RunHistory.Wipe.DifferentGrid";
            return null;
        }

        reasonKey = null;
        return new(baselineRun, leftRecord, left, selectedRun, rightRecord, right) { BaselineCamera = baseline.CameraLabel, SelectedCamera = selected.CameraLabel };
    }

    /// <summary>화면 글에 쓰는 카메라 이름(RunCaptureDisplay.CameraLabel). BaselineRun · SelectedRun은 "실행 #N · 시각" 글이다.</summary>
    public string BaselineCamera { get; init; } = BaselineRecord.CameraId;
    public string SelectedCamera { get; init; } = SelectedRecord.CameraId;

    private static bool HasPitch(RunCaptureRecord record) =>
        record.MillimetersPerPixelX is > 0 and < double.PositiveInfinity
        && record.MillimetersPerPixelY is > 0 and < double.PositiveInfinity;

    private static BitmapSource? ReadMono8(RunCaptureDisplay? capture)
    {
        if (capture is not { Record: { Pixels.Length: > 0, ImageError: null, PixelFormat: "Mono8" or "Gray8" } record }) return null;
        if (record.SourceRelativePath?.StartsWith("simulation-input/", StringComparison.Ordinal) == true
            && record.Width is int width && width > 0 && record.Height is int height && height > 0
            && record.Pixels.LongLength == (long)width * height && record.ContentLength == record.Pixels.LongLength)
        {
            var raw = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, record.Pixels, width);
            raw.Freeze();
            return raw;
        }

        var image = (record.PreviewGray8 is null ? capture : RunCaptureDisplay.Create(record with { PreviewGray8 = null })).Image as BitmapSource;
        return image is not null && image.Format == PixelFormats.Gray8
            && image.PixelWidth == record.Width && image.PixelHeight == record.Height ? image : null;
    }
}

public sealed record RunExecutionConditionRow(SimulationExecutionConditionEvent Event, string Text);
