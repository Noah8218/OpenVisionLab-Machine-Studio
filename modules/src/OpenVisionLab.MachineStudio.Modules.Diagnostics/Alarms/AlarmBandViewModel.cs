using OpenVisionLab.Machine.Extensibility;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using OpenVisionLab.MachineStudio.Extensibility;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 실행이 알람(시퀀스 Faulted)으로 끝났을 때 화면 위에 뜨는 알람 띠의 표시 상태와 문구를 만든다.
/// 흐름: RuntimeDebuggerViewModel.LastSequenceError가 바뀔 때마다 Refresh로 다시 계산하고, [원인 스텝으로]는 MainViewModel의 NavigateRuntimeErrorCommand에 위임한다.
/// 상태: 사용자가 [×]로 닫은 알람은 키(SequenceId · StepId · Message)로 기억해 같은 알람이 새 객체로 다시 들어와도 숨기며, 오류가 사라지거나 다른 알람이 오면 해제한다.
/// 외부 검사 오류: 카메라 트리거 · 비전 결과 오류/타임아웃이고 그 카메라의 검사 제공자가 외부 2D/3D이면 원인 줄 · 연동 약속 · [이상 조건 끄기] · [연동 설정 열기]를 더 보인다.
/// [이상 조건 끄기]는 실행 시작 때 켜져 있었고 지금도 같은 값인 비전 응답 조건만 라이브 VM에서 기본값으로 돌린다(레시피 · 프로젝트는 건드리지 않고 되돌리기 대상도 아니다).
/// [내장 판정으로 바꾸기]는 레시피 편집이 가능할 때만 보이며, 그 카메라의 판정 방식만 내장 판정으로 바꾼다(실제 변경과 되돌리기는 MainViewModel 쪽 콜백이 한다).
/// 고칠 단추: RunAlarmItemBuilder.FromExecutionError의 고칠 길 중 값 바꾸기 · 부품 넣기 · 시퀀스 다시 만들기만 단추로 낸다(첫 후보가 주 단추, 나머지는 ExtraFixes). 누르면 applyFix 콜백이 편집 한 건으로 적용하고, 성공하면 띠를 지운다.
/// 실행 중이거나 편집이 잠겨 있으면(fixBlock) 고칠 단추는 보이지 않으며, 고칠 단추 후보가 있으면 [원인 스텝으로] 뒤에도 띠를 남겨 이동 뒤 제안 값 단추를 누를 수 있게 한다.
/// 연관: RuntimeDebuggerViewModel, RuntimeSequenceErrorLocation, MainViewModel, RuntimeAlarmBandView.
/// </summary>
public sealed class AlarmBandViewModel : RuntimeAlarmBandViewModel
{
    private readonly Func<int?>? _getProductRunNumber;
    private readonly Func<ICommand> _getNavigateCommand;
    private RuntimeSequenceErrorLocation? _location;
    private (string SequenceId, string? StepId, string Message)? _dismissedKey;
    private readonly Func<VisionResponseConditionsViewModel?>? _getConditions;
    private readonly Func<VisionConditionsSnapshot?>? _getConditionsAtRunStart;
    private readonly Action<string>? _openIntegration;
    private readonly Action<string>? _showToast;
    private readonly Func<bool>? _canSwitchToBuiltIn;
    private readonly Func<string, bool>? _switchToBuiltIn;
    private readonly Func<RunCheckFix, bool>? _applyFix;
    private readonly Func<RunCheckFixBlock>? _fixBlock;
    // spec5 1605 · 1613: 서보 ON 알람의 [라이브 I/O 열기]는 화면 이동이라 fixBlock(실행 중 · 편집 잠금)과 무관하고, 눌러도 알람을 닫지 않는다. null이면 단추가 없다.
    private readonly Action? _openLiveIo;
    // 카메라 ID → 그 카메라의 가장 최근 요청. null이면 원인 줄에 요청 ID · 걸린 시간을 넣지 않는다.
    private readonly Func<string, VisionChipRequest?>? _getLatestRequest;
    private IReadOnlyList<(RunCheckFix Fix, string Caption)> _fixCandidates = [];
    private bool _canApplyPrimaryFix;
    private string _primaryFixText = string.Empty;
    private string _primaryFixTip = string.Empty;
    private bool _canSwitchToBuiltInNow;
    private string? _cameraId;
    private bool _isExternalInspectionError;
    private bool _conditionsWereOn;
    private bool _canDisableCondition;
    private bool _canOpenIntegration;
    private string _disableConditionText = string.Empty;
    private string _causeLineText = string.Empty;
    private string _contractLineText = string.Empty;
    private bool _isDetailsExpanded;
    private (string SequenceId, string? StepId, string Message)? _shownKey;
    // 이상 조건 편집기 · 조건 띠로 켠 고장(엔진에 걸린 것). 알람이 처음 보일 때의 목록을 원인 줄에 쓰고, [이상 조건 끄기]는 지금 켜진 목록으로 정한다.
    private readonly Func<IReadOnlyList<(string TargetId, string DisplayText)>>? _getFaultConditions;
    private readonly Action? _clearFaultConditions;
    private readonly Func<bool>? _canResetAlarm;
    private readonly Action? _resetAlarm;
    private IReadOnlyList<(string TargetId, string DisplayText)> _alarmFaultConditions = [];
    private bool _faultConditionsOn;
    private bool _canResetAlarmNow;
    private string _conditionCauseText = string.Empty;

