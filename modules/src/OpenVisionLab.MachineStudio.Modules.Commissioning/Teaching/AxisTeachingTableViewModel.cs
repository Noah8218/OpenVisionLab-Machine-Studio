using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Teaching;

/// <summary>위치 티칭 표의 한 행. 이름·값은 문자열 그대로 두고, 검사는 표 전체(<see cref="AxisTeachingTableViewModel"/>)가 한다.</summary>
public sealed class AxisTeachingRow : ViewModelBase
{
    private readonly AxisTeachingTableViewModel _owner;
    private string _name;
    private string _valueText;
    private bool _isSelected;
    private bool _hasNameError;
    private bool _hasValueError;
    private string _rowError = string.Empty;
    internal bool FocusNameOnLoad { get; set; }

    internal AxisTeachingRow(AxisTeachingTableViewModel owner, string name, string valueText)
    {
        _owner = owner; _name = name; _valueText = valueText;
    }

    // 배치 잠금 중에는 표 쪽에서도 쓰기를 거부한다(칸의 읽기 전용 표시만 믿지 않는다). 거부하면 칸 글을 저장된 값으로 되돌린다.
    public string Name
    {
        get => _name;
        set
        {
            if (!_owner.IsEditable) { OnPropertyChanged(nameof(Name)); return; }
            if (SetProperty(ref _name, value ?? string.Empty)) { RefreshLabels(); _owner.OnRowEdited(); }
        }
    }
    public string ValueText
    {
        get => _valueText;
        set
        {
            if (!_owner.IsEditable) { OnPropertyChanged(nameof(ValueText)); return; }
            if (SetProperty(ref _valueText, value ?? string.Empty)) _owner.OnRowEdited();
        }
    }
    /// <summary>이름·값 칸의 읽기 전용 여부와 행 선택 단추의 사용 여부. 표의 편집 가능 여부를 그대로 따른다.</summary>
    public bool IsEditable => _owner.IsEditable;
    public bool IsReadOnly => !_owner.IsEditable;
    /// <summary>읽기 전용일 때만 이름·값 칸에 보이는 도움말. 편집 가능하면 null이라 아무것도 뜨지 않는다.</summary>
    public string? LockedHint => _owner.IsEditable ? null : OpenVisionLanguageService.T("Teaching.LockedHint");
    internal void RefreshEditable() { OnPropertyChanged(nameof(IsEditable)); OnPropertyChanged(nameof(IsReadOnly)); OnPropertyChanged(nameof(LockedHint)); }
    /// <summary>표에 보이는 1부터 시작하는 순번. 검색으로 걸러도 원래 순번을 보인다.</summary>
    public int Number => _owner.Rows.IndexOf(this) + 1;
    public string NumberText => Number.ToString(CultureInfo.CurrentCulture);
    public bool ShowMoveActions => !_owner.IsRenaming(this);
    public string UsageText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.MoveCount"), _owner.Moves(_name).Count());
    public string MoveAction => OpenVisionLanguageService.T(_owner.Moves(_name).Any() ? "Teaching.MoveOpen" : "Teaching.MoveAdd");
    public ICommand ConnectMoveCommand => _owner.ConnectMoveCommand;
    public bool ShowMoveReview => _owner.MoveRow == this;
    public ICommand? ApplyReviewedMoveCommand => ShowMoveReview ? _owner.ApplyMoveCommand : null;
    public string SelectLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 선택"), Number);
    public string NameLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 이름"), Number);
    public string ValueLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.PositionValue"), Number, _owner.Unit);
    public string MenuLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 작업"), Number);
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !_owner.IsEditable) { OnPropertyChanged(nameof(IsSelected)); return; }
            if (SetProperty(ref _isSelected, value) && value) _owner.Select(this);
        }
    }
    public bool HasNameError { get => _hasNameError; internal set => SetProperty(ref _hasNameError, value); }
    public string RowError { get => _rowError; internal set => SetProperty(ref _rowError, value); }
    public bool HasValueError { get => _hasValueError; internal set => SetProperty(ref _hasValueError, value); }
    // 행 메뉴(⋯)는 팝업이라 표의 DataContext를 찾아 올라가기 어렵다. 행이 표의 명령을 그대로 내보인다.
    public ICommand RecordCommand => _owner.RecordCommand;
    public ICommand DuplicateCommand => _owner.DuplicateCommand;
    public ICommand RemoveCommand => _owner.RemoveCommand;
    internal void SetSelectedSilently(bool value) => SetProperty(ref _isSelected, value, nameof(IsSelected));
    internal void RefreshLabels()
    {
        OnPropertyChanged(nameof(Number)); OnPropertyChanged(nameof(NumberText)); OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(NameLabel)); OnPropertyChanged(nameof(ValueLabel)); OnPropertyChanged(nameof(MenuLabel)); OnPropertyChanged(nameof(UsageText));
        OnPropertyChanged(nameof(ShowMoveActions));
        OnPropertyChanged(nameof(MoveAction)); OnPropertyChanged(nameof(ShowMoveReview));
        OnPropertyChanged(nameof(ApplyReviewedMoveCommand));
    }
}

