using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>설비 이상을 고르고 엔진에 걸고 푸는 화면 모델. 본체는 FaultManagerViewModel로만 안다.</summary>
public sealed class EquipmentFaultsViewModel : ViewModelBase, IFaultManager
{
    public VisionResponseConditionsViewModel VisionConditions { get; } = new();
    public ObservableCollection<ActiveSimulationFaultItem> ActiveFaults { get; } = new();
    public bool HasActiveFaults => ActiveFaults.Count > 0;
    public int ActiveFaultCount => ActiveFaults.Count;
    public bool HasActiveConditions => ActiveConditionCount > 0;
    public IReadOnlyList<(string TargetId, string DisplayText)> ActiveFaultDetails =>
        ActiveFaults.Select(fault => (fault.TargetId, fault.DisplayText)).ToArray();

    private Func<Action<SimulationFaultKind, string, FaultQuickMode>?>? BeginQuickModeObservation { get; set; }
    private Func<Action<int>?>? BeginQuickClearAllObservation { get; set; }
    internal Action<string>? ToastNotifier { get; set; }
    internal Action<string, string, Action>? ToastActionNotifier { get; set; }
    Action<string>? IFaultManager.ToastNotifier { get => ToastNotifier; set => ToastNotifier = value; }
    Action<string, string, Action>? IFaultManager.ToastActionNotifier { get => ToastActionNotifier; set => ToastActionNotifier = value; }

    void IFaultManager.ObserveLessonActions(IStudioLessons? lessons)
    {
        BeginQuickModeObservation = () => lessons?.BeginFaultToggle() is { } observe
            ? (kind, channel, mode) => observe(kind.ToString(), channel, mode switch
            {
                FaultQuickMode.AlwaysOn => true,
                FaultQuickMode.AlwaysOff => false,
                _ => null
            })
            : null;
        BeginQuickClearAllObservation = lessons is null ? null : lessons.BeginFaultClearAll;
    }

    IReadOnlyList<SimulationCommand> IFaultManager.CaptureObservationStimuli() => CaptureObservationStimuli();
    Task IFaultManager.ApplyRunConditionsAsync(IReadOnlyList<SimulationCommand> conditions, SimulationSnapshot snapshot, CancellationToken cancellationToken)
    {
        var active = snapshot.GetFaults().Select(fault => (fault.Kind, fault.TargetId)).ToHashSet();
        return ApplyRunConditionsAsync(conditions.Cast<InjectSimulationFaultCommand>()
            .Where(condition => !active.Contains((condition.Kind, condition.TargetId))).ToArray(), cancellationToken);
    }

    IReadOnlyList<string> IFaultManager.DescribeRunConditions() => RunStartFaultConditions.Build(this);
    string? IFaultManager.RunDelayWarning() => RunStartFaultConditions.DelayWarning(this);
    void IFaultManager.ClearRunConditions() => RunStartFaultConditions.Clear(this);
    Task IFaultManager.ApplyPendingAsync() => ApplyPendingAsync();
    void IFaultManager.SetLive(bool value) => SetLive(value);
    void IFaultManager.SetEnabled(bool value, bool invalidateCommands) => SetEnabled(value, invalidateCommands);
    void IFaultManager.SetPaused(bool value) => SetPaused(value);
    void IFaultManager.InvalidateCommands() => InvalidateCommands();

    private static readonly IReadOnlyList<SimulationFaultKindOption> KindOptions =
    [
        new(SimulationFaultKind.StuckDigitalInput, "Stuck digital input"),
        new(SimulationFaultKind.CylinderTravelBlocked, "Blocked cylinder travel"),
        new(SimulationFaultKind.AxisMotionBlocked, "Blocked axis motion"),
        new(SimulationFaultKind.AxisFollowingError, "Axis following error"),
        new(SimulationFaultKind.CylinderExtendedSensorLost, "Cylinder sensor lost"),
        new(SimulationFaultKind.AxisServoAlarm, "Axis servo alarm")
    ];

    private static readonly IReadOnlyList<FaultForcedValueOption> ValueOptions =
    [
        new(false, "Force OFF"),
        new(true, "Force ON")
    ];

    private readonly Func<SimulationCommand, Task<SimulationCommandResult>> _dispatch;
    private readonly Func<MachineProjectDocument>? _getProject;
    private readonly Func<long>? _getRevision;
    private readonly SimulationFaultTargetCatalog _targetCatalog = new();
    private SimulationSnapshot? _latestSnapshot;
    private SimulationFaultKindOption _selectedKind = KindOptions[0];
    private SimulationFaultTarget? _selectedTarget;
    private FaultForcedValueOption _selectedForcedValue = ValueOptions[0];
    private ActiveSimulationFaultItem? _selectedActiveFault;
    private string _clearAllNoticeText = string.Empty;
    private string _operationStatusText = OpenVisionLanguageService.T(
        "Fault.SelectTargetHint",
        "런타임 대상을 선택해 고장을 주입하세요.",
        "Select a runtime target to inject a fault.");
    private bool _isEnabled;
    // 엔진에 바로 보낼 수 있는지(실행 모드). 아니면 조작은 _pending에만 쌓이고 실행 시작 때 ApplyPendingAsync가 엔진에 보낸다. 레시피·설정 파일에는 저장하지 않는다.
    private bool _isLive;
    private readonly Dictionary<(SimulationFaultKind Kind, string TargetId), InjectSimulationFaultCommand> _pending = new();
    private MachineProjectDocument? _conditionProject;
    private bool _isPaused;
    private bool _isOperationPending;
    private ICommand? _injectCommand;
    private ICommand? _clearSelectedCommand;
    private ICommand? _clearAllCommand;
    private ICommand? _quickClearAllCommand;
    private RelayCommand? _resetVisionConditionsCommand;
    private int _operationGeneration;
    private int _disposed;

