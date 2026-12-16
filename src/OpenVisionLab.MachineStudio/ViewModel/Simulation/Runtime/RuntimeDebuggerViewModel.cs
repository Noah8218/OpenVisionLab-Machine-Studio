using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Events;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum RuntimeWatchKind
{
    Sequence,
    Axis,
    Signal,
    Equipment
}

public sealed record RuntimeWatchTarget(RuntimeWatchKind Kind, string Id, string Name)
{
    // 화면에는 종류 · 이름만(사용자 지시 2026-12-03). Id는 선택 키로만 쓴다.
    public string KindText => OpenVisionLanguageService.T($"Debugger.Kind.{Kind}");
    public string DisplayText => $"{KindText} · {Name}";
}

public sealed record RuntimeSequenceErrorLocation(string ProjectId, SequenceExecutionError Error, string? TargetId, long TickIndex)
{
    /// <summary>화면 글. 프로젝트로 만들면(<see cref="ForProject"/>) 유닛 이름 / #번호 스텝 / 대상 이름이고, 프로젝트 없이 만든 값은 ID를 쓰지 않고 오류 코드와 틱만 보인다.</summary>
    public string DisplayText => ScreenText ?? $"{Error.Code} · tick {TickIndex}";
    /// <summary>ForProject가 채우는 "유닛 / #번호 스텝 / 대상 · tick".</summary>
    public string? ScreenText { get; init; }
    public RunCheckCauseLine? SensorStop { get; init; }
    /// <summary>도움말: 원래 시퀀스 · 스텝 · 대상 ID와 알람 코드(지원 · 진단용).</summary>
    public string IdTip => $"{Error.SequenceId} / {Error.StepId ?? "—"} / {TargetId ?? "—"} · {Error.Code}";

    // 사용자 지시 2026-12-03: 시퀀스 · 스텝 · 대상 ID 대신 유닛 이름 · "#번호 스텝 이름" · 대상 이름을 쓴다.
    // dev.21: 알람 코드(enum 이름)는 내부 식별자라 화면 글에서 뺐다(알람 행 머리에 한국어 알람 문구가 있다). 코드는 IdTip에 남는다.
    // 코드가 빠지면서 좁은 배치(1280×760)에서도 위치 줄이 한 줄에 들어가 알람 두 행이 기존 스크롤 높이 안에 보인다.
    internal static RuntimeSequenceErrorLocation ForProject(MachineProjectDocument project, SequenceExecutionError error, string? targetId, long tickIndex) =>
        new(project.Id, error, targetId, tickIndex)
        {
            ScreenText = $"{ScreenNames.Sequence(project, error.SequenceId)} / {(error.StepId is null ? "—" : ScreenNames.Step(project, error.SequenceId, error.StepId))} / {(targetId is null ? "—" : ScreenNames.Target(project, targetId))} · tick {tickIndex}"
        };
}

public sealed class RuntimeWatchItem : ViewModelBase
{
    private RuntimeWatchTarget _target;
    private string _valueText = string.Empty;
    private bool? _lastSignal;
    private long _generation;
    private long _tick;
    private TimeSpan? _changeTime;

    internal TimeSpan? ObserveSignal(long generation, long tick, TimeSpan time, bool? value)
    {
        if (_generation != generation || tick < _tick || value is null)
        {
            _changeTime = null;
            _lastSignal = null;
        }
        if (_lastSignal.HasValue && _lastSignal != value) _changeTime = time;
        _lastSignal = value;
        _generation = generation;
        _tick = tick;
        return _changeTime;
    }

    public RuntimeWatchItem(RuntimeWatchTarget target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
    }

    public RuntimeWatchTarget Target => _target;
    public string Name => _target.Name;
    public string KindText => _target.KindText;

    public string ValueText
    {
        get => _valueText;
        internal set => SetProperty(ref _valueText, value);
    }

    internal void UpdateTarget(RuntimeWatchTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_target == target)
        {
            return;
        }

        _target = target;
        OnPropertyChanged(nameof(Target));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(KindText));
    }
}

public sealed record BreakpointChoice(string Text, BreakpointCondition Condition);

public sealed class SequenceBreakpointItem : ViewModelBase
{
    private bool _isEnabled;

    public SequenceBreakpointItem(string sequenceId, string stepId, string displayText)
    {
        SequenceId = sequenceId;
        StepId = stepId;
        DisplayText = displayText;
    }

    public string SequenceId { get; }
    public string StepId { get; }
    public string DisplayText { get; }
    public BreakpointCondition Condition { get; internal set; } = new(BreakpointTrigger.Always);

    public bool IsEnabled
    {
        get => _isEnabled;
        internal set => SetProperty(ref _isEnabled, value);
    }
}

public sealed class RuntimeDebuggerViewModel : ViewModelBase, IDisposable
{
    private readonly Func<SimulationCommand, Task<SimulationCommandResult>> _dispatch;
    private readonly RuntimeTimelineViewModel _timeline;
    private readonly RuntimeAlarmCollectionViewModel _alarmCollection;
    private readonly RuntimeDebuggerWatchTargetCatalog _watchTargetCatalog = new();
    private IReadOnlyList<SimulationSequenceObservation> _sequenceObservations = Array.Empty<SimulationSequenceObservation>();
    private IReadOnlyList<MutualSignalWaitPresentation> _mutualSignalWaits = [];
    private SimulationSnapshot? _latestSnapshot;
    internal OpenVisionLab.Machine.Core.History.RunCylinderStopRecord? CylinderStop =>
        _latestSnapshot is { } snapshot && snapshot.ProjectId == _project?.Id ? snapshot.CylinderStop : null;
    private string? _projectId;
    private MachineProjectDocument? _project;
    private RuntimeSequenceErrorLocation? _lastSequenceError;
    private bool _defaultWatchApplied;
    private bool _isEnabled;
    private bool _isOperationPending;
    private RuntimeWatchTarget? _selectedWatchTarget;
    private RuntimeWatchItem? _selectedWatch;
    private SequenceBreakpointItem? _selectedBreakpoint;
    private string _operationStatusText = T(
        "Debugger.ReadyHint",
        "일시정지 후 다음 시퀀스 경계로 이동하거나 중단점을 설정하세요.",
        "Pause to move to the next sequence boundary or configure a breakpoint.");
    private ICommand? _semanticStepCommand;
    private ICommand? _toggleBreakpointCommand;
    private ICommand? _addWatchCommand;
    private ICommand? _removeWatchCommand;
    private ICommand? _clearTimelineCommand;
    private int _operationGeneration;
    private int _disposed;

