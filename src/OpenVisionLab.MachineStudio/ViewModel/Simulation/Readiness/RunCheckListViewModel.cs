using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum RunCheckListMode { Blocking, Confirm, CheckOnly }

/// <summary>고칠 단추를 누를 수 없는 이유. 단추는 숨기지 않고 끄며 이유를 보인다.</summary>
public enum RunCheckFixBlock { None, Running, EditLocked }

/// <summary>라인 G 명세 S7(실행 확인 창 줄)의 값 자리. 화면은 미정이라 값과 문구만 낸다.</summary>
public sealed record RunCheckRunContext(int? FeedCount, string? NgSampleRuleText, int ForcedSignalCount, int FaultConditionCount);

/// <summary>
/// 역할: 점검 항목의 고칠 길 하나를 단추 글자와 명령으로 나타낸다.
/// 흐름: RunCheckListViewModel이 행을 만들 때 생성하고, Command가 목록의 고치기 경로를 부른다.
/// 상태: 만든 시점의 글자를 보관한다(언어 바꿈은 반영하지 않는다).
/// 연관 클래스: RunCheckListViewModel(명령 처리), RunCheckFix(순수 계층 고칠 길).
/// </summary>
public sealed class RunCheckFixViewModel
{
    private readonly RelayCommand _command;

    public RunCheckFixViewModel(RunCheckFix fix, string caption, Action<RunCheckFix> invoke, Func<bool> canInvoke)
    {
        Fix = fix;
        Caption = caption;
        ToolTip = fix.Kind == RunCheckFixKind.GoToTarget ? OpenVisionLanguageService.T("RunCheck.Fix.GoToTooltip") : null;
        // RelayCommand.Execute는 canExecute를 보지 않으므로 직접 Execute를 불러도 막힘이면 실행하지 않는다.
        _command = new RelayCommand(_ => { if (canInvoke()) invoke(fix); }, _ => canInvoke());
    }

    public RunCheckFix Fix { get; }
    public string Caption { get; }
    /// <summary>이동만 하는 단추에만 값이 있다("값은 바꾸지 않고 …"). 나머지는 null이라 툴팁이 뜨지 않는다.</summary>
    public string? ToolTip { get; }
    public ICommand Command => _command;

    /// <summary>실행 확인 창에서 주 단추 모양으로 보일 첫 고칠 단추. 목록이 행을 만들 때 한 번 정한다.</summary>
    public bool IsEmphasized { get; internal set; }

    internal void RaiseCanExecuteChanged() => _command.RaiseCanExecuteChanged();
}

/// <summary>
/// 역할: 점검 항목 한 건을 표시용 글자(심각도 · 결론)와 고칠 길 단추로 나타낸다.
/// 흐름: RunCheckListViewModel이 항목마다 만든다.
/// 상태: 불변. 만든 시점의 언어로 글자를 보관한다.
/// 연관 클래스: RunCheckItem(원본), RunCheckFixViewModel(고칠 길).
/// </summary>
public sealed class RunCheckRowViewModel : ViewModelBase
{
    private bool _isDetailsExpanded;

    public RunCheckRowViewModel(RunCheckItem item, string severityText, string conclusionText, IReadOnlyList<RunCheckFixViewModel> fixes)
    {
        Item = item;
        SeverityText = severityText;
        ConclusionText = conclusionText;
        AllFixes = fixes;
        PrimaryFix = fixes.Count > 0 ? fixes[0] : null;
        OtherFixes = fixes.Skip(1).ToArray();
        SetValueFixes = fixes.Where(IsDialogButton).ToArray();
        DetailText = item.Detail;
        IsPersistent = item.Fixes.Any(fix => fix.Kind != RunCheckFixKind.GoToTarget);
        DetailFixes = [];
        DetailLines = [];
    }

