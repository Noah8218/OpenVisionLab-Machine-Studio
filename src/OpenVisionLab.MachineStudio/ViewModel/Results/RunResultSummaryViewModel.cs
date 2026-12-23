using OpenVisionLab.Machine.Extensibility;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Core.Verification;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 결과 오른쪽 "실행 결과" 칸(읽기 전용, A안 사용자 결정 2026-12-06). RunHistoryViewModel의 선택 기록(없으면 가장 최근 기록)을 따라
/// 실행 상태(+ 시뮬레이션 시간), 알람(멈춘 스텝 · 응답 대기 원인 · NG 배출 경로 경고와 조치 단추), 정답 대조(맞음 · 놓친 NG · 과검출 · 정답 출처),
/// 검증 목표(달성 수 · 미달 이유 · [검증 목표 정하기])를 다시 만든다. 제품별 판정 · NG인 이유 · 촬영 이미지는 가운데 결과 분석(RunHistoryViewModel)이 보인다.
/// 기록 값만 쓰며 새 데이터를 만들지 않는다.
/// 연관: RunHistoryViewModel(원천 · [결과 분석에서 보기]가 이 칸의 실행을 고른다), RunResultSummaryView(화면), MachineProjectDocument(정답 출처 이름 · 검증 목표, 선택).
/// </summary>
public sealed class RunResultSummaryViewModel : ViewModelBase, IDisposable
{
    private readonly RunHistoryViewModel? _history;
    private MachineRunRecord? _record;
    private int _number;

    private readonly Func<MachineProjectDocument?>? _project;

    // 응답 대기 원인 단추 콜백(MainViewModel이 연결, null이면 해당 단추는 보이지 않는다): 카메라 연동 설정 열기 · 켜 둔 조건이 지금도 켜져 있는지 · 그 조건 끄기.
    private readonly Action<string>? _openIntegration;
    private readonly Func<string, bool>? _isConditionStillOn;
    private readonly Action<string>? _disableCondition;
    // NG 판정 제품이 NG 자리가 아닌 배출 위치로 나간 경고 줄의 고치기 단추 콜백(유닛 id를 받는다, MainViewModel이 연결). canEdit는 실행 중이 아니고 편집할 수 있을 때 true.
    private readonly Action<string>? _addNgExit;
    private readonly Action<string>? _regenerate;
    private readonly Func<bool>? _canEdit;
    private readonly Action<string>? _addBranch;
    private readonly Func<MachineRunRecord, (string SequenceId, string StepId)?>? _findRunFault;
    private readonly Func<string, string, bool>? _openFaultStep;

    public RunResultSummaryViewModel(RunHistoryViewModel history, Func<MachineProjectDocument?>? project = null,
        Action<string>? openIntegration = null, Func<string, bool>? isConditionStillOn = null, Action<string>? disableCondition = null,
        Action<string>? addNgExit = null, Action<string>? regenerate = null, Func<bool>? canEdit = null,
        Func<MachineRunRecord, (string SequenceId, string StepId)?>? findRunFault = null, Func<string, string, bool>? openFaultStep = null,
        Action<string>? addBranch = null)
    {
        _history = history;
        _project = project;
        _openIntegration = openIntegration;
        _isConditionStillOn = isConditionStillOn;
        _disableCondition = disableCondition;
        _addNgExit = addNgExit;
        _regenerate = regenerate;
        _canEdit = canEdit;
        _findRunFault = findRunFault;
        _openFaultStep = openFaultStep;
        _addBranch = addBranch;
        FixLimitCommand = new RelayCommand(_ => { if (CauseWait is { } wait) _openIntegration?.Invoke(wait.CameraId); }, _ => _openIntegration is not null);
        DisableConditionCommand = new RelayCommand(_ => { if (CauseWait?.Condition is { } name) _disableCondition?.Invoke(name); RefreshWaitCondition(); }, _ => CanDisableWaitCondition);
        OpenFaultStepCommand = new RelayCommand(_ =>
        {
            if (RunFault is { } fault) _openFaultStep?.Invoke(fault.SequenceId, fault.StepId);
        }, _ => CanOpenFaultStep);
        history.PropertyChanged += OnHistoryChanged;
        history.Runs.CollectionChanged += OnRunsChanged;
        OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
        FollowHistory();
    }

    /// <summary>시험·단독 사용: 기록 하나를 직접 보인다.</summary>
    public RunResultSummaryViewModel(Func<MachineProjectDocument?>? project = null,
        Action<string>? openIntegration = null, Func<string, bool>? isConditionStillOn = null, Action<string>? disableCondition = null,
        Action<string>? addNgExit = null, Action<string>? regenerate = null, Func<bool>? canEdit = null)
    {
        _project = project;
        _openIntegration = openIntegration;
        _isConditionStillOn = isConditionStillOn;
        _disableCondition = disableCondition;
        _addNgExit = addNgExit;
        _regenerate = regenerate;
        _canEdit = canEdit;
        FixLimitCommand = new RelayCommand(_ => { if (CauseWait is { } wait) _openIntegration?.Invoke(wait.CameraId); }, _ => _openIntegration is not null);
        DisableConditionCommand = new RelayCommand(_ => { if (CauseWait?.Condition is { } name) _disableCondition?.Invoke(name); RefreshWaitCondition(); }, _ => CanDisableWaitCondition);
        OpenFaultStepCommand = new RelayCommand(_ => { }, _ => false);
    }

    // R5H2: 응답을 기다리다 사용자가 정지했거나 응답 제한을 넘겨 끝난 실행의 원인 줄은 첫 InspectionWaits 항목 기준이다. 옛 기록(null) · 빈 목록 · 끊김 항목은 원인 줄이 없다.
    // 요청이 만들어지기 전에 막힌 sendFailed(RequestId "")도 원인 줄을 가진다. 이때는 요청 · 기다린 시간 조각을 쓰지 않는다.
    private RunInspectionWaitRecord? CauseWait => _record?.InspectionWaits?.FirstOrDefault() is { End: RunInspectionWaitEnd.UserStop or RunInspectionWaitEnd.Limit or RunInspectionWaitEnd.SendFailed } wait ? wait : null;
    public bool HasInspectionWaitCause => CauseWait is not null;
    // 요청을 보내기 전에 막힌 경우(sendFailed)는 응답 제한이 원인이 아니므로 [응답 제한 고치기]를 보이지 않는다.
    public bool CanFixWaitLimit => CauseWait is { End: not RunInspectionWaitEnd.SendFailed };
    public string InspectionWaitCauseText
    {
        get
        {
            if (CauseWait is not { } wait) return string.Empty;
            var blocked = wait.End == RunInspectionWaitEnd.SendFailed;
            var parts = new List<string>();
            if (!blocked)
            {
                if (wait.RequestId.Length > 0) parts.Add(string.Format(CultureInfo.CurrentCulture, T("RunResult.Wait.Request"), wait.RequestId));
                parts.Add(string.Format(CultureInfo.CurrentCulture, T("RunResult.Wait.Waited"), wait.WaitedSeconds));
            }
            if (wait.LimitSeconds is { } limit) parts.Add(string.Format(CultureInfo.CurrentCulture, T("Alarm.BandCauseLimit"), limit.ToString("0.###", CultureInfo.CurrentCulture)));
            if (!string.IsNullOrEmpty(wait.LastState)) parts.Add(string.Format(CultureInfo.CurrentCulture, T("RunResult.Wait.LastState"), wait.LastState));
            parts.Add(string.Format(CultureInfo.CurrentCulture, T("RunResult.Wait.Condition"), wait.Condition is null ? T("RunResult.Wait.ConditionNone") : ConditionName(wait.Condition)));
            var causeKey = wait.End switch
            {
                RunInspectionWaitEnd.UserStop => "RunResult.Wait.CauseUserStop",
                RunInspectionWaitEnd.SendFailed => "RunResult.Wait.CauseSendFailed",
                _ => "RunResult.Wait.CauseLimit",
            };
            return T(causeKey) + " — " + string.Join(" · ", parts);
        }
    }

