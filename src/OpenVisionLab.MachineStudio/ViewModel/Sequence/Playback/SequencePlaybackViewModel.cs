using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안 v24(11 · 12차) 2. 시퀀스 편집의 재생 막대와 재생 헤드. 3D · 흐름도 · 스텝 표 · 장치별 트랙이 같은 시각을 본다.
/// <list type="bullet">
/// <item>시간은 <see cref="SequenceTimelineEstimator"/>의 실행 전 예상값이다. 실제 실행 기록이 아니다.</item>
/// <item>재생은 타이머 횟수가 아니라 실제 흐른 시간만큼 나아간다(창이 가려져 타이머가 늦어도 1배속).</item>
/// <item>재생 중에는 고른 스텝을 바꾸지 않고, 멈추면 그 시점의 스텝을 고른다.</item>
/// <item>3D 미리보기는 대기 상태 스냅샷에서 축 위치 · 실린더 · 컨베이어 구동 · 감지 상태만 바꾼 스냅샷이다(시뮬레이션을 돌리지 않는다).</item>
/// </list>
/// </summary>
public sealed class SequencePlaybackViewModel : ViewModelBase, IDisposable
{
    private readonly SequenceEditorViewModel _editor;
    private readonly Func<SimulationSnapshot?> _baseSnapshot;
    private readonly Func<bool> _isPreviewAllowed;
    private readonly Func<bool> _isPreviewAllowedOnRequest;
    private readonly DispatcherTimer _timer;
    private readonly RelayCommand _firstCommand;
    private readonly RelayCommand _previousCommand;
    private readonly RelayCommand _playPauseCommand;
    private readonly RelayCommand _nextCommand;
    private SequenceTimeline _timeline = SequenceTimeline.Empty;
    private SequenceDefinition? _playbackSequence;
    private double _time;
    private bool _isPlaying;
    private DateTime _lastTick;
    private bool _rebuildQueued;
    private bool _selectingFromPlayback;
    private string? _lastSelectedStepId;
    private string _previewSignature = string.Empty;
    // 끝난 실행 장면을 보이는 동안 사용자가 재생 막대를 조작한 런타임 세대. 새 실행 · 초기화로 세대가 바뀌면 다시 끝난 실행 장면을 보인다.
    private long? _previewRequestGeneration;
    private bool _disposed;

    /// <param name="isPreviewAllowed">편집할 수 있어 늘 재생 헤드 미리보기를 그리는 상태.</param>
    /// <param name="isPreviewAllowedOnRequest">실행이 끝나 실행 모드에 남은 상태. 끝난 실행 장면을 그대로 두고, 재생 · 이동 · 눈금 끌기를 하면 미리보기를 그린다.</param>
    public SequencePlaybackViewModel(SequenceEditorViewModel editor, Func<SimulationSnapshot?> baseSnapshot, Func<bool> isPreviewAllowed,
        Func<bool>? isPreviewAllowedOnRequest = null)
    {
        _editor = editor;
        _baseSnapshot = baseSnapshot;
        _isPreviewAllowed = isPreviewAllowed;
        _isPreviewAllowedOnRequest = isPreviewAllowedOnRequest ?? (() => false);
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (_, _) => Advance();
        _firstCommand = new RelayCommand(_ => GoTo(_timeline.OkItems.FirstOrDefault(), 0), _ => HasTimeline);
        _previousCommand = new RelayCommand(_ => Step(-1), _ => HasTimeline);
        _nextCommand = new RelayCommand(_ => Step(1), _ => HasTimeline);
        _playPauseCommand = new RelayCommand(_ => TogglePlay(), _ => HasTimeline);
        _playbackSequence = _editor.SelectedSequence;
        _editor.PropertyChanged += OnEditorPropertyChanged;
        _editor.Steps.CollectionChanged += OnStepsChanged;
        QueueRebuild();
    }

    public event EventHandler? TimelineChanged;
    public event EventHandler? TimeChanged;