    /// <summary>R5ZP4: 쓰이지 않은 장치 행들을 한 줄(이름 목록)과 고칠 단추 하나로 묶고, 설명 줄 · 나머지 단추는 [자세히]에 접는다.</summary>
    internal RunCheckRowViewModel(IReadOnlyList<RunCheckRowViewModel> members, string headerText)
    {
        var first = members[0];
        Item = first.Item;
        SeverityText = first.SeverityText;
        ConclusionText = headerText;
        AllFixes = members.SelectMany(row => row.AllFixes).ToArray();
        PrimaryFix = AllFixes.Count > 0 ? AllFixes[0] : null;
        OtherFixes = AllFixes.Skip(1).ToArray();
        var setValues = AllFixes.Where(IsDialogButton).ToArray();
        // 고칠 단추가 없으면 보이는 단추도 없다. 접힌 단추는 SetValueFixes에 넣지 않아 강조 · 첫 초점 대상이 아니다.
        SetValueFixes = setValues.Take(1).ToArray();
        DetailFixes = setValues.Skip(1).ToArray();
        DetailLines = members.Select(row => row.ConclusionText).ToArray();
        NavigationFixes = members.SelectMany(row => row.NavigationFixes).ToArray();
        DetailText = string.Join(Environment.NewLine, DetailLines);
        IsPersistent = members.Any(row => row.IsPersistent);
        IsGroup = true;
    }

    public bool IsGroup { get; }

    /// <summary>R483: 접힌 경고 줄이면 false. 펼치면 true가 된다. 목록은 줄을 지우지 않고 보이기만 바꾼다(창이 줄 수로 높이 · 빈 목록을 판단하기 때문).</summary>
    public bool IsShown { get => _isShown; internal set => SetProperty(ref _isShown, value); }
    private bool _isShown = true;

    /// <summary>[자세히]에 접힌 줄(묶음 행만). 묶음이 아니면 비어 있다.</summary>
    public IReadOnlyList<string> DetailLines { get; }

    /// <summary>[자세히]에 접힌 나머지 값 단추(묶음 행만).</summary>
    public IReadOnlyList<RunCheckFixViewModel> DetailFixes { get; }

    public bool HasDetails => IsGroup;
    public bool IsDetailsExpanded
    {
        get => _isDetailsExpanded;
        set { if (SetProperty(ref _isDetailsExpanded, value)) OnPropertyChanged(nameof(DetailsToggleText)); }
    }

    public string DetailsToggleText => OpenVisionLanguageService.T(_isDetailsExpanded ? "R5ZP4.Collapse" : "R5ZP4.Details");

    public RunCheckItem Item { get; }
    public string SeverityText { get; }
    public string ConclusionText { get; }
    public RunCheckFixViewModel? PrimaryFix { get; }
    internal IReadOnlyList<RunCheckFixViewModel> AllFixes { get; }
    public IReadOnlyList<RunCheckFixViewModel> OtherFixes { get; }

    /// <summary>실행 확인 창에 단추로 보일 고칠 길(값 바꾸기 · 부품 넣기 · 순서 다시 만들기). 화면 이동 · 설정 열기는 창이 이동할 수 없어 뺀다. 이름은 XAML 바인딩 때문에 유지한다.</summary>
    public IReadOnlyList<RunCheckFixViewModel> SetValueFixes { get; }
    public IReadOnlyList<RunCheckFixViewModel> NavigationFixes { get; init; } = [];

    private static bool IsDialogButton(RunCheckFixViewModel fix) =>
        fix.Fix.Kind is RunCheckFixKind.SetValue or RunCheckFixKind.AddComponent or RunCheckFixKind.RegenerateSequence or RunCheckFixKind.RemoveComponent
        || (fix.Fix.Kind == RunCheckFixKind.OpenSettings && fix.Fix.Code == "UseGeneratedSet");
    public string DetailText { get; }

    /// <summary>값을 바꾸는 고칠 길이 있는 알림은 저절로 사라지지 않게 한다.</summary>
    public bool IsPersistent { get; }
}