    // getConditions · getConditionsAtRunStart · openIntegration · showToast · canSwitchToBuiltIn · switchToBuiltIn이 null이면 해당 단추는 보이지 않는다.
    // applyFix 또는 fixBlock이 null이면 고칠 단추(주 단추 · ExtraFixes)는 보이지 않고 후보도 없는 것으로 본다.
    public AlarmBandViewModel(
        RuntimeDebuggerViewModel debugger,
        Func<MachineProjectDocument> getProject,
        Func<ICommand> getNavigateCommand,
        Func<VisionResponseConditionsViewModel?>? getConditions = null,
        Func<VisionConditionsSnapshot?>? getConditionsAtRunStart = null,
        Action<string>? openIntegration = null,
        Action<string>? showToast = null,
        Func<bool>? canSwitchToBuiltIn = null,
        Func<string, bool>? switchToBuiltIn = null,
        Func<RunCheckFix, bool>? applyFix = null,
        Func<RunCheckFixBlock>? fixBlock = null,
        Func<string, VisionChipRequest?>? getLatestRequest = null,
        Action? openLiveIo = null,
        Func<IReadOnlyList<(string TargetId, string DisplayText)>>? getFaultConditions = null,
        Action? clearFaultConditions = null,
        Func<bool>? canResetAlarm = null,
        Action? resetAlarm = null,
        Func<int?>? getProductRunNumber = null) : base(debugger, getProject)
    {
        _getProductRunNumber = getProductRunNumber;
        _getFaultConditions = getFaultConditions;
        _clearFaultConditions = clearFaultConditions;
        _canResetAlarm = canResetAlarm;
        _resetAlarm = resetAlarm;
        ResetAlarmCommand = new RelayCommand(_ => ResetAlarm());
        _openLiveIo = openLiveIo;
        _getLatestRequest = getLatestRequest;
        _getNavigateCommand = getNavigateCommand ?? throw new ArgumentNullException(nameof(getNavigateCommand));
        _getConditions = getConditions;
        _getConditionsAtRunStart = getConditionsAtRunStart;
        _openIntegration = openIntegration;
        _showToast = showToast;
        _canSwitchToBuiltIn = canSwitchToBuiltIn;
        _switchToBuiltIn = switchToBuiltIn;
        _applyFix = applyFix;
        _fixBlock = fixBlock;
        PrimaryFixCommand = new RelayCommand(_ => ApplyPrimaryFix());
        GoToCauseCommand = new RelayCommand(_ => GoToCause());
        DismissCommand = new RelayCommand(_ => Dismiss());
        DisableConditionCommand = new RelayCommand(_ => DisableCondition());
        OpenIntegrationCommand = new RelayCommand(_ => OpenIntegration());
        SwitchToBuiltInCommand = new RelayCommand(_ => SwitchToBuiltIn());
        ToggleDetailsCommand = new RelayCommand(_ => IsDetailsExpanded = !IsDetailsExpanded);
        // VM 수명이 앱 전체라 구독 해제는 두지 않는다.
        if (_getConditions?.Invoke() is { } live) live.Changed += (_, _) => Refresh();
        Refresh();
    }

    private protected override void OnVisibleChanged() => NotifyCylinderStop();

    private OpenVisionLab.Machine.Core.History.RunCylinderStopRecord? _dismissedRecovery;
    public bool HasRecoveredStop => !IsVisible && _debugger.CylinderStop is { AfterReset: not null } stop && stop != _dismissedRecovery;
    public override bool ShowAlarmOrRecovery => IsVisible || HasRecoveredStop;
    private OpenVisionLab.Machine.Core.History.RunCylinderStopRecord? DisplayedCylinderStop =>
        _debugger.CylinderStop is { } stop && (HasRecoveredStop
            || _location?.Error is { } error && error.SequenceId == stop.SequenceId && error.StepId == stop.StepId)
            ? stop : null;
    public bool HasCylinderStopText => _internalItem is null && (DisplayedCylinderStop is not null
        || IsVisible && _location?.Error is { Code: SequenceExecutionErrorCode.StepTimedOut or SequenceExecutionErrorCode.SignalReadFailed } error
            && CylinderStopPresentation.IsCylinderWait(_getProject(), error.SequenceId, error.StepId));
    public string CylinderStopText => HasCylinderStopText
        ? CylinderStopPresentation.Describe(DisplayedCylinderStop, _getProject()) : string.Empty;

    private void NotifyCylinderStop()
    {
        OnPropertyChanged(nameof(CylinderStopText));
        OnPropertyChanged(nameof(HasCylinderStopText));
        OnPropertyChanged(nameof(HasRecoveredStop));
        OnPropertyChanged(nameof(ShowAlarmOrRecovery));
    }
    public override ICommand GoToCauseCommand { get; }
    public ICommand DismissCommand { get; }
    public ICommand DisableConditionCommand { get; }
    public ICommand OpenIntegrationCommand { get; }
    public ICommand SwitchToBuiltInCommand { get; }
    public ICommand PrimaryFixCommand { get; }
    public string PrimaryFixText { get => _primaryFixText; private set => SetProperty(ref _primaryFixText, value); }
    public string PrimaryFixTip { get => _primaryFixTip; private set => SetProperty(ref _primaryFixTip, value); }
    public bool CanApplyPrimaryFix { get => _canApplyPrimaryFix; private set => SetProperty(ref _canApplyPrimaryFix, value); }
    // 주 단추를 뺀 나머지 고칠 단추. 고칠 단추를 보일 수 없는 상태에서는 비어 있다.
    public ObservableCollection<RuntimeAlarmBandFix> ExtraFixes { get; } = [];
    public bool CanSwitchToBuiltIn { get => _canSwitchToBuiltInNow; private set => SetProperty(ref _canSwitchToBuiltInNow, value); }
    public bool IsExternalInspectionError { get => _isExternalInspectionError; private set => SetProperty(ref _isExternalInspectionError, value); }
    public bool ConditionsWereOn { get => _conditionsWereOn; private set => SetProperty(ref _conditionsWereOn, value); }
    public bool CanDisableCondition { get => _canDisableCondition; private set => SetProperty(ref _canDisableCondition, value); }
    public bool CanOpenIntegration { get => _canOpenIntegration; private set => SetProperty(ref _canOpenIntegration, value); }
    public string DisableConditionText { get => _disableConditionText; private set => SetProperty(ref _disableConditionText, value); }
    public string CauseLineText { get => _causeLineText; private set => SetProperty(ref _causeLineText, value); }
    public string ContractLineText { get => _contractLineText; private set => SetProperty(ref _contractLineText, value); }

    /// <summary>제목 도움말: 엔진 기록 원문(알람 코드 · 메시지). 화면 글에는 쓰지 않는다. 띠가 숨으면 빈 글.</summary>
    public string TitleToolTip { get => _titleToolTip; private set => SetProperty(ref _titleToolTip, value); }
    private string _titleToolTip = string.Empty;

