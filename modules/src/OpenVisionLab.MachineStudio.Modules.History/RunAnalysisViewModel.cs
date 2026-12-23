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
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Persistence.History;
using OpenVisionLab.Machine.Recipes;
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
        _routeClock.Tick += (_, _) => AdvanceRoute();
        Runs.CollectionChanged += OnTrialHistoryChanged;
        OpenRestoredRunCommand = new AsyncRelayCommand(_ => OpenRestoredRunAsync(),
            _ => !_disposed && !IsBusy && Selected is { } selected && Runs.Contains(selected) && selected.Record.RecipeId == _project().Id, ReportError);
        SaveRunHtmlCommand = new AsyncRelayCommand(arg => SaveRunHtmlAsync(arg is "Compare"),
            arg => !_disposed && !IsBusy && Selected is not null && (arg is not "Compare" || HasComparison), ReportError);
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
            if (args.PropertyName == nameof(IsBusy) && !IsBusy) RefreshExceptions();
            if (args.PropertyName == nameof(CycleBreakdownText))
            {
                OnPropertyChanged(nameof(UnitTimeBars));
                OnPropertyChanged(nameof(ShowCycleMeasurements));
            }
            if (args.PropertyName == nameof(SelectedProductRow)) OpenProductPathCommand.RaiseCanExecuteChanged();
            if (args.PropertyName == nameof(IsRunDetailsExpanded)) OnPropertyChanged(nameof(RepeatStatistics));
            if (args.PropertyName is nameof(SelectedProductRow) or nameof(SelectedEvidenceTabIndex)) RefreshRoute();
            if (args.PropertyName == nameof(SelectedEvidenceTabIndex))
            {
                RefreshFirstDifference();
                OnPropertyChanged(nameof(CycleBreakdownText));
                RefreshLongestCycle();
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

    internal override void RefreshAnalysis()
    {
        RefreshComparison();
        if (IsBusy) _repetitions = null;
        else RefreshExceptions();
        OnPropertyChanged(nameof(RepeatStatistics));
        RefreshLongestCycle();
    }

    internal override void OnSelectionNotified()
    {
        _cycleSummary = null;
        _showCycleMeasurements = null;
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
        _findException?.RaiseCanExecuteChanged();
        _openRecordedWaitStepCommand?.RaiseCanExecuteChanged();
        _openFirstDifferenceStepCommand?.RaiseCanExecuteChanged();
        _batchCommand?.RaiseCanExecuteChanged();
        _openChanged?.RaiseCanExecuteChanged();
        _openTransferCommand?.RaiseCanExecuteChanged();
        _openLongestCycleCommand?.RaiseCanExecuteChanged();
        _openUnitTime?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HasFirstDifferenceStep));
        OnPropertyChanged(nameof(CanOpenImageWipe));
        OnPropertyChanged(nameof(CurrentCameraSettingsTargetText));
        // 본체 생성자가 목록을 준비하는 동안에는 명령이 아직 없다.
        foreach (var command in new[] { PrepareRerunCommand, DeleteCommand, CancelDraftCommand, CancelDeleteCommand }) command?.RaiseCanExecuteChanged();
        ApplyDraftCommand?.RaiseCanExecuteChanged();
        SaveRunHtmlCommand?.RaiseCanExecuteChanged();
        OpenRestoredRunCommand?.RaiseCanExecuteChanged();
        ConfirmDeleteCommand?.RaiseCanExecuteChanged();
        _rerunExecutionConditionsCommand?.RaiseCanExecuteChanged();
        _rerunSampleOrderCommand?.RaiseCanExecuteChanged();
    }

    public override void RefreshLocalization()
    {
        _restoredRun?.RefreshLocalization();
        _firstDifference = null;
        ArchivedScene.RefreshLocalization();
        OnPropertyChanged(nameof(RetryChoiceTitle));
        OnPropertyChanged(nameof(RetryChoiceSummary));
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
    }

    public override void Dispose()
    {
        _routeClock.Stop();
        Runs.CollectionChanged -= OnTrialHistoryChanged;
        _pendingRetest = null;
        _repetitions = null;
        _olderTrial = _newerTrial = null;
        ShowRetestResults = null;
        base.Dispose();
        _restoredRun = null;
        ChooseRestoredRun = null;
        _comparedRun = null;
        _comparisonCaptureOwner = null;
        _comparedCaptureThumbnails = [];
        _comparedCaptureThumbnail = null;
        _firstDifference = null;
    }

    private RunHistoryEntry? _comparedRun;
    private RunHistoryEntry? _restoredRun;
    private RunHistoryEntry? _comparisonCaptureOwner;
    private IReadOnlyList<RunCaptureDisplay> _comparedCaptureThumbnails = [];
    private RunCaptureDisplay? _comparedCaptureThumbnail;
    private IReadOnlyList<RunComparisonCapturePair> _comparisonCapturePairs = [];
    private RunComparisonCapturePair? _selectedComparisonCapturePair;
    private bool _comparisonChangedOnly;
    private int _ambiguousComparisonCameraCount;
    private readonly Dictionary<(bool Restored, string Baseline, string Selected), string> _comparisonPurposes = [];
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
    private RelayCommand? _openFirstDifferenceStepCommand;
    private FirstDifferenceReview? _firstDifference;

    private sealed record FirstDifferenceReview(MachineRunRecord Baseline, MachineRunRecord Selected,
        int BaselineNumber, int SelectedNumber, RunHistoryEvidence.Difference Difference, string Text)
    {
        internal bool Matches(RunHistoryEntry baseline, RunHistoryEntry selected) =>
            ReferenceEquals(Baseline, baseline.Record) && ReferenceEquals(Selected, selected.Record) &&
            BaselineNumber == baseline.Number && SelectedNumber == selected.Number;
    }

    public bool IsProductRouteOpen
    {
        get => _routeOpen;
        set { if (SetProperty(ref _routeOpen, value)) RefreshRoute(); }
    }
    public bool IsFirstDifferenceOpen
    {
        get => _differenceOpen;
        set { if (SetProperty(ref _differenceOpen, value)) RefreshFirstDifference(); }
    }
    private bool IsFirstDifferenceVisible => IsFirstDifferenceOpen && SelectedEvidenceTabIndex == 3 && HasComparison;
    private FirstDifferenceReview? VisibleFirstDifference => IsFirstDifferenceVisible && _firstDifference is { } review &&
        ComparedRun is { } baseline && Selected is { } selected && review.Matches(baseline, selected) ? review : null;
    public string FirstDifferenceText
    {
        get
        {
            var text = VisibleFirstDifference?.Text ?? string.Empty;
            if (_alarmReview.Length == 0 || !text.StartsWith(_alarmReview, StringComparison.Ordinal) ||
                !text.StartsWith(ComparisonHint, StringComparison.Ordinal)) return text;
            int end = text.IndexOf('\n');
            return end < 0 ? string.Empty : text[(end + 1)..].TrimStart();
        }
    }
    public bool HasFirstDifferenceStep => FindFirstDifferenceStep() is not null;
    public RelayCommand OpenFirstDifferenceStepCommand => _openFirstDifferenceStepCommand ??= new(_ =>
    {
        if (!CanNavigateFirstDifference || FindFirstDifferenceStep() is not { } location) return;
        (OpenProductExitStep ?? OpenStep)?.Invoke(location.Sequence, location.Step);
    }, _ => CanNavigateFirstDifference && HasFirstDifferenceStep);

    private bool CanNavigateFirstDifference => !_disposed && !IsBusy && !HasUnfinishedChange && _canApply() &&
        CanStartRerun?.Invoke() != false && (OpenProductExitStep is not null || OpenStep is not null);

    private (string Sequence, string Step)? FindFirstDifferenceStep()
    {
        return VisibleFirstDifference?.Difference is { SequenceId: { Length: > 0 } sequenceId, StepId: { Length: > 0 } stepId }
            ? MatchingStep(sequenceId, stepId) : null;
    }

    private (string Sequence, string Step)? MatchingStep(string sequenceId, string stepId)
    {
        if (Selected is not { } selected || !IsSameRecipe ||
            selected.Record.ProjectPath is { Length: > 0 } path && ProjectPath is { } projectPath &&
            !string.Equals(path, projectPath(), StringComparison.OrdinalIgnoreCase)) return null;

        (string? Unit, SequenceStepAction Action, string Target, string Parameter)? Identity(MachineProjectDocument? recipe)
        {
            if (recipe?.Sequences.Where(sequence => sequence.Id == sequenceId).Take(2).ToArray() is not [var sequence] ||
                sequence.Steps.Where(step => step.Id == stepId).Take(2).ToArray() is not [var step]) return null;
            return (sequence.UnitId, step.Action, step.TargetId, step.Parameter);
        }

        return Identity(selected.AppliedRecipe) is { } recorded && Identity(_project()) is { } current && recorded == current
            ? (sequenceId, stepId) : null;
    }

    private FirstDifferenceReview CompareRuns(RunHistoryEntry baseline, RunHistoryEntry selected)
    {
        if (_firstDifference?.Matches(baseline, selected) == true) return _firstDifference;
        var difference = RunHistoryEvidence.Compare(baseline, selected, _comparisonCapturePairs);
        bool limitReviewed = _limitReviewed;
        var correction = ReferenceEquals(baseline, ComparedRun) && ReferenceEquals(selected, Selected)
            ? _alarmReview : AlarmCorrectionReview.Describe(baseline, selected, out limitReviewed);
        var sections = new List<string>();
        if (correction.Length > 0) sections.Add(correction);
        var changes = limitReviewed ? string.Empty : RecipeChanges(baseline, selected);
        if (changes.Length > 0) sections.Add(changes);
        var routes = RunHistoryEvidence.CompareRoutes(baseline, selected);
        if (routes.Length > 0 && !(correction.Length > 0 && routes == T("RunHistory.Route.PathsUnknown")))
            sections.Add(routes);
        if (difference.Text.Length > 0) sections.Add(difference.Text);
        var text = string.Join(Environment.NewLine + Environment.NewLine, sections);
        return new(baseline.Record, selected.Record, baseline.Number, selected.Number, difference, text);
    }

    internal static string RecipeChanges(RunHistoryEntry baseline, RunHistoryEntry selected)
    {
        if (baseline.Record.RecipeId != selected.Record.RecipeId || string.IsNullOrWhiteSpace(baseline.Record.RecipeId) ||
            baseline.AppliedRecipe is not { } previous || selected.AppliedRecipe is not { } current) return string.Empty;
        var changes = RevisionChange.CompareLibrary(previous, current, forRunComparison: true)
            .Select(change => change.Before == change.Current ? $"{change.Item} · {change.Impact}"
                : $"{change.Item} · {change.Before} → {change.Current}")
            .Distinct(StringComparer.Ordinal).ToArray();
        return changes.Length == 0 ? string.Empty :
            T("RunHistory.Route.Edits") + Environment.NewLine + string.Join(Environment.NewLine, changes);
    }

    private void RefreshFirstDifference()
    {
        if (IsFirstDifferenceVisible && ComparedRun is { } baseline && Selected is { } selected &&
            _firstDifference?.Matches(baseline, selected) != true)
        {
            _firstDifference = CompareRuns(baseline, selected);
        }
        OnPropertyChanged(nameof(FirstDifferenceText));
        OnPropertyChanged(nameof(HasFirstDifferenceStep));
        _openFirstDifferenceStepCommand?.RaiseCanExecuteChanged();
    }
    internal Action? ShowRetestResults { get; set; }
    private (MachineProjectDocument Document, RunHistoryEntry Baseline, string Id)? _pendingRetest;
    internal Action<string>? CaptureRetest()
    {
        if (Selected is not { } baseline || !Runs.Contains(baseline)) return null;
        var document = _project();
        return id =>
        {
            if (!_disposed && ReferenceEquals(document, _project()) && id != baseline.Record.Id)
                _pendingRetest = (document, baseline, id);
        };
    }

    private void OnTrialHistoryChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        if (_pendingRetest is not { } pending || args.NewItems is null ||
            !args.NewItems.OfType<RunHistoryEntry>().Any(entry => entry.Record.Id == pending.Id)) return;
        _pendingRetest = null;
        // Finish the history insertion and its normal selection before opening the comparison.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() =>
        {
            if (_disposed || !ReferenceEquals(_project(), pending.Document) || HasUnfinishedChange ||
                Runs.FirstOrDefault(r => r.Record.Id == pending.Id) is not { } result ||
                !Runs.Contains(pending.Baseline) || result.Record.Outcome == "Stopped") return;
            ShowRetestResults?.Invoke();
            Selected = result;
            ComparedRun = pending.Baseline;
            if (!HasComparison || !ReferenceEquals(ComparedRun, pending.Baseline)) return;
            SelectedEvidenceTabIndex = 3;
            IsFirstDifferenceOpen = true;
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private RelayCommand? _findException;
    private RunHistoryEntry? _olderTrial;
    private RunHistoryEntry? _newerTrial;
    public bool HasOtherExceptions => _olderTrial is not null || _newerTrial is not null;

    private RunProductionComparison.Repetitions? _repetitions;

    private void RefreshExceptions()
    {
        _repetitions = null;
        _olderTrial = _newerTrial = null;
        if (Selected is { } current && Runs.Count > 1)
        {
            var candidates = Runs.Where(entry => entry != current &&
                (entry.Record.Outcome == "Faulted" || entry.Record.Outcome == "Completed" &&
                 (entry.Record.FixedCycleNg > 0 || entry.Record.Products.Any(p => p.Verdict == "NG")))).ToArray();
            if (candidates.Length > 0)
            {
                _repetitions = RunProductionComparison.Matching(current, Runs);
                var matched = _repetitions.Runs.ToHashSet(ReferenceEqualityComparer.Instance);
                matched.IntersectWith(candidates.Select(entry => entry.Record));
                var index = Runs.IndexOf(current);
                if (index >= 0)
                {
                    _olderTrial = Runs.Skip(index + 1).FirstOrDefault(entry => matched.Contains(entry.Record));
                    _newerTrial = Runs.Take(index).LastOrDefault(entry => matched.Contains(entry.Record));
                }
            }
        }
        OnPropertyChanged(nameof(HasOtherExceptions));
        _findException?.RaiseCanExecuteChanged();
    }

    private RunHistoryEntry? ExceptionAt(object? direction) => direction switch
    {
        "older" => _olderTrial,
        "newer" => _newerTrial,
        _ => null
    };

    public RelayCommand FindExceptionCommand => _findException ??= new(direction =>
    {
        if (IsBusy || HasUnfinishedChange || ExceptionAt(direction) is not { } next || !Runs.Contains(next)) return;
        Selected = next;
        IsRunDetailsExpanded = false;
        SelectedEvidenceTabIndex = next.Record.Outcome == "Faulted" ? 6 : 0;
        if (next.Record.Outcome == "Faulted" && ArchivedScene.AlarmPoints.FirstOrDefault() is { } alarm)
            ArchivedScene.SelectAlarmCommand.Execute(alarm);
        if (next.Record.Outcome == "Completed" && ProductRows.FirstOrDefault(row => row.Record.Verdict == "NG") is { } ng)
            SelectedProductRow = ng;
    }, direction => !IsBusy && !HasUnfinishedChange && ExceptionAt(direction) is not null);

    public string RepeatStatistics => IsRunDetailsExpanded && Selected is { } current
        ? RunHistoryEvidence.RepeatStatistics(current, _repetitions ??= RunProductionComparison.Matching(current, Runs))
        : string.Empty;
    private readonly System.Windows.Threading.DispatcherTimer _routeClock =
        new(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private int _position = -1;
    private RelayCommand? _playRoute;
    public IReadOnlyList<ProductRoutePoint> ProductRoute { get; private set; } = [];
    public ProductRoutePoint? CurrentPoint => _position >= 0 && _position < ProductRoute.Count ? ProductRoute[_position] : null;
    public ImageSource? RouteImage => CurrentPoint?.Capture is { } capture
        ? CaptureThumbnails.FirstOrDefault(image => ReferenceEquals(image.Record, capture))?.Image : null;
    public string RouteProgress => CurrentPoint is { } point ? $"{_position + 1}/{ProductRoute.Count} · {point.Text}" : ProductRouteHint;
    public string PlayCaption => T(_routeClock.IsEnabled ? "History.Trial.Pause" :
        _position >= 0 && _position == ProductRoute.Count - 1 ? "History.Trial.Restart" : "History.Trial.Play");

    public RelayCommand PlayRouteCommand => _playRoute ??= new(_ =>
    {
        if (_routeClock.IsEnabled) { PauseRoute(); return; }
        if (_position == ProductRoute.Count - 1) _position = -1;
        _routeClock.Start();
        AdvanceRoute();
    }, _ => !_disposed && ProductRoute.Count > 1);

    private void AdvanceRoute()
    {
        if (_disposed || !IsProductRouteOpen || SelectedEvidenceTabIndex != 0 || ProductRoute.Count == 0)
        {
            PauseRoute();
            return;
        }
        if (_position + 1 < ProductRoute.Count) _position++;
        if (_position + 1 >= ProductRoute.Count) _routeClock.Stop();
        OnPropertyChanged(nameof(CurrentPoint));
        OnPropertyChanged(nameof(RouteImage));
        OnPropertyChanged(nameof(RouteProgress));
        OnPropertyChanged(nameof(PlayCaption));
        OpenRoutePointCommand.RaiseCanExecuteChanged();
    }

    internal void PauseRoute()
    {
        _routeClock.Stop();
        OnPropertyChanged(nameof(PlayCaption));
    }

    public string ProductRouteHint => T(ProductRoute.Count == 0 ? "RunHistory.Route.Unavailable"
        : Selected?.Record.TimingEvidence is not { Truncated: false } ? "RunHistory.Route.Partial" : "RunHistory.Route.Hint");

    private void RefreshRoute()
    {
        _routeClock.Stop();
        _position = -1;
        ProductRoute = !_disposed && IsProductRouteOpen && SelectedEvidenceTabIndex == 0 && Selected is { } run
            && SelectedProductRow?.Record is { } product && ArchivedScene.TimelineFor(run.Record) is { } timeline
            ? RunHistoryEvidence.Route(run, product, timeline) : [];
        OnPropertyChanged(nameof(ProductRoute));
        OnPropertyChanged(nameof(ProductRouteHint));
        OnPropertyChanged(nameof(CurrentPoint));
        OnPropertyChanged(nameof(RouteImage));
        OnPropertyChanged(nameof(RouteProgress));
        OnPropertyChanged(nameof(PlayCaption));
        _playRoute?.RaiseCanExecuteChanged();
    }

    private void OpenRoutePoint(object? parameter)
    {
        PauseRoute();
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
    internal Func<string?>? ChooseRestoredRun { get; set; }
    public AsyncRelayCommand OpenRestoredRunCommand { get; }

    internal override void LoadProject()
    {
        _restoredRun = null;
        _comparisonPurposes.Clear();
        if (ComparedRun is { IsRestored: true }) ComparedRun = null;
        base.LoadProject();
    }

    private async Task OpenRestoredRunAsync()
    {
        var project = _project();
        var selected = Selected;
        var previous = ComparedRun;
        bool IsCurrent() => !_disposed && !IsBusy && ReferenceEquals(_project(), project)
            && selected is not null && selected == Selected && Runs.Contains(selected) && previous == ComparedRun;
        if (ChooseRestoredRun?.Invoke() is not { } path || !IsCurrent()) return;
        MachineRunRecord record;
        try
        {
            record = await Task.Run(() => RecipePackage.ReadRestoredRunAsync(path, project.Id));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or ProjectDocumentLoadException or ArgumentException)
        {
            if (IsCurrent()) StatusText = T("RunHistory.RestoredFailed");
            return;
        }
        if (!IsCurrent()) return;
        if (StatusText == T("RunHistory.RestoredFailed")) StatusText = string.Empty;
        // 복원본은 비교 대상으로만 쓰며, 같은 ID의 현지 실행과도 비교할 수 있다.
        _restoredRun = new RunHistoryEntry(record) { IsRestored = true };
        ComparedRun = _restoredRun;
    }

    public override IReadOnlyList<RunHistoryEntry> ComparisonRuns
    {
        get
        {
            if (Selected is not { } selected || selected.Record.RecipeId != _project().Id) return [];
            var local = Runs.Where(run => run.Record.RecipeId == selected.Record.RecipeId && run.Record.Id != selected.Record.Id);
            return _restoredRun is { } copy && copy.Record.RecipeId == selected.Record.RecipeId ? [copy, .. local] : local.ToArray();
        }
    }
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
        get => HasComparison ? _comparisonPurposes.GetValueOrDefault((ComparedRun!.IsRestored, ComparedRun.RunId, Selected!.RunId), "recorded") : "recorded";
        set
        {
            if (!HasComparison || value is not ("recorded" or "regression" or "input" or "policy" or "restore") || value == ComparisonPurpose) return;
            _comparisonPurposes[(ComparedRun!.IsRestored, ComparedRun.RunId, Selected!.RunId)] = value;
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
    private bool _limitReviewed;
    private string _alarmReview = string.Empty;
    public string ComparisonHint
    {
        get
        {
            if (!HasComparison || Selected is not { } current || ComparedRun is not { } previous)
                return T(ComparisonRuns.Count == 0 ? "RunHistory.ComparisonNeedsTwo" : "RunHistory.SelectComparison");
            if ((previous.Record.NgSampleInjected == true) != (current.Record.NgSampleInjected == true))
                return T(current.Record.NgSampleInjected == true ? "RunHistory.Route.NgSelected" : "RunHistory.Route.NgBaseline");
            if (!RunProductionComparison.SameRunSettings(previous, current)) return T("History.Trial.Different");
            return _alarmReview.Length > 0 ? _alarmReview.Split('\n')[0].TrimEnd() : T("RunHistory.ComparisonHint");
        }
    }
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
                CompareNumber("RunReport.Configured", Selected.AppliedRecipe?.MaterialFlow.TotalFeedCount, ComparedRun.AppliedRecipe?.MaterialFlow.TotalFeedCount),
                CompareNumber("RunReport.Feeds", selected.TargetFeedCount, compared.TargetFeedCount),
                CompareNumber("RunReport.Actual", selected.ActualFeedCount, compared.ActualFeedCount),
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
            return $"{applied.Name}\n{T("RunHistory.Product")}: {flow.WorkpieceName}\n{T("RunReport.Configured")}: {flow.TotalFeedCount?.ToString(CultureInfo.CurrentCulture) ?? T("RunHistory.LegacySupply")}\nOK: {flow.OkRoute} · NG: {flow.NgRoute}\n{units}\n\n{T("RunHistory.RuntimeSettings")}\n{Selected.Record.RuntimeSettingsJson ?? T("RunHistory.Missing")}";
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
    private MachineRunRecord? _longestCycleRun;
    private RunCycleBreakdown.Cycle? _longestCycle;
    private RelayCommand? _openLongestCycleCommand;
    private string? _cycleEvidenceNotice;

    public bool IsCycleSummaryOpen
    {
        get => _cycleSummaryOpen;
        set
        {
            if (!SetProperty(ref _cycleSummaryOpen, value)) return;
            OnPropertyChanged(nameof(CycleBreakdownText));
            RefreshLongestCycle();
        }
    }
    public sealed record UnitTimeBar(string Line, string Detail, GridLength Waiting, GridLength Active, GridLength Rest)
    {
        internal RunCycleBreakdown.UnitTime Target { get; init; } = null!;
    }

    private RelayCommand? _openUnitTime;
    public RelayCommand OpenUnitTimeCommand => _openUnitTime ??= new(arg =>
    {
        if (arg is not UnitTimeBar bar || IsBusy || !IsCycleVisible || Selected is not { } entry ||
            !Runs.Contains(entry) || !UnitTimeBars.Any(row => ReferenceEquals(row, bar))) return;
        var target = bar.Target;
        var matches = Steps.Where(row => row.Record.SequenceId == target.Sample.SequenceId &&
            row.Record.StepId == target.StepId && row.Record.EndSeconds == target.End).Take(2).ToArray();
        SelectedTimingStep = matches is [var step] ? step : null;
        if (SelectedTimingStep is { } selected &&
            ArchivedScene.OpenCycleScene(entry.Record, target.Sample, selected.Record, exactStep: true))
        {
            _cycleEvidenceNotice = null;
            SelectedEvidenceTabIndex = 6;
        }
        else _cycleEvidenceNotice = SelectedTimingStep is null ? "RunHistory.Cycle.NoLinkedEvidence" : "RunHistory.Cycle.RecordedStepOnly";
        OnPropertyChanged(nameof(LongestCycleNotice));
    }, arg => !IsBusy && IsCycleVisible && arg is UnitTimeBar);

    private (MachineRunRecord? Run, MachineProjectDocument? Recipe, string Culture, string Text, UnitTimeBar[] Bars)? _cycleSummary;

    private bool? _showCycleMeasurements;
    public bool ShowCycleMeasurements
    {
        get => _showCycleMeasurements ?? UnitTimeBars.Count == 0;
        set => SetProperty(ref _showCycleMeasurements, (bool?)value);
    }

    public string CycleBreakdownText => CycleSummary().Text;
    public IReadOnlyList<UnitTimeBar> UnitTimeBars => CycleSummary().Bars;

    private (string Text, UnitTimeBar[] Bars) CycleSummary()
    {
        if (!IsCycleVisible || Selected is not { } entry) return (string.Empty, []);
        var culture = System.Globalization.CultureInfo.CurrentUICulture.Name + OpenVisionLanguageService.T("RunHistory.Cycle.Header");
        if (_cycleSummary is { } cached && ReferenceEquals(cached.Run, entry.Record) &&
            ReferenceEquals(cached.Recipe, entry.AppliedRecipe) && cached.Culture == culture) return (cached.Text, cached.Bars);
        var text = RunCycleBreakdown.Describe(entry.Record, entry.AppliedRecipe, out var times, includeRanking: false);
        var maximum = times.Count == 0 ? 0 : times.Max(t => t.Mean);
        static GridLength Star(double value) => new(Math.Max(0, value), GridUnitType.Star);
        var bars = times.Select(t => new UnitTimeBar(
            string.Format(OpenVisionLanguageService.T("RunHistory.Cycle.Bar"), t.Unit, t.Mean, t.Wait + t.Receive),
            string.Format(OpenVisionLanguageService.T("RunHistory.Cycle.BarTip"), t.Count, t.Receive, t.Peak),
            Star(t.Wait + t.Receive), Star(t.Mean - t.Wait - t.Receive), Star(maximum - t.Mean)) { Target = t }).ToArray();
        _cycleSummary = (entry.Record, entry.AppliedRecipe, culture, text, bars);
        return (text, bars);
    }

    private bool IsCycleVisible => !_disposed && IsCycleSummaryOpen && SelectedEvidenceTabIndex == 5;
    private RunCycleBreakdown.Cycle? VisibleLongestCycle => IsCycleVisible && Selected is { } run && Runs.Contains(run) &&
        ReferenceEquals(run.Record, _longestCycleRun) ? _longestCycle : null;
    public string LongestCycleSummary => VisibleLongestCycle is { } cycle
        ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Cycle.LongestCycle"), cycle.Unit, cycle.Number, cycle.Duration) : string.Empty;
    public string LongestCycleNotice => !IsCycleVisible ? string.Empty : _cycleEvidenceNotice is { } notice ? T(notice)
        : VisibleLongestCycle is null ? T("RunHistory.Cycle.NoLongestCycle") : string.Empty;
    public RelayCommand OpenLongestCycleCommand => _openLongestCycleCommand ??= new(_ => OpenLongestCycle(),
        _ => !IsBusy && VisibleLongestCycle is not null);

    private RunCycleBreakdown.ReceiveTrace? _receive;
    private RelayCommand? _openTransferCommand;
    private RunCycleBreakdown.ReceiveTrace? Receive => IsCycleVisible && Selected is { } entry &&
        Runs.Contains(entry) && ReferenceEquals(_longestCycleRun, entry.Record) ? _receive : null;

    public bool HasReceive => Receive is not null;
    public bool HasTransfer => Receive?.Sender is not null;
    public string ReceiveText => Receive is { } wait ? string.Format(CultureInfo.CurrentCulture,
        T("RunHistory.Cycle.Receive"), ScreenNames.Sequence(Selected!.AppliedRecipe, wait.Sequence), wait.Seconds,
        wait.Sender is not null && wait.Transfer is not null
            ? ScreenNames.Step(Selected.AppliedRecipe, wait.Sender, wait.Transfer) : T("RunHistory.Cycle.NoTransfer")) : string.Empty;
    private (string Sequence, string Step)? TransferTarget() =>
        CanNavigateFirstDifference && Receive is { Sender: { } sender, Transfer: { } transfer }
            ? MatchingStep(sender, transfer) : null;

    public RelayCommand OpenTransferCommand => _openTransferCommand ??= new(_ =>
    {
        if (TransferTarget() is { } target) (OpenProductExitStep ?? OpenStep)?.Invoke(target.Sequence, target.Step);
    }, _ => TransferTarget() is not null);

    private void RefreshLongestCycle()
    {
        if (!ReferenceEquals(_longestCycleRun, Selected?.Record))
        {
            _longestCycleRun = null;
            _receive = null;
            _longestCycle = null;
            _cycleEvidenceNotice = null;
        }
        if (IsCycleVisible && _longestCycleRun is null && Selected is { } run && Runs.Contains(run))
        {
            _longestCycleRun = run.Record;
            _longestCycle = RunCycleBreakdown.Longest(run.Record, run.AppliedRecipe);
            _receive = RunCycleBreakdown.LongestReceive(run.Record, run.AppliedRecipe);
        }
        OnPropertyChanged(nameof(HasReceive));
        OnPropertyChanged(nameof(HasTransfer));
        OnPropertyChanged(nameof(ReceiveText));
        _openTransferCommand?.RaiseCanExecuteChanged();
        _findException?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(LongestCycleSummary));
        OnPropertyChanged(nameof(LongestCycleNotice));
        _openLongestCycleCommand?.RaiseCanExecuteChanged();
        _openUnitTime?.RaiseCanExecuteChanged();
    }

    private void OpenLongestCycle()
    {
        if (IsBusy || VisibleLongestCycle is not { } cycle || Selected is not { } run) return;
        var matches = Steps.Where(row => row.Record.SequenceId == cycle.SequenceId && row.Record.StepId == cycle.LongestStepId &&
            row.Record.EndSeconds > cycle.StartSeconds && row.Record.EndSeconds <= cycle.EndSeconds).Take(2).ToArray();
        var step = matches is [var only] ? only : null;
        if (ArchivedScene.OpenCycleScene(run.Record, cycle, step?.Record))
        {
            if (!ReferenceEquals(Selected, run) || !ReferenceEquals(run.Record, _longestCycleRun)) return;
            SelectedTimingStep = step;
            _cycleEvidenceNotice = null;
            SelectedEvidenceTabIndex = 6;
        }
        else if (ReferenceEquals(Selected, run) && ReferenceEquals(run.Record, _longestCycleRun))
        {
            if (step is not null) SelectedTimingStep = step;
            _cycleEvidenceNotice = step is null ? "RunHistory.Cycle.NoLinkedEvidence" : "RunHistory.Cycle.RecordedStepOnly";
        }
        OnPropertyChanged(nameof(LongestCycleNotice));
    }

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

    private bool _productionOpen;
    public bool IsProductionOpen
    {
        get => _productionOpen;
        set { if (SetProperty(ref _productionOpen, value)) OnPropertyChanged(nameof(ProductionText)); }
    }

    public string ProductionText => IsProductionOpen && HasComparison
        ? RunProductionComparison.Describe(ComparedRun!, Selected!, Runs.ToArray()) : string.Empty;

    internal async Task SaveRunHtmlAsync(bool includeComparison = false)
    {
        if (_disposed || IsBusy || Selected is not { } selected) return;
        var record = selected.Record;
        var number = selected.Number;
        var baseline = includeComparison && HasComparison ? ComparedRun : null;
        if (includeComparison && baseline is null) return;
        IsBusy = true;
        try
        {
            if (ChooseRunHtmlPath?.Invoke() is not { } path || _disposed) return;
            if (Selected != selected || !ReferenceEquals(record, selected.Record) ||
                includeComparison && (!HasComparison || !ReferenceEquals(baseline, ComparedRun)))
            {
                StatusText = T("RunPairReport.SelectionChanged");
                return;
            }
            var comparison = baseline is null ? null : new RunHtmlReport.Comparison(
                RunProductionComparison.Describe(baseline, selected, Runs.ToArray()),
                RunHistoryEvidence.RepeatStatistics(selected, Runs),
                CompareRuns(baseline, selected).Text);
            await Task.Run(() => RunHtmlReport.Save(path, record, number, CancellationToken.None, comparison));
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
            _alarmReview = HasComparison && ComparedRun is { } previous && Selected is { } latest
                ? AlarmCorrectionReview.Describe(previous, latest, out _limitReviewed) : string.Empty;
            foreach (var name in new[] { nameof(ComparisonRuns), nameof(ComparedRun), nameof(HasComparison), nameof(ProductionText), nameof(ComparisonRows), nameof(ComparisonHint),
                nameof(ComparedCaptureThumbnails), nameof(ComparedCaptureThumbnail), nameof(ComparedImage), nameof(ComparedCaptureDescription), nameof(ComparedCaptureDescriptionTip), nameof(ComparedImageStatusText) }) OnPropertyChanged(name);
        }
        finally { _refreshingComparison = false; }
        TimingReview.SelectRuns(Selected, ComparedRun);
        RefreshComparisonCapturePairs();
        RefreshFirstDifference();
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