/// <summary>
/// 역할: 실행 전 점검 목록(머리 줄 · 행 · 고칠 단추 · 실행 확인 줄)을 화면과 무관하게 만든다.
/// 흐름: 항목 수신 → 행 · 머리 줄 만들기 → 고칠 단추 누름 → applyFix 호출 → recheck → 목록 다시 만들기.
/// 상태: 현재 항목 · 행 · 마지막 결과를 보관하고, 고치는 중에는 재진입을 무시한다. 실행 중 · 편집 잠금이면 고칠 단추를 숨기지 않고 끄며 이유(FixBlockedText)를 낸다. 문구는 만들 때 언어로 한 번 만든다(언어 바꿈 미반영).
/// 연관 클래스: RunCheckItemBuilder(항목 생성), RunCheckFixViewModel(단추), OpenVisionLanguageService(문구).
/// </summary>
public sealed class RunCheckListViewModel : ViewModelBase
{
    private readonly Func<RunCheckFix, bool> _applyFix;
    private readonly Func<IReadOnlyList<RunCheckItem>> _recheck;
    private IReadOnlyList<RunCheckItem> _items;
    private string _headlineText = string.Empty;
    private bool _hasErrors;
    private RunCheckFixViewModel? _defaultFix;
    private string? _lastResultText;
    private IReadOnlyList<RunCheckItem> _lastResolvedItems = [];
    private bool _isBlockingResolved;
    private bool _isApplying;
    private readonly Func<RunCheckFixBlock>? _fixBlock;
    /// <summary>문구 인자 · 대상의 ID → 화면 이름(호출자가 <see cref="ArgumentName"/>로 준다). 결론 · 고칠 단추 · 묶음 머리 · R5Y5 알림에 쓴다. null이면 인자를 그대로 쓴다.</summary>
    private readonly Func<string, string?>? _componentName;
    private readonly Func<RunCheckTarget, bool>? _canNavigate;
    private IReadOnlyList<RunCheckRowViewModel> _foldedRows = [];
    private bool _isFoldedExpanded;
    private string _summaryText = string.Empty;
    private readonly RelayCommand _toggleFoldedCommand;

    /// <summary>R483: 경고 줄이 이 수 이상이면 실행 확인 창은 접고, 준비 점검 창은 요약 줄을 낸다.</summary>
    private const int WarningFoldThreshold = 5;

    public RunCheckListViewModel(RunCheckListMode mode, IReadOnlyList<RunCheckItem> items,
        Func<RunCheckFix, bool> applyFix, Func<IReadOnlyList<RunCheckItem>> recheck, RunCheckRunContext? context = null,
        Func<RunCheckFixBlock>? fixBlock = null, Func<string, string?>? componentName = null,
        Func<RunCheckTarget, bool>? canNavigate = null)
    {
        Mode = mode;
        _items = items;
        _applyFix = applyFix;
        _recheck = recheck;
        _fixBlock = fixBlock;
        _componentName = componentName;
        _canNavigate = canNavigate;
        _toggleFoldedCommand = new RelayCommand(_ => IsFoldedExpanded = !IsFoldedExpanded);
        ContextLines = BuildContextLines(context);
        Rebuild();
    }

    public event EventHandler<RunCheckFix>? NavigationRequested;

    public RunCheckListMode Mode { get; }
    public ObservableCollection<RunCheckRowViewModel> Rows { get; } = [];
    public IReadOnlyList<string> ContextLines { get; }

    public string HeadlineText { get => _headlineText; private set => SetProperty(ref _headlineText, value); }
    public bool HasErrors { get => _hasErrors; private set => SetProperty(ref _hasErrors, value); }
    public bool CanStart => Mode != RunCheckListMode.CheckOnly && !HasErrors;

    /// <summary>첫 행부터 찾은 첫 "값을 바꾸는" 고칠 길. 없으면 null이라 화면은 [시작]/[닫기]가 기본이다.</summary>
    public RunCheckFixViewModel? DefaultFix { get => _defaultFix; private set => SetProperty(ref _defaultFix, value); }

