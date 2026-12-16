using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안 C(사용자 결정 2026-12-05) 가운데 결과 분석 [실행 기록] 탭의 머리 · 요약 숫자 줄 · "NG인 이유" 카드.
/// 흐름: 고른 실행(Selected)이 바뀌면 ChangedSelection → NotifyHeadline이 제품 표 행을 한 번 만들어 두고(표 선택이 같은 행 개체를 가리키게) 첫 NG 제품을 고른다.
///   표에서 다른 제품을 고르면 그 제품의 카드로 바뀐다. 계산은 RunResultHeadline(오른쪽 실행 결과 칸과 같은 곳)이 한다.
/// 카드 단추: [촬영 이미지 보기] = 이 화면의 촬영 이미지 탭으로, [비전 설정에서 기준 보기] = 기존 OpenCaptureInVisionCommand(3. 비전 설정, 그 촬영 고정).
/// </summary>
public partial class RunHistoryViewModel
{
    internal const int ImagesTabIndex = 1; // RunHistoryView 증거 탭: 0 제품 · 1 촬영 이미지 · … · 6 이벤트 장면
    internal IReadOnlyList<RunProductDisplay> _productRows = [];
    internal MachineRunRecord? _headlineRecord;
    internal string? _headlineProductId;
    internal RunResultNgCause? _ngCause;
    internal bool _suppressProductRowWrite;
    internal RelayCommand? _showNgCaptureCommand;
    internal RelayCommand? _openNgCaptureInVisionCommand;