    public SceneSnapshotStore PreviewSnapshots { get; } = new();
    public SequenceTimeline Timeline => _timeline;
    public bool HasTimeline => !_timeline.IsEmpty;
    public double Total => _timeline.Total;
    public double Time => _time;
    public bool IsPlaying => _isPlaying;
    public SequenceTimelineItem? CurrentItem => _timeline.ItemAt(_time);
    public string TimeText => string.Format(CultureInfo.InvariantCulture, "{0:0.00} s / {1:0.00} s", _time, _timeline.Total);
    public string PlayText => OpenVisionLanguageService.T(_isPlaying ? "Seq.Playback.Pause" : "Seq.Playback.Play");
    public string? SelectedStepId => _editor.SelectedStep?.Id;
    public string SelectedInterval => SelectedStepId is { } step &&
        Timeline.Items.FirstOrDefault(item => item.StepId == step) is { } item
        ? $"{item.Index + 1:00} · {item.Name}    {item.Start:0.###}–{item.End:0.###} s" : string.Empty;
    /// <summary>고른 스텝에 적용 전 변경이 있는지(트랙 블록 점선 테두리).</summary>
    public bool HasPendingDraft => _editor.HasPendingStepDraft;
    public string? SequenceId => _editor.SelectedSequence?.Id;
    /// <summary>
    /// 3D 칸이 실제 장비 스냅샷 대신 재생 헤드 미리보기를 그릴지. 실행 중 · 스텝 시험 중에는 끈다.
    /// 실행이 끝나 실행 모드에 남은 동안에는 사용자가 재생 막대를 조작한 뒤에만 켠다(2026-12-06 사용자 보고: 1사이클 뒤 [재생]에 3D가 멈춤).
    /// </summary>
    public bool IsPreviewActive => HasTimeline && !_disposed && !_editor.HasStepTrialScene
        && (_isPreviewAllowed() || (IsPreviewRequested && _isPreviewAllowedOnRequest()));

    private bool IsPreviewRequested => _previewRequestGeneration is { } generation && _baseSnapshot()?.RuntimeGeneration == generation;

    public ICommand FirstCommand => _firstCommand;
    public ICommand PreviousCommand => _previousCommand;
    public ICommand PlayPauseCommand => _playPauseCommand;
    public ICommand NextCommand => _nextCommand;

    /// <summary>뷰가 예상 시간을 다시 계산하게 한다(단계 진입 · 실행 끝 등).</summary>
    public void Refresh()
    {
        Rebuild();
        RaisePreviewState();
    }

    /// <summary>실행 시작 · 끝처럼 미리보기를 그릴 수 있는지만 바뀐 경우. 예상 시간은 다시 계산하지 않는다.</summary>
    public void RefreshPreviewState()
    {
        if (_disposed) return;
        RaisePreviewState();
        PublishPreview();
    }

    /// <summary>눈금 · 재생 헤드 끌기. commit이면 그 시점 스텝을 고른다.</summary>
    public void Scrub(double time, bool commit)
    {
        Stop(selectCurrent: false);
        RequestPreview();
        SetTime(Math.Clamp(time, 0, _timeline.Total));
        if (commit && CurrentItem is { } item) SelectStep(item.StepId);
    }

    /// <summary>트랙 블록 · 3D 번호 · 점에서 고른 스텝. 그 스텝 시작 시각으로 재생 헤드를 옮긴다.</summary>
    public void SelectItem(SequenceTimelineItem item)
    {
        Stop(selectCurrent: false);
        RequestPreview();
        SetTime(item.Start);
        SelectStep(item.StepId);
    }

    /// <summary>트랙에서 대기 스텝의 타임아웃 끝을 끈 값(초, 0.5 단위)을 그 스텝의 초안에 넣는다. 적용은 [변경 적용].</summary>
    public void SetDraftTimeout(string stepId, double seconds)
    {
        if (!SelectStep(stepId)) return;
        _editor.StepTimeoutText = SequenceEditorViewModel.FormatStepTimeout((int)Math.Round(Math.Max(0.5, seconds) * 1000));
        QueueRebuild();
    }