    /// <summary>알람이 났을 때 켜져 있던 이상 조건(첫 원인). 접힘과 관계없이 제목 아래에 보인다. 없으면 빈 글.</summary>
    public string ConditionCauseText { get => _conditionCauseText; private set { if (SetProperty(ref _conditionCauseText, value)) OnPropertyChanged(nameof(HasConditionCause)); } }
    public bool HasConditionCause => ConditionCauseText.Length > 0;

    /// <summary>[알람 초기화]: 알람으로 멈춘 실행의 상태를 초기화한다(실행 중이 아니고 초기화할 수 있을 때만). 그 뒤 [정지] 또는 새 실행으로 이어 간다.</summary>
    public ICommand ResetAlarmCommand { get; }
    public bool CanResetAlarm { get => _canResetAlarmNow; private set => SetProperty(ref _canResetAlarmNow, value); }

    // "자세히" 접기: 본문 한 줄과 주 단추(고칠 단추가 있으면 그 첫째, 없으면 [원인 스텝으로])만 두고 나머지 단추 · 안내 줄을 접는다. 위 Can* 값은 접힘과 무관하다.
    public bool IsDetailsExpanded { get => _isDetailsExpanded; private set { if (SetProperty(ref _isDetailsExpanded, value)) NotifyDetails(); } }
    public ICommand ToggleDetailsCommand { get; }
    public string DetailsToggleText => OpenVisionLanguageService.T(IsDetailsExpanded ? "Alarm.BandCollapse" : "Alarm.BandDetails");
    // 주 단추 하나 말고 보일 단추 · 안내 줄이 더 있다. 주 단추가 없으면 단추가 둘 이상이거나 안내 줄이 있을 때.
    public bool HasDetails
    {
        get
        {
            var primary = CanApplyPrimaryFix || CanGoToCause;
            var others = (CanApplyPrimaryFix && CanGoToCause ? 1 : 0) + ExtraFixes.Count + (CanDisableCondition ? 1 : 0)
                + (CanSwitchToBuiltIn ? 1 : 0) + (CanOpenIntegration ? 1 : 0) + (IsExternalInspectionError ? 2 : CauseLineText.Length > 0 ? 1 : 0);
            return primary ? others > 0 : others > 1;
        }
    }
    private bool Collapsed => HasDetails && !IsDetailsExpanded;
    public bool ShowGoToCause => CanGoToCause && (!CanApplyPrimaryFix || !Collapsed);
    public bool ShowExtraFixes => !Collapsed;
    // 켜 둔 고장 조건을 끄는 단추는 첫 원인 줄과 함께 접힘과 관계없이 보인다.
    public bool ShowDisableCondition => CanDisableCondition && (!Collapsed || _faultConditionsOn);
    public bool ShowSwitchBuiltIn => CanSwitchToBuiltIn && !Collapsed;
    public bool ShowOpenIntegration => CanOpenIntegration && !Collapsed;
    // 원인 줄만 있는 알람(R5Z2 같은 축)도 같은 줄 자리를 쓴다. 연동 약속 줄은 비어 있다.
    public bool ShowExternalLines => (IsExternalInspectionError || CauseLineText.Length > 0) && !Collapsed;

    private void NotifyDetails()
    {
        foreach (var name in new[] { nameof(HasDetails), nameof(DetailsToggleText), nameof(ShowGoToCause), nameof(ShowExtraFixes),
                     nameof(ShowDisableCondition), nameof(ShowSwitchBuiltIn), nameof(ShowOpenIntegration), nameof(ShowExternalLines) })
            OnPropertyChanged(name);
    }

    // 편집 가능 상태(IsSceneEditable · 실행 중)가 바뀔 때 MainViewModel이 불러 [내장 판정으로 바꾸기] 표시를 다시 계산한다.
    internal override void RefreshEditState()
    {
        Refresh();
        NotifyCylinderStop();
    }

    // 실행 루프 내부 오류(R233): 시퀀스 알람과 별개로 띠를 띄우는 항목. 닫거나(Dismiss) 되돌리기가 끝나면(ClearInternalError) 사라지고, 그때까지는 시퀀스 알람보다 먼저 보인다.
    private RunCheckItem? _internalItem;

    internal override void ShowInternalError(RunCheckItem item)
    {
        _internalItem = item ?? throw new ArgumentNullException(nameof(item));
        IsDetailsExpanded = false;
        Refresh();
        NotifyCylinderStop();
    }

    internal override void ClearInternalError()
    {
        if (_internalItem is null) return;
        _internalItem = null;
        Refresh();
        NotifyCylinderStop();
    }