    /// <summary>머리 제목: 고른 실행이면 "실행 #N · 시각"(목록 · 고르기 상자와 같은 RunLabel), 없으면 "결과 분석".</summary>
    public string HeadlineTitle => Selected?.RunLabel ?? T("RunHistory.AnalysisTitle");
    /// <summary>고른 실행이 있으면 상태 표식 · 요약 숫자 줄을 보인다.</summary>
    public bool HasHeadline => Selected is not null;
    internal ProcessGoalSummary HeadlineGoal => Selected?.Record is { } record
        ? ProcessGoalDisplay.Build(record) : ProcessGoalSummary.Empty;
    public string HeadlineStateText => Selected?.Outcome ?? string.Empty;
    public string HeadlineGoalWarning => HeadlineGoal is { HasFail: true } goal
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, T("RunOutcome.GoalWarning"), goal.FailCount) : string.Empty;
    public OvlBadgeTone HeadlineStateTone => RunResultHeadline.OutcomeTone(Selected?.Record.Outcome);
    /// <summary>상태 표식 도움말: 검증 목표 요약(있으면)과 "누르면 [자세히]를 펼침" 안내.</summary>
    public string HeadlineStateTip => (GoalSummaryText.Length > 0 ? GoalSummaryText + Environment.NewLine : string.Empty) + T("RunHistory.DetailsTip");

    internal bool _runDetailsExpanded;
    internal RelayCommand? _toggleRunDetailsCommand;
    /// <summary>
    /// 시안 C: 옛 실행 요약 글 · 카메라 대상 안내 · 비교 보고서 · 검증 목표 줄은 기본으로 접힌 [자세히]에 있다. 머리 상태 표식을 누르면 펼친다/접는다.
    /// </summary>
    public bool IsRunDetailsExpanded { get => _runDetailsExpanded; set => SetProperty(ref _runDetailsExpanded, value); }
    public RelayCommand ToggleRunDetailsCommand => _toggleRunDetailsCommand ??= new(_ => IsRunDetailsExpanded = !IsRunDetailsExpanded, _ => Selected is not null);
    public IReadOnlyList<RunResultKpi> Kpis => Selected is { } entry ? RunResultHeadline.Kpis(entry.Record, OutcomeSummary) : [];
    public RunResultKpiSet ContextualKpis => new(Kpis.Where(kpi => kpi.Key == "Tact"
        || (OutcomeSummary?.IsInspectionNotApplicable != true && (kpi.Key is "Missed" or "Overkill"))).ToArray());

    /// <summary>제품 표 행. Products와 같은 내용을 고른 실행마다 한 번만 만들어 표 선택(SelectedProductRow)이 같은 개체를 가리키게 한다.</summary>
    public IReadOnlyList<RunProductDisplay> ProductRows => _productRows;

    /// <summary>제품 표에서 고른 행. 처음에는 첫 NG 제품이며, OK 제품을 고르거나 선택을 풀면 카드가 사라진다.</summary>
    public RunProductDisplay? SelectedProductRow
    {
        get => _productRows.FirstOrDefault(row => row.Record.Id == _headlineProductId);
        set
        {
            if (_suppressProductRowWrite || value?.Record.Id == _headlineProductId) return;
            _headlineProductId = value?.Record.Id;
            RefreshNgCause();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedProductRow));
            OnPropertyChanged(nameof(HasProductExitStep));
        }
    }

    public bool HasSelectedProductRow => SelectedProductRow is not null;

    public bool HasNgCause => _ngCause is not null;
    public string NgCauseTitle => _ngCause?.Title ?? string.Empty;
    public IReadOnlyList<RunResultNgCauseLine> NgCauseLines => _ngCause?.Lines ?? [];
    public IReadOnlyList<string> NgCauseNotes => _ngCause?.Notes ?? [];
    public string NgCauseNoteText => _ngCause?.NoteText ?? string.Empty;
    public bool HasNgCauseNoteText => NgCauseNoteText.Length > 0;
    public bool CanShowNgCapture => _ngCause?.Capture is not null;
    /// <summary>[비전 설정에서 기준 보기]: 지금 레시피의 기록이고 그 카메라가 지금도 레시피에 있을 때만 보인다(다른 레시피의 기록이면 보내지 않는다).</summary>
    public bool CanOpenNgCaptureInVision => _ngCause?.Capture is { } capture && OpenCaptureInVision is not null && IsSameRecipe
        && _project().Devices.Any(device => device.Id == capture.CameraId && device.Camera is not null);

    public RelayCommand ShowNgCaptureCommand => _showNgCaptureCommand ??= new(_ => { if (_ngCause?.Capture is { } capture) ShowCapture(capture, openVision: false); }, _ => CanShowNgCapture);
    // 단추는 보이되, 기존 [현재 카메라 설정]과 같은 조건(편집 상태 · 실행 중 아님 등)에서만 켠다. 실행이 끝난 뒤 시뮬레이션 상태면 꺼져 있고 도움말이 이유를 말한다.
    public RelayCommand OpenNgCaptureInVisionCommand => _openNgCaptureInVisionCommand ??= new(_ => { if (_ngCause?.Capture is { } capture) ShowCapture(capture, openVision: true); },
        _ => CanOpenNgCaptureInVision && Selected is { } entry && _ngCause?.Capture is { } capture && CanOpenCaptureInVisionNow(entry, capture));

    /// <summary>
    /// 기존 [입력 이미지를 비전에서 열기](OpenCaptureInVisionCommand)를 지금 그 기록 · 촬영으로 쓸 수 있는지. CanOpenCameraSettings와 같은 조건이며 그 촬영을 미리 고르지 않고 판단한다.
    /// </summary>
    internal bool CanOpenCaptureInVisionNow(RunHistoryEntry entry, RunCaptureRecord capture) =>
        OpenCaptureInVision is not null && !_disposed && !IsBusy && _canApply() && Runs.Contains(entry) && entry.Record.RecipeId == _project().Id
        && entry.Record.Captures.Any(item => ReferenceEquals(item, capture)) && _canOpenCameraSettings(capture);

    /// <summary>
    /// 고른 실행의 촬영 하나를 보인다. openVision이면 기존 [입력 이미지를 비전에서 열기] 경로로 3. 비전 설정을 열고 그 촬영을 고정한다(그 경로를 지금 쓸 수 없으면 아무것도 바꾸지 않는다).
    /// 그 밖에는 이 화면의 촬영 이미지 탭에서 그 촬영을 고른다. 오른쪽 실행 결과 칸의 카드 단추도 이 경로를 쓴다.
    /// </summary>
    internal void ShowCapture(RunCaptureRecord capture, bool openVision)
    {
        if (Selected is not { } entry || !entry.Record.Captures.Any(item => ReferenceEquals(item, capture))) return;
        if (openVision)
        {
            if (!CanOpenCaptureInVisionNow(entry, capture)) return;
            SelectedCapture = capture;
            OpenCaptureInVisionCommand.Execute(null);
            return;
        }
        SelectedCapture = capture;
        SelectedEvidenceTabIndex = ImagesTabIndex;
    }

    // ChangedSelection이 부른다. 같은 기록을 다시 보이면(목록 갱신 등) 고른 제품을 그대로 둔다.
    internal void NotifyHeadline()
    {
        var record = Selected?.Record;
        var keep = ReferenceEquals(_headlineRecord, record) ? _headlineProductId : null;
        _headlineRecord = record;
        _productRows = Products;
        _headlineProductId = record is null ? null
            : keep is not null && record.Products.Any(product => product.Id == keep) ? keep : RunResultHeadline.FirstNgProductId(record);
        RefreshNgCause();
        // 표 ItemsSource가 바뀌는 동안 DataGrid가 옛 선택을 지우며 null을 되써도 고른 제품을 잃지 않게, 행 알림이 끝난 뒤 선택을 알린다.
        _suppressProductRowWrite = true;
        try
        {
            foreach (var name in new[] { nameof(HeadlineTitle), nameof(HasHeadline), nameof(HeadlineStateText), nameof(HeadlineStateTone),
                         nameof(HeadlineStateTip), nameof(HeadlineGoalWarning), nameof(Kpis), nameof(ContextualKpis),
                         nameof(ProductRows), nameof(OutcomeSummary) }) OnPropertyChanged(name);
        }
        finally { _suppressProductRowWrite = false; }
        OnPropertyChanged(nameof(SelectedProductRow));
        OnPropertyChanged(nameof(HasSelectedProductRow));
        OnPropertyChanged(nameof(HasProductExitStep));
        NotifyProductTrace();
    }

    internal void RefreshNgCause()
    {
        var entry = Selected;
        var devices = DevicesOf(entry);
        _ngCause = entry is null ? null
            : RunResultHeadline.NgCause(entry.Record, _headlineProductId, entry.Number, RecipeOf(entry), entry.AppliedRecipe, id => RecordCameraName(entry, id));
        foreach (var name in new[] { nameof(HasNgCause), nameof(NgCauseTitle), nameof(NgCauseLines), nameof(NgCauseNotes), nameof(NgCauseNoteText), nameof(HasNgCauseNoteText), nameof(CanShowNgCapture), nameof(CanOpenNgCaptureInVision) }) OnPropertyChanged(name);
        _showNgCaptureCommand?.RaiseCanExecuteChanged();
        _openNgCaptureInVisionCommand?.RaiseCanExecuteChanged();
    }
}