    /// <summary>고칠 값 단추가 접히지 않고 보이는 상태(막힘 없음 + 값 단추가 있는 행). 실행 확인 창은 이때 [시작]을 보통 단추로 낮춘다.</summary>
    public bool HasVisibleFix => FixesVisible && Rows.Any(row => row.SetValueFixes.Count > 0);

    /// <summary>실행 중 · 편집 잠금이면 고칠 값 단추를 아예 보이지 않는다.</summary>
    public bool FixesVisible => CurrentFixBlock() == RunCheckFixBlock.None;

    /// <summary>R483: 실행 확인 창에서 접힌 경고 줄이 있으면 true.</summary>
    public bool HasFoldedWarnings => _foldedRows.Count > 0;

    /// <summary>R483: 접힌 경고 줄을 보이는 중이면 true. 바꾸면 접힌 줄의 보이기가 함께 바뀐다.</summary>
    public bool IsFoldedExpanded
    {
        get => _isFoldedExpanded;
        set
        {
            if (!SetProperty(ref _isFoldedExpanded, value)) return;
            foreach (var row in _foldedRows) row.IsShown = value;
            OnPropertyChanged(nameof(FoldedToggleText));
        }
    }

    public ICommand ToggleFoldedCommand => _toggleFoldedCommand;

    /// <summary>R483: "나머지 경고 n건 펼치기" / "나머지 경고 n건 접기".</summary>
    public string FoldedToggleText => FormatKey(_isFoldedExpanded ? "RunCheck.Fold.Collapse" : "RunCheck.Fold.Expand", _foldedRows.Count.ToString(CultureInfo.CurrentCulture));

    /// <summary>R483: 준비 점검 창의 "경고 n건 · 고칠 단추가 있는 것 m건을 위에 보입니다". 해당하지 않으면 빈 글자.</summary>
    public string SummaryText { get => _summaryText; private set { if (SetProperty(ref _summaryText, value)) OnPropertyChanged(nameof(HasSummary)); } }
    public bool HasSummary => _summaryText.Length > 0;

    public string? LastResultText { get => _lastResultText; private set => SetProperty(ref _lastResultText, value); }
    public IReadOnlyList<RunCheckItem> LastResolvedItems { get => _lastResolvedItems; private set => SetProperty(ref _lastResolvedItems, value); }

    /// <summary>Blocking 모드에서 고친 뒤 오류가 0이 되면 true. 호출자가 실행 시작 흐름으로 이어 간다.</summary>
    public bool IsBlockingResolved { get => _isBlockingResolved; private set => SetProperty(ref _isBlockingResolved, value); }

    /// <summary>막힘이 있으면 고칠 단추를 끄고 이유를 낸다. null이면 막힘 없음.</summary>
    public string? FixBlockedText => CurrentFixBlock() switch
    {
        RunCheckFixBlock.Running => OpenVisionLanguageService.T("RunCheck.Blocked.Running"),
        RunCheckFixBlock.EditLocked => OpenVisionLanguageService.T("RunCheck.Blocked.EditLocked"),
        _ => null
    };

    /// <summary>실행 상태가 바뀔 때 호출자가 부른다. 막힘 문구와 모든 고칠 단추의 CanExecute를 다시 알린다.</summary>
    public void RefreshFixAvailability()
    {
        OnPropertyChanged(nameof(FixBlockedText));
        OnPropertyChanged(nameof(FixesVisible));
        OnPropertyChanged(nameof(HasVisibleFix));
        foreach (var fix in Rows.SelectMany(row => row.AllFixes))
            fix.RaiseCanExecuteChanged();
    }

    private RunCheckFixBlock CurrentFixBlock() => _fixBlock?.Invoke() ?? RunCheckFixBlock.None;