    /// <summary>트랙에서 지연 스텝의 끝을 끈 값(초)을 그 스텝의 초안 값에 넣는다.</summary>
    public void SetDraftDelay(string stepId, double seconds)
    {
        if (!SelectStep(stepId) || _editor.SelectedStepDraft is not { } draft) return;
        draft.Parameter = Math.Max(0.5, seconds).ToString("0.###", CultureInfo.InvariantCulture);
        QueueRebuild();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _editor.SetPlaybackPlaying(false);
        _editor.PropertyChanged -= OnEditorPropertyChanged;
        _editor.Steps.CollectionChanged -= OnStepsChanged;
    }

    private bool SelectStep(string stepId)
    {
        if (SequenceId is not { } sequenceId) return false;
        if (_editor.SelectedStep?.Id == stepId) return true;
        _selectingFromPlayback = true;
        try { _editor.SelectStep(sequenceId, stepId); }
        finally { _selectingFromPlayback = false; }
        _lastSelectedStepId = _editor.SelectedStep?.Id;
        return _editor.SelectedStep?.Id == stepId;
    }

    private void Step(int direction)
    {
        Stop(selectCurrent: false);
        var ok = _timeline.OkItems;
        if (ok.Count == 0) return;
        var current = CurrentItem;
        var index = current is null ? -1 : IndexOf(ok, current);
        var target = ok[Math.Clamp(index + direction, 0, ok.Count - 1)];
        GoTo(target, target.Start);
    }

    private static int IndexOf(IReadOnlyList<SequenceTimelineItem> items, SequenceTimelineItem item)
    {
        for (int index = 0; index < items.Count; index++) if (ReferenceEquals(items[index], item)) return index;
        return -1;
    }

    private void GoTo(SequenceTimelineItem? item, double time)
    {
        Stop(selectCurrent: false);
        RequestPreview();
        SetTime(time);
        if (item is not null) SelectStep(item.StepId);
    }

