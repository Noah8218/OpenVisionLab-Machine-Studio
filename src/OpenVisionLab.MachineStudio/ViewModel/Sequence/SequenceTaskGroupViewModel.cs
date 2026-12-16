using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class SequenceTaskGroupViewModel(SequenceTaskKind kind, IReadOnlyList<SequenceStepEditorItem> steps) : ViewModelBase
{
    private bool _isExpanded;
    private string? _selectedStepId;
    private string _issueText = string.Empty;
    private string _runtimeStatusText = string.Empty;
    private double? _runtimeBudget;
    private IReadOnlySet<string>? _multiSelectedIds;

    public IReadOnlyList<SequenceStepEditorItem> Steps { get; } = steps;
    public IReadOnlyList<SequenceTaskRoute> Routes { get; internal set; } = Array.Empty<SequenceTaskRoute>();
    public string Key => string.Join("\n", Steps.Select(step => step.Id));
    public SequenceStepEditorItem FirstStep => Steps[0];
    public string Title => kind == SequenceTaskKind.PositionAndCapture ? Steps[^1].DisplayName : FirstStep.DisplayName;
    public string CategoryText => kind == SequenceTaskKind.Step ? FirstStep.StepListActionText : OpenVisionLanguageService.T("Process.Task." + kind);
    // 종류 배지 아이콘 키(OvlIcon.Kind). 시안 20번 그림의 대응: 대기 · 촬영 · 검사 · 분기, 그 밖은 target.
    public string KindIconKey => kind == SequenceTaskKind.PositionAndCapture ? "r44.camera" : kind != SequenceTaskKind.Step ? "r44.target" : FirstStep.Action switch
    {
        OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitSignal or OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitAxisDone or OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.Wait => "r44.wait",
        OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.TriggerCamera => "r44.camera",
        OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitVisionResult => "r44.inspect",
        OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.BranchInspection or OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.IfSignal => "r44.branch",
        _ => "r44.target"
    };
    public string RangeText => Steps.Count == 1 ? $"{FirstStep.Order}" : $"{FirstStep.Order}–{Steps[^1].Order}";
    public string TargetText => string.Join(" / ", Steps.Select(step => step.CardTargetText).Where(text => text != "—").Distinct(StringComparer.Ordinal));
    public string NumberText => Steps.Count == 1 ? FirstStep.Order.ToString("00") : $"{FirstStep.Order:00}–{Steps[^1].Order:00}";
    // 시안 노드 요약 한 줄: 대상 · 값(타임아웃 포함).
    public string SummaryText
    {
        get
        {
            var values = Steps.Select(SummaryValue);
            return string.Join(" · ", new[] { TargetText, string.Join(" / ", values.Where(text => text.Length > 0 && text != "—").Distinct(StringComparer.Ordinal)) }
                .Where(text => text.Length > 0));
        }
    }
    /// <summary>시안 v26 R04: 카드 요약 도움말. 화면 글 아래에 신호 꼬리표("CV-01.run")를 붙여 원래 키는 도움말에서만 보인다.</summary>
    public string SummaryToolTip
    {
        get
        {
            var keys = string.Join(" / ", Steps.Select(step => step.CardTargetKeyText).Where(text => text.Length > 0).Distinct(StringComparer.Ordinal));
            return keys.Length == 0 ? SummaryText : $"{SummaryText}\n{keys}";
        }
    }
    private static string SummaryValue(SequenceStepEditorItem step)
    {
        if (step.Action == SequenceStepAction.TriggerCamera &&
            string.Equals(step.Parameter?.Trim(), "default", StringComparison.OrdinalIgnoreCase))
            return OpenVisionLanguageService.T("Seq.CardCaptureDefault");

        var value = step.StepListParameterText;
        if (step.Action is (SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.WaitVisionResult)
            && step.StepTimingText is { Length: > 0 } timing)
            return string.IsNullOrWhiteSpace(value) || value == "—" ? timing : $"{value} · {timing}";
        return value;
    }

    public string RouteText => Steps[^1].StepListNextText;
    public bool IsGroup => Steps.Count > 1;
    public bool IsSelected => Steps.Any(step => step.Id == _selectedStepId);
    public bool IsOnExitPath { get; internal set; }
    // 다중 선택(spec5:1014): 파선 테두리. 묶음 카드는 선택 대상이 아니라 단일 스텝 카드만 켜진다.
    public bool IsMultiSelected => !IsGroup && _multiSelectedIds is not null && _multiSelectedIds.Contains(FirstStep.Id);
    public bool IsExecuting => Steps.Any(step => step.IsExecuting);
    private string? _playheadStepId;
    /// <summary>시안 v24: 재생 막대의 재생 헤드가 이 카드의 스텝에 있다(실행 전 예상 시간 기준).</summary>
    public bool IsPlayhead => _playheadStepId is { } id && Steps.Any(step => step.Id == id);

    internal void SetPlayhead(string? stepId)
    {
        if (_playheadStepId == stepId) return;
        var before = IsPlayhead;
        _playheadStepId = stepId;
        if (before != IsPlayhead) OnPropertyChanged(nameof(IsPlayhead));
    }
    public bool IsAlarm => Steps.Any(step => step.IsAlarm);
    // 시안 v21 .r49-node.done: 지금 실행 중인 카드는 지나간 카드로 보지 않는다.
    public bool IsVisited => !IsExecuting && Steps.Any(step => step.IsVisited);
    public string RuntimeStatusText => _runtimeStatusText;
    public bool HasRuntimeStatus => _runtimeStatusText.Length > 0;
    public double RuntimeBudget => _runtimeBudget ?? 0;
    public bool HasRuntimeBudget => _runtimeBudget is not null;
    public bool IsSearchMatch => Steps.Any(step => step.IsSearchMatch);
    public bool HasIssue => _issueText.Length > 0;
    public string IssueText => _issueText;
    // spec5:1047 ①: 카드 "△ n" = 이 카드 스텝의 검증 오류 수 + 이어지지 않은 스텝 경고 수.
    public int IssueCount { get; private set; }
    public string IssueBadgeText => "△ " + IssueCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public bool HasIssueBadge => IssueCount > 0;
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }

    // 시안 D8: 이동 스텝 한 장짜리 노드에만 "~n.nn s". 묶음 · 모르는 값은 null(숨김).
    public string? EstimateText { get; private set; }
    public bool HasEstimate => EstimateText is not null;

    internal void RefreshRuntimeStatus(bool paused, TimeSpan elapsed, TimeSpan alarmElapsed)
    {
        var step = Steps.FirstOrDefault(item => item.IsAlarm) ?? Steps.FirstOrDefault(item => item.IsExecuting);
        string status = step is null ? string.Empty : OpenVisionLanguageService.T(step.IsAlarm ? "Seq.Flow.RuntimeAlarm"
            : paused ? "Seq.Flow.RuntimePaused" : "Seq.Flow.RuntimeRunning");
        double? budget = null;
        if (step is { TimeoutMs: > 0 } && SequenceStepEditorItem.RequiresPositiveTimeout(step.Action))
        {
            double seconds = Math.Max(0, (step.IsAlarm ? alarmElapsed : elapsed).TotalSeconds);
            double limit = step.TimeoutMs / 1000d;
            budget = Math.Clamp(seconds / limit, 0, 1);
            status = string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Flow.RuntimeBudget"), status, seconds, limit);
        }
        if (SetProperty(ref _runtimeStatusText, status, nameof(RuntimeStatusText))) OnPropertyChanged(nameof(HasRuntimeStatus));
        if (SetProperty(ref _runtimeBudget, budget, nameof(RuntimeBudget))) OnPropertyChanged(nameof(HasRuntimeBudget));
    }

    internal void Refresh(string? selectedStepId, IEnumerable<SequenceValidationIssue> issues, IReadOnlyList<SequenceStepEditorItem>? allSteps = null, IReadOnlySet<string>? multiSelectedIds = null)
    {
        _multiSelectedIds = multiSelectedIds;
        EstimateText = Steps.Count == 1 && allSteps is not null ? SequenceEditorViewModel.EstimateMoveDurationText(allSteps, FirstStep) : null;
        _selectedStepId = selectedStepId;
        var own = issues.Where(issue => Steps.Any(step => step.Id == issue.StepId)).ToArray();
        _issueText = string.Join("\n", own.Select(issue => issue.DisplayText));
        IssueCount = own.Length + Steps.Count(step => step.IsUnreachable);
        OnPropertyChanged(string.Empty);
    }
}