    private bool CanApplyFix() => CurrentFixBlock() == RunCheckFixBlock.None;

    private void ApplyFix(RunCheckFix fix)
    {
        if (_isApplying)
            return;

        _isApplying = true;
        try
        {
            if (fix.Kind == RunCheckFixKind.GoToTarget)
            {
                if (_applyFix(fix)) NavigationRequested?.Invoke(this, fix);
                return;
            }

            if (!_applyFix(fix))
            {
                LastResultText = OpenVisionLanguageService.T("RunCheck.Result.NotApplied");
                return;
            }

            // R5Y5: [로봇 집기 도구를 진공 흡착으로]를 누른 항목의 첫 인자가 진공 흡착 장치 이름이다(RunCheckItemBuilder VacuumNotTool).
            var vacuumItem = fix.Code == "UseVacuumTool" ? _items.FirstOrDefault(item => item.Fixes.Contains(fix)) : null;
            var newItems = _recheck();
            var newKeys = newItems.Select(item => item.Key).ToHashSet();
            LastResolvedItems = _items.Where(item => !newKeys.Contains(item.Key)).ToArray();
            _items = newItems;
            Rebuild();
            LastResultText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunCheck.Result.Fixed"), newItems.Count);
            if (vacuumItem is { Arguments.Count: > 0 } && fix.Target.Id is { } robotId)
                LastResultText += " " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5Y5.GripToolNote"), ScreenArgument(vacuumItem.Arguments[0], _componentName), ScreenArgument(robotId, _componentName));
            if (Mode == RunCheckListMode.Blocking && !HasErrors)
                IsBlockingResolved = true;
        }
        finally { _isApplying = false; }
    }

    private void Rebuild()
    {
        Rows.Clear();
        var flatRows = _items.Select(BuildRow).ToList();
        var unusedRows = flatRows.Where(row => row.Item.Code.StartsWith(UnusedCodePrefix, StringComparison.Ordinal)).ToList();
        var shownRows = new List<RunCheckRowViewModel>();
        foreach (var row in flatRows)
        {
            if (!unusedRows.Contains(row)) shownRows.Add(row);
            else if (row == unusedRows[0]) shownRows.Add(BuildUnusedGroup(unusedRows, _componentName)); // 묶음 행은 첫 쓰이지 않은 장치 행 자리에 둔다.
        }

        foreach (var row in FoldWarnings(shownRows)) Rows.Add(row);

        // 머리 줄의 건수 · 첫 결론은 묶기 전 항목 기준으로 유지한다.
        var firstError = flatRows.FirstOrDefault(row => row.Item.Severity == ProjectDocumentDiagnosticSeverity.Error);
        var firstWarning = flatRows.FirstOrDefault(row => row.Item.Severity == ProjectDocumentDiagnosticSeverity.Warning);
        var errorCount = flatRows.Count(row => row.Item.Severity == ProjectDocumentDiagnosticSeverity.Error);
        var warningCount = flatRows.Count(row => row.Item.Severity == ProjectDocumentDiagnosticSeverity.Warning);
        HeadlineText = errorCount > 0 ? FormatKey("RunCheck.Headline.Blocking", errorCount.ToString(CultureInfo.CurrentCulture), firstError!.ConclusionText)
            : warningCount > 0 ? FormatKey("RunCheck.Headline.Confirm", warningCount.ToString(CultureInfo.CurrentCulture), firstWarning!.ConclusionText)
            : OpenVisionLanguageService.T("RunCheck.Headline.None");
        HasErrors = errorCount > 0;
        OnPropertyChanged(nameof(CanStart));
        DefaultFix = Rows.SelectMany(row => row.AllFixes).FirstOrDefault(vm => vm.Fix.Kind != RunCheckFixKind.GoToTarget);
        var firstSetValue = Rows.SelectMany(row => row.SetValueFixes).FirstOrDefault();
        if (firstSetValue is not null)
            firstSetValue.IsEmphasized = true;
        OnPropertyChanged(nameof(HasVisibleFix));
    }