    private void TogglePlay()
    {
        if (_isPlaying) { Stop(selectCurrent: true); return; }
        RequestPreview();
        if (_time >= _timeline.Total - 0.01) SetTime(0);
        _isPlaying = true;
        _lastTick = DateTime.UtcNow;
        _timer.Start();
        _editor.SetPlaybackPlaying(true);
        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(PlayText));
    }

    private void Stop(bool selectCurrent)
    {
        if (!_isPlaying) return;
        _isPlaying = false;
        _timer.Stop();
        _editor.SetPlaybackPlaying(false);
        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(PlayText));
        if (selectCurrent && CurrentItem is { } item) SelectStep(item.StepId);
    }

    private void Advance()
    {
        var now = DateTime.UtcNow;
        var elapsed = Math.Min(0.5, (now - _lastTick).TotalSeconds);
        _lastTick = now;
        SetTime(Math.Min(_timeline.Total, _time + elapsed));
        if (_time >= _timeline.Total) Stop(selectCurrent: true);
    }

    private void SetTime(double time)
    {
        var before = CurrentItem;
        _time = time;
        OnPropertyChanged(nameof(Time));
        OnPropertyChanged(nameof(TimeText));
        if (!ReferenceEquals(before, CurrentItem)) OnPropertyChanged(nameof(CurrentItem));
        SyncPlayhead();
        PublishPreview();
        TimeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRebuild();

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SequenceEditorViewModel.SelectedSequence):
                // 언어를 바꾸면 같은 시퀀스도 다시 통지된다. 실제로 다른 시퀀스를 선택할 때만 처음으로 돌아간다.
                if (!ReferenceEquals(_playbackSequence, _editor.SelectedSequence))
                {
                    _playbackSequence = _editor.SelectedSequence;
                    Stop(selectCurrent: false);
                    SetTime(0);
                }
                QueueRebuild();
                break;
            case nameof(SequenceEditorViewModel.SelectedStep):
                // 다른 곳(흐름도 · 표 · 목록)에서 고르면 재생 헤드를 그 스텝 시작으로 옮긴다. 재생 중에는 따라가지 않는다.
                if (!_selectingFromPlayback && !_isPlaying && _editor.SelectedStep?.Id is { } stepId && stepId != _lastSelectedStepId
                    && _timeline.FindItem(stepId) is { } item)
                    SetTime(item.Start);
                _lastSelectedStepId = _editor.SelectedStep?.Id;
                OnPropertyChanged(nameof(SelectedStepId));
                OnPropertyChanged(nameof(SelectedInterval));
                QueueRebuild();
                break;
            case nameof(SequenceEditorViewModel.HasPendingStepDraft):
                OnPropertyChanged(nameof(HasPendingDraft));
                QueueRebuild();
                break;
            case nameof(SequenceEditorViewModel.StepTimeoutText):
            case nameof(SequenceEditorViewModel.SelectedStepDraft):
            case nameof(SequenceEditorViewModel.HasStepTrialScene):
            case nameof(SequenceEditorViewModel.IsEditable):
                QueueRebuild();
                break;
        }
    }

    private void QueueRebuild()
    {
        if (_rebuildQueued || _disposed) return;
        _rebuildQueued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _rebuildQueued = false;
            if (!_disposed) Rebuild();
        }));
    }

    private void Rebuild()
    {
        var project = _editor.Project;
        var sequence = _editor.SelectedSequence;
        var selectedId = _editor.SelectedStep?.Id;
        var draft = _editor.HasPendingStepDraft ? _editor.SelectedStepDraft : null;
        _timeline = SequenceTimelineEstimator.Build(project, sequence,
            step => draft is not null && step.Id == selectedId
                ? new StepDraftValues(draft.TimeoutMs, draft.Parameter, string.IsNullOrEmpty(draft.NextStepId) ? null : draft.NextStepId)
                : null,
            OpenVisionLanguageService.T("Seq.Track.ControlLane"));
        if (_time > _timeline.Total) _time = 0;
        _previewSignature = string.Empty;
        OnPropertyChanged(nameof(Timeline));
        OnPropertyChanged(nameof(SelectedInterval));
        OnPropertyChanged(nameof(HasTimeline));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(CurrentItem));
        _firstCommand.RaiseCanExecuteChanged();
        _previousCommand.RaiseCanExecuteChanged();
        _nextCommand.RaiseCanExecuteChanged();
        _playPauseCommand.RaiseCanExecuteChanged();
        RaisePreviewState();
        PublishPreview();
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RaisePreviewState()
    {
        OnPropertyChanged(nameof(IsPreviewActive));
        SyncPlayhead();
    }

    // 실행이 끝나 실행 모드에 남은 동안 재생 막대를 조작하면, 그 런타임 세대 동안 3D가 끝난 실행 장면 대신 미리보기를 그린다.
    // 미리보기 바탕은 끝난 실행의 마지막 스냅샷이다(축 · 실린더 · 컨베이어는 재생 헤드까지의 스텝 값으로 바뀐다).
    private void RequestPreview()
    {
        if (IsPreviewActive || !HasTimeline || !_isPreviewAllowedOnRequest() || _baseSnapshot() is not { } snapshot) return;
        _previewRequestGeneration = snapshot.RuntimeGeneration;
        _previewSignature = string.Empty;
        RaisePreviewState();
        PublishPreview();
    }

    // 흐름도 카드 고리: 편집 중(미리보기를 그릴 때)에만 보인다. 실행 중에는 실행 맥박이 대신한다.
    private void SyncPlayhead() => _editor.SetPlayheadStep(IsPreviewActive ? CurrentItem?.StepId : null);

    private void PublishPreview()
    {
        if (!IsPreviewActive || _baseSnapshot() is not { } baseSnapshot || CurrentItem is not { } item) return;
        var signature = item.StepId + "|" + item.IsNg + "|" + baseSnapshot.RuntimeGeneration + "|" + _timeline.GetHashCode();
        if (signature == _previewSignature) return;
        _previewSignature = signature;
        if (SequencePreviewSnapshotBuilder.Build(baseSnapshot, _editor.Project, _editor.SelectedSequence, _timeline, item) is { } preview)
            PreviewSnapshots.Publish(preview);
    }
}

