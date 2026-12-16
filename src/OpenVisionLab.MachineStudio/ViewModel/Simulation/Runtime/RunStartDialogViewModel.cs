using System.Collections.Specialized;
using System.ComponentModel;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Workpieces;
using System.Windows.Input;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>사용자가 누른 실행 방식. 대화상자는 이 방식을 주 단추로 보인다.</summary>
public enum RunStartKind { OneCycle, AsConfigured, RecordTiming, NewCycleAfterReset, Continuous }

/// <summary>대화상자 결과. Alternate는 보조 단추(다른 방식)를 눌러 시작한 경우다. FixedThenRun은 시작 전 차단 창(오류)에서 고쳐 오류가 0이 된 경우로, 시작하지 않고 호출자가 점검을 다시 해 실행 시작 흐름을 이어 간다(R5H3).</summary>
public enum RunStartChoiceKind { Cancel, AsRequested, Alternate, FixedThenRun, ChangeSettings }

/// <summary>"자세히" 안의 한 줄(항목 이름 · 실제 값 · 선택 설명).</summary>
public sealed record RunStartDetailRow(string Label, string Value, string? Note = null)
{
    internal bool IsRecipeChange { get; init; }
}

/// <summary>NG를 낼 카메라 후보(값 = 카메라 Id, 표시 = 이름).</summary>
public sealed record RunStartCameraOption(string Id, string Name);

/// <summary>화면에 보일 값. CheckHeadline이 null이면 확인할 항목이 없다(초록 결과 줄). NgCameras는 NG 카메라 콤보 후보다. CheckList가 있으면 점검 항목 행과 고칠 단추를 보이고, 고친 뒤 머리 줄은 목록을 따른다.
/// ConditionLines는 켜 둔 이상 조건 한 줄씩(null = 이상 조건 정보 없음, 빈 목록 = 없음), DelayWarningText는 응답 지연 경고 줄, ClearConditions는 [이상 조건 모두 해제]가 부르는 동작이다.
/// ImageSetNoteText는 큰 단추 아래 "세트 n장 중 1장만 씁니다" 줄(null = 숨김), OpenFaultTest는 자세히 안 [이상 조건 시험 열기]가 부르는 동작(null = 단추 숨김)이다.
/// NgSampleSynthNote는 NG 샘플 체크 상자 아래 "NG 샘플 차례는 합성 결함 이미지로 촬영합니다(카메라 이름)" 줄(null = 숨김)이다.</summary>
public sealed record RunStartRequest(RunStartKind Kind, string PrimaryText, string? AlternateText, string TargetText, string MethodText,
    string? CheckHeadline, IReadOnlyList<RunStartDetailRow> Details, IReadOnlyList<RunStartCameraOption>? NgCameras = null,
    RunCheckListViewModel? CheckList = null, IReadOnlyList<string>? ConditionLines = null, string? DelayWarningText = null, Action? ClearConditions = null,
    string? ImageSetNoteText = null, Action? OpenFaultTest = null, RunStartExternalTrigger? ExternalTrigger = null,
    RunStartEachNote? EachNote = null, RunStartDelayLimitNote? DelayLimit = null, string? NgSampleSynthNote = null,
    Func<IReadOnlyList<RunStartDetailRow>?>? RefreshDetails = null, bool AllowSettingsChange = false, bool AllowNgSample = true);

/// <summary>RunStartConditionLines.DelayLimit의 결과(순수 값). LimitFix가 null이면 [응답 제한을 n s로]가 없고, CanResetDelay가 false면 [응답 지연을 기본값으로]가 없다.</summary>
public sealed record RunStartDelayLimit(string CameraId, double DelaySeconds, int LimitSeconds, OpenVisionLab.Machine.Simulation.Readiness.RunCheckFix? LimitFix, bool CanResetDelay);

/// <summary>spec5 R499 ①: 응답 지연이 응답 제한 이상일 때의 경고 줄과 단추 둘. 단추 글자가 null이면 그 단추는 없다.
/// SetLimit은 insp.timeout을 레시피 수정 1건(Ctrl+Z)으로 바꿔 바꿨으면 true(편집 잠금이면 false), ResetDelay는 이상 조건 지연을 기본값으로 돌린다(레시피는 그대로).</summary>
public sealed record RunStartDelayLimitNote(string Text, string? LimitButtonText = null, Func<bool>? SetLimit = null, string? ResetButtonText = null, Action? ResetDelay = null);