    /// <summary>
    /// R483: 경고 줄(묶음 행은 한 줄)이 5개 이상이면 고칠 단추가 있는 경고를 경고 구간 앞에 모은다.
    /// 실행 확인 창은 고칠 단추가 없는 경고를 접고(오류 · 정보 줄은 그대로), 그 밖의 창은 요약 줄만 낸다.
    /// 쓰이지 않은 장치 묶음(R5ZP4)을 먼저 묶은 뒤 세므로 두 접기가 겹치지 않는다.
    /// </summary>
    private List<RunCheckRowViewModel> FoldWarnings(List<RunCheckRowViewModel> rows)
    {
        var warnings = rows.Where(row => row.Item.Severity == ProjectDocumentDiagnosticSeverity.Warning).ToList();
        var folded = new List<RunCheckRowViewModel>();
        var summary = string.Empty;
        if (warnings.Count >= WarningFoldThreshold)
        {
            var withFix = warnings.Where(row => row.SetValueFixes.Count > 0).ToList();
            var withoutFix = warnings.Where(row => row.SetValueFixes.Count == 0).ToList();
            var queue = new Queue<RunCheckRowViewModel>(withFix.Concat(withoutFix));
            rows = rows.Select(row => row.Item.Severity == ProjectDocumentDiagnosticSeverity.Warning ? queue.Dequeue() : row).ToList();
            if (Mode == RunCheckListMode.Confirm) folded = withoutFix;
            else summary = FormatKey("RunCheck.Summary.Warnings", warnings.Count.ToString(CultureInfo.CurrentCulture), withFix.Count.ToString(CultureInfo.CurrentCulture));
        }

        _foldedRows = folded;
        if (folded.Count == 0) _isFoldedExpanded = false;
        foreach (var row in rows) row.IsShown = !folded.Contains(row) || _isFoldedExpanded;
        SummaryText = summary;
        OnPropertyChanged(nameof(HasFoldedWarnings));
        OnPropertyChanged(nameof(IsFoldedExpanded));
        OnPropertyChanged(nameof(FoldedToggleText));
        return rows;
    }

    private RunCheckRowViewModel BuildRow(RunCheckItem item)
    {
        var severityKey = SeverityKey(item);
        // R5H3: 시작 전 차단 창에서는 고친 뒤 실행으로 이어 가므로 고치는 단추 글자에 " 후 실행"이 붙는다. 이동 단추는 창만 닫아 그대로 둔다.
        // 값 자동 고치기(SetValue)는 확장 모듈이 맡는다. 모듈이 없으면(공개판) 그 단추를 만들지 않는다(사용자 결정 2026-12-09: 안내 없이 숨김).
        var fixes = item.Fixes.Where(fix => Mode != RunCheckListMode.CheckOnly || fix.Kind is RunCheckFixKind.GoToTarget or RunCheckFixKind.RemoveComponent)
            .Where(fix => fix.Kind != RunCheckFixKind.SetValue || OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixApplier.IsAvailable)
            .Select(fix => new RunCheckFixViewModel(fix,
            Mode == RunCheckListMode.Blocking && fix.Kind != RunCheckFixKind.GoToTarget ? FormatKey("RunCheck.Fix.ThenRunSuffix", BuildFixCaption(fix, _componentName)) : BuildFixCaption(fix, _componentName),
            ApplyFix, CanApplyFix)).ToArray();
        return new RunCheckRowViewModel(item, OpenVisionLanguageService.T($"RunCheck.Severity.{severityKey}"), ConclusionText(item, _componentName), fixes)
        {
            NavigationFixes = fixes.Where(fix => fix.Fix.Kind == RunCheckFixKind.GoToTarget && _canNavigate?.Invoke(fix.Fix.Target) == true).ToArray()
        };
    }

    private const string UnusedCodePrefix = "Generator.Unused.";