/// <summary>
/// 축 설정 탭의 위치 티칭 표(시안 teachingInspector). 저장 모델은 바꾸지 않는다: 표는 기존 "teach" 설정 칸의 값("이름=값; …")을
/// 행으로 펼쳐 보여 주고, 행을 고치면 같은 칸의 값을 다시 쓴다. 그래서 미적용 표시·되돌리기·설정 적용·실행 취소는 기존 설정 초안 경로를 그대로 탄다.
/// 왼쪽 장비 트리의 상세 설정 텍스트 칸도 같은 칸 인스턴스를 쓰므로, 그쪽에서 고친 글은 <see cref="OnFieldChanged"/>로 다시 행이 된다.
/// 검색어·연속 입력·쪽 번호·범위 보기 여부는 화면 상태이며 저장하지 않는다.
/// 셸 장치 편집기가 축 스테이지를 고를 때마다 <see cref="IStudioAxisTeachingContribution"/>로 하나 만든다(1-c3에서 셸 ViewModel/Layout에서 옮김).
/// </summary>
public sealed class AxisTeachingTableViewModel : ViewModelBase, IStudioAxisTeachingEditor
{
    /// <summary>한 쪽에 보이는 행 수. 시안은 창 높이에 따라 2~6행이며, 이 패널은 세로 스크롤이 있으므로 가장 큰 6행으로 고정한다.</summary>
    internal const int PageSize = 6;
    private readonly MachineProjectDocument _project;
    private readonly VirtualAxisDefinition _axis;
    private readonly Func<bool> _canEdit;
    private readonly EventHandler _requery;
    private bool _lastEditable;
    private readonly IStudioHost? _host;
    private IStudioTextDraft? _field;
    private bool _syncing;
    private string _searchText = string.Empty;
    private bool _isContinuousEntry;
    private bool _isRangeMode;
    private int _pageIndex;
    private int _allPageIndex;
    private string _errorText = string.Empty;
    private AxisTeachingRow? _invalidRow;
    private string _noticeText = string.Empty;
    private AxisTeachingRow? _selected;
    private AxisTeachingRow? _reviewRow;
    private TeachingStepTarget? _review;
    private Func<bool>? _isCurrentStep;
    private bool _includeStep;
    private readonly Dictionary<AxisTeachingRow, (string Name, double Value)> _originalRows = [];
    private readonly Dictionary<string, double> _originalPositions = new(StringComparer.Ordinal);
    private IReadOnlyList<TeachingPositionChange> _changes = [];
    private IReadOnlyList<TeachingStepTarget> _singleChangeTargets = [];
    private bool _batchRequested;
    private IReadOnlyList<AxisTeachingRow> _pageRows = [];