/// <summary>spec5 R5ZD1: 시퀀스에 외부 트리거를 기다리는 스텝이 있을 때 창 맨 위 줄의 값. Auto는 레시피의 자동 전송(기본 true) 여부,
/// SetAutoTrigger는 레시피 수정 1건(Ctrl+Z)으로 바꾸고 바꿨으면 true(편집 잠금이면 false)를 돌려주는 동작(MainViewModel.SetAutoTrigger, 외부 트리거 대기 띠도 같은 동작을 쓴다), SendTrigger는 [트리거 입력 보내기](null = 단추 비활성)다.</summary>
public sealed record RunStartExternalTrigger(bool Auto, Func<bool, bool> SetAutoTrigger, Action? SendTrigger = null);

/// <summary>spec5 R5ZW3 · R6B18 · R281: NG 카메라가 "카메라마다 차례로"일 때 창 첫머리 한 줄. FeedTo가 있으면 [투입 n개로] 단추를 두고, SetFeed는 레시피 투입 수량 수정 1건(Ctrl+Z)으로 바꿔 바꿨으면 true(편집 잠금이면 false)를 돌려준다.</summary>
public sealed record RunStartEachNote(string Text, int? FeedTo = null, Func<int, bool>? SetFeed = null, string? ButtonText = null);