    internal override void Refresh()
    {
        _location = _debugger.LastSequenceError;
        if (_internalItem is { } internalItem)
        {
            TitleText = RunCheckListViewModel.ConclusionText(internalItem, id => RunCheckListViewModel.ArgumentName(_getProject(), id));
            TitleToolTip = string.Empty;
            CanGoToCause = false;
            _alarmFaultConditions = [];
            RefreshRepair(null);
            RefreshFixes(_getProject());
            RefreshFaultConditions();
            NotifyDetails();
            IsVisible = true;
            return;
        }

        if (_location is null || KeyOf(_location) != _dismissedKey) _dismissedKey = null;
        var project = _getProject();
        if (_location is null || _dismissedKey is not null || _location.ProjectId != project.Id
            || _debugger.CylinderStop is { AfterReset: not null } recovered
                && recovered.SequenceId == _location.Error.SequenceId && recovered.StepId == _location.Error.StepId)
        {
            IsVisible = false;
            CanGoToCause = false;
            TitleText = string.Empty;
            TitleToolTip = string.Empty;
            _alarmFaultConditions = [];
            RefreshRepair(null);
            RefreshFixes(null);
            RefreshFaultConditions();
            _shownKey = null;
            IsDetailsExpanded = false;
            NotifyDetails();
            return;
        }

        var error = _location.Error;
        // 새 알람(키가 바뀜)이면 그때 켜져 있던 이상 조건을 원인으로 잡아 둔다(알람과 관계있는 조건이 앞). 같은 알람의 다시 계산에서는 그대로 둔다.
        var key = KeyOf(_location);
        if (_shownKey != key)
        {
            var targets = AlarmTargets(project, error);
            _alarmFaultConditions = [.. (_getFaultConditions?.Invoke() ?? []).OrderBy(condition => IsRelated(project, targets, condition.TargetId) ? 0 : 1)];
        }
        var stepLabel = BuildStepLabel(project, error.SequenceId, error.StepId);
        // 제목은 엔진 영어 원문 대신 화면 문구(AlarmMessage)로 쓴다. 원문은 [자세히]의 마지막 줄에만 둔다.
        var message = (error.ContextError?.CameraTriggerOmitted == true ? null : DisconnectAlarmName(error.Code, _getConditionsAtRunStart?.Invoke()))
            ?? AlarmMessage(project, error);
        TitleText = Title(stepLabel, message);
        // 엔진 기록 원문(알람 코드 · 메시지)은 제목 도움말에만 둔다. 섞인 장치 ID · 제품 경로 키는 화면 이름으로 바꾼다.
        TitleToolTip = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandEngineDetail"),
            $"{error.Code}: {ScreenNames.ReplaceIds(project, error.Message)}");
        CanGoToCause = stepLabel is not null;
        RefreshRepair(project);
        RefreshFixes(project);
        RefreshFaultConditions();
        // 새 알람(키가 바뀜)이면 접힌 상태로 되돌린다. 같은 알람의 다시 계산에서는 펼침을 유지한다.
        if (_shownKey != key) IsDetailsExpanded = false;
        _shownKey = key;
        NotifyDetails();
        IsVisible = true;
    }

    // 지금 라이브 조건 VM에서 "실행 시작 때 켜져 있었고 지금도 같은 값인" 조건. 스냅샷이나 라이브 VM이 없으면 모두 꺼진 것으로 본다.
    private (bool Mode, bool Delay, bool Reject, bool Disconnect) StillOn(VisionConditionsSnapshot? start, VisionResponseConditionsViewModel? live)
    {
        if (start is null || live is null) return default;
        return (start.Mode != InspectionResponseMode.FollowRecipe && live.ResponseMode == start.Mode,
            start.DelaySeconds > VisionResponseConditionsViewModel.DefaultDelaySeconds && live.DelaySeconds == start.DelaySeconds,
            start.RejectRequest && live.RejectRequest,
            start.NeverConnected && live.NeverConnected);
    }

    private static CameraInspectionDefinition? FindExternalInspection(MachineProjectDocument project, RuntimeSequenceErrorLocation location, out string? cameraId)
    {
        cameraId = null;
        var error = location.Error;
        if (!IsExternalInspectionCode(error.Code) || error.ContextError?.CameraTriggerOmitted == true) return null;
        var id = location.TargetId;
        if (string.IsNullOrEmpty(id))
            id = project.Sequences.FirstOrDefault(item => item.Id == error.SequenceId)?.Steps.FirstOrDefault(step => step.Id == error.StepId)?.TargetId;
        if (string.IsNullOrEmpty(id)) return null;
        cameraId = id;
        var inspection = project.Devices.FirstOrDefault(device => device.Id == id)?.Camera?.Inspection;
        return inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D ? inspection : null;
    }

    private void RefreshRepair(MachineProjectDocument? project)
    {
        var inspection = project is null || _location is null ? null : FindExternalInspection(project, _location, out _cameraId);
        if (inspection is null)
        {
            _cameraId = null;
            IsExternalInspectionError = false;
            ConditionsWereOn = false;
            CanDisableCondition = false;
            CanOpenIntegration = false;
            CanSwitchToBuiltIn = false;
            DisableConditionText = string.Empty;
            CauseLineText = string.Empty;
            ContractLineText = string.Empty;
            return;
        }

        var start = _getConditionsAtRunStart?.Invoke();
        var live = _getConditions?.Invoke();
        var on = StillOn(start, live);
        var names = new List<string>();
        if (on.Mode) names.Add(live!.ResponseModes.First(option => option.Mode == start!.Mode).Name);
        if (on.Delay) names.Add(string.Format(CultureInfo.CurrentCulture, "{0} {1:0.#} s", OpenVisionLanguageService.T("Verify.VisionResetNameDelay"), start!.DelaySeconds));
        if (on.Reject) names.Add(OpenVisionLanguageService.T("Verify.VisionResetNameReject"));
        // spec5:1571 — on.Disconnect는 NeverConnected(처음부터 연결 안 됨)다. 검사 중 끊김은 on.Mode 쪽 이름("연결 끊김 (검사 중)")으로 구분된다.
        if (on.Disconnect) names.Add(OpenVisionLanguageService.T("Alarm.BandNameNeverConnected"));

        IsExternalInspectionError = true;
        ConditionsWereOn = start is not null && !start.IsDefault;
        CanDisableCondition = names.Count > 0;
        CanOpenIntegration = _openIntegration is not null;
        CanSwitchToBuiltIn = _switchToBuiltIn is not null && _canSwitchToBuiltIn?.Invoke() == true;
        DisableConditionText = names.Count == 0
            ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandDisableCondition"), string.Join(", ", names));
        // 시작 때 조건 상태를 모르면(스냅샷 또는 라이브 VM 없음) 켜짐/꺼짐을 단정하지 않는다.
        var request = _cameraId is null ? null : _getLatestRequest?.Invoke(_cameraId);
        var state = OpenVisionLanguageService.T(ConditionsWereOn ? "Alarm.BandConditionsOn" : "Alarm.BandConditionsOff");
        var line = request is null
            ? start is null || live is null
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseLineNoState"), inspection.EffectiveTimeoutSeconds)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseLine"), inspection.EffectiveTimeoutSeconds, state)
            : BuildRequestCauseLine(request, inspection.EffectiveTimeoutSeconds, start is null || live is null ? null : state);
        // R302: 스텝 타임아웃 칸은 외부 검사 응답 대기에 쓰이지 않는다. 타임아웃 알람이면 두 값을 함께 보인다.
        if (_location?.Error is { Code: SequenceExecutionErrorCode.VisionResultTimedOut, LimitMilliseconds: { } stepMs })
            line += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseStepTimeout"),
                (stepMs / 1000d).ToString("0.###", CultureInfo.CurrentCulture), inspection.EffectiveTimeoutSeconds);
        CauseLineText = line;
        ContractLineText = OpenVisionLanguageService.T("Alarm.BandContract");
    }

    // 요청 ID · 걸린 시간(응답 시간이 있을 때만) · 응답 제한 · 이상 조건(상태를 알 때만).
    private static string BuildRequestCauseLine(VisionChipRequest request, int limitSeconds, string? state)
    {
        var parts = new List<string> { string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseRequest"), request.Id) };
        if (request.ResponseMs is { } ms) parts.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseElapsed"), ms.ToString("0.#", CultureInfo.CurrentCulture)));
        parts.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseLimit"), limitSeconds));
        if (state is not null) parts.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseState"), state));
        return string.Join(" · ", parts);
    }

    private void RefreshFixes(MachineProjectDocument? project)
    {
        IReadOnlyList<(RunCheckFix Fix, string Caption)> candidates = [];
        RunCheckItem? item = _internalItem;
        var canApplyFixes = _applyFix is not null && _fixBlock is not null;
        // 알람 항목 인자 중 ID(이름이 빈 부품 · 채널 · 축 · 유닛)는 단추 · 원인 줄에서 화면 이름으로 바꾼다(RunCheckItem 인자 규칙).
        Func<string, string?> screenName = id => RunCheckListViewModel.ArgumentName(project, id);
        if (project is not null && (_location is not null || _internalItem is not null) && (canApplyFixes || _openLiveIo is not null))
        {
            // 계산 실패는 데이터 손상 신호가 아니므로 후보 없음으로 두고 띠는 그대로 띄운다. 원인은 추적 로그에 남긴다.
            if (item is null)
            {
                try { item = RunAlarmItemBuilder.FromExecutionError(project, _location!.Error, _getProductRunNumber?.Invoke()); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceError("RuntimeAlarmBand fix candidates failed: " + ex); }
            }
            if (item is not null && canApplyFixes)
                candidates = [.. item.Fixes
                    .Where(fix => fix.Code == "OpenExitZone" || fix.Kind is RunCheckFixKind.SetValue or RunCheckFixKind.AddComponent or RunCheckFixKind.RegenerateSequence or RunCheckFixKind.SendInput or RunCheckFixKind.RestoreLastGood or RunCheckFixKind.ReleaseCameraMount)
                    .Where(fix => !IsSendInputBlockedByCondition(fix))
                    .Where(fix => fix.Kind != RunCheckFixKind.SetValue || OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixApplier.IsAvailable)
                    .Select(fix => (fix, RunCheckListViewModel.BuildFixCaption(fix, screenName)))];
        }

        // R371: 응답 제한 초과(연동 늦음)의 원인이 응답 지연(지연 ≥ 응답 제한)이면 응답 제한을 늘리는 단추를 맨 앞에 둔다. 응답 없음 · 연결 끊김 · 요청 거부가 켜진 실행은 원인이 지연이 아니라 제외한다.
        // shortcut: 시작 때 조건 스냅샷의 지연만 본다(라이브 지연은 알람 뒤에 바뀔 수 있음), 알람에 지연을 직접 싣게 되면 그 값으로 바꾼다.
        if (project is not null && _applyFix is not null && _fixBlock is not null && IsExternalInspectionError && _cameraId is { } limitCameraId
            && _location?.Error.Code == SequenceExecutionErrorCode.VisionResultTimedOut
            && _getConditionsAtRunStart?.Invoke() is { NeverConnected: false, RejectRequest: false, Mode: not (InspectionResponseMode.NoResponse or InspectionResponseMode.DisconnectDuringInspection) } startConditions
            && RunAlarmItemBuilder.ResponseLimitFix(project, limitCameraId, startConditions.DelaySeconds) is { } limitFix)
            candidates = [(limitFix, RunCheckListViewModel.BuildFixCaption(limitFix, screenName)), .. candidates];

        // R5Z2: 카메라와 지그가 같은 축에 실려 시야를 벗어난 알람은 원인 줄을 보인다(외부 검사 원인 줄과 같은 자리 · 외부 검사 오류면 그쪽을 그대로 둔다).
        // R5ZD5 · R5Z63: 항목의 안내 줄(측면 카메라 · 카메라를 옮겨도 시야가 따라옴)이 먼저, 같은 축 원인 줄이 그 뒤.
        if (!IsExternalInspectionError)
        {
            var causeLines = new List<string>();
            // 대기 스텝이 시간 안에 바뀌지 않은 알람은 기다린 장치 · 신호와 기대 상태를 먼저 적는다.
            if (project is not null && _location is not null && WaitCauseLine(project, _location.Error) is { } waitLine) causeLines.Add(waitLine);
            if (_location?.SensorStop is { } observed) causeLines.Add(BuildCauseLine(observed, screenName));
            if (_location?.Error.ContextError?.HeightAcquisitionFault is { HasValidityMask: true })
                causeLines.Add(OpenVisionLanguageService.T("Alarm.BandHeightMaskPath"));
            if (item is not null) causeLines.AddRange(item.Notes.Select(key => OpenVisionLanguageService.T(key)));
            if (item is not null) causeLines.AddRange(item.CauseLines.Select(line => BuildCauseLine(line, screenName)));
            // 기다린 입력에 이상 조건(상시 OFF 등)이 걸려 있으면 "켜 주는 장치가 없다 · [트리거 입력 보내기]"는 틀린 진단이라 내지 않는다.
            if (item?.Fixes.FirstOrDefault(fix => fix.Kind == RunCheckFixKind.SendInput && fix.Arguments.Count > 0 && fix.Arguments[0].Length > 0) is { } sendInputFix
                && !IsSendInputBlockedByCondition(sendInputFix))
                causeLines.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZD0.BandHint"),
                    // 저장된 채널 이름 대신 알람 제목과 같은 신호 이름을 쓴다. 채널을 찾지 못하면 예전처럼 인자 글이다.
                    project is not null && sendInputFix.Value is { Length: > 0 } sendInputChannelId && ScreenNames.Signal(project, sendInputChannelId) is { Length: > 0 } sendInputName
                        ? sendInputName
                        : RunCheckListViewModel.ScreenArgument(sendInputFix.Arguments[0], screenName)));
            if (item?.Code == "Alarm.CaptureOutsideFovSameAxis") causeLines.Add(OpenVisionLanguageService.T("Alarm.BandCauseSameAxis"));
            CauseLineText = string.Join(Environment.NewLine, causeLines);
        }

        // R5ZH0: 촬영 빗나감 알람이면 제목 끝에 알람 시점의 제품 지금 자리를 붙인다. Refresh가 TitleText를 매번 새로 대입하므로 중복해서 쌓이지 않는다.
        // 제품 이름에 섞인 경로 키(…/unit-run0001/WP001)는 화면 번호로 줄인다.
        if (item?.NearestProduct is { } place && TitleText.Length > 0) TitleText += " · " + NearestProductSentence(place with { Name = ScreenNames.ReplaceIds(project, place.Name) });

        _fixCandidates = candidates;
        var shown = candidates.Count > 0 && _fixBlock!() == RunCheckFixBlock.None;
        PrimaryFixText = shown ? candidates[0].Caption : string.Empty;
        PrimaryFixTip = shown && candidates[0].Fix.Kind == RunCheckFixKind.SendInput ? OpenVisionLanguageService.T("R5ZD1.SendTriggerTip") : string.Empty;
        CanApplyPrimaryFix = shown;
        ExtraFixes.Clear();
        if (shown)
            for (var index = 1; index < candidates.Count; index++)
            {
                var (fix, caption) = candidates[index];
                ExtraFixes.Add(new RuntimeAlarmBandFix($"RuntimeAlarmBandFix_{index - 1}", caption, new RelayCommand(_ => ApplyFix(fix, caption))));
            }
        if (_openLiveIo is { } openLiveIo && item?.Fixes.Any(fix => fix.Kind == RunCheckFixKind.OpenSettings && fix.Code == "OpenLiveIo") == true)
            ExtraFixes.Add(new RuntimeAlarmBandFix("RuntimeAlarmBandOpenLiveIo", OpenVisionLanguageService.T("RunCheck.Fix.OpenLiveIo"), new RelayCommand(_ => openLiveIo())));
    }

    // R5P1 · R5N1: 인자가 있는 원인 줄. 끝 문구(SuffixKey)는 같은 줄에 이어 붙인다. ID인 인자는 화면 이름으로 바꾼다.
    private static string BuildCauseLine(RunCheckCauseLine line, Func<string, string?> screenName)
    {
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(line.Key),
            line.Arguments.Select(argument => (object)RunCheckListViewModel.ScreenArgument(argument, screenName)).ToArray());
        if (line.SuffixKey is not null)
            text += string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(line.SuffixKey),
                (line.SuffixArguments ?? []).Select(argument => (object)RunCheckListViewModel.ScreenArgument(argument, screenName)).ToArray());
        return text;
    }

    // "제품 WP001은 지금 X 1388(시야 앞 84 mm), Y 40(시야 밖 12 mm)". 어긋남이 0이면 해당 괄호를 뺀다. 숫자는 현재 문화권 소수 1자리.
    private static string NearestProductSentence(NearestProductPlace place)
    {
        static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandNearestProduct"), place.Name, Number(place.X));
        if (place.XGapMm != 0)
            text += string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandNearestProductX"),
                OpenVisionLanguageService.T(place.XGapMm < 0 ? "Alarm.BandNearestFront" : "Alarm.BandNearestBack"), Number(Math.Abs(place.XGapMm)));
        if (place.YGapMm > 0)
            text += string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandNearestProductY"), Number(place.Y), Number(place.YGapMm));
        return text;
    }

    private void ApplyPrimaryFix()
    {
        if (CanApplyPrimaryFix) ApplyFix(_fixCandidates[0].Fix, _fixCandidates[0].Caption);
    }

    // 적용(편집 한 건)은 콜백이 한다. 성공하면 알람을 닫고, 실패하면 띠를 그대로 둔다. 눌린 사이 잠기면 적용하지 않는다.
    private void ApplyFix(RunCheckFix fix, string caption)
    {
        if (_applyFix is null || _fixBlock?.Invoke() != RunCheckFixBlock.None) return;
        // 앞 값은 적용 전에 읽어 둬야 한다(적용 뒤에는 이미 바뀐 값이다).
        var project = _getProject();
        var before = fix.Kind == RunCheckFixKind.SetValue ? RunCheckFixApplier.TryReadCurrent(project, fix) : null;
        var generationBefore = fix.Kind == RunCheckFixKind.SetValue ? GenerationStateOf(project, fix) : null;
        if (_applyFix(fix))
        {
            var toast = BuildFixDoneToast(project, fix, caption, before);
            // R5ZH2: 이 단추로 자동 생성 상태가 "켜짐"에서 "고친 값 유지"로 실제로 바뀐 때만 알림 끝에 붙인다.
            if (generationBefore == SequenceGenerationState.On && GenerationStateOf(_getProject(), fix) == SequenceGenerationState.OnKeepsEdits)
                toast += " · " + OpenVisionLanguageService.T("Alarm.BandFixDoneKeepsEdits");
            _showToast?.Invoke(toast);
            Dismiss();
        }
        // 값 자동 고치기가 없는 공개판에서는 적용 쪽이 이미 "전체판에서 제공"을 알렸으므로 실패 알림으로 덮지 않는다.
        else if (fix.Kind != RunCheckFixKind.SetValue || RunCheckFixApplier.IsAvailable) _showToast?.Invoke(OpenVisionLanguageService.T("Alarm.BandFixFailed"));
    }

    // 고칠 단추가 가리키는 시퀀스의 유닛 자동 생성 상태. SequenceEditorViewModel.GenerationState와 같은 규칙(켜짐이고 기준선과 다른 값 · 직접 넣은 스텝이 없으면 On, 있으면 OnKeepsEdits)이며
    // 시퀀스를 모르거나 자동 생성이 켜져 있지 않으면 null이다. 상태는 저장하지 않고 스텝에서 매번 계산되므로 적용 전 · 후를 비교하면 실제로 바뀌었는지 알 수 있다.
    private static SequenceGenerationState? GenerationStateOf(MachineProjectDocument project, RunCheckFix fix)
    {
        var sequence = fix.Target.SequenceId is null ? null : project.Sequences.FirstOrDefault(item => item is not null && item.Id == fix.Target.SequenceId);
        var unit = sequence?.UnitId is null ? null : project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == sequence.UnitId);
        if (sequence is null || unit?.SequenceGeneration is not { Enabled: true } generation) return null;
        IReadOnlyList<SequenceStepDefinition>? baseline = generation.Baseline is { Count: > 0 } saved ? saved : null;
        var merge = UnitSequenceGenerator.Merge(baseline, sequence.Steps, baseline ?? []);
        return merge.EditedFieldCount + merge.ManualStepCount == 0 ? SequenceGenerationState.On : SequenceGenerationState.OnKeepsEdits;
    }

    // 값이 실제로 바뀐 SetValue(스텝 Parameter · TimeoutMs, 부품 Transform.X)는 "이름 앞 → 뒤 단위", 그 밖에는 고칠 단추 글자를 그대로 쓴다.
    private static string BuildFixDoneToast(MachineProjectDocument project, RunCheckFix fix, string caption, string? before)
    {
        // R5P1: 카메라 오프셋은 앞 값 → 뒤 값 대신 바뀐 값과 "다시 실행" 안내를 보인다.
        if (fix.Code == "SetCameraOffset" && fix.Value is { } offsetValue)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandFixDoneCameraOffset"), FormatNumber(offsetValue));
        // 시안에 자동 생성 꺼짐 동작이 없어 덧붙이는 문구: 부품만 넣고 시퀀스는 다시 만들지 않았으므로 재실행해도 같은 알람이 난다는 점을 알린다.
        if (fix.Code == "AddFeedPositionAlarm"
            && (fix.Target.Kind == RunCheckTargetKind.Unit ? fix.Target.Id : fix.Component?.UnitId) is { } feedUnitId
            && project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == feedUnitId)?.SequenceGeneration?.Enabled != true)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandFixDoneToast"), caption) + " · " + OpenVisionLanguageService.T("RunCheck.FixDoneFeedNoAutoGen");
        var timeout = fix.Target.Field == "TimeoutMs";
        string? after = null;
        if (before is not null && fix.Value is { } value)
            after = timeout
                ? int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds) ? FormatNumber((milliseconds / 1000d).ToString(CultureInfo.InvariantCulture)) : null
                : FormatNumber(value);
        if (before is null || after is null || FormatNumber(before) == after)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandFixDoneToast"), caption);
        var name = fix.Target.Kind == RunCheckTargetKind.Step
            ? project.Sequences.FirstOrDefault(item => item.Id == fix.Target.SequenceId)?.Steps.FirstOrDefault(step => step.Id == fix.Target.Id)?.Name
            : project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == fix.Target.Id)?.Name;
        if (string.IsNullOrEmpty(name)) name = fix.Target.Id;
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandFixDoneToastValue"), name, FormatNumber(before), after, timeout ? "s" : "mm");
    }

    // 숫자는 소수 1자리까지(0.#, 불변 문화권). 숫자가 아니면 원문을 그대로 쓴다.
    private static string FormatNumber(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number.ToString("0.#", CultureInfo.InvariantCulture) : text;

    // 켜 둔 고장 조건(조건 띠 · 편집기)을 모두 끈다. 실제 해제는 MainViewModel 콜백(이상 조건 띠의 [모두 해제]와 같은 명령)이 비동기로 하고,
    // 끝나면 이상 조건 상태 알림이 띠를 다시 계산한다.
    private void DisableFaultConditions()
    {
        if (!_faultConditionsOn || _clearFaultConditions is null) return;
        _clearFaultConditions();
        _showToast?.Invoke(OpenVisionLanguageService.T("Alarm.BandConditionsOffToast"));
    }

    private void RefreshFaultConditions()
    {
        var live = _getFaultConditions?.Invoke() ?? [];
        ConditionCauseText = _alarmFaultConditions.Count == 0 || !IsVisibleAlarm ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseConditions"),
                string.Join(", ", _alarmFaultConditions.Select(condition => condition.DisplayText)));
        _faultConditionsOn = IsVisibleAlarm && !IsExternalInspectionError && live.Count > 0 && _clearFaultConditions is not null;
        if (_faultConditionsOn)
        {
            CanDisableCondition = true;
            DisableConditionText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandDisableCondition"),
                string.Join(", ", live.Select(condition => condition.DisplayText)));
        }
        CanResetAlarm = IsVisibleAlarm && _resetAlarm is not null && _canResetAlarm?.Invoke() == true;
    }

    // 실행 제어 명령 상태가 바뀔 때(알람 정리가 끝나 실행 제어가 한가해짐 등) MainViewModel이 불러 [알람 초기화] 표시만 다시 정한다.
    internal override void RefreshResetAvailability() => CanResetAlarm = IsVisibleAlarm && _resetAlarm is not null && _canResetAlarm?.Invoke() == true;

    // 지금 띠가 시퀀스 알람(내부 오류 항목이 아님)을 보이는 중인지. Refresh 안에서 IsVisible을 정하기 전에도 쓰므로 위치와 닫힘으로 판단한다.
    private bool IsVisibleAlarm => _internalItem is null && _location is not null && _dismissedKey is null && _location.ProjectId == _getProject().Id;

    private void ResetAlarm()
    {
        if (!CanResetAlarm || _resetAlarm is null) return;
        _resetAlarm();
    }

    // 고칠 단추 [트리거 입력 보내기](SendInput)가 가리키는 입력에 이상 조건이 켜져 있었으면 그 단추와 안내는 틀린 진단이다.
    private bool IsSendInputBlockedByCondition(RunCheckFix fix) =>
        fix.Kind == RunCheckFixKind.SendInput && fix.Value is { Length: > 0 } channelId
        && _alarmFaultConditions.Any(condition => condition.TargetId == channelId);

    // 대기 스텝 시간 초과의 원인 줄: "원인 · 패널 감지 센서 ON 대기 — 제한 5 s 안에 바뀌지 않았습니다". 대기 스텝이 아니면 null.
    private static string? WaitCauseLine(MachineProjectDocument project, SequenceExecutionError error)
    {
        var step = project.Sequences.FirstOrDefault(item => item.Id == error.SequenceId)?.Steps.FirstOrDefault(item => item.Id == error.StepId);
        string? channelId = null;
        bool on = true;
        if (error.Code == SequenceExecutionErrorCode.StepTimedOut && step is { Action: SequenceStepAction.WaitSignal })
        {
            channelId = step.TargetId;
            on = WaitsOn(step);
        }
        else if (error.Code == SequenceExecutionErrorCode.TriggerInputTimedOut)
            channelId = project.Devices.FirstOrDefault(device => device.Id == step?.TargetId)?.Camera?.TriggerInputChannelId;
        if (string.IsNullOrEmpty(channelId)) return null;
        double? limitMs = error.LimitMilliseconds ?? (step is { TimeoutMs: > 0 } ? step.TimeoutMs : null);
        // 역할 실습(웨이퍼, 2026-12-06): 센서 정의 이름("Stage Sensor 1")은 기본 이름이다. 장비 배치에서 지은 부품 이름(ScreenNames.DeviceName)을 쓴다.
        var name = project.Devices.FirstOrDefault(device => device.Sensor?.OutputChannelId == channelId) is { } sensor
            && ScreenNames.DeviceName(project, sensor.Id) is { Length: > 0 } sensorName
            ? sensorName
            // 신호 대기 · 트리거 입력 모두 알람 제목과 같은 신호 이름(ScreenNames.Signal)이다. 화면 태그는 문장에 넣지 않는다.
            : ScreenNames.Signal(project, channelId);
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandCauseWait"), name,
            OpenVisionLanguageService.T(on ? "Shell.SignalOn" : "Shell.SignalOff"),
            limitMs is { } limit ? (limit / 1000d).ToString("0.###", CultureInfo.CurrentCulture) : "-");
    }

    // 알람과 관계있는 대상 ID: 스텝 대상과, 대상이 장치이거나 장치 채널이면 그 장치의 채널 · 트리거 입력.
    private static HashSet<string> AlarmTargets(MachineProjectDocument project, SequenceExecutionError error)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var step = project.Sequences.FirstOrDefault(item => item.Id == error.SequenceId)?.Steps.FirstOrDefault(item => item.Id == error.StepId);
        if (step?.TargetId is not { Length: > 0 } target) return ids;
        ids.Add(target);
        foreach (var device in project.Devices.Where(device => device.Id == target || device.ChannelIds.Contains(target)))
        {
            ids.Add(device.Id);
            ids.UnionWith(device.ChannelIds);
            if (device.Camera?.TriggerInputChannelId is { Length: > 0 } trigger) ids.Add(trigger);
        }
        return ids;
    }

    // 이상 조건 대상(채널 · 축 · 배치 부품)이 알람 대상과 같은 장치인지. 배치 부품은 묶인 장치로 본다.
    private static bool IsRelated(MachineProjectDocument project, HashSet<string> targets, string conditionTargetId) =>
        targets.Contains(conditionTargetId)
        || project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == conditionTargetId)?.BehaviorBindingId is { } bound && targets.Contains(bound);

    private void DisableCondition()
    {
        if (!IsExternalInspectionError && _faultConditionsOn) { DisableFaultConditions(); return; }
        if (!IsExternalInspectionError || _getConditions?.Invoke() is not { } live) return;
        var on = StillOn(_getConditionsAtRunStart?.Invoke(), live);
        if (!(on.Mode || on.Delay || on.Reject || on.Disconnect)) return;
        if (on.Mode) live.ResponseMode = InspectionResponseMode.FollowRecipe;
        if (on.Disconnect) live.NeverConnected = false;
        if (on.Reject) live.RejectRequest = false;
        if (on.Delay) live.DelayText = VisionResponseConditionsViewModel.DefaultDelaySeconds.ToString("0.#", CultureInfo.InvariantCulture);
        _showToast?.Invoke(OpenVisionLanguageService.T("Alarm.BandConditionsOffToast"));
        Refresh();
    }

    private void OpenIntegration()
    {
        if (IsExternalInspectionError && _cameraId is { } cameraId) _openIntegration?.Invoke(cameraId);
    }

    // 판정 방식 변경은 콜백이 하고 토스트도 콜백이 성공할 때 낸다. 바뀐 뒤에는 외부 검사 오류가 아니므로 띠의 고칠 길이 사라진다.
    private void SwitchToBuiltIn()
    {
        if (!IsExternalInspectionError || _cameraId is not { } cameraId || !CanSwitchToBuiltIn) return;
        _switchToBuiltIn!(cameraId);
        Refresh();
    }

    private protected override void OnAlarmChanged()
    {
        Refresh();
        NotifyCylinderStop();
    }

    private void GoToCause()
    {
        if (_location is null || _getNavigateCommand() is not { } navigate || !navigate.CanExecute(_location)) return;
        navigate.Execute(_location);
        // 고칠 단추 후보가 있으면 이동 뒤에도 띠를 남겨 제안 값 단추를 누를 수 있게 한다.
        if (_fixCandidates.Count == 0) Dismiss();
    }

    private void Dismiss()
    {
        if (HasRecoveredStop)
        {
            _dismissedRecovery = _debugger.CylinderStop;
            NotifyCylinderStop();
            return;
        }
        if (_internalItem is not null) { ClearInternalError(); return; }
        if (_location is null) return;
        _dismissedKey = KeyOf(_location);
        Refresh();
    }
}

/// <summary>알람 띠의 보조 고칠 단추 하나(글자 + 명령). AutomationId는 RuntimeAlarmBandFix_{0부터 세는 순번}.</summary>
public sealed record RuntimeAlarmBandFix(string AutomationId, string Text, ICommand Command);