    private static RunCheckRowViewModel BuildUnusedGroup(IReadOnlyList<RunCheckRowViewModel> members, Func<string, string?>? targetName)
    {
        var names = members.Select(row => ScreenArgument(row.Item.Arguments.Count > 0 ? row.Item.Arguments[0] : row.Item.Target.Id ?? string.Empty, targetName));
        return new RunCheckRowViewModel(members, FormatKey("R5ZP4.UnusedHeader", string.Join(", ", names)));
    }

    private static string SeverityKey(RunCheckItem item) => item.Code.StartsWith("Alarm.", StringComparison.Ordinal) ? "Alarm" : item.Severity.ToString();

    /// <summary>점검 창 행과 실행 전 점검 창 실패 문구가 같은 결론 문구를 쓰게 한다.</summary>
    /// <param name="targetName">대상 ID → 화면 이름(<see cref="ArgumentName"/>). 인자가 없는 항목은 대상 ID 대신 이 이름을 쓴다(사용자 지시 2026-12-03). 이름을 찾지 못하면 기록된 ID.</param>
    internal static string ConclusionText(RunCheckItem item, Func<string, string?>? targetName = null)
    {
        if (item.Conclusion is { Length: > 0 } conclusion) return conclusion;
        // 점검 항목 작성기(Simulation)는 이름이 빈 부품 · 장치 · 채널 · 축 · 유닛에서 ID를 인자로 넘긴다. 인자가 레시피의 ID와 같으면 화면 이름으로 바꾼다.
        var arguments = item.Arguments.Count > 0
            ? item.Arguments.Select(argument => ScreenArgument(argument, targetName)).ToArray()
            : [item.Target.Id is { Length: > 0 } id ? targetName?.Invoke(id) ?? id : string.Empty];
        var template = LookupKey($"RunCheck.{item.Code}") ?? OpenVisionLanguageService.T($"RunCheck.Generic.{SeverityKey(item)}");
        // R5J2 · R5Y4: 쓰이지 않은 장치 항목의 두 번째 인자는 이유 키. 문구에 {1}이 있으면 그 자리에, 없으면 끝에 덧붙인다.
        if (item.Code.StartsWith(UnusedCodePrefix, StringComparison.Ordinal) && item.Arguments.Count > 1)
        {
            var why = OpenVisionLanguageService.T($"RunCheck.UnusedWhy.{item.Arguments[1]}");
            return template.Contains("{1}", StringComparison.Ordinal) ? FormatTemplate(template, [arguments[0], why]) : $"{FormatTemplate(template, [arguments[0]])} — {why}";
        }
        return FormatTemplate(template, arguments);
    }

    /// <summary>
    /// 점검 · 알람 문구 인자의 ID → 화면 이름. <see cref="ScreenNames.TryTarget"/>(장치 · 채널 · 축 · 부품 · 이름 있는 유닛 · 시퀀스)에
    /// 이름이 빈 유닛("유닛 N", <see cref="ScreenNames.UnitLabel"/>)과 장치에 묶이지 않은 채널(축 구동 신호면 그 축 이름, 아니면 "이름 없는 장치")을 더한다.
    /// 레시피에 없는 글(이미 이름 · 수치)이면 null이라 호출한 쪽이 인자를 그대로 쓴다.
    /// </summary>
    internal static string? ArgumentName(MachineProjectDocument? project, string id)
    {
        if (project is null) return null;
        if (ScreenNames.TryTarget(project, id) is { } name) return name;
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var index = units.FindIndex(unit => unit.Id == id);
        if (index >= 0) return ScreenNames.UnitLabel(units[index], index);
        if (!project.Channels.Any(channel => channel.Id == id)) return null;
        var axis = project.Axes.FirstOrDefault(item => item.DriveSignals is { } signals
            && (signals.ServoOnChannelId == id || signals.InPositionChannelId == id || signals.AlarmChannelId == id || signals.HomedChannelId == id));
        return axis is not null && ScreenNames.AxisName(project, axis.Id) is { Length: > 0 } axisName ? axisName : OpenVisionLanguageService.T("ScreenName.UnnamedDevice");
    }