/// <summary>"카메라마다 차례로" 안내의 카메라 수 · 최소 투입 수 · 문구를 레시피에서 만드는 순수 함수(spec5 1096 · 2049).</summary>
public static class RunStartEachNoteBuilder
{
    /// <summary>촬영 스텝 대상 카메라 id(스텝 순서, 중복 제외). 검사 안 함(None) 카메라는 판정을 남기지 않아 뺀다(MachineProjectRuntimeCompiler의 InspectionCameraIds와 같은 기준).</summary>
    public static IReadOnlyList<string> CameraIds(OpenVisionLab.Machine.Core.Projects.MachineProjectDocument project)
    {
        var noJudgment = project.Devices.Where(device => device.Camera?.Inspection?.Provider == OpenVisionLab.Machine.Core.Devices.CameraInspectionProvider.None).Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        return project.Sequences.Where(sequence => sequence.UnitId is not null).SelectMany(sequence => sequence.Steps ?? [])
            .Where(step => step is not null && step.Action == OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.WaitVisionResult && !noJudgment.Contains(step.TargetId))
            .Select(step => step.TargetId).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>"@each"이고 카메라가 2대 이상일 때만. 규칙 없음 · 투입 수 미정(무제한) · 투입이 이미 충분하면 null.</summary>
    public static RunStartEachNote? Build(OpenVisionLab.Machine.Core.Projects.MaterialFlowDefinition flow, int cameraCount, Func<int, bool>? setFeed)
    {
        if (!MaterialFlowRuntimeProviders.IsAvailable || flow.NgCameraId != OpenVisionLab.Machine.Core.Projects.MaterialFlowDefinition.EachCamera || !flow.Enabled || cameraCount < 2) return null;
        var rule = flow.NgSampleRule ?? OpenVisionLab.Machine.Core.Projects.NgSampleRule.None;
        if (rule == OpenVisionLab.Machine.Core.Projects.NgSampleRule.Random20) return new RunStartEachNote(OpenVisionLanguageService.T("R281.EachRandom"));
        if (MaterialFlowRuntimeProviders.MinFeedForEachCamera(rule, cameraCount) is not { } min || flow.TotalFeedCount is not { } feed || feed >= min) return null;
        return new RunStartEachNote(string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R281.EachMinFeed"), min, cameraCount), min, setFeed);
    }

    /// <summary>
    /// 실행 시작 확인 창 첫머리 줄(시안 r5r10Top의 R5ZW3 · R6B18). NG 샘플이 3개마다이고 촬영 카메라가 2대 이상인데 설정 투입 수가
    /// 3 × 카메라 수보다 적을 때만 원인 문구와 [n개로](카메라마다 차례로) 또는 [투입 n개로](그 밖의 NG 카메라 설정) 단추를 만든다.
    /// 1사이클 · 타이밍 기록(제품 1개)과 연속 실행에는 만들지 않는다. 실행 설정 창의 안내(R281)는 Build가 맡는다.
    /// </summary>
    public static RunStartEachNote? BuildForRunStart(OpenVisionLab.Machine.Core.Projects.MaterialFlowDefinition flow, int cameraCount, RunStartKind kind, Func<int, bool>? setFeed)
    {
        if (kind is RunStartKind.OneCycle or RunStartKind.RecordTiming or RunStartKind.Continuous || !flow.Enabled || cameraCount < 2) return null;
        if (cameraCount > 33 || MaterialFlowRuntimeProviders.MinFeedForEachCamera(flow.NgSampleRule ?? OpenVisionLab.Machine.Core.Projects.NgSampleRule.None, cameraCount) is not { } need
            || flow.TotalFeedCount is not { } feed || feed >= need) return null;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        return flow.NgCameraId == OpenVisionLab.Machine.Core.Projects.MaterialFlowDefinition.EachCamera
            ? new RunStartEachNote(string.Format(culture, OpenVisionLanguageService.T("R5ZW3.FeedNote"), cameraCount, need, feed), need, setFeed,
                string.Format(culture, OpenVisionLanguageService.T("R5ZW3.FeedButton"), need))
            : new RunStartEachNote(string.Format(culture, OpenVisionLanguageService.T("R6B18.FeedNote"), need, feed), need, setFeed,
                string.Format(culture, OpenVisionLanguageService.T("R6B18.FeedButton"), need));
    }
}

/// <summary>대화상자가 돌려주는 선택. SkipConfirmNextTime이면 호출자가 ConfirmBeforeRun을 끈다. NgSample · NgCameraId는 이번 제품을 NG 샘플로 투입하는 선택(카메라 null = 전부)이다.</summary>
public sealed record RunStartChoice(RunStartChoiceKind Kind, bool SkipConfirmNextTime, bool NgSample = false, string? NgCameraId = null)
{
    public static RunStartChoice Cancelled { get; } = new(RunStartChoiceKind.Cancel, false);
}

/// <summary>
/// 역할: "실행 시작 확인" 창의 표시 값(결과 줄 · 단추 문구 · 꺼 둔 항목)과 선택 결과를 창 없이 만든다.
/// 흐름: MainViewModel이 만든 RunStartRequest를 받아 속성으로 풀고, 단추 명령과 점검 결과가 Choice를 정한 뒤 창에 닫기를 요청한다.
/// 상태: 요청과 "다음부터 바로 시작" 체크 · NG 샘플 체크 · NG 카메라 선택, 마지막 선택(기본 취소)을 보관한다. NG 두 항목은 제품 1개 요청(1사이클 · 타이밍 기록)에서만 보이고 켜진다. 실행 설정 항목은 아직 원천이 없어 꺼 둔다.
/// 연관 클래스: MainViewModel(요청 생성 · 선택 반영), MainMessageDialogHost(창 생성 · Owner · 모달), RunStartDialogView(표시).
/// </summary>
public sealed class RunStartDialogViewModel : ViewModelBase, IDisposable
{
    private readonly RunStartRequest _request;
    private IReadOnlyList<RunStartDetailRow> _details;
    private bool _skipConfirmNextTime;
    private bool _ngSample;
    private int _ngCameraIndex;
    private bool _conditionsCleared;
    private ICommand? _clearConditionsCommand;

    public RunStartDialogViewModel(RunStartRequest request)
    {
        _request = request;
        _details = request.Details;
        _triggerAuto = request.ExternalTrigger?.Auto ?? true;
        ChooseCommand = new RelayCommand(parameter =>
        {
            if (parameter is RunStartChoiceKind kind) Finish(kind);
        }, parameter => parameter is RunStartChoiceKind kind && (kind != RunStartChoiceKind.ChangeSettings || IsChangeSettingsEnabled));
        if (request.CheckList is not { } list) return;
        list.PropertyChanged += OnChecksChanged;
        list.Rows.CollectionChanged += OnRowsChanged;
        list.NavigationRequested += OnTargetOpened;
    }

    internal event Action<bool>? CloseRequested;
    public ICommand ChooseCommand { get; }

    public void Dispose()
    {
        if (CheckList is not { } list) return;
        list.PropertyChanged -= OnChecksChanged;
        list.Rows.CollectionChanged -= OnRowsChanged;
        list.NavigationRequested -= OnTargetOpened;
    }

    private void OnTargetOpened(object? sender, RunCheckFix fix) => Finish(RunStartChoiceKind.Cancel);

    private void OnChecksChanged(object? sender, PropertyChangedEventArgs args)
    {
        RaiseCheckSummaryChanged();
        OnPropertyChanged(nameof(HasVisibleFix));
        OnPropertyChanged(nameof(IsStartPrimary));
        OnPropertyChanged(nameof(IsBlockingResolved));
        if (args.PropertyName == nameof(RunCheckListViewModel.IsBlockingResolved) && IsBlockingResolved)
            Finish(RunStartChoiceKind.FixedThenRun);
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        RaiseCheckSummaryChanged();
        OnPropertyChanged(nameof(HasVisibleFix));
        OnPropertyChanged(nameof(IsStartPrimary));
        RefreshDetails();
    }

    private void Finish(RunStartChoiceKind kind)
    {
        Choose(kind);
        CloseRequested?.Invoke(kind != RunStartChoiceKind.Cancel);
    }

    private void RaiseCheckSummaryChanged() { OnPropertyChanged(nameof(ResultText)); OnPropertyChanged(nameof(HasChecks)); }

    /// <summary>점검 항목 행 · 고치기 결과 문구를 보이는 목록. 항목이 없었던 창이면 null.</summary>
    public RunCheckListViewModel? CheckList => _request.CheckList;

    /// <summary>점검 오류가 있어 시작할 수 없는 차단 창이면 true. 시작 단추 · NG 샘플 · "다음부터 바로 시작" 줄을 숨기고 취소만 남긴다(spec5 1462).</summary>
    public bool IsBlocking => _request.CheckList is { Mode: RunCheckListMode.Blocking };
    public bool IsCheckOnly => _request.CheckList is { Mode: RunCheckListMode.CheckOnly };
    public bool ShowStartControls => !IsBlocking && !IsCheckOnly;

    /// <summary>차단 창에서 고쳐 오류가 0이 되면 true. 창은 이때 FixedThenRun으로 닫는다.</summary>
    public bool IsBlockingResolved => _request.CheckList?.IsBlockingResolved ?? false;

    public string TitleText => OpenVisionLanguageService.T(IsCheckOnly ? "R24.Readiness" : IsBlocking ? "Shell.Run.BlockingTitle" : "Shell.Run.ConfirmTitle");
    public string PrimaryText => _request.PrimaryText;
    public string? AlternateText => _request.AlternateText;
    /// <summary>고칠 값 단추가 보이면 true. 이때 첫 고칠 단추가 강조 단추가 되고 [시작]은 보통 단추가 된다(창에 강조 단추는 하나).</summary>
    public bool HasVisibleFix => _request.CheckList?.HasVisibleFix ?? false;
    public bool IsStartPrimary => ShowStartControls && !HasVisibleFix;
    public bool HasAlternate => _request.AlternateText is not null && !IsBlocking;
    public bool HasChecks => (_request.CheckList is { } list ? list.Rows.Count > 0 : _request.CheckHeadline is not null) || HasConditions;

    /// <summary>켜 둔 이상 조건 한 줄씩. [이상 조건 모두 해제]를 누른 뒤에는 비어 있다.</summary>
    public IReadOnlyList<string> ConditionLines => _conditionsCleared ? [] : _request.ConditionLines ?? [];
    public bool HasConditions => ConditionLines.Count > 0;
    public string ConditionLineText => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.CondLine"), string.Join(", ", ConditionLines));
    // R5ZT1: 이상 조건은 프로젝트에 남아 있는 앞 실행 값이다. 값은 바뀌지 않고 표시만 한다(해제는 [이상 조건 모두 해제]).
    public string ConditionLastRunText => OpenVisionLanguageService.T("Shell.Run.Dialog.CondLastRun");
    public string? DelayWarningText => HasConditions && !_delayReset ? _request.DelayWarningText : null;
    public bool HasDelayWarning => DelayWarningText is not null;
    public string ClearConditionsText => OpenVisionLanguageService.T("Shell.Run.Dialog.CondClearAll");

    // R499 ①: 응답 지연 ≥ 응답 제한 경고와 단추 둘. 단추가 성공하면 줄을 숨긴다(실패하면 그대로). 실행은 막지 않는다.
    // [기본값으로]는 이상 조건 지연만 기본값으로 돌리므로 "응답 지연" 조건 줄은 처음 값 그대로 남는다(창을 다시 열면 사라진다).
    private bool _delayLimitResolved;
    private bool _delayReset;
    private ICommand? _setLimitCommand;
    private ICommand? _resetDelayCommand;
    public bool HasDelayLimit => HasConditions && _request.DelayLimit is not null && !_delayLimitResolved;
    public string DelayLimitText => _request.DelayLimit?.Text ?? string.Empty;
    public bool HasSetLimitButton => _request.DelayLimit is { LimitButtonText: not null, SetLimit: not null };
    public string SetLimitText => _request.DelayLimit?.LimitButtonText ?? string.Empty;
    public bool HasResetDelayButton => _request.DelayLimit is { ResetButtonText: not null, ResetDelay: not null };
    public string ResetDelayText => _request.DelayLimit?.ResetButtonText ?? string.Empty;
    public ICommand SetLimitCommand => _setLimitCommand ??= new RelayCommand(_ =>
    {
        if (_request.DelayLimit?.SetLimit is not { } setLimit || !setLimit()) return;
        _delayLimitResolved = true;
        OnPropertyChanged(nameof(HasDelayLimit));
        RefreshDetails();
    }, _ => HasSetLimitButton);
    public ICommand ResetDelayCommand => _resetDelayCommand ??= new RelayCommand(_ =>
    {
        if (_request.DelayLimit?.ResetDelay is not { } resetDelay) return;
        resetDelay();
        _delayLimitResolved = true;
        _delayReset = true;
        OnPropertyChanged(nameof(HasDelayLimit));
        OnPropertyChanged(nameof(DelayWarningText));
        OnPropertyChanged(nameof(HasDelayWarning));
        RefreshDetails();
    }, _ => HasResetDelayButton);

    /// <summary>[이상 조건 모두 해제]. 호출자의 해제 동작을 부르고 창의 이상 조건 줄을 지워 결론을 초록으로 돌린다. 일부러 건 조건일 수 있어 시작은 막지 않는다.</summary>
    public ICommand ClearConditionsCommand => _clearConditionsCommand ??= new RelayCommand(_ =>
    {
        _request.ClearConditions?.Invoke();
        _conditionsCleared = true;
        RaiseCheckSummaryChanged();
        OnPropertyChanged(nameof(ConditionLines));
        OnPropertyChanged(nameof(HasConditions));
        OnPropertyChanged(nameof(ConditionLineText));
        OnPropertyChanged(nameof(DelayWarningText));
        OnPropertyChanged(nameof(HasDelayWarning));
        OnPropertyChanged(nameof(HasDelayLimit));
        RefreshDetails();
    }, _ => HasConditions);

    // R5ZD1: 외부 트리거 줄. 자동이면 "시뮬레이션이 자동으로 보냅니다 · [직접 보내기로]", 직접이면 "기다립니다 — [트리거 입력 보내기] [자동으로 보내기]".
    // 바꾸기는 호출자의 레시피 수정 1건이고, 실패(편집 잠금)하면 표시도 그대로 둔다.
    private bool _triggerAuto;
    private ICommand? _triggerToManualCommand;
    private ICommand? _triggerToAutoCommand;
    private ICommand? _sendTriggerCommand;

    public bool HasExternalTrigger => _request.ExternalTrigger is not null;
    public bool IsTriggerAuto => HasExternalTrigger && _triggerAuto;
    public bool IsTriggerManual => HasExternalTrigger && !_triggerAuto;
    public string TriggerAutoText => OpenVisionLanguageService.T("Shell.Run.Dialog.TriggerAuto");
    public string TriggerManualText => OpenVisionLanguageService.T("Shell.Run.Dialog.TriggerManual");
    public string TriggerToManualText => OpenVisionLanguageService.T("Shell.Run.Dialog.TriggerToManual");
    public string TriggerToAutoText => OpenVisionLanguageService.T("R5ZD1.SendAuto");
    public string SendTriggerText => OpenVisionLanguageService.T("R5ZD1.SendTrigger");
    public ICommand TriggerToManualCommand => _triggerToManualCommand ??= new RelayCommand(_ => ChangeTrigger(false), _ => IsTriggerAuto);
    public ICommand TriggerToAutoCommand => _triggerToAutoCommand ??= new RelayCommand(_ => ChangeTrigger(true), _ => IsTriggerManual);
    public ICommand SendTriggerCommand => _sendTriggerCommand ??= new RelayCommand(_ => _request.ExternalTrigger?.SendTrigger?.Invoke(), _ => _request.ExternalTrigger?.SendTrigger is not null);

    private void ChangeTrigger(bool auto)
    {
        if (_request.ExternalTrigger is not { } trigger || !trigger.SetAutoTrigger(auto)) return;
        _triggerAuto = auto;
        OnPropertyChanged(nameof(IsTriggerAuto));
        OnPropertyChanged(nameof(IsTriggerManual));
        RefreshDetails();
    }

    public string? ImageSetNoteText => _request.ImageSetNoteText;
    public bool HasImageSetNote => _request.ImageSetNoteText is not null && !IsBlocking;

    public bool HasFaultTest => _request.OpenFaultTest is not null;
    public string OpenFaultTestText => OpenVisionLanguageService.T("Shell.Run.Dialog.FaultOpen");

    // R5ZW3: [투입 n개로]가 성공하면 투입이 충분해져 줄을 숨긴다(실패하면 그대로).
    private bool _eachFeedApplied;
    private ICommand? _eachFeedCommand;
    public bool HasEachNote => _request.EachNote is not null && !_eachFeedApplied && !IsBlocking;
    public string EachNoteText => _request.EachNote?.Text ?? string.Empty;
    public bool HasEachFeedButton => _request.EachNote is { FeedTo: not null, SetFeed: not null };
    public string EachFeedButtonText => _request.EachNote?.ButtonText ?? string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R281.EachFeedButton"), _request.EachNote?.FeedTo);
    public ICommand EachFeedCommand => _eachFeedCommand ??= new RelayCommand(_ =>
    {
        if (_request.EachNote is not { FeedTo: { } to, SetFeed: { } setFeed } || !setFeed(to)) return;
        _eachFeedApplied = true;
        OnPropertyChanged(nameof(HasEachNote));
        RefreshDetails();
    }, _ => HasEachFeedButton);

    private ICommand? _openFaultTestCommand;

    /// <summary>[이상 조건 시험 열기]. 창을 취소로 닫은 뒤(실행은 시작하지 않음) 호출자의 이동 동작을 부른다.</summary>
    public ICommand OpenFaultTestCommand => _openFaultTestCommand ??= new RelayCommand(_ =>
    {
        Finish(RunStartChoiceKind.Cancel);
        _request.OpenFaultTest?.Invoke();
    }, _ => HasFaultTest);

    /// <summary>
    /// 이상 조건이 있으면 "시작 전에 확인할 것 n개"(n = 점검 행 수 + 1, 점검에 고칠 오류가 있으면 점검 머리 줄 유지).
    /// 확인할 항목이 없으면 "바로 시작해도 됩니다 · 대상 · 방식"(이상 조건 정보가 있으면 뒤에 "· 이상 조건 없음"), 있으면 목록의 결론 문구를 첫머리에 쓴다.
    /// </summary>
    public string ResultText
    {
        get
        {
            if (IsCheckOnly && CheckList is { Rows.Count: 0 }) return OpenVisionLanguageService.T("Seq.Readiness.Clear");
            var checkHeadline = _request.CheckList is { } list ? (list.Rows.Count > 0 ? list.HeadlineText : null) : _request.CheckHeadline;
            if (HasConditions && _request.CheckList is not { HasErrors: true })
                return string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.CondHeadline"),
                    (_request.CheckList is { } rows ? rows.Rows.Count : checkHeadline is null ? 0 : 1) + 1);
            // 단일 흐름 경고의 원인과 수정 안내는 바로 아래의 점검 행에서 한 번만 보여 준다.
            if (CheckList is { Mode: RunCheckListMode.Confirm, HasErrors: false, HasFoldedWarnings: false, Rows.Count: 1 } checks
                && checks.Rows[0].Item.Code.StartsWith("FlowReadiness.", StringComparison.Ordinal))
                return string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.CondHeadline"), 1);
            if (checkHeadline is not null) return checkHeadline;
            var ready = string.Join(" · ", OpenVisionLanguageService.T("RunCheck.Headline.None"), _request.TargetText, _request.MethodText);
            return _request.ConditionLines is null ? ready : ready + " · " + OpenVisionLanguageService.T("Shell.Run.Dialog.CondNone");
        }
    }
    public string ResultNoteText => OpenVisionLanguageService.T("Shell.Run.Dialog.Note");
    public IReadOnlyList<RunStartDetailRow> Details => _details;

    private void RefreshDetails()
    {
        if (_request.RefreshDetails?.Invoke() is { } details && !_details.SequenceEqual(details))
        {
            _details = details;
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(DetailsText));
        }
    }