    /// <param name="host">현재 위치와 축 목표 칸을 읽을 셸. 시험에서는 null이며, 이때 현재 위치는 <see cref="CurrentPosition"/>을 쓴다.</param>
    internal AxisTeachingTableViewModel(IStudioHost? host, StudioAxisTeachingTarget target)
    {
        _host = host; _project = target.Project; _axis = target.Axis; ComponentId = target.ComponentId; _canEdit = target.CanEdit;
        // 호스트가 잠금 변화를 알려 주지 않으므로 명령과 같은 시점(CommandManager 재조회)에 편집 가능 여부를 다시 읽는다. WPF는 이 처리기를 약한 참조로 잡는다.
        _lastEditable = _canEdit();
        _requery = (_, _) => RefreshEditableState();
        CommandManager.RequerySuggested += _requery;
        if (host is not null)
            CurrentPosition = () => host.RunState.CurrentAxis is { State: AxisState.Idle or AxisState.Stopped, Velocity: 0, DriveAlarmActive: false } current
                && current.Id == _axis.Id && ReferenceEquals(host.Selection.Axis, _axis) ? current.Position : null;
        AddCommand = new RelayCommand(_ => AddRowAndFocus(), _ => _canEdit() && !_isRangeMode);
        ToggleRangeModeCommand = new RelayCommand(_ => IsRangeMode = !IsRangeMode);
        ResetViewCommand = new RelayCommand(_ => ResetView());
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);
        PreviousPageCommand = new RelayCommand(_ => MovePage(-1), _ => _pageIndex > 0);
        NextPageCommand = new RelayCommand(_ => MovePage(1), _ => _pageIndex < PageCount - 1);
        DuplicateCommand = new RelayCommand(row => Duplicate(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
        RemoveCommand = new RelayCommand(row => Remove(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
        RecordCommand = new RelayCommand(row => Record(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
        ReviewBatchCommand = new RelayCommand(_ => { _batchRequested = true; RefreshBatch(); }, _ => CanReviewBatch);
        ConnectMoveCommand = new RelayCommand(row => ReviewMove(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
        ApplyMoveCommand = new RelayCommand(_ => ApplyMove(), _ => _canEdit() && _move is not null);
        CancelMoveCommand = new RelayCommand(_ => ClearMoveReview());
    }

    public ObservableCollection<AxisTeachingRow> Rows { get; } = [];
    public IReadOnlyList<AxisTeachingRow> PageRows => _pageRows;
    public string AxisId => _axis.Id;
    /// <summary>티칭 대상 스테이지 부품 ID. 화면 글에는 쓰지 않는다(셸 머리 줄 도움말에만 있다).</summary>
    public string ComponentId { get; }

    // 각 표시 영역이 표를 연결할 때 한 번씩 읽는다. 같은 표를 보여 주는 영역끼리 WPF 자식을 공유하지 않는다.
    public FrameworkElement ToolbarView => CommissioningModule.CreateTeachingToolbar(this);
    public FrameworkElement BodyView => CommissioningModule.CreateTeachingBody(this);
    public IStudioAxisTargetPreview? TargetPreview => _host is null ? null : CommissioningModule.AxisViewModelFor(_host);
    public string Unit => _axis.ResolveUnit();
    /// <summary>"기록"(현재값 기록)이 읽는 시뮬레이션 축의 현재 위치. 화면이 연결하며, 축 상태가 없으면 null이다.</summary>
    public Func<double?>? CurrentPosition { get; set; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            var next = (value ?? string.Empty).Length > 80 ? value![..80] : value ?? string.Empty;
            var was = _searchText.Length > 0;
            if (!was && next.Length > 0) _allPageIndex = _pageIndex;
            if (!SetProperty(ref _searchText, next)) return;
            _pageIndex = next.Length == 0 && was ? _allPageIndex : 0;
            OnPropertyChanged(nameof(HasSearchText));
            RefreshPage();
        }
    }
    public bool HasSearchText => _searchText.Length > 0;
    /// <summary>연속 입력: 마지막 행의 위치 칸에서 Enter를 누르면 새 행을 만들어 이름 칸으로 간다(화면이 처리).</summary>
    public bool IsContinuousEntry { get => _isContinuousEntry; set => SetProperty(ref _isContinuousEntry, value); }
    /// <summary>true면 위치 표 대신 범위·속도(소프트 리밋·원점·속도) 칸을 보인다.</summary>
    public bool IsRangeMode
    {
        get => _isRangeMode;
        set { if (SetProperty(ref _isRangeMode, value)) { OnPropertyChanged(nameof(IsTableMode)); OnPropertyChanged(nameof(RangeToggleText)); AddCommand.RaiseCanExecuteChanged(); } }
    }
    public bool IsTableMode => !_isRangeMode;
    public string RangeToggleText => OpenVisionLanguageService.Tr(_isRangeMode ? "위치 표로" : "범위·속도");
    public int PageCount => Math.Max(1, (FilteredRows().Count + PageSize - 1) / PageSize);
    public string PagerText
    {
        get
        {
            var filtered = FilteredRows();
            var head = HasSearchText
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("검색 {0} / 전체 {1}"), filtered.Count, Rows.Count)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("위치 {0}개"), Rows.Count);
            var text = head + " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("{0} / {1}쪽"), _pageIndex + 1, PageCount);
            if (_selected is not null)
                text += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("선택 {0}"), _selected.Number)
                    + (HasSearchText && !filtered.Contains(_selected) ? " " + OpenVisionLanguageService.Tr("(검색 밖)") : string.Empty);
            return text;
        }
    }
    public string EmptyText => Rows.Count > 0
        ? OpenVisionLanguageService.Tr("일치하는 위치가 없습니다.")
        : OpenVisionLanguageService.Tr("등록된 위치가 없습니다.");
    public bool HasNoPageRows => _pageRows.Count == 0;
    public string ErrorText { get => _errorText; private set => SetError(value, null); }
    public bool ShowTableError => HasError && (_invalidRow is null || !_pageRows.Contains(_invalidRow));

    private void SetError(string message, AxisTeachingRow? row)
    {
        if (_invalidRow is not null && _invalidRow != row) _invalidRow.RowError = string.Empty;
        _invalidRow = row;
        if (row is not null) row.RowError = message;
        if (SetProperty(ref _errorText, message, nameof(ErrorText))) OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowTableError));
    }
    public bool HasError => _errorText.Length > 0;
    /// <summary>기록 같은 동작의 결과 안내. 다음 편집에서 지운다.</summary>
    public string NoticeText { get => _noticeText; private set { if (SetProperty(ref _noticeText, value)) OnPropertyChanged(nameof(HasNotice)); } }
    public bool HasNotice => _noticeText.Length > 0;
    public AxisTeachingRow? SelectedRow => _selected;
    public bool HasStepReview => _review is not null && !IsBatchReview && Links.Count == 0;
    public RelayCommand ReviewBatchCommand { get; }
    public AxisTeachingBatchReview? Batch { get; private set; }
    public AxisTeachingCaptureImpact CaptureImpact { get; } = new();
    public TeachingCaptureOffsetChange? PendingCaptureOffset => CaptureImpact.SelectedOffset;
    private StudioTeachingMovePreview? _movePreview;
    public StudioTeachingMovePreview? MovePreview
    {
        get => _movePreview;
        private set => SetProperty(ref _movePreview, value);
    }
    public bool IsBatchReview => _batchRequested;
    public IReadOnlyList<TeachingLinkChoice> Links { get; private set; } = [];
    public IReadOnlyList<(TeachingStepTarget Target, string? NewName)> PendingLinks =>
        Links.Select(link => (link.Target, link.Relink ? link.NewName : null)).ToArray();
    public bool CanApplySelection => Links.All(link => link.Relink || link.Unlink) &&
        (!IsBatchReview || Batch?.Positions.Any(position => position.Included) == true);
    public bool CanReviewBatch => !IsBatchReview && _canEdit() && _singleChangeTargets.Any(target => !ReferenceEquals(target.Step, _review?.Step));
    public bool HasRetainedStepSummary => CanReviewBatch && _review?.PositionName != _changes[0].Name;
    public string RetainedStepSummary
    {
        get
        {
            if (!HasRetainedStepSummary) return string.Empty;
            if (_singleChangeTargets is [var target])
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.SingleStepRetained"),
                    target.Number, target.OriginalGoal, Unit);
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.MultipleStepsRetained"), _singleChangeTargets.Count);
        }
    }
    public TeachingStepTarget? PendingStepTarget => IncludeStep ? _review : null;
    public bool IncludeStep
    {
        get => _includeStep;
        set
        {
            if (value && !CanIncludeStep) return;
            if (!SetProperty(ref _includeStep, value)) return;
            OnPropertyChanged(nameof(PendingStepTarget));
            OnPropertyChanged(nameof(StepReviewText));
            RefreshCaptureImpact();
        }
    }

