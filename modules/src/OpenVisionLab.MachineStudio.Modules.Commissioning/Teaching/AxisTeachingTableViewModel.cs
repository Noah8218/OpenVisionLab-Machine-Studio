using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;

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

    internal AxisTeachingRow(AxisTeachingTableViewModel owner, string name, string valueText)
    {
        _owner = owner; _name = name; _valueText = valueText;
    }

    public string Name { get => _name; set { if (SetProperty(ref _name, value ?? string.Empty)) { OnPropertyChanged(nameof(UsageText)); _owner.OnRowEdited(); } } }
    public string ValueText { get => _valueText; set { if (SetProperty(ref _valueText, value ?? string.Empty)) _owner.OnRowEdited(); } }
    /// <summary>표에 보이는 1부터 시작하는 순번. 검색으로 걸러도 원래 순번을 보인다.</summary>
    public int Number => _owner.Rows.IndexOf(this) + 1;
    public string NumberText => Number.ToString(CultureInfo.CurrentCulture);
    public string UsageText => _owner.UsageText(_name);
    public string SelectLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 선택"), Number);
    public string NameLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 이름"), Number);
    public string ValueLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 값 (mm)"), Number);
    public string MenuLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("티칭 위치 {0} 작업"), Number);
    public bool IsSelected { get => _isSelected; set { if (SetProperty(ref _isSelected, value) && value) _owner.Select(this); } }
    public bool HasNameError { get => _hasNameError; internal set => SetProperty(ref _hasNameError, value); }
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
    private readonly IStudioHost? _host;
    private IStudioTextDraft? _field;
    private bool _syncing;
    private string _searchText = string.Empty;
    private bool _isContinuousEntry;
    private bool _isRangeMode;
    private int _pageIndex;
    private int _allPageIndex;
    private string _errorText = string.Empty;
    private string _noticeText = string.Empty;
    private AxisTeachingRow? _selected;
    private IReadOnlyList<AxisTeachingRow> _pageRows = [];

    /// <param name="host">현재 위치와 축 목표 칸을 읽을 셸. 시험에서는 null이며, 이때 현재 위치는 <see cref="CurrentPosition"/>을 쓴다.</param>
    internal AxisTeachingTableViewModel(IStudioHost? host, StudioAxisTeachingTarget target)
    {
        _host = host; _project = target.Project; _axis = target.Axis; ComponentId = target.ComponentId; _canEdit = target.CanEdit;
        if (host is not null) CurrentPosition = () => host.RunState.CurrentAxis?.Position;
        AddCommand = new RelayCommand(_ => AddRow(), _ => _canEdit() && !_isRangeMode);
        ToggleRangeModeCommand = new RelayCommand(_ => IsRangeMode = !IsRangeMode);
        ResetViewCommand = new RelayCommand(_ => ResetView());
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);
        PreviousPageCommand = new RelayCommand(_ => MovePage(-1), _ => _pageIndex > 0);
        NextPageCommand = new RelayCommand(_ => MovePage(1), _ => _pageIndex < PageCount - 1);
        DuplicateCommand = new RelayCommand(row => Duplicate(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
        RemoveCommand = new RelayCommand(row => Remove(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
        RecordCommand = new RelayCommand(row => Record(row as AxisTeachingRow), row => _canEdit() && row is AxisTeachingRow);
    }

    public ObservableCollection<AxisTeachingRow> Rows { get; } = [];
    public IReadOnlyList<AxisTeachingRow> PageRows => _pageRows;
    public string AxisId => _axis.Id;
    /// <summary>티칭 대상 스테이지 부품 ID. 화면 글에는 쓰지 않는다(셸 머리 줄 도움말에만 있다).</summary>
    public string ComponentId { get; }

    // 각 표시 영역이 표를 연결할 때 한 번씩 읽는다. 같은 표를 보여 주는 영역끼리 WPF 자식을 공유하지 않는다.
    public FrameworkElement ToolbarView => CommissioningModule.CreateTeachingToolbar(this);
    public FrameworkElement BodyView => CommissioningModule.CreateTeachingBody(this);
    public string Unit => string.IsNullOrWhiteSpace(_axis.Unit) ? "mm" : _axis.Unit;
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
        ? OpenVisionLanguageService.Tr("검색 결과가 없습니다. 검색을 해제하면 전체 위치를 볼 수 있습니다.")
        : OpenVisionLanguageService.Tr("위치를 추가하고 이름과 값을 입력하세요.");
    public bool HasNoPageRows => _pageRows.Count == 0;
    public string ErrorText { get => _errorText; private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _errorText.Length > 0;
    /// <summary>기록 같은 동작의 결과 안내. 다음 편집에서 지운다.</summary>
    public string NoticeText { get => _noticeText; private set { if (SetProperty(ref _noticeText, value)) OnPropertyChanged(nameof(HasNotice)); } }
    public bool HasNotice => _noticeText.Length > 0;
    public AxisTeachingRow? SelectedRow => _selected;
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
        OnPropertyChanged(nameof(TargetRangeText));
    }

    public void Detach()
    {
        if (_field is not null) _field.PropertyChanged -= OnFieldPropertyChanged;
        _field = null;
    }

    private void OnFieldPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IStudioTextDraft.Value) && !_syncing) OnFieldChanged();
    }

    /// <summary>표 밖(왼쪽 상세 설정 텍스트 칸)에서 칸 값이 바뀌었을 때 행을 다시 만든다.</summary>
    private void OnFieldChanged() { if (_field is not null) LoadRows(_field.Value); }

    private void LoadRows(string text)
    {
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
        if (_field is null) return;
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
            ErrorText = error;
            if (bad is not null) Reveal(bad);
        }
        return bad is null;
    }

    internal string UsageText(string name)
    {
        var key = name.Trim();
        var count = key.Length == 0 ? 0 : _project.Sequences.SelectMany(sequence => sequence.Steps)
            .Count(step => string.Equals(step.TargetId, _axis.Id, StringComparison.Ordinal) && string.Equals(step.TeachingPositionName, key, StringComparison.Ordinal));
        return count > 0 ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("사용 스텝 {0}개"), count) : OpenVisionLanguageService.Tr("사용 중인 스텝 없음");
    }

    /// <summary>행 선택 단추를 누르면 그 행의 값을 축 목표 칸(같은 셸의 축 시운전 화면 모델)에 넣는다. 축은 움직이지 않는다.</summary>
    internal void UseAsAxisTarget(AxisTeachingRow row)
    {
        var value = row.ValueText.Trim();
        if (_host is null || value.Length == 0) return;
        CommissioningModule.AxisViewModelFor(_host).AxisTargetPositionText = value;
    }

    internal void Select(AxisTeachingRow row)
    {
        if (ReferenceEquals(_selected, row)) return;
        _selected?.SetSelectedSilently(false);
        _selected = row;
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(PagerText));
    }

    /// <summary>+ 위치: 시뮬레이션 축의 현재 위치(없으면 원점)를 값으로 빈 이름 행을 끝에 추가한다. 추가한 행을 돌려준다.</summary>
    internal AxisTeachingRow? AddRow()
    {
        if (!_canEdit()) return null;
        var row = new AxisTeachingRow(this, string.Empty, Format(CurrentPosition?.Invoke() ?? _axis.HomePosition));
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
        if (row is null || !_canEdit()) return;
        if (CurrentPosition?.Invoke() is not { } position)
        {
            NoticeText = OpenVisionLanguageService.Tr("축의 현재 위치를 읽을 수 없어 기록하지 않았습니다. [수동 조작] 탭에서 현재 위치가 보이는지 확인한 뒤 다시 기록하세요.");
            return;
        }
        row.ValueText = Format(Math.Round(position, 2));
        NoticeText = OpenVisionLanguageService.Tr("현재 위치를 입력했습니다. 아래 [변경 적용]을 눌러야 레시피에 반영됩니다.");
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
        OnPropertyChanged(nameof(PageCount)); OnPropertyChanged(nameof(PagerText));
        PreviousPageCommand.RaiseCanExecuteChanged(); NextPageCommand.RaiseCanExecuteChanged();
    }

    public void RefreshEditability()
    {
        AddCommand.RaiseCanExecuteChanged(); DuplicateCommand.RaiseCanExecuteChanged(); RemoveCommand.RaiseCanExecuteChanged(); RecordCommand.RaiseCanExecuteChanged();
    }

    private static bool TryParse(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);

    private static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