/// <summary>
/// 재생 헤드 스텝까지 끝난 장비 상태를 대기 스냅샷 위에 얹는다(시안 v24 9차 '스텝까지 쌓은 장비 상태').
/// 축 위치, 실린더 전진 · 후진, 컨베이어 구동만 바꾸고 나머지(신호 · 카메라 · 작업물 슬롯)는 대기 스냅샷 그대로 둔다.
/// </summary>
internal static class SequencePreviewSnapshotBuilder
{
    public static SimulationSnapshot? Build(SimulationSnapshot baseSnapshot, MachineProjectDocument project, SequenceDefinition? sequence,
        SequenceTimeline timeline, SequenceTimelineItem current)
    {
        if (sequence is null) return null;
        var applied = current.IsNg
            ? timeline.Items.Where(item => (!item.IsNg && item.End <= current.Start + 1e-9) || (item.IsNg && item.Start <= current.Start + 1e-9))
            : timeline.Items.Where(item => !item.IsNg && item.Start <= current.Start + 1e-9);
        var axes = baseSnapshot.Axes.ToDictionary(axis => axis.Id, axis => axis.Position, StringComparer.Ordinal);
        var cylinders = new Dictionary<string, bool>(StringComparer.Ordinal);
        var conveyors = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var item in applied)
        {
            var step = sequence.Steps.FirstOrDefault(candidate => candidate.Id == item.StepId);
            if (step is null) continue;
            if (step.Action == SequenceStepAction.MoveAxis && axes.ContainsKey(step.TargetId)
                && double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var target))
                axes[step.TargetId] = target;
            if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel)
            {
                bool on = step.Parameter?.Trim().ToLowerInvariant() is "1" or "true" or "on" or "high";
                foreach (var device in project.Devices)
                {
                    if (device.Kind == DeviceKind.Cylinder && device.Cylinder?.ExtendCommandChannelId == step.TargetId) cylinders[device.Id] = on;
                    if (device.Kind == DeviceKind.Conveyor && (device.Conveyor?.RunCommandChannelId == step.TargetId || device.Id == step.TargetId)) conveyors[device.Id] = on;
                }
            }
        }
        var componentDevice = project.Layouts.SelectMany(layout => layout.Components)
            .Where(component => !string.IsNullOrEmpty(component.BehaviorBindingId))
            .GroupBy(component => component.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().BehaviorBindingId!, StringComparer.Ordinal);
        var layoutComponents = baseSnapshot.LayoutComponents.Select(component =>
        {
            var deviceId = componentDevice.GetValueOrDefault(component.Id) ?? component.Id;
            if (cylinders.TryGetValue(deviceId, out var extended))
                return component with { CylinderState = extended ? PneumaticCylinderState.Extended : PneumaticCylinderState.Retracted, MotionProgress = extended ? 1 : 0 };
            if (conveyors.TryGetValue(deviceId, out var running)) return component with { ConveyorRunning = running };
            return component;
        }).ToArray();
        var axisSnapshots = baseSnapshot.Axes.Select(axis => axes.TryGetValue(axis.Id, out var position) && Math.Abs(position - axis.Position) > 1e-9
            ? new AxisSnapshot(axis.Id, axis.Name, AxisState.Idle, position, 0, position, 0, axis.FollowingErrorLimit, axis.DriveAlarmActive,
                axis.MaximumVelocity, axis.Acceleration, axis.Deceleration)
            : axis).ToArray();
        return new SimulationSnapshot(baseSnapshot.SimulationTime, baseSnapshot.TickIndex, baseSnapshot.RunMode, baseSnapshot.ControlOwner,
            baseSnapshot.TimeScale, axisSnapshots, baseSnapshot.SignalRevision, baseSnapshot.Signals, baseSnapshot.Sequences, baseSnapshot.Cameras,
            baseSnapshot.AutomaticRun, layoutComponents, baseSnapshot.Extensions, baseSnapshot.Workpieces,
            baseSnapshot.LoadLocks, baseSnapshot.WaferHandlers, baseSnapshot.InspectionSortRouters, baseSnapshot.InspectionHandoffs,
            baseSnapshot.OhtHandoffs, baseSnapshot.Prealigners, baseSnapshot.SequenceDebug, baseSnapshot.AnalogSignals, baseSnapshot.ProjectId,
            baseSnapshot.RuntimeGeneration, baseSnapshot.ResetRetrySequenceId, baseSnapshot.UnitMaterialSlots, baseSnapshot.UnitMaterialExits,
            baseSnapshot.MaterialSupply, baseSnapshot.Robots);
    }
}