    public string ChangeSettingsText => OpenVisionLanguageService.T("Shell.Run.Dialog.ChangeSettings");
    public string NgSampleText => OpenVisionLanguageService.T("Shell.Run.Dialog.NgSample");
    public string NgCameraLabelText => OpenVisionLanguageService.T("Shell.Run.Dialog.NgCamera");
    public IReadOnlyList<string> NgCameraOptions => [OpenVisionLanguageService.T("Shell.Run.Dialog.NgCameraAll"), .. (_request.NgCameras ?? []).Select(camera => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZK7.CameraOnly"), camera.Name))];
    public string SkipNextText => SkipNextNameText;
    public string SkipNextNameText => OpenVisionLanguageService.T("Shell.Run.Dialog.SkipNextName");
    public string SkipNextTooltip => OpenVisionLanguageService.T("Shell.Run.Dialog.SkipNextTooltip");
    public string DetailsText => Details.Count(row => row.IsRecipeChange) switch
    {
        0 => OpenVisionLanguageService.T("Shell.Run.Dialog.Details"),
        var count => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.DetailsChanged"), count)
    };
    public string CancelText => IsCheckOnly ? OpenVisionLanguageService.T("Seq.StepTest.Close") : OpenVisionLanguageService.T("Project.Cancel", "취소", "Cancel");

    public bool IsChangeSettingsEnabled => _request.AllowSettingsChange && !IsBlocking;
    public string? ChangeSettingsTooltip => IsChangeSettingsEnabled ? null : NotReadyTooltip;
    // 설정대로 요청은 레시피 NG 규칙이 적용되므로 NG 두 줄을 숨긴다.
    public bool ShowNgSample => _request.AllowNgSample && _request.Kind is RunStartKind.OneCycle or RunStartKind.RecordTiming or RunStartKind.NewCycleAfterReset && ShowStartControls;
    public string? NgSampleSynthNoteText => _request.NgSampleSynthNote;
    public bool HasNgSampleSynthNote => _request.NgSampleSynthNote is not null && ShowNgSample;
    public bool IsNgSampleEnabled => ShowNgSample;
    public bool IsNgCameraEnabled => ShowNgSample && NgSample;
    /// <summary>NG 카메라 줄은 카메라가 둘 이상이고 NG 샘플 체크가 켜졌을 때만 보인다(R5ZK7).</summary>
    // 시안 48: 체크 전에도 줄은 보이고(꺼진 상태) 체크하면 켜진다.
    public bool ShowNgCamera => ShowNgSample && (_request.NgCameras?.Count ?? 0) >= 2;

    public bool NgSample
    {
        get => _ngSample;
        set { if (SetProperty(ref _ngSample, value)) { OnPropertyChanged(nameof(IsNgCameraEnabled)); } }
    }

    /// <summary>NgCameraOptions의 위치. 0 = 전부, 1부터 요청의 카메라 순서.</summary>
    public int NgCameraIndex { get => _ngCameraIndex; set => SetProperty(ref _ngCameraIndex, value); }
    public string NotReadyTooltip => OpenVisionLanguageService.T("RecipeStart.NotReady");

    public bool ShowSkipNextConfirmation => ShowStartControls && _request.Kind != RunStartKind.NewCycleAfterReset;
    public bool SkipConfirmNextTime { get => _skipConfirmNextTime; set => SetProperty(ref _skipConfirmNextTime, value); }

    public RunStartChoice Choice { get; private set; } = RunStartChoice.Cancelled;

    public void Choose(RunStartChoiceKind kind)
    {
        var start = kind is RunStartChoiceKind.AsRequested or RunStartChoiceKind.Alternate;
        var ng = kind == RunStartChoiceKind.AsRequested && ShowNgSample && NgSample;
        var cameras = _request.NgCameras ?? [];
        var cameraId = ng && NgCameraIndex >= 1 && NgCameraIndex <= cameras.Count ? cameras[NgCameraIndex - 1].Id : null;
        Choice = new RunStartChoice(kind, start && _request.Kind != RunStartKind.NewCycleAfterReset && SkipConfirmNextTime, ng, cameraId);
    }
}