    public RuntimeDebuggerViewModel(Func<SimulationCommand, Task<SimulationCommandResult>> dispatch)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _timeline = new(DescribeTimelineSource, DescribeTimelineMessage);
        _alarmCollection = new(
            () => IsEnabled && !IsDisposed,
            SequenceName,
            status => OperationStatusText = status);
        _alarmCollection.Project = () => _project;
        _alarmCollection.PropertyChanged += OnAlarmCollectionPropertyChanged;
    }

    internal Func<VisionConditionsSnapshot?>? GetConditionsAtRunStart { set => _alarmCollection.GetConditionsAtRunStart = value; }

    public ObservableCollection<SequenceBreakpointItem> Breakpoints { get; } = new();
    public ObservableCollection<RuntimeWatchTarget> WatchTargets { get; } = new();
    public ObservableCollection<RuntimeWatchItem> Watches { get; } = new();
    public ObservableCollection<RuntimeTimelineItem> Timeline => _timeline.Items;
    public IReadOnlyList<RuntimeTimelineFilterItem> TimelineFilters => _timeline.FilterOptions;
    public IReadOnlyList<RuntimeTimelineFilterItem> TimelineSeverityFilters => _timeline.SeverityFilterOptions;
    public ObservableCollection<RuntimeAlarmItem> Alarms => _alarmCollection.Alarms;
    public ObservableCollection<RuntimeAlarmItem> AlarmHistory => _alarmCollection.AlarmHistory;
    public ObservableCollection<RuntimeAlarmItem> VisibleAlarmHistory => _alarmCollection.VisibleAlarmHistory;
    public IReadOnlyList<RuntimeAlarmHistoryFilterItem> AlarmHistoryFilters => _alarmCollection.AlarmHistoryFilters;

    public RuntimeWatchTarget? SelectedWatchTarget
    {
        get => _selectedWatchTarget;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _selectedWatchTarget, value))
            {
                InvalidateCommands();
            }
        }
    }

    public RuntimeWatchItem? SelectedWatch
    {
        get => _selectedWatch;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _selectedWatch, value))
            {
                InvalidateCommands();
            }
        }
    }

    public SequenceBreakpointItem? SelectedBreakpoint
    {
        get => _selectedBreakpoint;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _selectedBreakpoint, value))
            {
                RefreshBreakpointChoices();
                OnPropertyChanged(nameof(BreakpointActionText));
                InvalidateCommands();
            }
        }
    }

    public IReadOnlyList<BreakpointChoice> BreakpointChoices { get; private set; } = [];
    public bool CanSelectBreakpointCondition => SelectedBreakpoint is { IsEnabled: false } && !IsOperationPending;
    public BreakpointChoice? SelectedBreakpointChoice
    {
        get => BreakpointChoices.FirstOrDefault(row => row.Condition == SelectedBreakpoint?.Condition);
        set
        {
            if (!CanSelectBreakpointCondition || SelectedBreakpoint is not { } item || value is null ||
                !BreakpointChoices.Contains(value) || item.Condition == value.Condition) return;
            item.Condition = value.Condition;
            OnPropertyChanged(nameof(SelectedBreakpointChoice));
        }
    }

    private void RefreshBreakpointChoices()
    {
        var choices = new List<BreakpointChoice>();
        void Add(BreakpointTrigger trigger) => choices.Add(new(T($"Debugger.Condition.{trigger}"), new(trigger)));
        Add(BreakpointTrigger.Always);
        if (_project is { } project && SelectedBreakpoint is { } selected)
        {
            var unit = project.Sequences.FirstOrDefault(sequence => sequence.Id == selected.SequenceId)?.UnitId;
            if (project.MaterialFlow.Enabled && !string.IsNullOrWhiteSpace(unit))
            {
                Add(BreakpointTrigger.ProductPresent);
                Add(BreakpointTrigger.ProductAbsent);
                Add(BreakpointTrigger.VerdictOk);
                Add(BreakpointTrigger.VerdictNg);
            }
            var codes = DigitalIoCommissioningViewModel.BuildChannelCodes(project);
            foreach (var channel in project.Channels.Where(channel => channel.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput))
            {
                var label = ScreenNames.Signal(project, channel.Id);
                var code = codes.GetValueOrDefault(channel.Id, string.Empty);
                if (label == channel.Id) label = string.Empty;
                if (string.IsNullOrWhiteSpace(label + code)) continue;
                var name = $"{code} {label}".Trim();
                choices.Add(new($"{name} · ON", new(BreakpointTrigger.SignalOn, channel.Id)));
                choices.Add(new($"{name} · OFF", new(BreakpointTrigger.SignalOff, channel.Id)));
            }
        }
        BreakpointChoices = choices;
        OnPropertyChanged(nameof(BreakpointChoices));
        OnPropertyChanged(nameof(SelectedBreakpointChoice));
        OnPropertyChanged(nameof(CanSelectBreakpointCondition));
    }

    public bool IsEnabled => _isEnabled;
    public bool IsOperationPending => _isOperationPending;
    public bool HasTimeline => _timeline.HasItems;
    public bool HasAlarms => _alarmCollection.HasAlarms;
    public bool HasAlarmHistory => _alarmCollection.HasAlarmHistory;
    public bool HasVisibleAlarmHistory => _alarmCollection.HasVisibleAlarmHistory;
    public bool HasAlarmHistoryEmptyState => _alarmCollection.HasAlarmHistoryEmptyState;
    public bool HasWatches => Watches.Count > 0;
    public IReadOnlyList<SimulationSequenceObservation> SequenceObservations => _sequenceObservations;
    public IReadOnlyList<MutualSignalWaitPresentation> MutualSignalWaits => _mutualSignalWaits;
    public int UnacknowledgedAlarmCount => _alarmCollection.UnacknowledgedAlarmCount;

    public string SequenceStateText
    {
        get
        {
            var sequence = ActiveSequence;
            return sequence is null
                ? T("Debugger.NoActiveSequence", "활성 시퀀스 없음", "No active sequence")
                : $"{SequenceName(sequence.SequenceId)} · "
                    + T(
                        $"Equipment.State.{sequence.Status}",
                        sequence.Status.ToString(),
                        sequence.Status.ToString());
        }
    }

    public string CurrentStepText
    {
        get
        {
            var sequence = ActiveSequence;
            if (sequence?.CurrentStepId is not { } stepId)
            {
                return T("Debugger.NoCurrentStep", "현재 단계 없음", "No current step");
            }

            // 시퀀스 흐름도 아래 줄 · 디버거 현재 단계: 스텝 ID 대신 "#번호 스텝 이름"(ScreenNames.Step).
            var activeSequenceId = sequence.ActiveSequenceId ?? sequence.SequenceId;
            return ScreenNames.Step(_project, activeSequenceId, stepId);
        }
    }

    public bool IsPausedForContinuation => _latestSnapshot?.RunMode == SimulationRunMode.Paused
        && _latestSnapshot.SequenceDebug.PauseReason is SequenceDebugPauseReason.User
            or SequenceDebugPauseReason.SemanticStep or SequenceDebugPauseReason.Breakpoint or SequenceDebugPauseReason.FixedTick;

    public string PauseReasonText => _latestSnapshot?.SequenceDebug.PauseReason switch
    {
        SequenceDebugPauseReason.SemanticStep => T("Debugger.PauseSemanticStep", "다음 단계 경계", "Next-step boundary"),
        SequenceDebugPauseReason.Breakpoint => T("Debugger.PauseBreakpoint", "중단점", "Breakpoint"),
        SequenceDebugPauseReason.SequenceCompleted => T("Debugger.PauseCompleted", "시퀀스 완료", "Sequence completed"),
        SequenceDebugPauseReason.SequenceFaulted => T("Debugger.PauseFaulted", "시퀀스 오류", "Sequence faulted"),
        SequenceDebugPauseReason.SequenceAborted => T("Debugger.PauseAborted", "시퀀스 중단", "Sequence aborted"),
        SequenceDebugPauseReason.FixedTick => T("Debugger.PauseFixedTick", "고정 틱", "Fixed tick"),
        SequenceDebugPauseReason.User => T("Debugger.PauseUser", "사용자 일시정지", "User pause"),
        _ => _latestSnapshot?.RunMode == SimulationRunMode.Paused
            ? T("Debugger.PauseReady", "일시정지 · 디버깅 준비", "Paused · debugger ready")
            : T("Debugger.RuntimeActive", "런타임 실행 중", "Runtime active")
    };

    public string BreakpointActionText => SelectedBreakpoint?.IsEnabled == true
        ? T("Debugger.RemoveBreakpoint", "중단점 해제", "Remove breakpoint")
        : T("Debugger.SetBreakpoint", "중단점 설정", "Set breakpoint");

    public string AlarmSummaryText => _alarmCollection.AlarmSummaryText;
    public string AlarmAcknowledgementSummaryText => _alarmCollection.AlarmAcknowledgementSummaryText;
    public string AlarmHistorySummaryText => _alarmCollection.AlarmHistorySummaryText;
    public string AlarmHistoryEmptyText => _alarmCollection.AlarmHistoryEmptyText;

    public RuntimeAlarmHistoryFilterItem? SelectedAlarmHistoryFilter
    {
        get => _alarmCollection.SelectedAlarmHistoryFilter;
        set
        {
            if (IsDisposed || !_alarmCollection.SetHistoryFilter(value?.State))
            {
                return;
            }

            OnPropertyChanged(nameof(SelectedAlarmHistoryFilter));
        }
    }

    public string TimelineSummaryText => _timeline.SummaryText;

    public string TimelineEmptyText => T(
        "Debugger.TimelineEmptyFiltered",
        "선택한 조건의 이벤트가 없습니다.",
        "No events match the selected filters.");

    public RuntimeTimelineFilterItem? SelectedTimelineFilter
    {
        get => _timeline.SelectedFilter;
        set
        {
            if (IsDisposed || !_timeline.SetCategory(value?.Key))
            {
                return;
            }

            OnPropertyChanged(nameof(SelectedTimelineFilter));
            RefreshTimelinePresentation();
        }
    }

    public RuntimeTimelineFilterItem? SelectedTimelineSeverityFilter
    {
        get => _timeline.SelectedSeverityFilter;
        set
        {
            if (IsDisposed || !_timeline.SetSeverity(value?.Key))
            {
                return;
            }

            OnPropertyChanged(nameof(SelectedTimelineSeverityFilter));
            RefreshTimelinePresentation();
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

    public ICommand SemanticStepCommand => _semanticStepCommand ??= new AsyncRelayCommand(
        _ => RunOperationAsync(StepSequenceAsync),
        _ => CanStepSequence(),
        useCommandManagerRequery: false);

    public ICommand ToggleBreakpointCommand => _toggleBreakpointCommand ??= new AsyncRelayCommand(
        _ => RunOperationAsync(ToggleBreakpointAsync),
        _ => !IsDisposed && IsEnabled && !_isOperationPending && SelectedBreakpoint is not null,
        useCommandManagerRequery: false);

    public ICommand AddWatchCommand => _addWatchCommand ??= new RelayCommand(
        _ => AddSelectedWatch(),
        _ => !IsDisposed
            && IsEnabled
            && SelectedWatchTarget is not null
            && !Watches.Any(item => item.Target == SelectedWatchTarget),
        useCommandManagerRequery: false);

    public ICommand RemoveWatchCommand => _removeWatchCommand ??= new RelayCommand(
        _ => RemoveSelectedWatch(),
        _ => !IsDisposed && SelectedWatch is not null,
        useCommandManagerRequery: false);

    public ICommand ClearTimelineCommand => _clearTimelineCommand ??= new RelayCommand(
        _ => ClearTimeline(),
        _ => !IsDisposed && _timeline.HasEvents,
        useCommandManagerRequery: false);

    public ICommand AcknowledgeAlarmCommand => _alarmCollection.AcknowledgeAlarmCommand;
    public ICommand AcknowledgeAllAlarmsCommand => _alarmCollection.AcknowledgeAllAlarmsCommand;

    private string? _waitingTriggerInputId;

    /// <summary>spec5 R5ZD1: 지금 실행 중인 시퀀스가 ON을 기다리는 외부 트리거 입력 신호 id. 기다리지 않으면 null.</summary>
    public string? WaitingTriggerInputId
    {
        get => _waitingTriggerInputId;
        private set => SetProperty(ref _waitingTriggerInputId, value);
    }

    public RuntimeSequenceErrorLocation? LastSequenceError
    {
        get => _lastSequenceError;
        private set
        {
            var text = _lastSequenceError?.DisplayText;
            if (SetProperty(ref _lastSequenceError, value) && !string.Equals(text, value?.DisplayText, StringComparison.Ordinal))
                OnPropertyChanged(nameof(LastSequenceErrorText));
        }
    }

    /// <summary>
    /// 지난 알람 위치 글(<see cref="RuntimeSequenceErrorLocation.DisplayText"/>). 알람 동안 스냅샷마다 위치 레코드가 새로 만들어지므로(틱 표시),
    /// 화면은 레코드를 거치지 않고 이 글에 바인딩한다. 레코드는 알림을 내지 않아 레코드를 거치는 바인딩은 스냅샷마다 다시 연결된다.
    /// </summary>
    public string? LastSequenceErrorText => _lastSequenceError?.DisplayText;

    private long _lastSequenceErrorGeneration = -1;

    /// <summary>사용자가 알람으로 멈춘 실행을 끝냈을 때([알람 초기화] · [정지]) 지난 알람 위치를 지운다. 엔진에 알람이 남아 있으면 다음 스냅샷이 다시 채운다.</summary>
    internal void ClearSequenceError()
    {
        if (!IsDisposed) LastSequenceError = null;
    }

    public void LoadProject(MachineProjectDocument project, bool resetSession)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (IsDisposed)
        {
            return;
        }

        Interlocked.Increment(ref _operationGeneration);
        var projectChanged = !string.Equals(_projectId, project.Id, StringComparison.Ordinal);
        _projectId = project.Id;
        _project = project;

        if (resetSession || projectChanged)
        {
            _latestSnapshot = null;
            WaitingTriggerInputId = null;
            OperationStatusText = T(
                "Debugger.ReadyHint",
                "일시정지 후 다음 시퀀스 경계로 이동하거나 중단점을 설정하세요.",
                "Pause to move to the next sequence boundary or configure a breakpoint.");
            Watches.Clear();
            _timeline.Clear();
            LastSequenceError = null;
            _alarmCollection.Reset();
            _defaultWatchApplied = false;
            SelectedWatch = null;
            OnPropertyChanged(nameof(HasTimeline));
            OnPropertyChanged(nameof(TimelineFilters));
            OnPropertyChanged(nameof(SelectedTimelineFilter));
            OnPropertyChanged(nameof(TimelineSeverityFilters));
            OnPropertyChanged(nameof(SelectedTimelineSeverityFilter));
            OnPropertyChanged(nameof(HasWatches));
        }

        var enabledBreakpoints = resetSession || projectChanged
            ? []
            : Breakpoints
                .Where(item => item.IsEnabled)
                .ToDictionary(item => (item.SequenceId, item.StepId), item => item.Condition);
        var selectedKey = SelectedBreakpoint is null
            ? default((string SequenceId, string StepId)?)
            : (SelectedBreakpoint.SequenceId, SelectedBreakpoint.StepId);
        Breakpoints.Clear();
        foreach (var sequence in project.Sequences)
        {
            foreach (var step in sequence.Steps)
            {
                var item = new SequenceBreakpointItem(
                    sequence.Id,
                    step.Id,
                    // 중단점 목록 글: 시퀀스 이름(없으면 유닛 이름) · "#번호 스텝 이름". 스텝 ID는 쓰지 않는다.
                    $"{(string.IsNullOrWhiteSpace(sequence.Name) ? ScreenNames.Sequence(project, sequence.Id) : sequence.Name)} · {ScreenNames.Step(sequence, step.Id)}")
                {
                    IsEnabled = enabledBreakpoints.ContainsKey((sequence.Id, step.Id)),
                    Condition = enabledBreakpoints.GetValueOrDefault((sequence.Id, step.Id), new BreakpointCondition(BreakpointTrigger.Always))
                };
                Breakpoints.Add(item);
            }
        }

        SelectedBreakpoint = selectedKey is { } key
            ? Breakpoints.FirstOrDefault(item => item.SequenceId == key.SequenceId && item.StepId == key.StepId)
            : Breakpoints.FirstOrDefault();
        RefreshWatchTargets();
        RefreshSnapshotPresentation();
        _timeline.RefreshLocalization();
        RefreshTimelinePresentation();
    }

    public void ApplySnapshot(SimulationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (IsDisposed)
        {
            return;
        }

        var previousCylinderStop = CylinderStop;
        _latestSnapshot = snapshot;
        if (CylinderStop != previousCylinderStop) OnPropertyChanged(nameof(CylinderStop));
        WaitingTriggerInputId = snapshot.Sequences
            .FirstOrDefault(sequence => sequence.Status == SequenceExecutionStatus.Running && sequence.WaitingTriggerInputId is not null)?.WaitingTriggerInputId;
        if (_project is not null && snapshot.Sequences.FirstOrDefault(sequence =>
            sequence.Status == SequenceExecutionStatus.Faulted && sequence.LastError is not null)?.LastError is { } error)
        {
            var targetId = _project.Sequences.FirstOrDefault(sequence => sequence.Id == error.SequenceId)?
                .Steps.FirstOrDefault(step => step.Id == error.StepId)?.TargetId;
            LastSequenceError = RuntimeSequenceErrorLocation.ForProject(_project, error, targetId, snapshot.TickIndex) with
            {
                SensorStop = RunAlarmItemBuilder.ObserveSensorStop(_project, error, snapshot)
            };
            _lastSequenceErrorGeneration = snapshot.RuntimeGeneration;
        }
        // 알람 뒤 새 자동 실행이 시작되면(다른 런타임 세대에서 알람 없이 진행 중) 지난 알람 위치를 지운다. 알람 띠가 끝난 알람을 계속 보이지 않게 한다.
        else if (LastSequenceError is not null && snapshot.AutomaticRun.IsActive && snapshot.RuntimeGeneration != _lastSequenceErrorGeneration)
        {
            LastSequenceError = null;
        }
        var enabledBreakpoints = snapshot.SequenceDebug.Breakpoints
            .ToDictionary(item => (item.SequenceId, item.StepId), item => item.Condition);
        foreach (var item in Breakpoints)
        {
            var enabled = enabledBreakpoints.TryGetValue((item.SequenceId, item.StepId), out var condition);
            if (item.IsEnabled == enabled && (!enabled || item.Condition == condition)) continue;
            item.IsEnabled = enabled;
            if (condition is not null) item.Condition = condition;
            if (item == SelectedBreakpoint)
            {
                OnPropertyChanged(nameof(SelectedBreakpointChoice));
                OnPropertyChanged(nameof(CanSelectBreakpointCondition));
            }
        }

        RefreshWatchTargets();
        if (!_defaultWatchApplied && snapshot.Sequences.FirstOrDefault() is { } sequence)
        {
            var target = WatchTargets.FirstOrDefault(item =>
                item.Kind == RuntimeWatchKind.Sequence && item.Id == sequence.SequenceId);
            if (target is not null)
            {
                Watches.Add(new RuntimeWatchItem(target));
            }
            _defaultWatchApplied = true;
        }

        foreach (var watch in Watches)
        {
            watch.ValueText = FormatWatchValue(watch, snapshot);
        }
        _alarmCollection.ApplySnapshot(snapshot);
        RefreshSnapshotPresentation();
        InvalidateCommands();
    }

    private static readonly System.Text.RegularExpressions.Regex StepTransition = new(
        @"^(?:(?<seq>[^\s:]+): (?<prev>\S*)|(?<prevSeq>[^\s:]+):(?<prev>\S*)) -> (?:(?<curSeq>[^\s:]+):)?(?<cur>\S+?)\.?$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // 이미지 생성 실패 · 타임아웃과 그 뒤 자동 실행 중단 원문의 화면 문구(타임라인 · 실행 로그 공용). 레시피가 없거나 다른 원문이면 null.
    internal string? DescribeImageGenerationMessage(SimulationEvent runtimeEvent) =>
        ImageGenerationEventText.TryLocalize(runtimeEvent.Message, _project);

    // 타임라인 메시지 본문: 스텝 전환 "sequence.U-01: s05 -> s06." → "〈유닛 이름〉: #05 이름 → #06 이름", 그 밖의 글은 장치 · 부품 · 축 · 시퀀스 ID를 이름으로(ScreenNames.ReplaceIds).
    private string DescribeTimelineMessage(SimulationEvent runtimeEvent, string message)
    {
        if (DescribeImageGenerationMessage(runtimeEvent) is { } imageGeneration) return imageGeneration;
        if (_project is null) return ScreenNames.ReplaceIds(null, message);
        if (runtimeEvent.Code == "SequenceStepTransition" && StepTransition.Match(runtimeEvent.Message) is { Success: true } match)
        {
            var previousSequence = match.Groups["seq"].Success ? match.Groups["seq"].Value : match.Groups["prevSeq"].Value;
            var currentSequence = match.Groups["curSeq"].Success ? match.Groups["curSeq"].Value : previousSequence;
            string Step(string sequenceId, string stepId) => stepId.Length == 0 ? "—" : ScreenNames.Step(_project, sequenceId, stepId);
            var from = Step(previousSequence, match.Groups["prev"].Value);
            var to = Step(currentSequence, match.Groups["cur"].Value);
            return previousSequence == currentSequence
                ? $"{ScreenNames.Sequence(_project, currentSequence)}: {from} → {to}"
                : $"{ScreenNames.Sequence(_project, previousSequence)}: {from} → {ScreenNames.Sequence(_project, currentSequence)}: {to}";
        }
        if (DescribeSequenceEntered(_project, runtimeEvent.Message) is { } entered) return entered;
        return ReplaceIdsAndSteps(_project, message);
    }

    private static readonly System.Text.RegularExpressions.Regex SequenceEntered = new(
        @"^(?<seq>.+?) entered (?<step>[\w\-]+(?:\.[\w\-]+)*)\.$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// 시퀀스 시작 원문 "〈시퀀스 ID〉 entered 〈스텝 ID〉."와 자동 사이클 원문 "Automatic cycle N entered 〈스텝 ID〉."를 Runtime.SequenceEntered 문구
    /// ("투입 유닛이 #01 투입 대기에 진입했습니다.")로 만든다. 실행 로그 번역(SimulationLogEntry.LocalizeMessage)은 ID를 그대로 넣고 조사를 붙여
    /// ID 치환(ScreenNames.ReplaceIds)이 낱말 경계를 찾지 못하므로, 번역 전 원문에서 이름을 넣는다. 시퀀스나 스텝을 레시피에서 찾지 못하면 null.
    /// </summary>
    internal static string? DescribeSequenceEntered(MachineProjectDocument project, string rawMessage)
    {
        if (SequenceEntered.Match(rawMessage) is not { Success: true } match) return null;
        var sequenceText = match.Groups["seq"].Value;
        var stepId = match.Groups["step"].Value;
        var sequence = project.Sequences.FirstOrDefault(item => item.Id == sequenceText)
            ?? (sequenceText.StartsWith("Automatic cycle ", StringComparison.Ordinal) && project.Simulation.AutomaticRun?.SequenceId is { Length: > 0 } automaticId
                ? project.Sequences.FirstOrDefault(item => item.Id == automaticId) : null);
        if (sequence is null || !sequence.Steps.Any(step => step?.Id == stepId)) return null;
        var subject = sequence.Id == sequenceText ? ScreenNames.Sequence(project, sequence.Id) : sequenceText;
        return OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Runtime.SequenceEntered"), subject, ScreenNames.Step(sequence, stepId)));
    }

    private static readonly System.Text.RegularExpressions.Regex IdToken = new(
        @"(?<![\w.\-])[\w\-]+(?:\.[\w\-]+)*",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // 엔진 원문에서 스텝 ID가 오는 자리: "시퀀스/스텝" 묶음(중단점 원문), "entered 〈스텝〉", "paused before 〈스텝〉", "paused at 〈스텝〉", "retried from 〈스텝〉".
    private static readonly System.Text.RegularExpressions.Regex StepSlot = new(
        @"(?<![\w.\-/])(?<seq>[\w\-]+(?:\.[\w\-]+)*)/(?<step>[\w\-]+(?:\.[\w\-]+)*)"
        + @"|(?<=\b(?:entered|paused before|paused at|retried from) )(?<verbStep>[\w\-]+(?:\.[\w\-]+)*)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// 타임라인 메시지의 ID를 화면 이름으로 바꾼다. 시퀀스 시작 · 자동 사이클 · 중단점 · 일시정지 · 재시도 원문("sequence.U-01 entered step-01.",
    /// "Automatic cycle 2 entered s05.", "sequence.U-01/s05 breakpoint …")의 스텝 ID는 "#01 이름"(ScreenNames.Step), "시퀀스/스텝" 묶음은 "유닛 이름 · #05 이름"이다.
    /// 스텝 ID는 짧아 영어 낱말과 겹칠 수 있으므로 엔진 문형의 스텝 자리에서만, 원문에 나온 시퀀스(자동 사이클 원문은 자동 실행 시퀀스)의 스텝일 때만 바꾼다.
    /// 나머지 글의 장치 · 부품 · 축 · 시퀀스 ID는 ScreenNames.ReplaceIds가 바꾼다. 넣은 스텝 이름은 다시 바꾸지 않도록 스텝 자리 사이의 글에만 ReplaceIds를 쓴다.
    /// </summary>
    internal static string ReplaceIdsAndSteps(MachineProjectDocument project, string message)
    {
        if (string.IsNullOrEmpty(message) || project.Sequences.Count == 0) return ScreenNames.ReplaceIds(project, message);
        var sequences = project.Sequences.Where(sequence => !string.IsNullOrEmpty(sequence.Id))
            .GroupBy(sequence => sequence.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        static bool Has(global::OpenVisionLab.Machine.Core.Sequences.SequenceDefinition sequence, string stepId) => sequence.Steps.Any(step => step?.Id == stepId);
        var context = IdToken.Matches(message).Select(match => match.Value).Where(sequences.ContainsKey).Distinct(StringComparer.Ordinal)
            .Select(id => sequences[id]).ToList();
        if (message.StartsWith("Automatic cycle ", StringComparison.Ordinal) && project.Simulation.AutomaticRun?.SequenceId is { Length: > 0 } automaticId
            && sequences.TryGetValue(automaticId, out var automatic) && !context.Contains(automatic)) context.Add(automatic);
        var builder = new System.Text.StringBuilder(message.Length + 16);
        var last = 0;
        foreach (System.Text.RegularExpressions.Match match in StepSlot.Matches(message))
        {
            string? replacement = null;
            if (match.Groups["seq"].Success)
            {
                if (sequences.TryGetValue(match.Groups["seq"].Value, out var sequence) && Has(sequence, match.Groups["step"].Value))
                    replacement = ScreenNames.Sequence(project, sequence.Id) + " · " + ScreenNames.Step(sequence, match.Groups["step"].Value);
            }
            else if (context.FirstOrDefault(sequence => Has(sequence, match.Value)) is { } owner)
                replacement = ScreenNames.Step(owner, match.Value);
            if (replacement is null) continue;
            builder.Append(ScreenNames.ReplaceIds(project, message[last..match.Index])).Append(replacement);
            last = match.Index + match.Length;
        }
        return last == 0 ? ScreenNames.ReplaceIds(project, message) : builder.Append(ScreenNames.ReplaceIds(project, message[last..])).ToString();
    }

    private string DescribeTimelineSource(SimulationEvent runtimeEvent)
    {
        if (_project is null || runtimeEvent.Code != "SequenceStepTransition") return string.Empty;
        var transition = runtimeEvent.Message.Split(" -> ", StringSplitOptions.None);
        if (transition.Length != 2) return string.Empty;
        var target = transition[1].TrimEnd('.');
        foreach (var sequence in _project.Sequences)
        {
            string? stepId = runtimeEvent.Message.StartsWith(sequence.Id + ": ", StringComparison.Ordinal) ? target
                : target.StartsWith(sequence.Id + ":", StringComparison.Ordinal) ? target[(sequence.Id.Length + 1)..] : null;
            var step = sequence.Steps.FirstOrDefault(item => item.Id == stepId);
            if (step is null) continue;
            var unit = _project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == sequence.UnitId);
            return $"{unit?.Name ?? sequence.Name} · {step.Name}";
        }
        return string.Empty;
    }

    public void ApplyEvent(SimulationEvent runtimeEvent)
    {
        ArgumentNullException.ThrowIfNull(runtimeEvent);
        if (IsDisposed)
        {
            return;
        }

        _timeline.Add(runtimeEvent);
        RefreshTimelinePresentation();
    }

    public void SetEnabled(bool value, bool invalidateCommands)
    {
        if (IsDisposed)
        {
            return;
        }

        if (SetProperty(ref _isEnabled, value, nameof(IsEnabled)) && invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    public void InvalidateCommands()
    {
        (_semanticStepCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_toggleBreakpointCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanSelectBreakpointCondition));
        (_addWatchCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_removeWatchCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_clearTimelineCommand as RelayCommand)?.RaiseCanExecuteChanged();
        _alarmCollection.InvalidateCommands();
    }

    public void RefreshLocalization()
    {
        if (IsDisposed)
        {
            return;
        }

        RefreshBreakpointChoices();
        _timeline.RefreshLocalization();
        RefreshTimelinePresentation();
        if (_latestSnapshot is not null)
        {
            foreach (var watch in Watches)
            {
                watch.ValueText = FormatWatchValue(watch, _latestSnapshot);
            }
        }
        _alarmCollection.RefreshLocalization();
        RefreshSnapshotPresentation();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Interlocked.Increment(ref _operationGeneration);
        _alarmCollection.PropertyChanged -= OnAlarmCollectionPropertyChanged;
        InvalidateCommands();
    }

    private SequenceExecutionSnapshot? ActiveSequence => _latestSnapshot?.Sequences
        .FirstOrDefault(sequence => sequence.Status == SequenceExecutionStatus.Running)
        ?? _latestSnapshot?.Sequences.FirstOrDefault();

    private bool CanStepSequence() => !IsDisposed
        && IsEnabled
        && !_isOperationPending
        && _latestSnapshot?.RunMode == SimulationRunMode.Paused
        && !(_latestSnapshot.AutomaticRun.IsActive && _latestSnapshot.Cameras.Any(camera => camera.State == VirtualCameraState.AwaitingExternalResult))
        && ActiveSequence?.Status == SequenceExecutionStatus.Running;

    private async Task StepSequenceAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        if (ActiveSequence is not { } sequence)
        {
            return;
        }
        var result = await _dispatch(new StepSequenceCommand(sequence.SequenceId));
        if (IsDisposed || operationGeneration != Volatile.Read(ref _operationGeneration))
        {
            return;
        }

        OperationStatusText = result.IsAccepted
            ? T("Debugger.StepAccepted", "다음 시퀀스 경계까지 실행했습니다.", "Advanced to the next sequence boundary.")
            : FormatRejected(result);
    }

    private async Task ToggleBreakpointAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        var operationGeneration = Volatile.Read(ref _operationGeneration);
        if (SelectedBreakpoint is not { } breakpoint)
        {
            return;
        }
        var enable = !breakpoint.IsEnabled;
        var result = await _dispatch(new SetSequenceBreakpointCommand(
            breakpoint.SequenceId,
            breakpoint.StepId,
            enable) { Condition = breakpoint.Condition });
        if (IsDisposed || operationGeneration != Volatile.Read(ref _operationGeneration))
        {
            return;
        }

        OperationStatusText = result.IsAccepted
            ? T(
                enable ? "Debugger.BreakpointSet" : "Debugger.BreakpointRemoved",
                enable ? "중단점을 설정했습니다." : "중단점을 해제했습니다.",
                enable ? "Breakpoint set." : "Breakpoint removed.")
            : FormatRejected(result);
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (IsDisposed || _isOperationPending)
        {
            return;
        }
        SetProperty(ref _isOperationPending, true, nameof(IsOperationPending));
        InvalidateCommands();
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
                SetProperty(ref _isOperationPending, false, nameof(IsOperationPending));
                InvalidateCommands();
            }
        }
    }

    private void AddSelectedWatch()
    {
        if (IsDisposed)
        {
            return;
        }

        if (SelectedWatchTarget is not { } target || Watches.Any(item => item.Target == target))
        {
            return;
        }
        var item = new RuntimeWatchItem(target);
        if (_latestSnapshot is not null)
        {
            item.ValueText = FormatWatchValue(item, _latestSnapshot);
        }
        Watches.Add(item);
        SelectedWatch = item;
        OnPropertyChanged(nameof(HasWatches));
        InvalidateCommands();
    }

    private void RemoveSelectedWatch()
    {
        if (IsDisposed)
        {
            return;
        }

        if (SelectedWatch is not { } item)
        {
            return;
        }
        Watches.Remove(item);
        SelectedWatch = null;
        OnPropertyChanged(nameof(HasWatches));
        InvalidateCommands();
    }

    private void ClearTimeline()
    {
        if (IsDisposed)
        {
            return;
        }

        _timeline.Clear();
        LastSequenceError = null;
        RefreshTimelinePresentation();
    }

    private void RefreshWatchTargets()
    {
        if (_latestSnapshot is null)
        {
            return;
        }
        // 재생 중 스냅샷마다 감시 대상(시퀀스 · 축 · 신호 · 배치 부품)을 새 레코드로 만들어 정렬하던 할당을 줄인다(2026-12-06 재생 할당 측정).
        // 목록은 아래 원천 값으로만 정해지므로 지난번 목록을 만든 원천과 같으면 목록도 같다. 예전에도 같은 목록이면 아무것도 바꾸지 않았다.
        if (SameWatchTargetSources(_latestSnapshot))
        {
            return;
        }
        IReadOnlyList<RuntimeWatchTarget> targets = _watchTargetCatalog.Build(
            _latestSnapshot,
            SequenceName);
        RememberWatchTargetSources(_latestSnapshot);
        (RuntimeWatchKind Kind, string Id)? selectedKey = SelectedWatchTarget is null
            ? null
            : (SelectedWatchTarget.Kind, SelectedWatchTarget.Id);
        if (WatchTargets.SequenceEqual(targets))
        {
            return;
        }

        var targetsByKey = targets.ToDictionary(item => (item.Kind, item.Id));
        foreach (var watch in Watches)
        {
            if (targetsByKey.TryGetValue((watch.Target.Kind, watch.Target.Id), out var target))
            {
                watch.UpdateTarget(target);
            }
        }

        WatchTargets.Clear();
        foreach (var target in targets)
        {
            WatchTargets.Add(target);
        }
        SelectedWatchTarget = WatchTargets.FirstOrDefault(item => selectedKey is { }
            && item.Kind == selectedKey.Value.Kind
            && item.Id == selectedKey.Value.Id)
            ?? WatchTargets.FirstOrDefault();
    }

    // 감시 대상 목록의 원천: 시퀀스(ID · 지금 화면 이름) · 축 · 신호 · 배치 부품(ID · 이름)을 스냅샷 순서대로 펼친 값과, 이름 정렬에 쓰는 현재 문화권.
    // 시퀀스 이름은 프로젝트 · 언어에 따라 바뀌므로 저장해 둔 이름을 믿지 않고 비교할 때마다 SequenceName으로 다시 얻는다.
    private string[] _watchTargetSources = [];
    private CultureInfo? _watchTargetCulture;

    private bool SameWatchTargetSources(SimulationSnapshot snapshot)
    {
        var sources = _watchTargetSources;
        if (!ReferenceEquals(_watchTargetCulture, CultureInfo.CurrentCulture)
            || sources.Length != 2 * (snapshot.Sequences.Count + snapshot.Axes.Count + snapshot.Signals.Count + snapshot.LayoutComponents.Count))
        {
            return false;
        }
        int at = 0;
        bool Same(string id, string name) =>
            string.Equals(sources[at++], id, StringComparison.Ordinal) & string.Equals(sources[at++], name, StringComparison.Ordinal);
        for (int index = 0; index < snapshot.Sequences.Count; index++)
        {
            var id = snapshot.Sequences[index].SequenceId;
            if (!Same(id, SequenceName(id))) return false;
        }
        for (int index = 0; index < snapshot.Axes.Count; index++)
        {
            if (!Same(snapshot.Axes[index].Id, snapshot.Axes[index].Name)) return false;
        }
        for (int index = 0; index < snapshot.Signals.Count; index++)
        {
            if (!Same(snapshot.Signals[index].Id, snapshot.Signals[index].Name)) return false;
        }
        for (int index = 0; index < snapshot.LayoutComponents.Count; index++)
        {
            if (!Same(snapshot.LayoutComponents[index].Id, snapshot.LayoutComponents[index].Name)) return false;
        }
        return true;
    }

    private void RememberWatchTargetSources(SimulationSnapshot snapshot)
    {
        var sources = new List<string>(2 * (snapshot.Sequences.Count + snapshot.Axes.Count + snapshot.Signals.Count + snapshot.LayoutComponents.Count));
        foreach (var item in snapshot.Sequences) { sources.Add(item.SequenceId); sources.Add(SequenceName(item.SequenceId)); }
        foreach (var item in snapshot.Axes) { sources.Add(item.Id); sources.Add(item.Name); }
        foreach (var item in snapshot.Signals) { sources.Add(item.Id); sources.Add(item.Name); }
        foreach (var item in snapshot.LayoutComponents) { sources.Add(item.Id); sources.Add(item.Name); }
        _watchTargetSources = sources.ToArray();
        _watchTargetCulture = CultureInfo.CurrentCulture;
    }

    private void RefreshTimelinePresentation()
    {
        OnPropertyChanged(nameof(HasTimeline));
        OnPropertyChanged(nameof(TimelineSummaryText));
        OnPropertyChanged(nameof(TimelineEmptyText));
        OnPropertyChanged(nameof(TimelineFilters));
        OnPropertyChanged(nameof(SelectedTimelineFilter));
        OnPropertyChanged(nameof(TimelineSeverityFilters));
        OnPropertyChanged(nameof(SelectedTimelineSeverityFilter));
        InvalidateCommands();
    }

    private string FormatWatchValue(RuntimeWatchItem watch, SimulationSnapshot snapshot)
    {
        var target = watch.Target;
        if (target.Kind != RuntimeWatchKind.Signal) return FormatDeviceWatch(target, snapshot);
        var signal = snapshot.Signals.FirstOrDefault(input => input.Id == target.Id);
        var time = watch.ObserveSignal(snapshot.RuntimeGeneration, snapshot.TickIndex, snapshot.SimulationTime, signal?.Value);
        if (signal is null) return T("Shell.Unavailable");
        var text = signal.Value ? T("Shell.SignalOn") : T("Shell.SignalOff");
        if (time is { } at) text += " · " + string.Format(CultureInfo.CurrentCulture, T("Debugger.SignalObserved"), at.TotalSeconds);
        if (_project is null || snapshot.ProjectId != _project.Id) return text;
        foreach (var state in snapshot.Sequences.Where(state => state.Status == SequenceExecutionStatus.Running))
        {
            var sequence = _project.Sequences.FirstOrDefault(item => item.Id == (state.ActiveSequenceId ?? state.SequenceId));
            var step = sequence?.Steps.FirstOrDefault(item => item.Id == state.CurrentStepId);
            if (step is not { Action: SequenceStepAction.WaitSignal } || step.TargetId != target.Id ||
                step.ExtensionData is { Count: > 0 }) continue;
            var parameter = step.Parameter?.Trim();
            if (!bool.TryParse(parameter, out var expected))
            {
                if (parameter is not ("0" or "1")) continue;
                expected = parameter == "1";
            }
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, T("Debugger.SignalWaiting"),
                ScreenNames.Step(sequence!, step.Id), expected ? "ON" : "OFF", state.ElapsedInStep.TotalSeconds);
        }
        return text;
    }

    private string FormatDeviceWatch(RuntimeWatchTarget target, SimulationSnapshot snapshot) => target.Kind switch
    {
        RuntimeWatchKind.Sequence => snapshot.Sequences.FirstOrDefault(item => item.SequenceId == target.Id) is { } sequence
            ? $"{T($"Equipment.State.{sequence.Status}")} · {StepName(sequence.ActiveSequenceId ?? sequence.SequenceId, sequence.CurrentStepId)} · {sequence.ElapsedInStep.TotalMilliseconds:0} ms"
            : T("Shell.Unavailable"),
        RuntimeWatchKind.Axis => snapshot.Axes.FirstOrDefault(item => item.Id == target.Id) is { } axis
            ? $"{T($"Equipment.State.{axis.State}")} · {axis.Position:0.###} · {axis.Velocity:0.###}/s"
            : T("Shell.Unavailable"),
        RuntimeWatchKind.Equipment => snapshot.LayoutComponents.FirstOrDefault(item => item.Id == target.Id) is { } component
            ? (component.CylinderState is { } state ? T($"Equipment.State.{state}") : null)
                ?? (component.ConveyorRunning is { } running
                    ? $"{(running ? T("Shell.Running") : T("Equipment.State.Stopped"))} · {T($"Equipment.Direction.{component.ConveyorDirection}")}"
                    : component.IsDetected is { } detected
                        ? (detected ? T("Shell.SignalOn") : T("Shell.SignalOff"))
                        : T($"Properties.Value.{component.Kind}", T("Debugger.Kind.Equipment"), T("Debugger.Kind.Equipment")))
            : T("Shell.Unavailable"),
        _ => T("Shell.Unavailable")
    };

    // 시퀀스는 유닛 이름(ScreenNames.Sequence). 프로젝트가 없을 때만(단독 시험) 중단점 목록 이름 → ID 순.
    private string SequenceName(string sequenceId) => _project is not null ? ScreenNames.Sequence(_project, sequenceId)
        : Breakpoints.FirstOrDefault(item => item.SequenceId == sequenceId)?.DisplayText.Split('·')[0].Trim() ?? sequenceId;

    private string StepName(string sequenceId, string? stepId)
    {
        if (stepId is null)
        {
            return T("Debugger.NoCurrentStep", "현재 단계 없음", "No current step");
        }
        if (_project is not null) return ScreenNames.Step(_project, sequenceId, stepId);

        var item = Breakpoints.FirstOrDefault(candidate =>
            candidate.SequenceId == sequenceId && candidate.StepId == stepId);
        return item?.DisplayText.Split('·').ElementAtOrDefault(1)?.Trim() ?? ScreenNames.Step(null, sequenceId, stepId);
    }

    private void OnAlarmCollectionPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!IsDisposed && args.PropertyName is { } propertyName)
        {
            OnPropertyChanged(propertyName);
        }
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private void RefreshSnapshotPresentation()
    {
        var signalWaits = MutualSignalWaitPresentation.Create(_project, _latestSnapshot);
        if (!_mutualSignalWaits.SequenceEqual(signalWaits))
        {
            _mutualSignalWaits = signalWaits;
            OnPropertyChanged(nameof(MutualSignalWaits));
        }
        var observations = SimulationSequenceObservation.Create(_project, _latestSnapshot);
        var current = _sequenceObservations;
        if (current.Count == observations.Count && current.Zip(observations, (old, fresh) => old.IsSameRow(fresh)).All(same => same))
        {
            // 행 구성이 같으면 객체를 유지하고 값만 갱신해, 실행 중 틱마다 행 컨테이너가 다시 만들어지지 않게 한다.
            for (int i = 0; i < current.Count; i++) current[i].UpdateFrom(observations[i]);
        }
        else
        {
            _sequenceObservations = observations;
            OnPropertyChanged(nameof(SequenceObservations));
        }
        OnPropertyChanged(nameof(SequenceStateText));
        OnPropertyChanged(nameof(CurrentStepText));
        OnPropertyChanged(nameof(PauseReasonText));
        OnPropertyChanged(nameof(IsPausedForContinuation));
        OnPropertyChanged(nameof(BreakpointActionText));
        OnPropertyChanged(nameof(TimelineSummaryText));
    }

    private static string FormatRejected(SimulationCommandResult result) => string.Format(
        CultureInfo.CurrentCulture,
        T("Debugger.CommandRejected", "명령 거부 · {0} · {1}", "Command rejected · {0} · {1}"),
        result.ErrorCode,
        result.Detail);

    private static string T(string key, string korean, string english) =>
        OpenVisionLanguageService.T(key, korean, english);

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