    // 인자가 레시피의 ID이면 화면 이름으로 바꾼다(RunCheckItem 인자 규칙). 빈 글 · 이름 · 수치는 그대로 둔다.
    internal static string ScreenArgument(string argument, Func<string, string?>? targetName) =>
        targetName is not null && argument.Length > 0 ? targetName(argument) ?? argument : argument;

    /// <param name="targetName">인자의 ID → 화면 이름(<see cref="ArgumentName"/>). null이면 인자를 그대로 쓴다.</param>
    internal static string BuildFixCaption(RunCheckFix fix, Func<string, string?>? targetName = null)
    {
        // R5Z22: 이동만 하는 단추임이 글자로 보이게 "수정할 곳 열기"로 쓴다(옛 키 RunCheck.Fix.GoToStep은 값을 유지).
        if (fix.Code == "GoToStep") return OpenVisionLanguageService.T("RunCheck.Fix.GoToStepOpen");
        var template = (fix.AcceptedRange is not null ? LookupKey($"RunCheck.Fix.{fix.Code}.Range") : null)
            ?? LookupKey(fix.Code == "AddProposedComponent" && fix.Value?.StartsWith("conveyor:", StringComparison.Ordinal) == true ? "RunCheck.Fix.AddConveyor"
                : fix.Code == "AddBranch" && fix.Value == "alarm" ? "RunCheck.Fix.AddBranchAlarm" : $"RunCheck.Fix.{fix.Code}")
            ?? OpenVisionLanguageService.T(fix.Kind == RunCheckFixKind.GoToTarget ? "RunCheck.Fix.GoToStep" : "RunCheck.Fix.Generic");
        return FormatTemplate(template, [.. fix.Arguments.Select(argument => ScreenArgument(argument, targetName)), fix.AcceptedRange ?? string.Empty]);
    }

    private static IReadOnlyList<string> BuildContextLines(RunCheckRunContext? context)
    {
        var lines = new List<string>();
        if (context is null)
            return lines;

        if (context.FeedCount is { } feedCount)
            lines.Add(FormatKey("RunCheck.Context.Feed", feedCount.ToString(CultureInfo.CurrentCulture), context.NgSampleRuleText ?? OpenVisionLanguageService.T("RunCheck.Context.NgSampleNone")));
        if (context.ForcedSignalCount > 0)
            lines.Add(FormatKey("RunCheck.Context.Forced", context.ForcedSignalCount.ToString(CultureInfo.CurrentCulture)));
        if (context.FaultConditionCount > 0)
            lines.Add(FormatKey("RunCheck.Context.Faults", context.FaultConditionCount.ToString(CultureInfo.CurrentCulture)));
        return lines;
    }

    /// <summary>T(key)는 키가 없으면 키를 그대로 돌려주므로, 그 경우 null로 바꿔 일반 문구로 대신하게 한다.</summary>
    private static string? LookupKey(string key)
    {
        var text = OpenVisionLanguageService.T(key);
        return text == key ? null : text;
    }

    private static string FormatKey(string key, params string[] arguments) => FormatTemplate(OpenVisionLanguageService.T(key), arguments);

    private static string FormatTemplate(string template, IReadOnlyList<string> arguments)
    {
        var padded = new object[Math.Max(6, arguments.Count)];
        for (var i = 0; i < padded.Length; i++)
            padded[i] = i < arguments.Count ? arguments[i] : string.Empty;

        try { return string.Format(CultureInfo.CurrentCulture, template, padded); }
        catch (FormatException) { return template; } // 문구에 잘못된 자리 표시({ 등)가 있어도 목록 표시가 멈추지 않게 템플릿 원문을 쓴다.
    }
}