    /// <param name="getRevision">레시피 판(제자리 변경 포함 편집마다 오른다). 주면 실행 스냅샷의 대상 원천 · 레시피 · 판 · 언어가 그대로일 때
    /// 대상 이름 · 대상 목록 · 띠 행 글을 다시 계산하지 않는다(<see cref="SameTargetSources"/>). 없으면 예전처럼 스냅샷마다 다시 계산한다.</param>
    public EquipmentFaultsViewModel(
        Func<SimulationCommand, Task<SimulationCommandResult>> dispatch,
        Func<MachineProjectDocument>? getProject = null,
        Func<long>? getRevision = null)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _getProject = getProject;
        _getRevision = getRevision;
        VisionConditions.Changed += (_, _) => RaiseConditionCountChanged();
    }

    /// <summary>고장 수 + 비전 조건 수. HasActiveFaults(실행 제어 허용 판단에 쓰임)에는 넣지 않는다.</summary>
    public int ActiveConditionCount => ActiveFaults.Count + VisionConditions.ActiveCount;

    private void RaiseConditionCountChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(ActiveConditionCount));
        OnPropertyChanged(nameof(HasActiveConditions));
        OnPropertyChanged(nameof(ActiveFaultChipText));
        OnPropertyChanged(nameof(ActiveFaultTitleChipText));
        _resetVisionConditionsCommand?.RaiseCanExecuteChanged();
        RaiseShownChanged();
    }

    /// <summary>[검사 조건 기본값으로 되돌리기]. 비전 응답 조건이 하나라도 기본과 다르거나 검사 실행 방식이 자동 응답일 때만 실행된다.</summary>
    public ICommand ResetVisionConditionsCommand => _resetVisionConditionsCommand ??= new RelayCommand(
        _ => ResetVisionConditions(),
        _ => !IsDisposed && VisionConditions.CanReset);

    // ---- 시안 v26 R13: 띠에는 켠 조건과 [조건 추가 ▾]로 넣은 조건만 보인다 ----

    private bool _isVisionRowPinned;

    /// <summary>비전 응답 줄(응답 · 연결 끊김 · 지연)이 띠에 보이는지. 기본과 다른 값이 있거나 [조건 추가 ▾]로 넣었을 때.</summary>
    public bool IsVisionRowShown => _isVisionRowPinned || VisionConditions.ActiveCount > 0;

    /// <summary>띠 본문에 보일 줄이 하나라도 있는지. 없으면 머리 한 줄("이상 조건 없음 · [조건 추가 ▾]")만 남는다.</summary>
    public bool HasShownConditions => IsVisionRowShown || QuickItems.Any(item => item.IsShown);

    /// <summary>[조건 추가 ▾] 목록: 아직 띠에 없는 행과(대상 장치 순서 그대로) 비전 응답 줄.</summary>
    // 스냅샷마다 RaiseShownChanged로 알리므로 항목(글 · 행)이 같으면 같은 배열을 돌려준다. 새 배열이면 묶인 메뉴가 항목을 매번 새로 만든다.
    public IReadOnlyList<FaultConditionAddOption> AddableConditions
    {
        get
        {
            var next = QuickItems.Where(item => !item.IsShown).Select(item => new FaultConditionAddOption(item.Label, item))
                .Concat(IsVisionRowShown ? [] : [new FaultConditionAddOption(OpenVisionLanguageService.T("V26Ver.AddVisionResponse"), null)])
                .ToArray();
            if (!next.SequenceEqual(_addableConditions)) _addableConditions = next;
            return _addableConditions;
        }
    }
    private FaultConditionAddOption[] _addableConditions = [];

    public ICommand AddConditionCommand => _addConditionCommand ??= new RelayCommand(
        parameter =>
        {
            if (parameter is FaultConditionAddOption { Item: { } item })
            {
                item.IsPinned = true;
                // 체크 하나로 켜는 행(미감지 · 서보 알람)은 넣는 것이 곧 켜는 뜻이라 바로 켠다. 상시 ON/OFF를 골라야 하는 세그먼트 · 값 입력 행은 넣기만 한다.
                if (!item.IsSegment && !item.IsAnalog && item.IsNormal && item.SetModeCommand.CanExecute(nameof(FaultQuickMode.AlwaysOn)))
                    item.SetModeCommand.Execute(nameof(FaultQuickMode.AlwaysOn));
            }
            else if (parameter is FaultConditionAddOption) _isVisionRowPinned = true;
            RaiseShownChanged();
        },
        parameter => !IsDisposed && parameter is FaultConditionAddOption);

    private ICommand? _addConditionCommand;

    private void UnpinAllConditions()
    {
        foreach (var item in QuickItems) item.IsPinned = false;
        _isVisionRowPinned = false;
        RaiseShownChanged();
    }

    private void RaiseShownChanged()
    {
        if (IsDisposed) return;
        OnPropertyChanged(nameof(IsVisionRowShown));
        OnPropertyChanged(nameof(HasShownConditions));
        OnPropertyChanged(nameof(AddableConditions));
    }

    private void ResetVisionConditions()
    {
        _isVisionRowPinned = false;
        var changes = VisionConditions.ResetToDefaults();
        var details = string.Join(" · ", changes.Select(change => change.Changed
            ? Format("Verify.VisionResetChanged", change.Name, change.Before, change.After)
            : Format("Verify.VisionResetSame", change.Name)));
        ToastNotifier?.Invoke(Format("Verify.VisionResetToast", details));
    }

    public IReadOnlyList<SimulationFaultKindOption> AvailableKinds => KindOptions;
    public IReadOnlyList<FaultForcedValueOption> ForcedValueOptions => ValueOptions;
    public ObservableCollection<SimulationFaultTarget> Targets { get; } = new();

    internal IReadOnlyList<InjectSimulationFaultCommand> CaptureObservationStimuli() =>
        _pending.Values.Concat(ActiveFaults.Select(fault =>
            new InjectSimulationFaultCommand(fault.Kind, fault.TargetId, fault.ForcedValue, fault.AnalogValue)))
            .DistinctBy(fault => (fault.Kind, fault.TargetId)).ToArray();

    /// <summary>이상 조건 띠 행: StuckDigitalInput 대상, 실린더 미감지 대상, 서보 알람 대상 순. 대상 목록은 스냅숏에서 종류별로 얻는다.</summary>
    public ObservableCollection<FaultQuickToggleItem> QuickItems { get; } = new();

    // 화면 활성은 IsEnabled에 묶고, 조작 중 중복 조작은 각 행 명령의 CanExecute가 막는다.
    private bool CanOperateQuick => !IsDisposed && IsEnabled && !IsOperationPending;

    public string ActiveFaultChipText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Verify.FaultOnCount"),
        ActiveConditionCount);

    private bool _isVerificationResultShown;
    private bool _isSummaryUnfolded;

    /// <summary>검증 결과가 있는 TC를 보는 중이면 이상 조건 막대를 한 줄 요약으로 접는다. [펼치기]로 펼친 상태는 TC를 바꾸면 해제한다.</summary>
    public bool IsFaultSummaryMode => _isVerificationResultShown && !_isSummaryUnfolded;

    public void SetVerificationResultShown(bool shown)
    {
        _isVerificationResultShown = shown;
        _isSummaryUnfolded = false;
        OnPropertyChanged(nameof(IsFaultSummaryMode));
    }

    public ICommand UnfoldSummaryCommand => _unfoldSummaryCommand ??= new RelayCommand(_ =>
    {
        _isSummaryUnfolded = true;
        OnPropertyChanged(nameof(IsFaultSummaryMode));
    });
    private ICommand? _unfoldSummaryCommand;

    /// <summary>"이상 조건: 패널 감지 센서 상시 ON" 형태의 요약(장치 이름, 내부 ID는 쓰지 않음). 고착 신호가 없으면 "없음".</summary>
    public string FaultSummaryText
    {
        get
        {
            var stuck = ActiveFaults.Where(fault => fault.Kind == SimulationFaultKind.StuckDigitalInput && fault.ForcedValue is not null)
                .Select(fault => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(fault.ForcedValue == true ? "Verify.FaultSummary.StuckOn" : "Verify.FaultSummary.StuckOff"), TargetDisplayName(fault.TargetId)));
            var list = string.Join(", ", stuck);
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Verify.FaultSummary"),
                list.Length > 0 ? list : OpenVisionLanguageService.T("Verify.FaultSummary.None"));
        }
    }

    public string ActiveFaultTitleChipText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.FaultChipCount"), ActiveConditionCount);

    public SimulationFaultKindOption SelectedKind
    {
        get => _selectedKind;
        set
        {
            if (IsDisposed || value is null)
            {
                return;
            }

            if (!SetProperty(ref _selectedKind, value))
            {
                return;
            }

            OnPropertyChanged(nameof(RequiresForcedValue));
            RefreshTargets();
        }
    }

    public SimulationFaultTarget? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (!IsDisposed && SetProperty(ref _selectedTarget, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public FaultForcedValueOption SelectedForcedValue
    {
        get => _selectedForcedValue;
        set
        {
            if (!IsDisposed && value is not null)
            {
                SetProperty(ref _selectedForcedValue, value);
            }
        }
    }

    public ActiveSimulationFaultItem? SelectedActiveFault
    {
        get => _selectedActiveFault;
        set
        {
            if (!IsDisposed && SetProperty(ref _selectedActiveFault, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetEnabled(value, invalidateCommands: true);
    }

    internal void SetLive(bool value) => _isLive = value;

    internal void SetEnabled(bool value, bool invalidateCommands)
    {
        if (IsDisposed || !SetProperty(ref _isEnabled, value, nameof(IsEnabled)))
        {
            return;
        }

        Interlocked.Increment(ref _operationGeneration);
        if (invalidateCommands)
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>시뮬레이션 일시정지 여부. 설비 이상 탭의 "일시정지 중에는 이상 조건을 바꾸지 않습니다" 안내 표시에만 쓰고, 조작을 막지는 않는다.</summary>
    public bool IsPaused => _isPaused;

    internal void SetPaused(bool value)
    {
        if (!IsDisposed)
        {
            SetProperty(ref _isPaused, value, nameof(IsPaused));
        }
    }

    internal void InvalidateCommands()
    {
        if (IsDisposed)
        {
            return;
        }

        (_injectCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearSelectedCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_quickClearAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    public bool RequiresForcedValue =>
        SelectedKind.Kind == SimulationFaultKind.StuckDigitalInput;

    public bool HasTargets => Targets.Count > 0;

    public string TargetSelectionHelpText => HasTargets
        ? string.Empty
        : OpenVisionLanguageService.T(
            "Fault.NoMatchingTarget",
            "현재 스냅샷에 이 고장 유형과 일치하는 런타임 대상이 없습니다.",
            "No matching runtime target for this fault type in the current snapshot.");

    public string ActiveFaultCountText => ActiveFaults.Count == 0
        ? OpenVisionLanguageService.T("Fault.NoActiveFaults")
        : ActiveFaults.Count == 1
            ? OpenVisionLanguageService.T("Fault.OneActiveFault")
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Fault.ActiveFaults"),
                ActiveFaults.Count);

    /// <summary>[모두 해제] 완료 안내. 이상이 다시 켜지면 지운다.</summary>
    public string ClearAllNoticeText
    {
        get => _clearAllNoticeText;
        private set
        {
            if (!IsDisposed)
            {
                SetProperty(ref _clearAllNoticeText, value);
            }
        }
    }

    public string OperationStatusText
    {
        get => _operationStatusText;
        private set
        {
            if (!IsDisposed)
            {
                SetProperty(ref _operationStatusText, value);
            }
        }
    }

    public ICommand InjectCommand => _injectCommand ??= new AsyncRelayCommand(
        _ => RunOperationAsync(InjectAsync),
        _ => CanInject());

    public ICommand ClearSelectedCommand => _clearSelectedCommand ??= new AsyncRelayCommand(
        _ => RunOperationAsync(ClearSelectedAsync),
        _ => !IsDisposed && IsEnabled && !_isOperationPending && SelectedActiveFault is not null);

    public ICommand ClearAllCommand => _clearAllCommand ??= new AsyncRelayCommand(
        _ => RunOperationAsync(() => ClearAllAsync()),
        _ => !IsDisposed && IsEnabled && !_isOperationPending && ActiveFaults.Count > 0);

    /// <summary>이상 조건 띠의 [모두 해제]. 시안은 켜진 항목이 없어도 실행 중이 아니면 누를 수 있으므로 ActiveFaults 개수를 조건에 넣지 않는다.</summary>
    public ICommand QuickClearAllCommand => _quickClearAllCommand ??= new AsyncRelayCommand(
        _ => RunOperationAsync(() => ClearAllAsync(BeginQuickClearAllObservation?.Invoke())),
        _ => CanOperateQuick);

    public void RefreshLocalization()
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(AvailableKinds));
        OnPropertyChanged(nameof(ForcedValueOptions));
        OnPropertyChanged(nameof(TargetSelectionHelpText));
        OnPropertyChanged(nameof(ActiveFaultCountText));
        OnPropertyChanged(nameof(FaultSummaryText));
        OnPropertyChanged(nameof(ActiveFaultChipText));
        OnPropertyChanged(nameof(ActiveFaultTitleChipText));
        VisionConditions.RefreshLocalization();
        OperationStatusText = OpenVisionLanguageService.T(
            HasActiveFaults ? "Fault.ActiveHint" : "Fault.SelectTargetHint");
        if (_latestSnapshot is not null)
        {
            // 언어를 바꾸면 이름 · 행 글을 모두 다시 만든다.
            _targetSourceSnapshot = null;
            ApplySnapshot(_latestSnapshot);
        }
    }

    public bool IsOperationPending => _isOperationPending;

    private void SetOperationPending(bool value)
    {
        if (!IsDisposed && SetProperty(ref _isOperationPending, value, nameof(IsOperationPending)))
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void ApplySnapshot(SimulationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (IsDisposed)
        {
            return;
        }

        _latestSnapshot = snapshot;
        var hadActiveFaults = ActiveFaults.Count > 0;

        (SimulationFaultKind Kind, string TargetId)? selectedKey = SelectedActiveFault is null
            ? null
            : (SelectedActiveFault.Kind, SelectedActiveFault.TargetId);
        // 축은 실행 스냅샷의 축 정의 이름 대신 레시피의 축 화면 이름(활성 배치에 묶인 스테이지가 하나면 그 부품 이름)을 쓴다. 레시피에 없는 축만 스냅샷 이름.
        var namingProject = _getProject?.Invoke();
        // 재생 중에는 스냅샷마다 이 경로를 지난다. 대상 원천 · 레시피 · 판 · 언어가 지난 스냅샷과 같으면 이름 사전 · 대상 목록 · 띠 행 글이 같으므로 다시 만들지 않고,
        // 켜진 이상 조건도 같으면 목록을 비우고 다시 채우지 않는다(비우면 묶인 목록이 스냅샷마다 Reset을 받는다). 2026-12-06 재생 할당 측정.
        var sameSources = SameTargetSources(snapshot, namingProject);
        var sameFaults = sameSources && SameFaults(_appliedFaults, snapshot.GetFaults());
        RememberTargetSources(snapshot, namingProject);
        _appliedFaults = snapshot.GetFaults();
        if (!sameSources)
        {
            _snapshotNames = snapshot.Signals
                .Select(signal => (signal.Id, signal.Name))
                .Concat(snapshot.AnalogSignals.Select(signal => (signal.Id, signal.Name)))
                .Concat(snapshot.LayoutComponents.Select(component => (component.Id, component.Name)))
                .Concat(snapshot.Axes.Select(axis => (axis.Id,
                    Name: namingProject is not null && ScreenNames.AxisName(namingProject, axis.Id) is { Length: > 0 } axisName ? axisName : axis.Name)))
                .GroupBy(item => item.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.Ordinal);
        }
        var names = _snapshotNames;

        if (sameFaults)
        {
            if (ActiveFaults.Count > 0)
            {
                ClearAllNoticeText = string.Empty;
            }
            SyncQuickItems(reuseTargets: true);
            RefreshTargetsFromSnapshot(sameSources: true);
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        ActiveFaults.Clear();
        foreach (var fault in snapshot.GetFaults())
        {
            // TargetName은 예전처럼 실행 스냅샷의 이름이고, 화면 문구 DisplayText는 레시피 장치 이름으로 만든다.
            // 스냅샷 이름이 비거나 대상 ID와 같으면 ID 대신 화면 이름(TargetDisplayName)을 쓴다.
            names.TryGetValue(fault.TargetId, out var name);
            var targetLabel = string.IsNullOrWhiteSpace(name) || name == fault.TargetId ? TargetDisplayName(fault.TargetId) : name;
            var displayText = DescribeCondition(fault.Kind, fault.TargetId, fault.ForcedValue, fault.AnalogValue);
            var tag = TargetTag(namingProject, fault.TargetId);
            ActiveFaults.Add(new ActiveSimulationFaultItem(
                fault.Kind,
                fault.TargetId,
                targetLabel,
                displayText,
                fault.ForcedValue,
                fault.ActivatedTick)
            {
                AnalogValue = fault.AnalogValue,
                TargetTag = tag.Length > 0 && !displayText.Contains(tag, StringComparison.Ordinal) ? tag : string.Empty
            });
        }

        SelectedActiveFault = selectedKey is null
            ? ActiveFaults.FirstOrDefault()
            : ActiveFaults.FirstOrDefault(item =>
                item.Kind == selectedKey.Value.Kind
                && string.Equals(item.TargetId, selectedKey.Value.TargetId, StringComparison.Ordinal))
                ?? ActiveFaults.FirstOrDefault();

        OnPropertyChanged(nameof(ActiveFaultCountText));
        OnPropertyChanged(nameof(FaultSummaryText));
        OnPropertyChanged(nameof(ActiveFaultChipText));
        OnPropertyChanged(nameof(ActiveFaultTitleChipText));
        OnPropertyChanged(nameof(HasActiveFaults));
        OnPropertyChanged(nameof(ActiveFaultCount));
        OnPropertyChanged(nameof(ActiveConditionCount));
        OnPropertyChanged(nameof(HasActiveConditions));
        if (ActiveFaults.Count > 0)
        {
            ClearAllNoticeText = string.Empty;
        }

        SyncQuickItems(reuseTargets: sameSources);
        if (hadActiveFaults && ActiveFaults.Count == 0)
        {
            OperationStatusText = OpenVisionLanguageService.T("Fault.RuntimeCleared");
        }
        RefreshTargetsFromSnapshot(sameSources);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- 스냅샷 대상 원천 비교(재생 할당 줄이기, 2026-12-06) ----
    // 대상 이름 사전 · 대상 목록 · 띠 행은 스냅샷의 신호 · 아날로그 신호 · 배치 부품 · 축의 ID · 이름 · 종류(부품은 센서 출력 채널)와
    // 레시피(객체 · 판) · 언어로만 정해진다. 이 값이 지난번과 같으면 결과도 같다.
    private SimulationSnapshot? _targetSourceSnapshot;
    private MachineProjectDocument? _targetSourceProject;
    private long _targetSourceRevision;
    private OpenVisionLanguage _targetSourceLanguage;
    private IReadOnlyList<SimulationFaultSnapshot>? _appliedFaults;
    // 지금 Targets를 만든 고장 종류. 원천이 같아도 종류가 바뀌었으면 다시 만든다.
    private SimulationFaultKind? _targetsKind;

    private bool SameTargetSources(SimulationSnapshot snapshot, MachineProjectDocument? project)
    {
        if (_getRevision is null || _targetSourceSnapshot is not { } previous
            || !ReferenceEquals(_targetSourceProject, project) || _targetSourceRevision != _getRevision()
            || _targetSourceLanguage != OpenVisionLanguageService.CurrentLanguage)
        {
            return false;
        }
        if (ReferenceEquals(previous, snapshot)) return true;
        if (previous.Signals.Count != snapshot.Signals.Count || previous.AnalogSignals.Count != snapshot.AnalogSignals.Count
            || previous.LayoutComponents.Count != snapshot.LayoutComponents.Count || previous.Axes.Count != snapshot.Axes.Count)
        {
            return false;
        }
        for (int index = 0; index < snapshot.Signals.Count; index++)
        {
            var (a, b) = (previous.Signals[index], snapshot.Signals[index]);
            if (a.Kind != b.Kind || !string.Equals(a.Id, b.Id, StringComparison.Ordinal) || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
        }
        for (int index = 0; index < snapshot.AnalogSignals.Count; index++)
        {
            var (a, b) = (previous.AnalogSignals[index], snapshot.AnalogSignals[index]);
            if (a.Kind != b.Kind || !string.Equals(a.Id, b.Id, StringComparison.Ordinal) || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
        }
        for (int index = 0; index < snapshot.LayoutComponents.Count; index++)
        {
            var (a, b) = (previous.LayoutComponents[index], snapshot.LayoutComponents[index]);
            if (a.Kind != b.Kind || !string.Equals(a.Id, b.Id, StringComparison.Ordinal) || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || !string.Equals(a.SensorOutputChannelId, b.SensorOutputChannelId, StringComparison.Ordinal)) return false;
        }
        for (int index = 0; index < snapshot.Axes.Count; index++)
        {
            var (a, b) = (previous.Axes[index], snapshot.Axes[index]);
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    // 비교 기준은 늘 마지막 스냅샷으로 바꾼다(같은 원천이면 어느 쪽이든 결과가 같고, 지난 스냅샷을 붙잡아 두지 않는다).
    private void RememberTargetSources(SimulationSnapshot snapshot, MachineProjectDocument? project)
    {
        _targetSourceSnapshot = snapshot;
        _targetSourceProject = project;
        _targetSourceRevision = _getRevision?.Invoke() ?? 0;
        _targetSourceLanguage = OpenVisionLanguageService.CurrentLanguage;
    }

    private static bool SameFaults(IReadOnlyList<SimulationFaultSnapshot>? previous, IReadOnlyList<SimulationFaultSnapshot> current)
    {
        if (previous is null || previous.Count != current.Count) return false;
        if (ReferenceEquals(previous, current)) return true;
        for (int index = 0; index < current.Count; index++)
        {
            if (!Equals(previous[index], current[index])) return false;
        }
        return true;
    }

    private void RefreshTargetsFromSnapshot(bool sameSources)
    {
        if (!sameSources || _targetsKind != SelectedKind.Kind)
        {
            RefreshTargets();
            return;
        }
        // 대상 목록이 그대로이므로 RefreshTargets처럼 고른 대상(ID 기준)만 맞춘다. 목록 · 개수 · 안내 글은 바뀌지 않아 알리지 않는다.
        var previousTargetId = SelectedTarget?.Id;
        SimulationFaultTarget? match = null;
        for (int index = 0; index < Targets.Count && match is null; index++)
        {
            if (string.Equals(Targets[index].Id, previousTargetId, StringComparison.Ordinal)) match = Targets[index];
        }
        SelectedTarget = match ?? (Targets.Count > 0 ? Targets[0] : null);
    }

    private static readonly SimulationFaultKind[] QuickKinds =
    [
        SimulationFaultKind.StuckDigitalInput,
        SimulationFaultKind.CylinderExtendedSensorLost,
        SimulationFaultKind.AxisServoAlarm
    ];

    /// <param name="reuseTargets">ApplySnapshot이 대상 원천 · 레시피 · 판 · 언어가 지난번과 같다고 본 때. 행 목록과 행 글은 그대로이므로 켜짐 상태만 맞춘다.</param>
    private void SyncQuickItems(bool reuseTargets = false)
    {
        var project = _getProject?.Invoke();
        if (project?.Id != _conditionProject?.Id)
        {
            _pending.Clear();
            QuickItems.Clear();
        }
        _conditionProject = project;
        var detectionLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        var wanted = reuseTargets || _latestSnapshot is null
            ? new List<SimulationFaultTarget>()
            : QuickKinds.SelectMany(kind => _targetCatalog.GetTargets(_latestSnapshot, kind)).ToList();
        // 시안의 띠는 센서 신호만 세그먼트로 보인다. 축·실린더 신호는 표시에서만 거르고, 대상 카탈로그·저장 계약은 그대로 둔다.
        if (!reuseTargets && _latestSnapshot is not null)
        {
            var sensorChannels = _latestSnapshot.LayoutComponents
                .Where(component => component.Kind == OpenVisionLab.Machine.Core.Layouts.LayoutComponentKind.DigitalSensor && component.SensorOutputChannelId is not null)
                .Select(component => component.SensorOutputChannelId!)
                .ToHashSet(StringComparer.Ordinal);
            var ioDigital = new HashSet<string>(StringComparer.Ordinal);
            var ioAnalog = new HashSet<string>(StringComparer.Ordinal);
            if (project is not null)
            {
                foreach (var device in project.Devices)
                {
                    // DescribeCondition의 "… 미감지"와 같은 이름(장비 배치에서 바꾼 부품 이름 우선).
                    if (device.IndexTable is { } table)
                        detectionLabels[table.InPositionChannelId] = Format("Verify.FaultTableNoSenseFormat", ScreenNames.DeviceName(project, device.Id));
                    if (device.Robot is { } robot)
                        detectionLabels[robot.GrippedChannelId] = Format("Verify.FaultRobotNoSenseFormat", ScreenNames.DeviceName(project, device.Id));
                    if (device.Kind != DeviceKind.IoBlock) continue;
                    foreach (string id in device.ChannelIds)
                    {
                        ioAnalog.Add(id);
                        if (id != device.Properties.GetValueOrDefault("pressure.ready")) ioDigital.Add(id);
                    }
                }
            }
            if (sensorChannels.Count > 0)
            {
                wanted.RemoveAll(target => target.Kind == SimulationFaultKind.StuckDigitalInput
                    && !sensorChannels.Contains(target.Id) && !ioDigital.Contains(target.Id) && !detectionLabels.ContainsKey(target.Id));
            }
            wanted.AddRange(_targetCatalog.GetTargets(_latestSnapshot, SimulationFaultKind.AnalogInputValue)
                .Where(target => ioAnalog.Contains(target.Id)));
        }
        var same = reuseTargets || QuickItems.Count == wanted.Count
            && QuickItems.Zip(wanted).All(pair => pair.First.Kind == pair.Second.Kind
                && pair.First.Target == pair.Second
                && pair.First.IsDetectionLoss == detectionLabels.ContainsKey(pair.Second.Id));
        if (!same)
        {
            QuickItems.Clear();
            foreach (var target in wanted)
            {
                QuickItems.Add(new FaultQuickToggleItem(target, string.Empty, ApplyQuickModeAsync, () => CanOperateQuick,
                    detectionLabels.ContainsKey(target.Id), ApplyQuickAnalogAsync));
            }
        }

        foreach (var item in QuickItems)
        {
            if (!reuseTargets)
            {
                var name = QuickTargetName(project, item.Target);
                item.Label = item.Kind switch
                {
                    SimulationFaultKind.CylinderExtendedSensorLost => Format("Verify.FaultCylinderNoSenseFormat", name),
                    SimulationFaultKind.AxisServoAlarm => Format("Verify.FaultServoAlarmFormat", name),
                    _ => detectionLabels.GetValueOrDefault(item.Target.Id, name)
                };
            }
            var active = ActiveFaults.FirstOrDefault(fault => fault.Kind == item.Kind
                && string.Equals(fault.TargetId, item.Target.Id, StringComparison.Ordinal));
            _pending.TryGetValue((item.Kind, item.Target.Id), out var pending);
            if (item.IsAnalog)
            {
                item.SynchronizeAnalogText((pending?.AnalogValue ?? active?.AnalogValue)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty);
                continue;
            }
            if (!_isLive && pending is not null)
            {
                item.Mode = item.IsSegment ? (pending.ForcedValue == true ? FaultQuickMode.AlwaysOn : FaultQuickMode.AlwaysOff) : FaultQuickMode.AlwaysOn;
                continue;
            }
            item.Mode = active is null
                ? FaultQuickMode.Normal
                : item.IsSegment
                    ? active.ForcedValue switch
                    {
                        true => FaultQuickMode.AlwaysOn,
                        false => FaultQuickMode.AlwaysOff,
                        null => FaultQuickMode.Normal
                    }
                    : FaultQuickMode.AlwaysOn;
        }
        RaiseShownChanged();
    }

    private Task ApplyQuickAnalogAsync(FaultQuickToggleItem item, string text) => RunOperationAsync(async () =>
    {
        if (!IsEnabled || IsDisposed) return;
        double? value = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) || !double.IsFinite(parsed))
            {
                ToastNotifier?.Invoke(OpenVisionLanguageService.T("Verify.FaultAnalogInvalid"));
                return;
            }
            value = parsed;
        }

        var target = item.Target;
        var key = (target.Kind, target.Id);
        var command = new InjectSimulationFaultCommand(target.Kind, target.Id, analogValue: value);
        if (!_isLive)
        {
            if (value.HasValue) _pending[key] = command;
            else _pending.Remove(key);
        }
        else
        {
            var generation = Volatile.Read(ref _operationGeneration);
            if (ActiveFaults.Any(fault => fault.Kind == key.Kind && fault.TargetId == key.Id))
            {
                var cleared = await _dispatch(new ClearSimulationFaultCommand(key.Kind, key.Id));
                if (!IsOperationCurrent(generation)) return;
                if (!cleared.IsAccepted)
                {
                    ToastNotifier?.Invoke(FormatRejection(cleared));
                    return;
                }
            }
            if (value.HasValue)
            {
                var applied = await _dispatch(command);
                if (!IsOperationCurrent(generation)) return;
                if (!applied.IsAccepted)
                {
                    ToastNotifier?.Invoke(FormatRejection(applied));
                    return;
                }
            }
        }
        item.SynchronizeAnalogText(value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty, discardDraft: true);
    });

    private async Task ApplyQuickModeAsync(FaultQuickToggleItem item, FaultQuickMode mode)
    {
        await RunOperationAsync(async () =>
        {
            try
            {
                var completed = BeginQuickModeObservation?.Invoke();
                await ApplyQuickModeCoreAsync(item, mode, completed);
            }
            finally
            {
                item.RaiseModeChanged();
            }
        });
    }

    // 같은 대상의 기존 고장을 먼저 해제한 뒤 ON/OFF면 새로 주입한다(기존 Inject/Clear 명령 재사용).
    private async Task ApplyQuickModeCoreAsync(FaultQuickToggleItem item, FaultQuickMode mode,
        Action<SimulationFaultKind, string, FaultQuickMode>? completed)
    {
        if (IsDisposed || !IsEnabled || item.Mode == mode)
        {
            return;
        }

        var target = item.Target;
        if (!_isLive)
        {
            if (mode == FaultQuickMode.Normal) _pending.Remove((target.Kind, target.Id));
            else _pending[(target.Kind, target.Id)] = new InjectSimulationFaultCommand(target.Kind, target.Id,
                item.IsDetectionLoss ? false : item.IsSegment ? mode == FaultQuickMode.AlwaysOn : null);
            item.Mode = mode;
            completed?.Invoke(target.Kind, target.Id, mode);
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        if (ActiveFaults.Any(fault => fault.Kind == target.Kind
            && string.Equals(fault.TargetId, target.Id, StringComparison.Ordinal)))
        {
            var cleared = await _dispatch(new ClearSimulationFaultCommand(target.Kind, target.Id));
            if (!IsOperationCurrent(operationGeneration))
            {
                return;
            }

            if (!cleared.IsAccepted)
            {
                OperationStatusText = FormatRejection(cleared);
                return;
            }

            if (mode == FaultQuickMode.Normal)
            {
                OperationStatusText = Format("Fault.Cleared", FormatKind(target.Kind), QuickTargetName(_getProject?.Invoke(), target));
                completed?.Invoke(target.Kind, target.Id, mode);
                return;
            }
        }

        bool? forcedValue = item.IsDetectionLoss ? false : item.IsSegment ? mode == FaultQuickMode.AlwaysOn : null;
        var result = await _dispatch(new InjectSimulationFaultCommand(target.Kind, target.Id, forcedValue));
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        OperationStatusText = result.IsAccepted
            ? Format("Fault.Injected", FormatKind(target.Kind), QuickTargetName(_getProject?.Invoke(), target))
            : FormatRejection(result);
        if (result.IsAccepted) completed?.Invoke(target.Kind, target.Id, mode);
    }

    private void RefreshTargets()
    {
        if (IsDisposed)
        {
            return;
        }

        var previousTargetId = SelectedTarget?.Id;
        var targets = new List<SimulationFaultTarget>();
        if (_latestSnapshot is not null)
        {
            // 대상 상자 글(Name)은 띠 · [조건 추가 ▾]와 같은 화면 이름(QuickTargetName)이다. 대상 ID는 ToolTip(DisplayName)과 명령에만 쓴다.
            var project = _getProject?.Invoke();
            foreach (var target in _targetCatalog.GetTargets(_latestSnapshot, SelectedKind.Kind))
            {
                targets.Add(target with { Name = QuickTargetName(project, target) });
            }
        }

        // 스냅샷마다 부르므로 대상(종류 · ID · 이름)이 그대로면 목록을 비우고 다시 채우지 않는다.
        // 다시 채우면 이 목록에 묶인 콤보 상자가 스냅샷마다 항목 · 선택 상태를 새로 만들고, 비우는 순간 선택이 null로 되돌아온다.
        if (!Targets.SequenceEqual(targets))
        {
            Targets.Clear();
            foreach (var target in targets)
            {
                Targets.Add(target);
            }
        }

        _targetsKind = SelectedKind.Kind;
        SelectedTarget = Targets.FirstOrDefault(target =>
                string.Equals(target.Id, previousTargetId, StringComparison.Ordinal))
            ?? Targets.FirstOrDefault();

        OnPropertyChanged(nameof(HasTargets));
        OnPropertyChanged(nameof(TargetSelectionHelpText));
        CommandManager.InvalidateRequerySuggested();
    }

    private bool CanInject()
    {
        if (IsDisposed || !IsEnabled || IsOperationPending || SelectedTarget is null)
        {
            return false;
        }

        return !ActiveFaults.Any(fault =>
            fault.Kind == SelectedKind.Kind
            && string.Equals(fault.TargetId, SelectedTarget.Id, StringComparison.Ordinal));
    }

    private async Task InjectAsync()
    {
        if (IsDisposed || !IsEnabled)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var target = SelectedTarget;
        if (target is null)
        {
            return;
        }

        bool? forcedValue = RequiresForcedValue ? SelectedForcedValue.Value : null;
        if (!_isLive)
        {
            _pending[(SelectedKind.Kind, target.Id)] = new InjectSimulationFaultCommand(SelectedKind.Kind, target.Id, forcedValue);
            SyncQuickItems();
            OperationStatusText = Format("Fault.Injected", FormatKind(SelectedKind.Kind), target.Name);
            return;
        }

        var result = await _dispatch(new InjectSimulationFaultCommand(
            SelectedKind.Kind,
            target.Id,
            forcedValue));
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        OperationStatusText = result.IsAccepted
            ? Format("Fault.Injected", FormatKind(SelectedKind.Kind), target.Name)
            : FormatRejection(result);
    }

    private async Task ClearSelectedAsync()
    {
        if (IsDisposed || !IsEnabled)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var fault = SelectedActiveFault;
        if (fault is null)
        {
            return;
        }

        var result = await _dispatch(new ClearSimulationFaultCommand(fault.Kind, fault.TargetId));
        if (!IsOperationCurrent(operationGeneration))
        {
            return;
        }

        OperationStatusText = result.IsAccepted
            ? Format("Fault.Cleared", FormatKind(fault.Kind), TargetDisplayName(fault.TargetId))
            : FormatRejection(result);
    }

    private async Task ClearAllAsync(Action<int>? completed = null)
    {
        if (IsDisposed || !IsEnabled)
        {
            return;
        }

        // 시안 v26 R13: [모두 해제]는 [조건 추가 ▾]로 넣어 둔 빈 행도 띠에서 뺀다.
        UnpinAllConditions();

        if (!_isLive)
        {
            _pending.Clear();
            foreach (var item in QuickItems.Where(item => item.IsAnalog))
                item.SynchronizeAnalogText(string.Empty, discardDraft: true);
            SyncQuickItems();
            ClearAllNoticeText = OpenVisionLanguageService.T("Verify.FaultClearAllDone");
            completed?.Invoke(_pending.Count(entry => entry.Key.Kind == SimulationFaultKind.StuckDigitalInput));
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        var activeFaults = ActiveFaults.ToArray();
        var clearedCount = 0;
        foreach (var fault in activeFaults)
        {
            if (!IsOperationCurrent(operationGeneration))
            {
                return;
            }

            var result = await _dispatch(new ClearSimulationFaultCommand(fault.Kind, fault.TargetId));
            if (!IsOperationCurrent(operationGeneration))
            {
                return;
            }

            if (!result.IsAccepted)
            {
                OperationStatusText = Format(
                    "Fault.ClearPartial",
                    clearedCount,
                    activeFaults.Length,
                    FormatRejection(result));
                return;
            }

            clearedCount++;
        }

        ClearAllNoticeText = OpenVisionLanguageService.T(
            "Verify.FaultClearAllDone",
            "설비 이상을 모두 해제했습니다. 실행은 시작하지 않았습니다.",
            "All equipment faults cleared. No run was started.");
        completed?.Invoke(_pending.Count(entry => entry.Key.Kind == SimulationFaultKind.StuckDigitalInput));
        // spec5:1560 · 1562 — 토스트 문구는 알림 줄과 같고, 해제 직전 이상 조건을 [되돌리기] 단추로 다시 켠다. Ctrl+Z 스택에는 넣지 않는다.
        var toastText = ClearAllNoticeText;
        if (ToastActionNotifier is { } notifyWithAction && activeFaults.Length > 0)
        {
            notifyWithAction(toastText, OpenVisionLanguageService.T("R24.Revert"), () => _ = RunOperationAsync(() => RestoreFaultsAsync(activeFaults)));
        }
        else
        {
            ToastNotifier?.Invoke(toastText);
        }
    }

    // 해제 직전에 켜져 있던 이상(종류 · 대상 · 강제값)을 기존 주입 명령으로 다시 켠다. 실행 중이라 비활성이면 ClearAll과 같게 아무것도 하지 않는다.
    private async Task RestoreFaultsAsync(IReadOnlyList<ActiveSimulationFaultItem> faults)
    {
        if (IsDisposed || !IsEnabled)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        foreach (var fault in faults)
        {
            var result = await _dispatch(new InjectSimulationFaultCommand(fault.Kind, fault.TargetId, fault.ForcedValue, fault.AnalogValue));
            if (!IsOperationCurrent(operationGeneration))
            {
                return;
            }

            if (!result.IsAccepted)
            {
                OperationStatusText = FormatRejection(result);
                return;
            }
        }
    }

    private IReadOnlyDictionary<string, string> _snapshotNames = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 이상 조건 대상의 화면 이름. 센서 출력이면 센서 장치 이름, 그 밖에는 레시피의 장치 · 채널 · 부품 · 축 이름(ScreenNames.TryTarget), 없으면 실행 스냅샷의 신호 · 축 이름.
    /// 어디에도 없으면 "레시피에 없는 장치"를 쓰고 대상 ID는 화면 글에 넣지 않는다.
    /// </summary>
    internal string TargetDisplayName(string targetId)
    {
        if (_getProject?.Invoke() is { } project)
        {
            if (SensorName(project, targetId) is { } sensorName) return sensorName;
            if (ScreenNames.TryTarget(project, targetId) is { Length: > 0 } name) return name;
        }
        // 스냅샷 이름이 대상 ID와 같으면(이름 없는 채널 등) 이름이 아니므로 쓰지 않는다.
        return _snapshotNames.TryGetValue(targetId, out var snapshotName) && !string.IsNullOrWhiteSpace(snapshotName) && snapshotName != targetId
            ? snapshotName : OpenVisionLanguageService.T("ScreenName.UnknownDevice");
    }

    // 센서 출력 채널이면 센서 장치의 화면 이름(ScreenNames.DeviceName: 활성 배치에 묶인 부품이 하나면 그 부품 이름, 아니면 정의 이름).
    // 부품 이름도 정의 이름도 비어 있으면 null이라 호출한 쪽이 채널 이름 규칙(TryTarget)으로 넘어간다.
    private static string? SensorName(MachineProjectDocument project, string channelId) =>
        project.Devices.FirstOrDefault(device => device.Sensor?.OutputChannelId == channelId) is { } sensor
        && (!string.IsNullOrWhiteSpace(sensor.Name) || ScreenNames.BoundPartName(ScreenNames.ActiveLayout(project), sensor.Id) is not null)
            ? ScreenNames.DeviceName(project, sensor.Id)
            : null;

    // 이상 조건 띠 · [조건 추가 ▾] 행 이름이자 이상 조건 편집기 대상 상자 · 상태 문구의 이름. 축 대상(서보 알람 · 이동 막힘 · 추종 오차)은 축 화면 이름,
    // 고착 입력이 센서 출력이면 센서 화면 이름으로 켠 조건 문구(DescribeCondition)와 같은 이름을 쓴다. 그 밖(실린더 부품 · I/O 채널)은 대상 목록 이름이고,
    // 이름이 비거나 대상 ID와 같으면 ID 대신 TargetDisplayName.
    private string QuickTargetName(MachineProjectDocument? project, SimulationFaultTarget target)
    {
        if (project is not null)
        {
            if (target.Kind is SimulationFaultKind.AxisServoAlarm or SimulationFaultKind.AxisMotionBlocked or SimulationFaultKind.AxisFollowingError
                && ScreenNames.AxisName(project, target.Id) is { Length: > 0 } axisName) return axisName;
            if (target.Kind == SimulationFaultKind.StuckDigitalInput && SensorName(project, target.Id) is { } sensorName) return sensorName;
        }
        return string.IsNullOrWhiteSpace(target.Name) || target.Name == target.Id ? TargetDisplayName(target.Id) : target.Name;
    }

    // 켠 조건 목록 둘째 줄의 화면 태그: 장치 채널은 "CV-01.run", 축은 "AX-01", 배치 부품은 장비 목록과 같은 태그. 찾지 못하면 빈 글(대상 ID는 쓰지 않는다).
    private static string TargetTag(MachineProjectDocument? project, string targetId)
    {
        if (project is null) return string.Empty;
        if (DeviceDisplayTag.ForChannels(project).GetValueOrDefault(targetId) is { Length: > 0 } channelTag) return channelTag;
        if (DeviceDisplayTag.ForAxis(project, targetId) is { Length: > 0 } axisTag) return axisTag;
        return DeviceDisplayTag.ForLayout(project, ScreenNames.ActiveLayout(project)).GetValueOrDefault(targetId, string.Empty);
    }

    /// <summary>
    /// 이상 조건 한 건의 화면 문구. 고착 입력은 "이름 상시 ON/OFF"(인덱스 테이블 위치 도달 · 로봇 흡착 확인 OFF는 띠와 같은 "… 미감지"),
    /// 그 밖의 종류는 "이름 서보 알람"처럼 이름 뒤에 종류, 아날로그 입력은 "이름 · 아날로그 입력값 n".
    /// </summary>
    internal string DescribeCondition(SimulationFaultKind kind, string targetId, bool? forcedValue, double? analogValue)
    {
        var name = TargetDisplayName(targetId);
        if (kind == SimulationFaultKind.StuckDigitalInput)
        {
            if (forcedValue == false && _getProject?.Invoke() is { } project)
            {
                if (project.Devices.FirstOrDefault(device => device.IndexTable?.InPositionChannelId == targetId) is { } table)
                    return Format("Verify.FaultTableNoSenseFormat", ScreenNames.DeviceName(project, table.Id));
                if (project.Devices.FirstOrDefault(device => device.Robot?.GrippedChannelId == targetId) is { } robot)
                    return Format("Verify.FaultRobotNoSenseFormat", ScreenNames.DeviceName(project, robot.Id));
            }
            return forcedValue is null ? $"{name} · {FormatKind(kind)}"
                : Format(forcedValue == true ? "Verify.FaultSummary.StuckOn" : "Verify.FaultSummary.StuckOff", name);
        }
        return kind switch
        {
            SimulationFaultKind.AxisServoAlarm => Format("Verify.FaultServoAlarmFormat", name),
            SimulationFaultKind.CylinderExtendedSensorLost => Format("Verify.FaultCylinderNoSenseFormat", name),
            SimulationFaultKind.AnalogInputValue => analogValue is { } value ? $"{name} · {FormatKind(kind)} {value.ToString(CultureInfo.CurrentCulture)}" : $"{name} · {FormatKind(kind)}",
            _ => $"{name} {FormatKind(kind)}"
        };
    }

    /// <summary>
    /// 켜 둔 이상 조건 한 줄씩: 엔진에 걸린 조건과 아직 엔진에 보내지 않은 보류 조건(편집 중에 켠 조건)을 함께, 같은 종류 · 대상은 한 번만.
    /// 실행 확인 창의 "이상 조건" 줄이 쓴다(예전에는 엔진에 걸린 조건만 세어 보류 조건이 "없음"으로 보였다).
    /// </summary>
    internal IReadOnlyList<string> ConditionLines() =>
    [
        .. ActiveFaults.Select(fault => fault.DisplayText),
        .. _pending.Values.Where(pending => !ActiveFaults.Any(fault => fault.Kind == pending.Kind && fault.TargetId == pending.TargetId))
            .Select(pending => DescribeCondition(pending.Kind, pending.TargetId, pending.ForcedValue, pending.AnalogValue))
    ];

    /// <summary>
    /// 실행 시작 명령 직전에 이번 실행의 이상 조건을 엔진에 건다(엔진은 아직 일시정지라 0틱부터 적용된다). 보낸 조건은 보류 목록에서 뺀다.
    /// 같은 명령 객체를 두 번 보내지 않도록 새 명령을 만든다. 거부돼도 나머지를 보내고 사유는 상태 줄에 남긴다.
    /// </summary>
    internal async Task ApplyRunConditionsAsync(IReadOnlyList<InjectSimulationFaultCommand> conditions, CancellationToken cancellationToken)
    {
        foreach (var condition in conditions)
        {
            if (IsDisposed) return;
            cancellationToken.ThrowIfCancellationRequested();
            _pending.Remove((condition.Kind, condition.TargetId));
            var result = await _dispatch(new InjectSimulationFaultCommand(condition.Kind, condition.TargetId, condition.ForcedValue, condition.AnalogValue));
            if (IsDisposed) return;
            if (!result.IsAccepted) OperationStatusText = FormatRejection(result);
        }
    }

    /// <summary>실행 시작 때 보류 목록(미리 켠 이상)을 기존 주입 명령으로 엔진에 보낸다. 한 건이 거부돼도 나머지를 보내고, 거부 사유는 상태 줄에 남긴다.</summary>
    internal async Task ApplyPendingAsync()
    {
        if (IsDisposed || _pending.Count == 0)
        {
            return;
        }

        foreach (var entry in _pending.ToArray())
        {
            _pending.Remove(entry.Key);
            var result = await _dispatch(entry.Value);
            if (IsDisposed)
            {
                return;
            }

            OperationStatusText = result.IsAccepted
                ? Format("Fault.Injected", FormatKind(entry.Key.Kind), TargetDisplayName(entry.Key.TargetId))
                : FormatRejection(result);
        }

        SyncQuickItems();
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (IsDisposed || IsOperationPending)
        {
            return;
        }

        SetOperationPending(true);
        try
        {
            await operation();
        }
        finally
        {
            if (IsDisposed)
            {
                _isOperationPending = false;
            }
            else
            {
                SetOperationPending(false);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Interlocked.Increment(ref _operationGeneration);
            (_injectCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (_clearSelectedCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (_clearAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private bool IsOperationCurrent(int operationGeneration) => !IsDisposed
        && IsEnabled
        && operationGeneration == Volatile.Read(ref _operationGeneration);

    private static string FormatKind(SimulationFaultKind kind) => kind switch
    {
        SimulationFaultKind.StuckDigitalInput => OpenVisionLanguageService.T("Fault.StuckDigitalInput"),
        SimulationFaultKind.CylinderTravelBlocked => OpenVisionLanguageService.T("Fault.CylinderTravelBlocked"),
        SimulationFaultKind.AxisMotionBlocked => OpenVisionLanguageService.T("Fault.AxisMotionBlocked"),
        SimulationFaultKind.AxisFollowingError => OpenVisionLanguageService.T("Fault.AxisFollowingError"),
        SimulationFaultKind.CylinderExtendedSensorLost => OpenVisionLanguageService.T("Fault.CylinderExtendedSensorLost"),
        SimulationFaultKind.AxisServoAlarm => OpenVisionLanguageService.T("Fault.AxisServoAlarm"),
        SimulationFaultKind.AnalogInputValue => OpenVisionLanguageService.T("Verify.FaultAnalogValue"),
        _ => kind.ToString()
    };

    private static string FormatRejection(SimulationCommandResult result) =>
        $"{OpenVisionLanguageService.T("Fault.Rejected")}: {result.ErrorCode}{(string.IsNullOrWhiteSpace(result.Detail) ? string.Empty : $" · {result.Detail}")}";

    private static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), arguments);
}