    // 끊김 알람은 기록의 어느 항목이든 있으면 한 줄로 보인다(결과 창 "알람:" 줄, 알람 띠와 같은 이름 키).
    public string InspectionWaitAlarmText
    {
        get
        {
            var ends = _record?.InspectionWaits?.Select(wait => wait.End).ToArray() ?? [];
            var nameKey = ends.Contains(RunInspectionWaitEnd.DisconnectDuring) ? "Alarm.Name.DisconnectDuring"
                : ends.Contains(RunInspectionWaitEnd.SendFailed) ? "Alarm.Name.DisconnectSendFailed" : null;
            return nameKey is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, T("RunResult.Wait.AlarmLine"), T(nameKey));
        }
    }
    public bool HasInspectionWaitAlarm => InspectionWaitAlarmText.Length > 0;

    // R6B0: 실행 확인 창의 "NG 샘플로 투입"으로 시작한 실행이면 결과 창 첫머리에 체크가 풀렸다는 한 줄(경고색 아님).
    public bool HasNgSampleLine => _record?.NgSampleInjected == true;
    public string? NgSampleLineText => HasNgSampleLine ? T("RunResult.NgSampleUsed") : null;

    // [이상 조건 끄기]는 기록의 조건이 지금도 켜져 있을 때만 보인다.
    public bool CanDisableWaitCondition => CauseWait?.Condition is { } name && _disableCondition is not null && _isConditionStillOn?.Invoke(name) == true;
    public ICommand FixLimitCommand { get; }
    public ICommand DisableConditionCommand { get; }
    public ICommand OpenFaultStepCommand { get; }
    public ICommand? SetGoalCommand { get; private set; }
    public ICommand? OpenAnalysisCommand { get; private set; }
    internal event Action? GoalFocusRequested;
    internal event Action<bool>? AnalysisFocusRequested;

    internal void AttachNavigation(ShellNavigationViewModel navigation, ICommand showEquipmentUnit)
    {
        SetGoalCommand = new RelayCommand(_ =>
        {
            if (GoalUnitId is not { } unitId) return;
            navigation.IsEquipmentWorkspace = true;
            if (!navigation.IsEquipmentWorkspace || !showEquipmentUnit.CanExecute(unitId)) return;
            showEquipmentUnit.Execute(unitId);
            GoalFocusRequested?.Invoke();
        });
        OpenAnalysisCommand = new RelayCommand(parameter =>
        {
            if (_history is null) return;
            navigation.IsResultsWorkspace = true;
            if (!navigation.IsResultsWorkspace) return;
            SelectShownRunInHistory();
            bool trace = parameter is RunOutcomeProductLink link && _history.OpenProductTrace(link.ProductIds);
            if (!trace)
            {
                _history.ClearProductTrace();
                _history.SelectedEvidenceTabIndex = 0;
            }
            AnalysisFocusRequested?.Invoke(trace);
        });
    }
    private (string SequenceId, string StepId)? RunFault => _record is { } record ? _findRunFault?.Invoke(record) : null;
    public bool CanOpenFaultStep => _openFaultStep is not null && RunFault is not null;
    public string FaultStepAlarmText => _record is { Faults.Count: > 0 } record
        ? string.Format(CultureInfo.CurrentCulture, T("RunResult.Wait.AlarmLine"), record.HeightAcquisitionFault is { } height
            ? ApprovedCameraInputPresentation.HeightFaultText(RunHistoryViewModel.LoadAppliedRecipe(record.AppliedRecipeJson), height)
            : record.Faults[0]) : string.Empty;
    // A안 알람 칸: 기록에 알람이 있으면 [수정할 곳 열기]를 열 수 없어도 알람 줄은 보인다. 끊김 알람 줄(InspectionWaitAlarmText)이 이미 있으면 같은 알람을 두 번 쓰지 않는다.
    public bool HasFaultLine => FaultStepAlarmText.Length > 0 && !HasInspectionWaitAlarm;
    /// <summary>알람 칸에 보일 것이 하나라도 있는지. 없으면 "없음"이 보인다.</summary>
    public bool HasAlarm => HasInspectionWaitAlarm || HasFaultLine || CanOpenFaultStep || HasInspectionWaitCause || HasNgRouteRows;

    /// <summary>라이브 이상 조건이 바뀐 뒤 MainViewModel이 불러 [이상 조건 끄기] 표시를 다시 계산한다.</summary>
    public void RefreshWaitCondition() => OnPropertyChanged(nameof(CanDisableWaitCondition));

    // R6B12: NG 판정 제품이 NG 자리가 아닌 배출 위치로 나갔으면 배출 위치마다 경고 한 줄과 고칠 단추 하나.
    public IReadOnlyList<RunResultNgRouteRow> NgRouteRows { get; private set; } = [];
    public bool HasNgRouteRows => NgRouteRows.Count > 0;

    /// <summary>편집 잠금이 풀리거나 걸리고, 고치기를 실행한 뒤 MainViewModel · 단추가 불러 단추 표시(편집 가능 여부, 넣기/다시 만들기)를 다시 계산한다.</summary>
    public void RefreshNgRoutes()
    {
        NgRouteRows = BuildNgRouteRows();
        OnPropertyChanged(nameof(NgRouteRows));
        OnPropertyChanged(nameof(HasNgRouteRows));
        OnPropertyChanged(nameof(HasAlarm));
    }

    // 판정 분기 여부는 RunCheckItemBuilder.AddMissingBranchChecks의 HasStep과 같은 뜻(그 유닛 시퀀스 어느 것이든 BranchInspection 스텝이 있음).
    private IReadOnlyList<RunResultNgRouteRow> BuildNgRouteRows()
    {
        var project = _project?.Invoke();
        if (_record is not { } record) return [];
        var applied = ProcessGoalDisplay.RecordedRecipe(record) ?? (_history is null ? project : null);
        if (applied is null) return [];
        var evidence = RunOutcomeEvidence.From(record, applied);
        var products = record.Products.ToLookup(product => product.Id, StringComparer.Ordinal);
        var canEdit = _canEdit?.Invoke() == true && project is not null && (_history is null || record.RecipeId == project.Id);
        var rows = new List<RunResultNgRouteRow>();
        foreach (var exit in evidence.Exits.Where(exit => exit.Route is "OK" or "COMMON" or "auto"))
        {
            var wrong = exit.ProductIds.SelectMany(id => products[id]).Where(product => product.Verdict == "NG").ToArray();
            if (wrong.Length == 0) continue;
            var unitId = wrong.Select(product => product.UnitId).FirstOrDefault(id => !string.IsNullOrEmpty(id)) ?? string.Empty;
            var hasBranch = applied.Sequences.Any(sequence => sequence.UnitId == unitId && sequence.Steps.Any(step => step is { Action: SequenceStepAction.BranchInspection }));
            var regenerate = (project ?? applied).Layouts.SelectMany(layout => layout.Components)
                .Any(part => part.Kind == LayoutComponentKind.ExitPosition && part.UnitId == unitId && part.MaterialRoute == "NG");
            var line = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, T("RunResult.NgRoute.Line"), wrong.Length, RunOutcomePresentation.ExitName(exit)));
            var addBranch = !hasBranch && canEdit && _addBranch is not null
                ? new RelayCommand(_ =>
                {
                    if (ReferenceEquals(_record, record) && ReferenceEquals(_project?.Invoke(), project) && _canEdit?.Invoke() == true)
                        _addBranch(unitId);
                })
                : null;
            var command = new RelayCommand(_ =>
            {
                if (!ReferenceEquals(_record, record) || _canEdit?.Invoke() != true
                    || _history is not null && _project?.Invoke()?.Id != project?.Id) return;
                (regenerate ? _regenerate : _addNgExit)?.Invoke(unitId);
                RefreshNgRoutes();
            });
            rows.Add(new RunResultNgRouteRow(line + " " + T(hasBranch ? "RunResult.NgRoute.Branch" : "RunResult.NgRoute.NoPath"), // TSV 읽기가 끝 공백을 Trim하므로 이음 공백을 여기서 넣는다
                T(regenerate ? "RunResult.NgRoute.Regenerate" : "R5ZM0.Fix.NgExit"), unitId, regenerate, canEdit && unitId.Length > 0, command, addBranch));
        }
        return rows;
    }

    // InspectionResponseMode 이름 → 화면 이름. 모르는 이름은 기록 그대로 보인다.
    private static string ConditionName(string name) => name switch
    {
        "AlwaysOk" => T("Verify.VisionModeAlwaysOk"),
        "AlwaysNg" => T("Verify.VisionModeAlwaysNg"),
        "ProcessingError" => T("Verify.VisionModeProcessingError"),
        "NoResponse" => T("Verify.VisionModeNoResponse"),
        "FormatError" => T("Verify.VisionModeFormatError"),
        "OtherRequest" => T("Verify.VisionModeOtherRequest"),
        "Duplicate" => T("Verify.VisionModeDuplicate"),
        "DisconnectDuringInspection" => T("Verify.VisionModeDisconnectDuring"),
        "NeverConnected" => T("Verify.VisionNeverConnected"),
        _ => name,
    };

    // R5T2: 하면(아래에서 위) 카메라가 하나라도 있으면 카메라 이름 뒤에 상면 · 하면을 붙인다. 없으면 이름 그대로. 저장 데이터는 바꾸지 않는다.
    // 이 칸은 A안(2026-12-06)부터 카메라 이름을 보이지 않는다. 아래 정적 함수는 가운데 결과 분석(RunHistoryViewModel)이 쓴다.
    /// <summary>기록 당시 레시피 문서로 만든 카메라 이름: 배치 부품 이름 규칙(<see cref="ScreenNames.Device(MachineProjectDocument?, string?)"/>)에 상면 · 하면 · 측면 꼬리.</summary>
    public static string CameraName(MachineProjectDocument recipe, string cameraId) =>
        CameraName(recipe.Devices, ScreenNames.Device(recipe, cameraId), cameraId);

    // 카메라 ID 대신 "이름 · 화면 태그"(ScreenNames.Device)에 상면 · 하면 · 측면 꼬리를 붙인다.
    public static string CameraName(IEnumerable<DeviceDefinition> devices, string cameraId)
    {
        var all = devices as IReadOnlyList<DeviceDefinition> ?? devices.ToArray();
        return CameraName(all, ScreenNames.Device(all, cameraId), cameraId);
    }

    private static string CameraName(IReadOnlyList<DeviceDefinition> all, string label, string cameraId)
    {
        var cameras = all.Where(d => d.Camera is not null).ToArray();
        // R5Z90: 측면 카메라는 상면 · 하면 구분과 상관없이 이름 뒤에 측면 방향을 붙인다.
        var sideKey = cameras.FirstOrDefault(d => d.Id == cameraId)?.Camera?.Geometry?.View switch
        {
            CameraViewDirection.Front => "S1F.SideFront",
            CameraViewDirection.Back => "S1F.SideBack",
            CameraViewDirection.Left => "S1F.SideLeft",
            CameraViewDirection.Right => "S1F.SideRight",
            _ => null,
        };
        if (sideKey is not null) return label + " " + OpenVisionLanguageService.T(sideKey);
        if (!cameras.Any(d => d.Camera!.Geometry?.View == CameraViewDirection.Bottom)) return label;
        var device = cameras.FirstOrDefault(d => d.Id == cameraId);
        if (device is null) return label;
        return label + " " + OpenVisionLanguageService.T(device.Camera!.Geometry?.View == CameraViewDirection.Bottom ? "R5T2.Side.Bottom" : "R5T2.Side.Top");
    }

    public bool HasRecord => _record is not null;
    public bool IsEmpty => _record is null;
    public string EmptyText => T("RunResult.Empty");
    // 화면 표기 규칙(2026-12-03): 실행은 "실행 #N · 시각"(목록 · 고르기 상자와 같은 ScreenNames.RunAt). 시작 시각이 없는 기록은 "실행 #N"만 쓴다.
    public string TitleText => _record is null ? T("RunResult.ViewTitle")
        : _record.StartedAtUtc == default ? ScreenNames.Run(_number) : ScreenNames.RunAt(_number, _record.StartedAtUtc);
    private ProcessGoalSummary _goal = ProcessGoalSummary.Empty;
    // R5G1: 정상 완료인데 검증 목표 미달 유닛이 있으면 상태 칸이 미달 개수를 말한다. 저장 값 · 판정 규칙은 그대로.
    public string StateText => _record is null ? string.Empty : _goal.HasFail ? _goal.StateText : T("RunHistory." + _record.Outcome);
    public string CompletionText => _record is null ? string.Empty : T("RunHistory." + _record.Outcome);
    public RunOutcomePresentation? OutcomeSummary { get; private set; }
    public bool IsGoalWarning => _goal.HasFail;
    /// <summary>머리 상태 표식의 뜻(RunResultHeadline.OutcomeTone). 표식은 글(StateText)을 함께 보이므로 색만으로 상태를 알리지 않는다.</summary>
    public OvlBadgeTone StateTone => RunResultHeadline.OutcomeTone(_record?.Outcome);

    /// <summary>실행 상태 칸의 시뮬레이션 시간 "시뮬레이션 시간 31.7 s"(제품이 2개 이상 배출되면 제품 1개당 평균을 붙인다, TimeText).</summary>
    public string SimTimeText => _record is null ? string.Empty : T("RunResult.SimTime") + " " + TimeText;

    // ── 정답 대조(A안): 맞음 · 놓친 NG · 과검출(CompareTruth, 가운데 요약 숫자 줄 · 실행 요약과 같은 값)과 정답 출처. ──
    private (int Known, int Hit, int Overkill, int Miss) _truth;
    public bool HasTruth => _truth.Known > 0;
    /// <summary>정답 대조 칸 제목: 정답이 있는 제품(고정 지그만 있는 실행은 이미지) 수를 함께 쓴다.</summary>
    public string TruthHeadText => _record is null || !HasTruth ? T("RunResult.Section.Truth")
        : string.Format(CultureInfo.CurrentCulture, T(IsFixedJigRun(_record) ? "RunResult.Truth.HeadImages" : "RunResult.Truth.Head"), _truth.Known);
    /// <summary>맞음 · 놓친 NG · 과검출 숫자(RunResultKpiStrip이 그린다). 놓친 NG가 있으면 bad, 과검출이 있으면 warn.</summary>
    public RunResultKpiSet TruthNumbers => new(!HasTruth ? [] :
    [
        new("Hit", T("RunResult.Truth.Hit"), _truth.Hit.ToString(CultureInfo.CurrentCulture), string.Format(CultureInfo.CurrentCulture, T("RunResult.Truth.HitTip"), _truth.Known)),
        new("Missed", T("RunResult.Kpi.Missed"), _truth.Miss.ToString(CultureInfo.CurrentCulture), string.Format(CultureInfo.CurrentCulture, T("RunResult.Kpi.MissedTip"), _truth.Known), _truth.Miss > 0 ? RunResultKpiTone.Bad : RunResultKpiTone.Normal),
        new("Overkill", T("RunResult.Kpi.Overkill"), _truth.Overkill.ToString(CultureInfo.CurrentCulture), string.Format(CultureInfo.CurrentCulture, T("RunResult.Kpi.OverkillTip"), _truth.Known), _truth.Overkill > 0 ? RunResultKpiTone.Warn : RunResultKpiTone.Normal),
    ]);
    /// <summary>"정답 출처: NG 샘플 계획(…)". 정답이 있는 제품이 없거나 출처를 모르면 빈 문자열.</summary>
    public string TruthSourceLine => HasTruth && TruthSourceText.Length > 0 ? string.Format(CultureInfo.CurrentCulture, T("RunResult.TruthSourceSuffix"), TruthSourceText) : string.Empty;
    public bool HasTruthSourceLine => TruthSourceLine.Length > 0;
    /// <summary>고정 지그만 있는 실행에서 정답과 판정이 다른 이미지 줄("파일: 정답 · 판정", 20줄까지). 그 밖의 실행은 빈 문자열(제품별 대조는 가운데 제품 표 [정답] 칸).</summary>
    public string TruthMismatchText => _record is { } record && IsFixedJigRun(record) ? FixedJigMismatchLines(record) : string.Empty;
    public bool HasTruthMismatch => TruthMismatchText.Length > 0;

    private RunHistoryEntry? HistoryEntry() => _record is { } record ? _history?.Runs.FirstOrDefault(entry => ReferenceEquals(entry.Record, record)) : null;

    /// <summary>[결과 분석에서 보기 →]: 이 칸이 보이는 실행(실행 기록 목록에 있을 때)을 가운데 결과 분석에서 고른다. 이미 고른 실행이면 그대로 둔다.</summary>
    public void SelectShownRunInHistory()
    {
        if (_history is { } history && HistoryEntry() is { } entry && !ReferenceEquals(history.Selected, entry)) history.Selected = entry;
    }

    // R5G1 · R496e: 결과 창 검증 목표 칸의 미달 · 확인 필요 유닛 "유닛 · 목표 · 이유" 줄.
    public string GoalWhyText => _goal.WhyLine.StartsWith(" — ", StringComparison.Ordinal) ? _goal.WhyLine[3..] : _goal.WhyLine;
    public bool HasGoalWhy => _goal.WhyLine.Length > 0;
    private string? _goalUnitId;
    private (int Total, int Pass, int Fail, int Review, string Why) _goalCount;
    /// <summary>
    /// 시안 v26 R15 · A안(2026-12-06): [검증 목표 정하기]가 여는 유닛. 처음 나온 미달 · 확인 필요 유닛, 모두 달성했으면 판정한 첫 유닛이다.
    /// A안은 목표를 모두 달성해도 [검증 목표 정하기]를 보인다(목표를 바꿀 자리로 가는 길).
    /// </summary>
    public string? GoalUnitId => _goalUnitId;
    public bool CanSetGoal => _goalUnitId is not null;
    /// <summary>검증 목표 칸 한 줄: "2개 중 2개 달성", 미달 · 확인 필요가 있으면 그 수를 붙인다. 판정한 유닛이 없으면 "검증 목표가 없습니다".</summary>
    public string GoalCountText => _record is null ? string.Empty
        : _goalCount.Total == 0 ? T("RunResult.Goal.None")
        : _goalCount.Fail + _goalCount.Review == 0 ? string.Format(CultureInfo.CurrentCulture, T("RunResult.Goal.Count"), _goalCount.Total, _goalCount.Pass)
        : string.Format(CultureInfo.CurrentCulture, T("RunResult.Goal.CountOpen"), _goalCount.Total, _goalCount.Pass, _goalCount.Fail, _goalCount.Review);
    // spec5 1711: 제품 2개 이상 배출 시 평균 표기.
    public string TimeText
    {
        get
        {
            if (_record is null) return string.Empty;
            var seconds = Math.Max(0, _record.EndedSimulationSeconds - _record.StartedSimulationSeconds);
            var exited = _record.Products.Count(p => p.State == "Exited");
            var text = string.Format(CultureInfo.CurrentCulture, "{0:0.##} s", seconds);
            return exited < 2 ? text : text + " · " + string.Format(CultureInfo.CurrentCulture, T("RunResult.TimePerProduct"), (seconds / exited).ToString("0.##", CultureInfo.CurrentCulture));
        }
    }
    public string VerdictText => _record is not { } record ? string.Empty
        : RunResultHeadline.VerdictLine(record, OutcomeSummary)
          + (record.ActualFeedCount is { } feed ? " · " + string.Format(CultureInfo.CurrentCulture, T("RunResult.FeedCount"), feed) : string.Empty);
    public string CaptureText => _record is null ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, T("RunResult.CaptureCount"), _record.Captures.Count, _record.Inspections.Count);
    /// <summary>정답 대조 한 줄 요약("정답 대조 — 정답 있는 제품 n개: 맞음 · 놓친 NG · 과검출" + 정답 출처). 정답 대조 칸의 도움말 · 읽기 이름이다.</summary>
    public string TruthSummaryText { get; private set; } = string.Empty;
    public string TruthSourceText { get; private set; } = string.Empty;

    public void Show(MachineRunRecord? record, int number)
    {
        _record = record;
        _number = number;
        var recorded = record is null ? null : ProcessGoalDisplay.RecordedRecipe(record);
        var project = recorded ?? (_history is null ? _project?.Invoke() : null);
        OutcomeSummary = record is null ? null : new(record, recorded);
        _goal = record is null ? ProcessGoalSummary.Empty : ProcessGoalDisplay.Build(record, project, recordedOnly: false);
        _goalCount = record is null ? (0, 0, 0, 0, string.Empty) : ProcessGoalDisplay.Count(record, project);
        _goalUnitId = record is null ? null : ProcessGoalDisplay.FirstReviewUnitId(record, project) ?? ProcessGoalDisplay.FirstUnitId(record, project);
        _truth = record is null ? (0, 0, 0, 0) : CompareTruth(record);
        TruthSourceText = record is null ? string.Empty : BuildTruthSource(record);
        TruthSummaryText = record is null ? string.Empty : Summarize(record);
        // 정답이 있는 제품이 없으면(TruthNoneSummary) 출처 글을 붙이지 않는다.
        if (record is not null && TruthSourceText.Length > 0 && HasTruth)
            TruthSummaryText += " · " + string.Format(CultureInfo.CurrentCulture, T("RunResult.TruthSourceSuffix"), TruthSourceText);
        NgRouteRows = BuildNgRouteRows();
        foreach (var name in new[] { nameof(NgRouteRows), nameof(HasNgRouteRows), nameof(HasRecord), nameof(IsEmpty), nameof(TitleText), nameof(StateText), nameof(CompletionText), nameof(OutcomeSummary), nameof(StateTone), nameof(IsGoalWarning),
                     nameof(SimTimeText), nameof(TimeText), nameof(VerdictText), nameof(CaptureText),
                     nameof(GoalWhyText), nameof(HasGoalWhy), nameof(GoalUnitId), nameof(CanSetGoal), nameof(GoalCountText),
                     nameof(TruthSummaryText), nameof(TruthSourceText), nameof(HasTruth), nameof(TruthHeadText), nameof(TruthNumbers), nameof(TruthSourceLine), nameof(HasTruthSourceLine), nameof(TruthMismatchText), nameof(HasTruthMismatch),
                     nameof(HasInspectionWaitCause), nameof(CanFixWaitLimit), nameof(InspectionWaitCauseText), nameof(HasInspectionWaitAlarm), nameof(InspectionWaitAlarmText), nameof(CanDisableWaitCondition), nameof(NgSampleLineText), nameof(HasNgSampleLine),
                     nameof(CanOpenFaultStep), nameof(FaultStepAlarmText), nameof(HasFaultLine), nameof(HasAlarm) })
            OnPropertyChanged(name);
    }

    /// <summary>NG로 판정한 촬영의 카메라 Id(중복 없이, 기록 순서). NG 카메라 칸의 원천.</summary>
    public static IReadOnlyList<string> NgCameraIds(IEnumerable<RunCaptureRecord> captures) =>
        captures.Where(c => c.Verdict == "NG").Select(c => c.CameraId).Distinct().ToArray();

    /// <summary>
    /// R5Z51 · R5ZF3: NG 판정에 기록된 측정값 "최대 높이 편차 mm"가 있을 때만 "최대 높이 편차 {값} mm · {Message}". 값은 다시 계산하지 않고 ResultJson의 InspectionEvidence 그대로다.
    /// 2D · OK · 그 측정값이 없는 판정은 null. 평면 기준 최대 편차 측정 종류는 앱에 없어 다루지 않는다.
    /// </summary>
    public static string? HeightNgReason(string? verdict, string? resultJson)
    {
        if (verdict != "NG" || string.IsNullOrEmpty(resultJson)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(resultJson);
            if (!document.RootElement.TryGetProperty("InspectionEvidence", out var evidence) || evidence.ValueKind != System.Text.Json.JsonValueKind.Object
                || !evidence.TryGetProperty("Metrics", out var metrics) || metrics.ValueKind != System.Text.Json.JsonValueKind.Object
                || !metrics.TryGetProperty("최대 높이 편차 mm", out var value) || !value.TryGetDouble(out var deviation)) return null;
            var message = evidence.TryGetProperty("Message", out var text) && text.ValueKind == System.Text.Json.JsonValueKind.String ? text.GetString() : null;
            return string.Format(CultureInfo.CurrentCulture, T("RunResult.HeightNgReason"), deviation.ToString("0.###", CultureInfo.InvariantCulture), message);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// R5ZS3: 높이맵 촬영(PixelFormat HeightMapFloat32LE, 폭×높이×4바이트 float 원본)이 하나라도 있으면 높이 색 범례 글을 만든다. 범위는 잰 값(유한값)의 전체 최소 ~ 최대 mm.
    /// 잰 값이 하나도 없으면 범위 없이 색 설명만 쓴다. 높이맵 촬영이 없으면 null. shortcut: 높이 단위는 mm로 적는다(기록의 Unit은 LU 표기, 변환 근거가 앱에 없음).
    /// </summary>
    // shortcut: 높이맵 촬영 전체 픽셀을 Show()에서 UI 스레드로 한 번 훑는다(범례는 기록 전체의 한 범위). 해상도가 큰 기록에서 느려지면 기록 저장 때 최소 · 최대를 같이 남기고 그 값을 쓴다.
    internal static string? HeightLegend(IEnumerable<RunCaptureRecord> captures)
    {
        var any = false;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var capture in captures)
        {
            if (capture.PixelFormat != "HeightMapFloat32LE" || capture.RawRaster is not null) continue;
            any = true;
            if (capture.Pixels is not { } bytes || capture.Width is not { } width || capture.Height is not { } height || (long)width * height * 4 != bytes.LongLength) continue;
            for (var offset = 0; offset < bytes.Length; offset += 4)
            {
                var value = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
                if (!float.IsFinite(value)) continue;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
        }
        if (!any) return null;
        return double.IsInfinity(min)
            ? T("RunResult.HeightLegendNoRange")
            : string.Format(CultureInfo.CurrentCulture, T("RunResult.HeightLegend"), min.ToString("0.###", CultureInfo.InvariantCulture), max.ToString("0.###", CultureInfo.InvariantCulture));
    }

    /// <summary>한 제품 촬영들의 이유 줄(NG 판정만, 줄바꿈으로 이음). 없으면 빈 문자열.</summary>
    // 기록 값 "COMMON"(공통 배출)은 표시 문구로 바꾸고, 그 밖의 값은 기록 그대로 보인다.
    public static string ExitRouteText(string? route) => route is null ? T("RunHistory.Missing") : route == "COMMON" ? T("RunHistory.ExitCommon") : route;

    public static string HeightNgReasons(IEnumerable<RunCaptureRecord> captures, Func<RunCaptureRecord, string>? captureLabel = null)
    {
        var shots = RunCaptureDisplay.InRecordedOrder(captures);
        return string.Join("\n", shots.Select(capture =>
        {
            var reason = capture.Verdict == "NG" ? ApprovedCameraInputPresentation.HeightResultText(capture) : null;
            reason ??= HeightNgReason(capture.Verdict, capture.ResultJson) ?? NotMeasurableReason(capture.ResultJson);
            return reason is not null && captureLabel is not null && shots.Count(shot => shot.ProductId == capture.ProductId && shot.CameraId == capture.CameraId) > 1
                ? captureLabel(capture) + " · " + reason : reason;
        }).Where(reason => reason is not null));
    }

    /// <summary>
    /// 2D 판정 불가 촬영(기록 ResultJson의 NotMeasurable: 이유 · 측정 영역 픽셀 수 · 필요 픽셀 수)의 이유 줄. "판정 불가 · 제품 측정 영역이 120 px라 …".
    /// NG가 아니므로 판정 칸은 비어 있고 이유 칸에만 보인다. 그 밖의 기록은 null.
    /// </summary>
    public static string? NotMeasurableReason(string? resultJson, bool brief = false)
    {
        if (string.IsNullOrEmpty(resultJson)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(resultJson);
            if (!document.RootElement.TryGetProperty("NotMeasurable", out var value) || value.ValueKind != System.Text.Json.JsonValueKind.Object
                || !value.TryGetProperty("Reason", out var reason) || reason.ValueKind != System.Text.Json.JsonValueKind.String) return null;
            int Pixels(string name) => value.TryGetProperty(name, out var number) && number.TryGetInt32(out var count) ? count : 0;
            return NotMeasurableText(reason.GetString(), Pixels("MeasurablePixels"), Pixels("RequiredPixels"), brief);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// 판정 불가 이유 코드와 픽셀 수를 화면 글로 바꾼다(NumericalCameraInput.MinMeasurablePixels 설명의 기준).
    /// brief는 판정 칸용 짧은 줄("판정 불가 · 제품 측정 영역 120 px, 최소 400 px 필요"). 모르는 코드는 null.
    /// </summary>
    public static string? NotMeasurableText(string? reason, int measurablePixels, int requiredPixels, bool brief = false)
    {
        var key = reason switch
        {
            "ProductTooFewPixels" => brief ? "RunResult.NotMeasurableBrief" : "RunResult.NotMeasurableTooSmall",
            "ProductFillsFieldOfView" => brief ? "RunResult.NotMeasurableFillsBrief" : "RunResult.NotMeasurableTooLarge",
            "LightingOutsideJudgmentRange" => brief ? "RunResult.NotMeasurableLightBrief" : "RunResult.NotMeasurableLight",
            _ => null
        };
        return key is null ? null : string.Format(CultureInfo.CurrentCulture, T(key),
            measurablePixels.ToString("N0", CultureInfo.CurrentCulture), requiredPixels.ToString("N0", CultureInfo.CurrentCulture));
    }


    // R251: 제품 정답 =그 제품 촬영 가운데 하나라도 NG면 NG, 모두 OK면 OK, 아니면 없음.
    internal static string? Truth(MachineRunRecord record, RunProductRecord product)
    {
        var truths = record.Captures.Where(c => c.ProductId == product.Id).Select(c => c.Truth).ToArray();
        if (truths.Contains("NG")) return "NG";
        return truths.Length > 0 && truths.All(t => t == "OK") ? "OK" : null;
    }

    // R277: 정답 출처 = 이미지 세트 정답(촬영의 ImageSetId + Truth) 및/또는 NG 샘플 계획(NgSample 제품의 촬영 Truth). 이름은 프로젝트에서 찾고 못 찾으면 Id/없음.
    private string BuildTruthSource(MachineRunRecord record)
    {
        var project = _project?.Invoke();
        var parts = new List<string>();
        var setIds = record.Captures.Where(c => !string.IsNullOrEmpty(c.ImageSetId) && c.Truth is not null).Select(c => c.ImageSetId!).Distinct().ToArray();
        if (setIds.Length > 0)
        {
            var names = setIds.Select(id => project?.ImageSets?.FirstOrDefault(s => s.Id == id)?.Name is { Length: > 0 } name ? name : id);
            parts.Add(string.Format(CultureInfo.CurrentCulture, T("RunResult.TruthSourceImageSet"), string.Join(", ", names)));
        }
        if (record.Products.Any(p => p.NgSample == true && record.Captures.Any(c => c.ProductId == p.Id && c.Truth is not null)))
        {
            var ruleKey = project?.MaterialFlow.NgSampleRule switch { NgSampleRule.Every3 => "Shell.Run.Dialog.NgEvery3", NgSampleRule.Random20 => "Shell.Run.Dialog.NgRandom20", _ => null };
            parts.Add(ruleKey is null ? T("RunResult.TruthSourceNgPlanNoName") : string.Format(CultureInfo.CurrentCulture, T("RunResult.TruthSourceNgPlan"), T(ruleKey)));
        }
        return string.Join(", ", parts);
    }

    // R5N2b: 투입 장치가 없는(모든 제품이 고정 지그) 실행은 촬영마다 이미지 1장씩 판정하므로 제품이 아니라 이미지마다 세고, 정답과 판정이 다른 이미지를 "파일: 정답 · 판정"으로 나열한다.
    // shortcut: 어긋난 이미지 줄은 20장까지만 보이고 나머지는 "…"로 줄인다. 더 보여야 하면 표를 따로 만든다.
    private static bool IsFixedJigRun(MachineRunRecord record) =>
        record.Products.Count > 0 && record.Products.All(p => p.IdentityKind != "Instance");

    /// <summary>
    /// 정답 대조 수. 고정 지그만 있는 실행은 정답이 붙은 촬영 이미지마다, 그 밖의 실행은 정답이 있는 제품마다 센다.
    /// 결과 창 "정답 대조" 줄과 실행 요약의 미검 · 과검 표시(RunHistoryViewModel.SessionRunProductText)가 같은 값을 쓴다.
    /// </summary>
    internal static (int Known, int Hit, int Overkill, int Miss) CompareTruth(MachineRunRecord record)
    {
        var pairs = IsFixedJigRun(record)
            ? record.Captures.Where(c => c.Truth is not null).Select(c => (Truth: c.Truth, c.Verdict)).ToArray()
            : record.Products.Select(p => (Truth: Truth(record, p), p.Verdict)).Where(x => x.Truth is not null).ToArray();
        return (pairs.Length, pairs.Count(x => x.Truth == x.Verdict),
            pairs.Count(x => x.Truth == "OK" && x.Verdict == "NG"), pairs.Count(x => x.Truth == "NG" && x.Verdict == "OK"));
    }

    private static string SummarizeFixedJig(MachineRunRecord record)
    {
        if (!record.Captures.Any(c => c.Truth is not null)) return T("RunResult.TruthNoneSummary");
        var (known, hit, overkill, miss) = CompareTruth(record);
        var text = string.Format(CultureInfo.CurrentCulture, T("V26Ver.TruthSummaryFixed"), known, hit, overkill, miss);
        var lines = FixedJigMismatchLines(record);
        return lines.Length == 0 ? text : text + "\n" + lines;
    }

    // 정답과 판정이 다른 이미지 줄("파일: 정답 · 판정"), 20줄까지 보이고 나머지는 "…". 없으면 빈 문자열.
    private static string FixedJigMismatchLines(MachineRunRecord record)
    {
        var lines = record.Captures.Where(c => c.Truth is not null && c.Truth != c.Verdict).Take(21).Select(c => string.Format(CultureInfo.CurrentCulture, T("RunResult.TruthMismatchLine"),
            System.IO.Path.GetFileName(c.SourceRelativePath ?? string.Empty) is { Length: > 0 } file ? file : c.ImageSetItemIndex is { } index ? "#" + (index + 1).ToString(CultureInfo.CurrentCulture) : c.AcquisitionId, c.Truth, c.Verdict ?? T("RunHistory.Missing"))).ToList();
        return lines.Count == 0 ? string.Empty : string.Join("\n", lines.Take(20)) + (lines.Count > 20 ? "\n…" : string.Empty);
    }

    private static string Summarize(MachineRunRecord record)
    {
        if (IsFixedJigRun(record)) return SummarizeFixedJig(record);
        var (known, hit, overkill, miss) = CompareTruth(record);
        if (known == 0) return T("RunResult.TruthNoneSummary");
        return string.Format(CultureInfo.CurrentCulture, T("V26Ver.TruthSummary"), known, hit, overkill, miss);
    }

    private void FollowHistory()
    {
        if (_history is null) return;
        var entry = _history.Selected ?? _history.Runs.FirstOrDefault();
        // 번호는 RunHistoryEntry.Number(오래된 기록부터 1)와 같은 값이다. 목록 카드 · 삭제 확인 · 제품 번호가 같은 번호를 쓴다.
        Show(entry?.Record, entry is null ? 0 : _history.Runs.Count - _history.Runs.IndexOf(entry));
    }

    private void OnHistoryChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(RunHistoryViewModel.Selected)) FollowHistory(); }
    private void OnRunsChanged(object? sender, NotifyCollectionChangedEventArgs e) => FollowHistory();
    private void OnLanguageChanged(object? sender, EventArgs e) => FollowHistory();
    private static string T(string key) => OpenVisionLanguageService.T(key);

    public void Dispose()
    {
        if (_history is null) return;
        _history.PropertyChanged -= OnHistoryChanged;
        _history.Runs.CollectionChanged -= OnRunsChanged;
        OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
    }
}


public sealed record RunResultNgRouteRow(string Text, string ButtonText, string UnitId, bool IsRegenerate, bool CanFix, ICommand FixCommand,
    ICommand? AddBranchCommand = null)
{
    public bool CanAddBranch => CanFix && AddBranchCommand is not null;
}


/// <summary>유닛별 검증 목표 판정을 모은 표시용 값. FailCount = 미달 유닛 수, NoVerdictCount = 미달 문구에 센 "판정 없음" 제품 수.</summary>
public sealed record ProcessGoalSummary(int FailCount, int NoVerdictCount, string WhyLine)
{
    public static readonly ProcessGoalSummary Empty = new(0, 0, string.Empty);
    public bool HasFail => FailCount > 0;
    public string StateText => NoVerdictCount > 0
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5G1.StateFailNoVerdict"), FailCount, NoVerdictCount)
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5G1.StateFail"), FailCount);
}

/// <summary>실행 기록과 프로젝트로 유닛마다 ProcessGoalEvaluator를 불러 R5G1 · R496e 표시값을 만든다(시안 goalInfo · r496GoalWhy).</summary>
public static class ProcessGoalDisplay
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MachineRunRecord, RecordedProject> RecordedProjects = new();

    internal static MachineProjectDocument? RecordedRecipe(MachineRunRecord record) => RecordedProjects
        .GetValue(record, run => new RecordedProject(RunHistoryViewModel.LoadAppliedRecipe(run.AppliedRecipeJson))).Recipe;

    private sealed record RecordedProject(MachineProjectDocument? Recipe);

    public static ProcessGoalSummary Build(MachineRunRecord record, MachineProjectDocument? project = null, bool recordedOnly = true)
    {
        if (recordedOnly) project = RecordedRecipe(record);
        if (project is null) return ProcessGoalSummary.Empty;
        var items = Evaluate(record, project);
        var bad = items.Where(item => item.Result.State == ProcessGoalState.Fail).ToList();
        var noVerdict = bad.Sum(item => item.Result.MissingVerdictCount);
        var why = Explain(items);
        return new(bad.Count, noVerdict, why);
    }

    /// <summary>시안 processGoalReport 요약 개수: 검증 목표(유닛) 수 · 달성 · 미달 · 확인 필요(나머지)와 미달 이유 한 줄.</summary>
    internal static (int Total, int Pass, int Fail, int Review, string Why) Count(MachineRunRecord record, MachineProjectDocument? project)
    {
        if (project is null) return (0, 0, 0, 0, string.Empty);
        var items = Evaluate(record, project);
        int pass = items.Count(item => item.Result.State == ProcessGoalState.Pass), fail = items.Count(item => item.Result.State == ProcessGoalState.Fail);
        var why = Explain(items);
        return (items.Count, pass, fail, items.Count - pass - fail, why);
    }

    /// <summary>시안 v26 R15: 결과 창 [검증 목표 정하기]가 열 유닛. 판정 순서(스테이션 · 유닛 순)에서 처음 달성하지 못한 유닛이다.</summary>
    internal static string? FirstReviewUnitId(MachineRunRecord record, MachineProjectDocument? project)
    {
        if (project is null) return null;
        var units = EvaluatedUnits(record, project);
        var items = Evaluate(record, project);
        for (int index = 0; index < items.Count; index++)
            if (items[index].Result.State != ProcessGoalState.Pass) return units[index].Id;
        return null;
    }

    /// <summary>A안(2026-12-06) [검증 목표 정하기]의 기본 유닛: 판정 순서(스테이션 · 유닛 순)의 첫 유닛. 판정한 유닛이 없으면 null.</summary>
    internal static string? FirstUnitId(MachineRunRecord record, MachineProjectDocument? project) =>
        project is null ? null : EvaluatedUnits(record, project).FirstOrDefault()?.Id;

    private static List<MachineUnitDefinition> EvaluatedUnits(MachineRunRecord record, MachineProjectDocument project,
        IReadOnlySet<string>? inspectionUnits = null)
    {
        inspectionUnits ??= GoalInspectionUnits(record, project);
        return project.Stations.SelectMany(station => station.Units)
            .Where(unit => unit.Goal is { UserSet: true } or { Kind: "axis" }
                || (unit.Goal is not null || record.Products.Any(product => product.UnitId == unit.Id))
                    && (inspectionUnits.Contains(unit.Id)
                        || unit.Goal is { Kind: "common" or "transfer" } && project.Sequences.Any(sequence => sequence.UnitId == unit.Id
                            && sequence.Steps.Any(step => step.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece))
                            && record.Products.Any(product => product.UnitId == unit.Id)))
            .ToList();
    }

    private static IReadOnlySet<string> GoalInspectionUnits(MachineRunRecord record, MachineProjectDocument project)
    {
        var units = RunOutcomeEvidence.InspectionUnits(record, project).ToHashSet(StringComparer.Ordinal);
        if (!RunOutcomeEvidence.From(record, RecordedRecipe(record)).HasArchivedOkWithoutEvidence)
            units.UnionWith(record.Products.Where(product => product.Verdict is "OK" or "NG").Select(product => product.UnitId).OfType<string>());
        units.UnionWith(record.Captures.Where(capture => capture.Verdict is "OK" or "NG").Select(capture => capture.SequenceLocation?.UnitId).OfType<string>());
        return units;
    }

    private static string Explain(List<(string UnitName, string GoalLabel, bool UserSet, ProcessGoalResult Result)> items)
    {
        var coverage = items.Select(item => item.Result.ProductCoverage).FirstOrDefault(value => value is not null);
        var unitResults = items.Where(item => item.Result.ProductCoverage is null).ToList();
        var why = unitResults.Any(item => item.Result.State != ProcessGoalState.Pass)
            ? ProcessGoalEvaluator.WhyLine(unitResults, OpenVisionLanguageService.Tr) : string.Empty;
        if (coverage is null) return why;

        var key = coverage.LedgerProductCount.HasValue ? "RunResult.Coverage.Observed" : "RunResult.Coverage.Legacy";
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key),
            coverage.ActualFeedCount, coverage.RecordedProductCount, coverage.LedgerProductCount);
        if (coverage.DuplicateProductRecordCount + coverage.DuplicateLedgerIdCount > 0)
            text += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(
                coverage.LedgerProductCount.HasValue ? "RunResult.Coverage.Duplicates" : "RunResult.Coverage.LegacyDuplicates"),
                coverage.DuplicateProductRecordCount, coverage.DuplicateLedgerIdCount);
        return " — " + text + why;
    }

    private static List<(string UnitName, string GoalLabel, bool UserSet, ProcessGoalResult Result)> Evaluate(MachineRunRecord record, MachineProjectDocument project)
    {
        // 유닛을 거르는 조건은 EvaluatedUnits와 같아야 한다(FirstReviewUnitId가 같은 순번으로 유닛 ID를 찾는다).
        var items = new List<(string UnitName, string GoalLabel, bool UserSet, ProcessGoalResult Result)>();
        var inspectionUnits = GoalInspectionUnits(record, project);
        foreach (var unit in EvaluatedUnits(record, project, inspectionUnits))
        {
            var sequences = project.Sequences.Where(sequence => sequence.UnitId == unit.Id).ToArray();
            var routes = new Dictionary<string, string?>();
            foreach (var part in project.Layouts.SelectMany(layout => layout.Components).Where(part => part.Kind == LayoutComponentKind.ExitPosition && part.UnitId == unit.Id))
                routes[part.Id] = part.MaterialRoute;
            var shape = ProcessGoalEvaluator.Shape(sequences.SelectMany(sequence => sequence.Steps), routes);
            var inspectionExpected = inspectionUnits.Contains(unit.Id);
            var result = unit.Goal is { Kind: "axis", Axis: { } axisId }
                ? EvaluateAxisGoal(record, unit, sequences, axisId)
                : ProcessGoalEvaluator.Evaluate(record, unit, shape: shape, inspectionExpected: inspectionExpected);
            var userSet = unit.Goal?.UserSet == true;
            var label = userSet || unit.Goal is null || unit.Goal.Kind == "axis" ? Label(unit.Goal)
                : !inspectionExpected ? OpenVisionLanguageService.T("R5D0b.Label.Transfer") : AutoLabel(shape);
            items.Add((unit.Name, label, userSet, result));
        }
        return items;
    }

    private static ProcessGoalResult EvaluateAxisGoal(MachineRunRecord record, MachineUnitDefinition unit, SequenceDefinition[] sequences, string axisId)
    {
        if (record.Outcome != "Completed") return ProcessGoalEvaluator.Evaluate(record, unit);
        var sequenceIds = sequences.Select(sequence => sequence.Id).ToHashSet(StringComparer.Ordinal);
        var positions = (record.ConditionSteps ?? []).Where(step => step.End == RunConditionStepEnd.Completed
            && step.AxisPosition is { Target: not null } position && position.AxisId == axisId && sequenceIds.Contains(position.RootSequenceId))
            .OrderBy(step => step.EndTime).Select(step => step.AxisPosition!).DistinctBy(position => position.MotionOrdinal).ToArray();
        var roots = positions.Select(position => position.RootSequenceId).Distinct(StringComparer.Ordinal).ToArray();
        if (roots is [var root] && record.AxisSequenceCycles?.GetValueOrDefault(root) is > 0 and var cycles)
            return ProcessGoalEvaluator.Evaluate(record, unit, positions.Select(position => position.Observed).ToArray(), cycles);
        return new(ProcessGoalState.Unverified, OpenVisionLanguageService.T("RunOutcome.AxisCompletionUnknown"));
    }

    private static string AutoLabel(ProcessGoalShape shape) => OpenVisionLanguageService.T("R5D0b.Auto." + shape);

    // 시안 processGoalLabel. 사용자가 정한 공통 배출은 "한 배출 위치로 모두 나감"으로 부른다(R5D0).
    private static string Label(UnitProcessGoalDefinition? goal) => goal?.Kind switch
    {
        "axis" => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D0b.Label.Axis"), string.Join(" → ", (goal.Positions ?? []).Select(value => value.ToString("R", CultureInfo.InvariantCulture)))),
        "transfer" => OpenVisionLanguageService.T("R5D0b.Label.Transfer"),
        "common" => OpenVisionLanguageService.T("R5D0b.Label.Common"),
        "sort" => OpenVisionLanguageService.T("R5D0b.Label.Sort"),
        _ => OpenVisionLanguageService.T("R5D0b.Label.None"),
    };
}