    public string IncludeStepLabel => _review is null ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.IncludeStep"), _review.Number);
    public bool CanIncludeStep => !IsBatchReview && _canEdit() && TryReviewValue(out var value) && value != _review!.OriginalGoal;
    public string StepReviewText
    {
        get
        {
            if (_review is not { } review) return string.Empty;
            if (!TryReviewValue(out var value)) return OpenVisionLanguageService.T("Teaching.ReviewChanged");
            string key = IncludeStep ? "Teaching.StepComparison" : "Teaching.StepComparisonRetained";
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key),
                review.PositionName, review.OriginalPosition, value, Unit, review.Number, review.OriginalGoal, value);
        }
    }

    public void ReviewStep(SequenceDefinition sequence, string stepId, Func<bool> isCurrent)
    {
        _review = TeachingStepTarget.FromStep(sequence, stepId, _axis);
        _isCurrentStep = isCurrent;
        _reviewRow = _review is null ? null : Rows.FirstOrDefault(row => row.Name == _review.PositionName);
        if (_reviewRow is not null) Reveal(_reviewRow);
        RefreshStepReview();
        RefreshBatchOffer();
    }

    private bool TryReviewValue(out double value)
    {
        value = default;
        return _review is { } review && _reviewRow is { } row && Rows.Contains(row)
            && row.Name.Trim() == review.PositionName && Rows.Count(r => r.Name.Trim() == review.PositionName) == 1
            && TryParse(row.ValueText.Trim(), out value) && value >= (_axis.SoftLimitMin ?? 0) && value <= (_axis.SoftLimitMax ?? 300)
            && _isCurrentStep?.Invoke() == true && review.IsCurrent(_project, _axis);
    }

    private void RefreshStepReview()
    {
        IncludeStep = false;
        OnPropertyChanged(nameof(HasStepReview));
        OnPropertyChanged(nameof(StepReviewText));
        OnPropertyChanged(nameof(IncludeStepLabel));
        OnPropertyChanged(nameof(CanIncludeStep));
    }
    /// <summary>목표 칸 아래 안내의 첫 줄. 적용된 소프트 리밋 범위를 보인다.</summary>
    public string TargetRangeText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("목표 위치 · {0}~{1} {2}"), Format(_axis.SoftLimitMin ?? 0), Format(_axis.SoftLimitMax ?? 300), Unit);

    public RelayCommand AddCommand { get; }
    public ICommand ToggleRangeModeCommand { get; }
    public ICommand ResetViewCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand RecordCommand { get; }

    /// <summary>설정 칸이 새로 만들어질 때(되돌리기·적용 뒤) 그 칸에 다시 연결하고 행을 칸 값으로 다시 만든다. 화면 상태(검색·쪽·범위 보기)는 유지한다.</summary>
    public void Attach(IStudioTextDraft field)
    {
        if (_field is not null) _field.PropertyChanged -= OnFieldPropertyChanged;
        _field = field;
        _field.PropertyChanged += OnFieldPropertyChanged;
        LoadRows(field.Value);
        _originalRows.Clear();
        _originalPositions.Clear();
        foreach (var row in Rows)
        {
            if (!TryParse(row.ValueText, out double value)) continue;
            _originalRows.Add(row, (row.Name, value));
            _originalPositions.TryAdd(row.Name, value);
        }
        _batchRequested = false;
        RefreshBatch();
        OnPropertyChanged(nameof(TargetRangeText));
    }

    public void Detach()
    {
        CommandManager.RequerySuggested -= _requery;
        MovePreview = null;
        CaptureImpact.Clear();
        ClearMoveReview();
        if (_field is not null) _field.PropertyChanged -= OnFieldPropertyChanged;
        _field = null;
    }

    private void OnFieldPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IStudioTextDraft.Value) && !_syncing) OnFieldChanged();
    }

    /// <summary>표 밖(왼쪽 상세 설정 텍스트 칸)에서 칸 값이 바뀌었을 때 행을 다시 만든다.</summary>
    private void OnFieldChanged()
    {
        if (_field is null) return;
        LoadRows(_field.Value);
        // The text editor replaces every row object. Only reattach a unique saved name.
        _originalRows.Clear();
        foreach (var row in Rows)
            if (_originalPositions.TryGetValue(row.Name, out double value)) _originalRows[row] = (row.Name, value);
        RefreshBatch();
    }

    private IEnumerable<(SequenceDefinition Sequence, SequenceStepDefinition Step, string? NewName)> ChangedLinks()
    {
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in _originalPositions.Keys) names[name] = null;
        foreach (var row in Rows)
            if (_originalRows.TryGetValue(row, out var original)) names[original.Name] = row.Name.Trim();

        foreach (var sequence in _project.Sequences)
        foreach (var step in sequence.Steps)
            if (step.Action == SequenceStepAction.MoveAxis && step.TargetId == _axis.Id &&
                step.TeachingPositionName is { } name && names.TryGetValue(name, out var next) && name != next)
                yield return (sequence, step, next);
    }

    private void RefreshBatch()
    {
        var changes = new List<TeachingPositionChange>();
        bool validNumbers = true;
        bool sameRows = Rows.Count == _originalRows.Count && Rows.Count == _originalPositions.Count;
        foreach (var row in Rows)
        {
            if (!_originalRows.TryGetValue(row, out var original))
            {
                sameRows = false;
                continue;
            }
            if (!TryParse(row.ValueText, out var value))
            {
                validNumbers = false;
                continue;
            }
            string name = row.Name.Trim();
            if (value != original.Value || name != original.Name)
                changes.Add(new(original.Name, original.Value, value) { NewName = name });
        }
        if (_host is not null)
        {
            int changedValues = changes.Count(change => change.Before != change.After);
            bool renamed = changes.Any(change => change.Name != change.NewName);
            if (changedValues > 1 || changedValues > 0 && (!sameRows || renamed)) _batchRequested = true;
            if (changedValues == 0 && sameRows && validNumbers) _batchRequested = false;
        }

        var links = new List<TeachingLinkChoice>();
        if (!IsBatchReview)
            foreach (var (sequence, step, next) in ChangedLinks())
            {
                if (TeachingStepTarget.FromStep(sequence, step.Id, _axis) is not { } target) continue;
                var label = $"{ScreenNames.Sequence(_project, sequence.Id)} · {ScreenNames.Step(sequence, step.Id)}";
                links.Add(new(target, next, label, Unit, () => OnPropertyChanged(nameof(CanApplySelection))));
            }
        Links = links;
        OnPropertyChanged(nameof(Links));
        if (_host is null)
        {
            OnPropertyChanged(nameof(HasStepReview));
            OnPropertyChanged(nameof(CanApplySelection));
            return;
        }

        bool validDraft = sameRows && ValidateRows(_axis.SoftLimitMin ?? 0, _axis.SoftLimitMax ?? 300, out _, out _, markRows: false);
        _changes = validDraft ? changes : [];
        _singleChangeTargets = !IsBatchReview && _changes.Count == 1
            && _changes[0].Name == _changes[0].NewName
            ? AxisTeachingBatchReview.FindChangedTargets(_project, _axis, _changes).Select(item => item.Target).ToArray()
            : [];
        if (Batch is not null) Batch.PropertyChanged -= OnSelectionChanged;
        Batch = IsBatchReview && _changes.Count > 0 ? new AxisTeachingBatchReview(_project, _axis, _changes) : null;
        if ((!validNumbers || IsBatchReview && !validDraft) && sameRows)
            ValidateRows(_axis.SoftLimitMin ?? 0, _axis.SoftLimitMax ?? 300, out _, out _);
        else if (IsBatchReview && Batch is null) ErrorText = OpenVisionLanguageService.T("Teaching.BatchExistingPositionsOnly");
        else if (ErrorText == OpenVisionLanguageService.T("Teaching.BatchExistingPositionsOnly")) ErrorText = string.Empty;
        if (Batch is not null) Batch.PropertyChanged += OnSelectionChanged;
        if (IsBatchReview) IncludeStep = false;
        OnPropertyChanged(nameof(Batch));
        OnPropertyChanged(nameof(CanApplySelection));
        OnPropertyChanged(nameof(IsBatchReview));
        OnPropertyChanged(nameof(HasStepReview));
        OnPropertyChanged(nameof(CanIncludeStep));
        RefreshBatchOffer();
        RefreshCaptureImpact();
    }

    private void RefreshBatchOffer()
    {
        OnPropertyChanged(nameof(CanReviewBatch));
        OnPropertyChanged(nameof(HasRetainedStepSummary));
        OnPropertyChanged(nameof(RetainedStepSummary));
        ReviewBatchCommand.RaiseCanExecuteChanged();
    }

    private void OnSelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(AxisTeachingBatchReview.Summary)) return;
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(CanApplySelection));
        RefreshCaptureImpact();
    }

    private void RefreshCaptureImpact()
    {
        IReadOnlyList<(TeachingStepTarget Target, double Value)> moves = [];
        if (_canEdit())
        {
            if (IsBatchReview && Batch is { } batch)
                moves = batch.Positions.Where(position => position.Included)
                    .SelectMany(position => position.Steps.Where(step => step.Included)
                        .Where(step => step.Target.OriginalGoal != position.Change.After)
                        .Select(step => (step.Target, position.Change.After))).ToArray();
            else if (IncludeStep && _review is { } target && TryReviewValue(out var value))
                moves = [(target, value)];
        }
        var distinct = moves.Select(move => (Before: move.Target.OriginalGoal, After: move.Value)).Distinct().Take(2).ToArray();
        MovePreview = distinct is [var pair] && pair.Before != pair.After
            ? new StudioTeachingMovePreview(_axis.Id, pair.Before, pair.After) : null;
        _ = CaptureImpact.RefreshAsync(_project, moves, MachineModules.Current.Get<ICaptureFitCheck>());
    }

    public bool TryApplyBatch()
    {
        if (!IsBatchReview || _field is null || !_canEdit() || _host is null) return false;
        if (!ValidateRows(_axis.SoftLimitMin ?? 0, _axis.SoftLimitMax ?? 300, out var values, out _)) return false;
        if (Batch is not { } review || !review.MatchesAxis(_axis) || _changes.Any(change => !values.TryGetValue(change.NewName, out var value) || value != change.After))
        {
            ErrorText = OpenVisionLanguageService.T("Teaching.BatchExistingPositionsOnly");
            return false;
        }
        var selected = review.GetSelection(_axis, _originalPositions) with { CaptureOffset = PendingCaptureOffset };
        if (selected.Positions.Count == 0)
        {
            ErrorText = OpenVisionLanguageService.T("Teaching.BatchEmpty");
            return false;
        }
        var renames = selected.Positions.ToDictionary(change => change.Name, change => change.NewName, StringComparer.Ordinal);
        var uniqueNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in _originalPositions.Keys)
        {
            var finalName = renames.GetValueOrDefault(name, name);
            if (uniqueNames.Add(finalName)) continue;
            ErrorText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("위치 이름 \"{0}\"이 중복됩니다."), finalName);
            return false;
        }
        if (!_host.Editing.TryApplyTeachingBatch(selected))
        {
            ErrorText = OpenVisionLanguageService.T("Teaching.BatchConflict");
            return false;
        }
        return true;
    }

    private void LoadRows(string text)
    {
        _review = null;
        _reviewRow = null;
        _isCurrentStep = null;
        RefreshStepReview();
        var selectedName = _selected?.Name;
        Rows.Clear();
        foreach (var entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = entry.Split('=', 2, StringSplitOptions.TrimEntries);
            Rows.Add(new AxisTeachingRow(this, pair[0], pair.Length == 2 ? pair[1] : string.Empty));
        }
        _selected = selectedName is null ? null : Rows.FirstOrDefault(row => row.Name == selectedName);
        _selected?.SetSelectedSilently(true);
        ErrorText = string.Empty;
        RefreshPage();
    }

    internal void OnRowEdited()
    {
        NoticeText = string.Empty;
        if (HasError) ValidateRows(_axis.SoftLimitMin ?? 0, _axis.SoftLimitMax ?? 300, out _, out _, markRows: true);
        WriteField();
    }

    // 칸 값의 형식은 기존 텍스트 칸과 같다("이름=값; 이름=값"). 변경 없음 판정이 칸 기준값과 글자 비교이므로 같은 형식을 유지한다.
    private void WriteField()
    {
        ClearMoveReview();
        if (_field is null) return;
        if (_review is not null) RefreshStepReview();
        RefreshBatch();
        _syncing = true;
        try { _field.Value = string.Join("; ", Rows.Select(row => row.Name.Trim() + "=" + row.ValueText.Trim())); }
        finally { _syncing = false; }
    }

    /// <summary>
    /// 표 전체를 시안 parseTeachingRows 순서로 검사한다. 첫 오류 행만 표시하고, 오류가 있으면 false다.
    /// 행 순서가 저장 순서이고 같은 이름은 허용하지 않는다(이전 텍스트 칸은 뒤 값이 앞 값을 덮어썼다).
    /// </summary>
    public bool Validate(double min, double max, out IReadOnlyDictionary<string, double> positions, out string error)
    {
        var valid = ValidateRows(min, max, out var teaching, out error);
        positions = teaching;
        if (IsBatchReview) return valid;
        if (valid && Links.Any(link => !link.Relink && !link.Unlink))
        {
            ErrorText = error = OpenVisionLanguageService.T("Teaching.LinkRequired");
            return false;
        }
        // Recheck the entire set, including moves added after the user made a choice.
        if (valid && (!ChangedLinks().Select(link => (link.Step, link.NewName))
                .SequenceEqual(Links.Select(link => (link.Target.Step, link.NewName))) ||
            Links.Any(link => !link.Target.IsCurrent(_project, _axis) ||
                link.Relink && (link.NewName is null || !teaching.ContainsKey(link.NewName))) ||
            IncludeStep && !TryReviewValue(out _)))
        {
            ErrorText = error = OpenVisionLanguageService.T("Teaching.ReviewChanged");
            return false;
        }
        return valid;
    }

    internal bool ValidateRows(double min, double max, out Dictionary<string, double> teaching, out string error, bool markRows = true)
    {
        teaching = new Dictionary<string, double>(StringComparer.Ordinal);
        error = string.Empty;
        AxisTeachingRow? bad = null; var badField = string.Empty;
        foreach (var row in Rows)
        {
            var name = row.Name.Trim(); var text = row.ValueText.Trim();
            if (name.Length is 0 or > 60) { error = OpenVisionLanguageService.Tr("위치 이름은 1~60자로 입력하세요."); bad = row; badField = "name"; break; }
            if (name.Contains(';') || name.Contains('=')) { error = OpenVisionLanguageService.Tr("위치 이름에는 ; 와 = 를 쓸 수 없습니다. 다른 글자로 바꾸세요."); bad = row; badField = "name"; break; }
            if (teaching.ContainsKey(name)) { error = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("위치 이름 \"{0}\"이 중복됩니다."), name); bad = row; badField = "name"; break; }
            if (text.Length == 0 || !TryParse(text, out var value)) { error = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("\"{0}\" 위치에 숫자를 입력하세요."), name); bad = row; badField = "value"; break; }
            if (value < min || value > max) { error = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("\"{0}\" 위치는 {1}~{2} {3} 범위로 입력하세요."), name, Format(min), Format(max), Unit); bad = row; badField = "value"; break; }
            teaching[name] = value;
        }
        if (markRows)
        {
            foreach (var row in Rows) { row.HasNameError = ReferenceEquals(row, bad) && badField == "name"; row.HasValueError = ReferenceEquals(row, bad) && badField == "value"; }
            SetError(error, bad);
            if (bad is not null) Reveal(bad);
        }
        return bad is null;
    }

    private TeachingMoveConnection? _move;
    private bool _waitForMove;
    public bool WaitForMove { get => _waitForMove; set => SetProperty(ref _waitForMove, value); }
    public AxisTeachingRow? MoveRow { get; private set; }
    public RelayCommand ConnectMoveCommand { get; }
    public RelayCommand ApplyMoveCommand { get; }
    public RelayCommand CancelMoveCommand { get; }
    public string MoveReviewText { get; private set; } = string.Empty;

    internal bool IsRenaming(AxisTeachingRow row) =>
        _originalRows.TryGetValue(row, out var old) && old.Name != row.Name.Trim();

    internal IEnumerable<(string SequenceId, string StepId)> Moves(string name)
    {
        var key = name.Trim();
        if (key.Length == 0) yield break;
        foreach (var sequence in _project.Sequences)
            foreach (var step in sequence.Steps)
                if (step.Action == SequenceStepAction.MoveAxis && step.TargetId == _axis.Id && step.TeachingPositionName == key)
                    yield return (sequence.Id, step.Id);
    }

    private void ReviewMove(AxisTeachingRow? row)
    {
        ClearMoveReview();
        if (row is null || !Rows.Contains(row) || _field is null || !_canEdit() || _host is null) return;
        var name = row.Name.Trim();
        if (_axis.TeachingPositions?.TryGetValue(name, out double registered) != true
            || !TryParse(row.ValueText, out var entered) || entered != registered || IsBatchReview || HasStepReview)
        {
            NoticeText = OpenVisionLanguageService.T("Teaching.MoveSave");
            return;
        }
        var links = Moves(name).ToArray();
        if (links.Length > 0)
        {
            if (links.Length > 1) NoticeText = OpenVisionLanguageService.T("Teaching.MoveMultiple");
            else if (!_host.Editing.TryOpenTeachingMove(ComponentId, links[0].SequenceId, links[0].StepId))
                NoticeText = OpenVisionLanguageService.T("Teaching.MoveChanged");
            return;
        }
        string Text(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);
        var unit = _project.Stations.SelectMany(station => station.Units).FirstOrDefault();
        var layout = _project.Layouts.FirstOrDefault(item => item.Id == _project.Simulation.ActiveLayoutId) ?? _project.Layouts.FirstOrDefault();
        var axisName = layout?.Components.FirstOrDefault(item => item.Id == ComponentId)?.Name ?? _axis.Name;
        _move = TeachingMoveConnection.Review(_project, ComponentId, name, Text("Teaching.MoveTitle", axisName),
            Text("Sequence.UnitSequenceName", unit?.Name ?? string.Empty), (role, target) => Text("SequenceGeneration.Step." + role, target));
        if (_move is null)
        {
            NoticeText = OpenVisionLanguageService.T("Teaching.MoveUnavailable");
            return;
        }
        NoticeText = string.Empty;
        WaitForMove = true;
        MoveRow = row;
        MoveReviewText = _move.PreviousPosition is { } previous
            ? Text("Teaching.MoveAfter", axisName, name, registered, Unit, previous)
            : Text("Teaching.MoveReview", axisName, name, registered, Unit);
        if (_move.ReplacesHome) MoveReviewText += Environment.NewLine + Text("Teaching.MoveReplace", _axis.HomePosition, Unit);
        if (_move.CreatesSequence) MoveReviewText += Environment.NewLine + OpenVisionLanguageService.T("Teaching.MoveFirst");
        OnPropertyChanged(nameof(MoveReviewText));
        row.RefreshLabels();
        ApplyMoveCommand.RaiseCanExecuteChanged();
    }

    private void ApplyMove()
    {
        if (_move is not { } move || !_canEdit() || _field is null || _host is null) return;
        bool applied = _host.Editing.TryConnectTeachingMove(move, WaitForMove);
        ClearMoveReview();
        if (!applied) NoticeText = OpenVisionLanguageService.T("Teaching.MoveChanged");
    }

    private void ClearMoveReview()
    {
        if (MoveRow is not { } row) return;
        _move = null;
        MoveRow = null;
        row.RefreshLabels();
        ApplyMoveCommand.RaiseCanExecuteChanged();
    }

    /// <summary>행 선택 단추를 누르면 그 행의 값을 축 목표 칸(같은 셸의 축 시운전 화면 모델)에 넣는다. 축은 움직이지 않는다.</summary>
    internal void UseAsAxisTarget(AxisTeachingRow row)
    {
        var value = row.ValueText.Trim();
        if (_host is null || value.Length == 0 || !_canEdit()) return;
        CommissioningModule.AxisViewModelFor(_host).AxisTargetPositionText = value;
    }

    public bool TrySelectPosition(string name)
    {
        if (Rows.FirstOrDefault(r => r.Name == name) is not { } row) return false;
        IsRangeMode = false;
        SearchText = name;
        Select(row);
        return true;
    }

    internal void Select(AxisTeachingRow row)
    {
        if (ReferenceEquals(_selected, row)) return;
        _selected?.SetSelectedSilently(false);
        _selected = row;
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(PagerText));
    }

    /// <summary>읽을 수 있는 현재 위치만 제안한다. 위치를 모르면 사용자가 직접 입력한다.</summary>
    private void AddRowAndFocus()
    {
        if (AddRow() is { } row) row.FocusNameOnLoad = true;
    }

    internal AxisTeachingRow? AddRow()
    {
        if (!_canEdit()) return null;
        var row = new AxisTeachingRow(this, string.Empty,
            CurrentPosition?.Invoke() is double value && double.IsFinite(value) ? Format(value) : string.Empty);
        Rows.Add(row);
        Reveal(row);
        WriteField();
        return row;
    }

    private void Duplicate(AxisTeachingRow? row)
    {
        if (row is null || !_canEdit()) return;
        // 시안처럼 복제 전에 표 전체를 검사한다. 이름이 비거나 겹친 상태에서 "복사" 이름을 만들지 않는다.
        if (!ValidateRows(_axis.SoftLimitMin ?? 0, _axis.SoftLimitMax ?? 300, out _, out _)) return;
        var index = Rows.IndexOf(row);
        var copy = new AxisTeachingRow(this, CopyName(row.Name), row.ValueText);
        Rows.Insert(index + 1, copy);
        foreach (var item in Rows) item.RefreshLabels();
        copy.IsSelected = true;
        Reveal(copy);
        WriteField();
    }

    private void Remove(AxisTeachingRow? row)
    {
        if (row is null || !_canEdit()) return;
        if (ReferenceEquals(_selected, row)) { _selected = null; OnPropertyChanged(nameof(SelectedRow)); }
        Rows.Remove(row);
        foreach (var item in Rows) item.RefreshLabels();
        ErrorText = string.Empty;
        RefreshPage();
        WriteField();
    }

    private void Record(AxisTeachingRow? row)
    {
        if (row is null || !_canEdit() || !Rows.Contains(row)) return;
        if (CurrentPosition?.Invoke() is not { } position || !StagePosition(row, position))
        {
            NoticeText = OpenVisionLanguageService.T("Teaching.RecordUnavailable");
        }
    }

    public bool TryStageRecordedPosition(string name, double position)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var matches = Rows.Where(row => row.Name.Trim() == name).Take(2).ToArray();
        if (matches.Length != 1 || _axis.TeachingPositions?.ContainsKey(name) != true) return false;
        return StagePosition(matches[0], position);
    }

    private bool InRange(double position) => double.IsFinite(position)
        && position >= (_axis.SoftLimitMin ?? 0) && position <= (_axis.SoftLimitMax ?? 300);

    private bool StagePosition(AxisTeachingRow row, double position)
    {
        double rounded = Math.Round(position, 2);
        if (_field is null || !_canEdit() || !InRange(position) || !InRange(rounded)) return false;
        IsRangeMode = false;
        row.IsSelected = true;
        Reveal(row);
        row.ValueText = Format(rounded);
        NoticeText = OpenVisionLanguageService.T("Teaching.RecordDraft");
        return true;
    }

    private static string CopyName(IEnumerable<string> names, string source)
    {
        var used = new HashSet<string>(names.Select(name => name.Trim()), StringComparer.Ordinal);
        var basis = source.Trim();
        for (var n = 1; ; n++)
        {
            var suffix = " " + OpenVisionLanguageService.Tr("복사") + (n == 1 ? string.Empty : " " + n.ToString(CultureInfo.CurrentCulture));
            var name = (basis.Length > 60 - suffix.Length ? basis[..(60 - suffix.Length)] : basis).TrimEnd() + suffix;
            if (!used.Contains(name)) return name;
        }
    }

    private string CopyName(string source) => CopyName(Rows.Select(row => row.Name), source);

    private void ResetView()
    {
        // 시안 teachViewReset: 검색과 연속 입력만 초기화한다. 티칭 위치와 목표는 그대로 둔다.
        _searchText = string.Empty; _pageIndex = 0; _allPageIndex = 0;
        OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(HasSearchText));
        IsContinuousEntry = false;
        RefreshPage();
    }

    private void MovePage(int delta)
    {
        _pageIndex = Math.Clamp(_pageIndex + delta, 0, PageCount - 1);
        RefreshPage();
    }

    /// <summary>행이 보이는 쪽으로 이동한다. 검색에 걸러져 안 보이면 검색을 해제한다(시안 revealTeachingRow).</summary>
    private void Reveal(AxisTeachingRow row)
    {
        if (HasSearchText && !FilteredRows().Contains(row))
        {
            _searchText = string.Empty;
            OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(HasSearchText));
            NoticeText = OpenVisionLanguageService.Tr("입력할 위치를 표시하도록 검색을 해제했습니다.");
        }
        _pageIndex = Math.Max(0, FilteredRows().IndexOf(row) / PageSize);
        if (IsRangeMode && HasError) IsRangeMode = false;
        RefreshPage();
    }

    private List<AxisTeachingRow> FilteredRows()
    {
        var query = _searchText.Trim();
        return query.Length == 0 ? Rows.ToList()
            : Rows.Where(row => row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || row.ValueText.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private void RefreshPage()
    {
        var filtered = FilteredRows();
        var pages = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        _pageIndex = Math.Clamp(_pageIndex, 0, pages - 1);
        _pageRows = filtered.Skip(_pageIndex * PageSize).Take(PageSize).ToArray();
        foreach (var row in Rows) row.RefreshLabels();
        OnPropertyChanged(nameof(PageRows)); OnPropertyChanged(nameof(HasNoPageRows)); OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowTableError));
        OnPropertyChanged(nameof(PageCount)); OnPropertyChanged(nameof(PagerText));
        PreviousPageCommand.RaiseCanExecuteChanged(); NextPageCommand.RaiseCanExecuteChanged();
    }

    /// <summary>배치 잠금 여부를 읽는 현재 값. 이름·값 칸과 행 선택 단추의 사용 여부가 이 값을 따른다.</summary>
    public bool IsEditable => _canEdit();

    private void RefreshEditableState()
    {
        var editable = _canEdit();
        if (editable == _lastEditable) return;
        _lastEditable = editable;
        OnPropertyChanged(nameof(IsEditable));
        foreach (var row in Rows) row.RefreshEditable();
        OnPropertyChanged(nameof(CanIncludeStep));
        RefreshBatchOffer();
        RefreshCaptureImpact();
    }

    public void RefreshEditability()
    {
        RefreshEditableState();
        ConnectMoveCommand.RaiseCanExecuteChanged();
        ApplyMoveCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanIncludeStep));
        RefreshBatchOffer();
        AddCommand.RaiseCanExecuteChanged(); DuplicateCommand.RaiseCanExecuteChanged(); RemoveCommand.RaiseCanExecuteChanged(); RecordCommand.RaiseCanExecuteChanged();
    }

    private static bool TryParse(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);

    private static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
