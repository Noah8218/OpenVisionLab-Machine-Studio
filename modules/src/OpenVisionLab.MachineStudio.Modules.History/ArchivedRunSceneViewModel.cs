using System.Globalization;
using System.Text.Json;
using System.Windows;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Displays one immutable scene from the selected run, without access to live renderer state.
/// 시안 r41EnhanceTimeline · r42TimelinePins: 보관 이벤트를 전체 · 촬영·검사 · 알람·경고로 거르고, 시뮬레이션 시각 위의 핀(일반 · 촬영 · 경고/알람 레인)으로 고른다.
/// 필터는 목록과 이전/다음만 좁힌다. 지금 장면이 필터 밖이 되어도 장면은 그대로 두고(보간 · 재실행 없음) 상태 줄로 알린다.
/// 알람 시점 단추는 필터와 상관없이 모든 알람을 보이고, 필터 밖 알람을 고르면 전체 필터로 바꾼 뒤 그 사실을 상태 줄에 붙인다.
/// 묶인 핀(개수 표시)은 화면이 가까운 이벤트 메뉴를 열고, 메뉴 항목이 SelectEventCommand로 그 이벤트를 고른다.
/// 시안 niBasePaintEventTrace traceInput: 이 시점까지의 촬영 중 하나를 골라 보인다(기본은 이 이벤트가 참조한 촬영, 없으면 가장 최근 촬영).
/// </summary>
public sealed class ArchivedRunSceneViewModel : ViewModelBase
{
    // 핀 지도에서 이 비율(전체 시간 대비)보다 가까운 같은 레인 이벤트는 핀 하나로 묶고 개수를 보인다.
    private const double PinGroupFraction = 0.02;

    private MachineProjectDocument? _project;
    private IReadOnlyList<RunSceneEvent>? _events;
    private IReadOnlyList<RunSceneEvent> _filtered = [];
    private IReadOnlyList<RunCaptureRecord> _captures = [];
    private IReadOnlyList<ArchivedSceneCapture> _traceCaptures = [];
    private ArchivedSceneCapture? _traceCapture;
    private RunSceneEvent? _current;
    private string _filter = "all";
    private string _timelineNote = string.Empty;
    private bool _hasPose;

    public ArchivedRunSceneViewModel()
    {
        PreviousCommand = new RelayCommand(_ => Move(-1), _ => Neighbor(-1) is not null);
        NextCommand = new RelayCommand(_ => Move(1), _ => Neighbor(1) is not null);
        SetFilterCommand = new RelayCommand(parameter => Filter = parameter as string ?? "all");
        FirstFilteredCommand = new RelayCommand(_ => Select(_filtered.FirstOrDefault()), _ => _filtered.Count > 0);
        SelectPinCommand = new RelayCommand(parameter => { if (parameter is ArchivedScenePin { Events.Count: 1 } pin) Select(pin.First); });
        SelectEventCommand = new RelayCommand(parameter => { if (parameter is RunSceneEvent item) SelectAny(item, "RunHistory.Scene.PinNote"); });
        SelectAlarmCommand = new RelayCommand(parameter => { if (parameter is ArchivedSceneAlarmPoint point) SelectAny(point.Event, "RunHistory.Scene.AlarmNote"); });
    }

    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand SetFilterCommand { get; }
    public RelayCommand FirstFilteredCommand { get; }
    /// <summary>핀 하나(이벤트 한 건)를 고른다. 묶인 핀은 화면이 메뉴를 열므로 여기서는 고르지 않는다.</summary>
    public RelayCommand SelectPinCommand { get; }
    /// <summary>보관 이벤트 하나를 고른다(묶인 핀 메뉴). 필터 밖이면 전체 필터로 바꾼다.</summary>
    public RelayCommand SelectEventCommand { get; }
    /// <summary>알람 시점 단추. 필터 밖 알람이면 전체 필터로 바꾼다.</summary>
    public RelayCommand SelectAlarmCommand { get; }
    public SceneSnapshotStore Snapshots { get; } = new();

    /// <summary>필터를 통과한 보관 이벤트(기록 순서).</summary>
    public IReadOnlyList<RunSceneEvent> Events => _filtered;
    private IReadOnlyList<RunSceneEvent> AllEvents => _events ?? [];
    public IReadOnlyList<LayoutItem> Items { get; private set; } = [];
    public IReadOnlyList<LayoutItem> ReferenceFrames { get; private set; } = [];
    public IEnumerable<VirtualAxisDefinition> Axes => _project?.Axes.AsEnumerable() ?? [];
    public IEnumerable<DeviceDefinition> Devices => _project?.Devices.AsEnumerable() ?? [];
    public IEnumerable<MachineUnitDefinition> Units => _project?.Stations.SelectMany(station => station.Units) ?? [];
    public bool HasEvents => AllEvents.Count > 0;
    public bool HasPose { get => _hasPose; private set => SetProperty(ref _hasPose, value); }

    // 보관 장면의 제품 이름표 번호(R〈실행 번호〉-WP〈순번〉)에 쓰는 그 기록의 실행 번호. 지금 세션 번호가 아니라 고른 기록의 번호다.
    private int? _productRunNumber;
    public int? ProductRunNumber { get => _productRunNumber; internal set => SetProperty(ref _productRunNumber, value); }
    public int LastIndex => Math.Max(0, _filtered.Count - 1);

    /// <summary>필터 목록 안의 위치. 지금 장면이 필터 밖이면 -1.</summary>
    public int Index
    {
        get => _current is null ? -1 : IndexOf(_filtered, _current);
        set { if (value >= 0 && value < _filtered.Count) Select(_filtered[value]); }
    }

    /// <summary>슬라이더용 위치. 필터 밖일 때도 0을 보이며, 값을 바꿀 때만 고른다.</summary>
    public int SliderIndex { get => Math.Max(0, Index); set => Index = value; }

    public RunSceneEvent? SelectedEvent => _current;

    public string Filter
    {
        get => _filter;
        set
        {
            var filter = value is "vision" or "alerts" ? value : "all";
            if (_filter == filter) return;
            _filter = filter;
            Refilter();
        }
    }

    public bool IsFilterAll => _filter == "all";
    public bool IsFilterVision => _filter == "vision";
    public bool IsFilterAlerts => _filter == "alerts";
    public bool IsOutsideFilter => _current is not null && Index < 0;

    public string FilterCountText => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.FilterCount"), _filtered.Count, AllEvents.Count);

    public string TimelineStatusText
    {
        get
        {
            if (_current is null) return string.Empty;
            var text = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.Status"), _current.SimulationSeconds, IndexOf(AllEvents, _current) + 1, AllEvents.Count);
            var index = Index;
            return text + " · " + (index >= 0 ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.StatusFilter"), index + 1, _filtered.Count)
                : T(_filtered.Count > 0 ? "RunHistory.Scene.OutsideFilter" : "RunHistory.Scene.FilterEmpty"))
                + (_timelineNote.Length > 0 ? " · " + T(_timelineNote) : string.Empty);
        }
    }

    /// <summary>시안 r41EnhanceTimeline 알람 시점 단추: 보관된 모든 알람(필터와 무관, 시각 순).</summary>
    public IReadOnlyList<ArchivedSceneAlarmPoint> AlarmPoints { get; private set; } = [];
    public bool HasAlarmPoints => AlarmPoints.Count > 0;

    /// <summary>
    /// 선택 이벤트 머리말 "1.25 s · 실행 중"(이벤트 종류 낱말, <see cref="KindText"/>). 엔진 코드(Running · CameraFrameReady · SequenceFaulted)는
    /// 도움말(<see cref="SelectedEventTip"/>)에만 둔다. 화면 문구로 옮긴 이미지 생성 이벤트는 문구가 종류를 말하므로 "1.25 s"만 보인다.
    /// </summary>
    public string EventHeadingText => _current is null ? string.Empty
        : TranslatedMessage(_current) is not null ? string.Format(CultureInfo.CurrentCulture, "{0:0.00} s", _current.SimulationSeconds)
        : string.Format(CultureInfo.CurrentCulture, "{0:0.00} s · {1}", _current.SimulationSeconds, KindText(_current));

    /// <summary>머리말 뒤 글(<see cref="DisplayMessage"/>). 기록 원문은 머리말 도움말에 남는다.</summary>
    public string EventMessageText => _current is null ? string.Empty : DisplayMessage(_current);

    /// <summary>머리말 도움말: 잘릴 수 있는 머리말 전체와 기록 원문(코드 · 메시지) 한 줄.</summary>
    public string? SelectedEventTip => _current is null ? null
        : string.Join(Environment.NewLine, new[] { JoinParts(EventHeadingText, EventMessageText), EventRawTip(_current) }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>
    /// 기록 핀 도움말 · 묶인 핀 메뉴 · 이벤트 고르기 목록의 이벤트 글. 이미지 생성 실패 · 타임아웃과 그 뒤 자동 실행 중단은 기록 레시피의 장치 · 유닛 이름 문구(ImageGenerationEventText),
    /// 그 밖의 이벤트는 "종류 낱말 · 화면 문구"(예: "실행 중 · 투입 유닛 · #03 배출 대기")다. 시퀀스 · 스텝 · 카메라 · 촬영 ID와 엔진 코드는 넣지 않는다.
    /// </summary>
    internal string EventText(RunSceneEvent item) => TranslatedMessage(item) ?? JoinParts(KindText(item), DisplayMessage(item));

    /// <summary>이벤트 고르기 목록 한 줄 "순번 · 1.25 s · 이벤트 글".</summary>
    internal string PickerText(RunSceneEvent item) =>
        string.Format(CultureInfo.CurrentCulture, "{0} · {1:0.###} s · {2}", item.Ordinal, item.SimulationSeconds, EventText(item));

    /// <summary>기록 원문 도움말 "원래 ID: 코드 · 메시지". 지원 · 진단에서 기록 파일과 맞춰 볼 때 쓴다.</summary>
    internal static string? EventRawTip(RunSceneEvent item) =>
        ScreenNames.IdTip(string.IsNullOrWhiteSpace(item.Message) ? item.Code : item.Code + " · " + item.Message);

    // 종류 낱말. 유닛 스텝은 기록한 시퀀스 상태(Ready · Running · Completed · Faulted · Aborted)를 장비 상태 낱말(Equipment.State.*)로 보인다.
    // 촬영 · 알람은 엔진 코드가 여러 개라 레인 이름과 같은 낱말 하나로 보이고, 코드는 도움말에만 둔다.
    private static string KindText(RunSceneEvent item)
    {
        var general = T("RunHistory.Scene.LaneNormal");
        return item.Kind switch
        {
            "unit-step" => OpenVisionLanguageService.T("Equipment.State." + item.Code, general, general),
            "capture" => T("RunHistory.Scene.LaneVision"),
            "alarm" => T("Equipment.State.Alarm"),
            _ => general
        };
    }

    /// <summary>
    /// 이벤트 원문을 화면 문구로 바꾼다. 유닛 스텝 원문 "시퀀스 ID · 스텝 ID"(SimulationRunRecorder.RecordSteps)는 "유닛 이름 · #03 스텝 이름",
    /// 촬영 원문(카메라 ID)은 "장치 이름 · 화면 태그 · 촬영 N", 알람 원문은 섞인 장치 · 부품 · 축 · 시퀀스 ID를 이름으로 바꾼 글이다.
    /// 이름은 기록의 적용 레시피(<see cref="Load"/>의 project)에서 찾고, 레시피에 없으면 "레시피에 없는 …"이다.
    /// </summary>
    private string DisplayMessage(RunSceneEvent item)
    {
        if (TranslatedMessage(item) is { } translated) return translated;
        switch (item.Kind)
        {
            case "unit-step":
                // shortcut: 기록 형식 "{시퀀스 ID} · {스텝 ID}"에 의존한다. 스텝이 없으면(시작 전) 뒤쪽이 비어 있다.
                var separator = item.Message.IndexOf(" · ", StringComparison.Ordinal);
                var sequenceId = (separator < 0 ? item.Message : item.Message[..separator]).Trim();
                var stepId = separator < 0 ? string.Empty : item.Message[(separator + 3)..].Trim();
                if (sequenceId.Length == 0) return string.Empty;
                var unit = ScreenNames.Sequence(_project, sequenceId);
                return stepId.Length == 0 ? unit : unit + " · " + ScreenNames.Step(_project, sequenceId, stepId);
            case "capture":
                var camera = ScreenNames.Device(_project, item.CameraId ?? item.Message);
                return string.IsNullOrEmpty(item.AcquisitionId) ? camera : camera + " · " + ScreenNames.Capture(item.AcquisitionId);
            default:
                return ScreenNames.ReplaceIds(_project, item.Message);
        }
    }

    private static string JoinParts(string first, string second) =>
        string.IsNullOrEmpty(second) ? first : string.IsNullOrEmpty(first) ? second : first + " · " + second;

    private string? TranslatedMessage(RunSceneEvent item) => ImageGenerationEventText.TryLocalize(item.Message, _project);

    /// <summary>이 시점까지의 촬영(시각 순). 고르는 목록 "카메라 · t s · n번째 사이클 · 스텝 참조".</summary>
    public IReadOnlyList<ArchivedSceneCapture> TraceCaptures => _traceCaptures;
    public bool HasTraceCaptures => _traceCaptures.Count > 0;

    public ArchivedSceneCapture? SelectedTraceCapture
    {
        get => _traceCapture;
        set
        {
            // 목록을 바꾸는 동안 ComboBox가 보내는 null은 무시한다(목록이 있으면 항상 하나를 보인다).
            if (value is null ? _traceCaptures.Count > 0 : !_traceCaptures.Contains(value)) return;
            if (!SetProperty(ref _traceCapture, value)) return;
            OnPropertyChanged(nameof(SelectedTraceIndex));
            NotifyTraceCapture();
        }
    }

    /// <summary>목록 안 위치(이벤트 고르기 목록과 같은 방식). 목록이 이벤트마다 새로 만들어지므로 화면은 위치로 고른다. 범위 밖 값은 무시한다.</summary>
    public int SelectedTraceIndex
    {
        get => _traceCapture is null ? -1 : Array.IndexOf(_traceCaptures.ToArray(), _traceCapture);
        set { if (value >= 0 && value < _traceCaptures.Count) SelectedTraceCapture = _traceCaptures[value]; }
    }

    /// <summary>"이 스텝이 참조한 촬영"(이벤트가 가리킨 촬영) 또는 "이 시점까지의 최근 촬영".</summary>
    public string TraceCaptureHeading => T(_traceCapture?.IsStepReference == true ? "RunHistory.Scene.CaptureReferenced" : "RunHistory.Scene.CaptureRecent");
    public System.Windows.Media.ImageSource? TraceCaptureImage => _traceCapture?.Image;
    public string TraceCaptureCaption => _traceCapture?.Caption ?? T("RunHistory.Scene.CaptureNone");

    public string TraceCaptureVerdictText => _traceCapture?.Capture is not { } capture ? string.Empty
        : capture.Verdict is not { Length: > 0 } verdict ? T("RunHistory.Scene.CaptureNoResult")
        : string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.CaptureVerdict"),
            T(capture.VerdictSource switch { "external" => "RunHistory.Scene.SourceExternal", "builtIn" => "RunHistory.Scene.SourceBuiltIn", _ => "RunHistory.Scene.SourceOther" }), verdict);

    public bool IsTraceCaptureNg => string.Equals(_traceCapture?.Capture.Verdict, "NG", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ArchivedScenePin> NormalPins { get; private set; } = [];
    public IReadOnlyList<ArchivedScenePin> VisionPins { get; private set; } = [];
    public IReadOnlyList<ArchivedScenePin> AlertPins { get; private set; } = [];
    public bool HasNoPins => NormalPins.Count + VisionPins.Count + AlertPins.Count == 0;

    public string EmptyText => OpenVisionLanguageService.T(!HasEvents
        ? _events is null ? "RunHistory.Scene.Legacy" : "RunHistory.Scene.NoEvents"
        : "RunHistory.Scene.Unavailable");

    internal void Load(MachineProjectDocument? project, IReadOnlyList<RunSceneEvent>? events, IReadOnlyList<RunCaptureRecord>? captures = null)
    {
        _project = project;
        _events = events;
        _captures = captures ?? [];
        _filter = "all";
        _timelineNote = string.Empty;
        _filtered = AllEvents;
        _current = AllEvents.FirstOrDefault();
        AlarmPoints = AllEvents.Where(item => LaneOf(item) == "alert").OrderBy(item => item.SimulationSeconds)
            .Select(item => new ArchivedSceneAlarmPoint(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.AlarmPoint"), item.SimulationSeconds), item)).ToArray();
        OnPropertyChanged(nameof(AlarmPoints));
        OnPropertyChanged(nameof(HasAlarmPoints));
        var layout = project is null ? null : MachineLayoutViewModel.ResolveDefinition(project);
        Items = layout is null
            ? Axes.Select(axis => new LayoutItem(axis.Id, axis.Name, LayoutItemKind.Axis, axis.Position, axis))
                .Concat(Devices.Select(device => new LayoutItem(device.Id, device.Name, LayoutItemKind.Device, device.MountPosition, device))).ToArray()
            : layout.Components.Select(component => new LayoutItem(component, layout.GridSize, layout.SnapToGrid)).ToArray();
        var geometry = UnitWorkpieceScenePoseResolver.CreateGeometry(layout?.Components ?? [], []);
        ReferenceFrames = UnitWorkpieceScenePoseResolver.CreateReferenceFrames(Units, geometry).Select(component => new LayoutItem(component, 1, false)).ToArray();
        foreach (var property in new[] { nameof(Items), nameof(ReferenceFrames), nameof(Axes), nameof(Devices), nameof(Units), nameof(Events), nameof(HasEvents), nameof(LastIndex) })
            OnPropertyChanged(property);
        ApplyEvent();
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(EventHeadingText));
        OnPropertyChanged(nameof(EventMessageText));
        OnPropertyChanged(nameof(SelectedEventTip));
        AlarmPoints = AlarmPoints.Select(point => point with { Label = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.AlarmPoint"), point.Event.SimulationSeconds) }).ToArray();
        OnPropertyChanged(nameof(AlarmPoints));
        BuildTraceCaptures();
        NotifyTimeline();
    }

    /// <summary>"알람" 레인 = Kind alarm, "촬영" = capture, 그 밖(유닛 스텝 등)은 일반.</summary>
    internal static string LaneOf(RunSceneEvent item) => item.Kind switch { "alarm" => "alert", "capture" => "vision", _ => "normal" };

    private bool Passes(RunSceneEvent item) => _filter switch
    {
        "vision" => LaneOf(item) == "vision",
        "alerts" => LaneOf(item) == "alert",
        _ => true
    };

    private void Refilter()
    {
        _timelineNote = string.Empty;
        _filtered = AllEvents.Where(Passes).ToArray();
        foreach (var name in new[] { nameof(Filter), nameof(IsFilterAll), nameof(IsFilterVision), nameof(IsFilterAlerts), nameof(Events), nameof(LastIndex) }) OnPropertyChanged(name);
        NotifyTimeline();
    }

    private void Select(RunSceneEvent? item)
    {
        if (item is null || ReferenceEquals(item, _current)) return;
        _current = item;
        ApplyEvent();
    }

    // 시안 r41TraceAlarm · r42PinEvent: 필터 밖 이벤트를 고르면 전체 필터로 바꾸고 그 사실을 상태 줄에 붙인다.
    private void SelectAny(RunSceneEvent item, string noteKey)
    {
        if (IndexOf(AllEvents, item) < 0) return;
        if (!Passes(item))
        {
            _filter = "all";
            Refilter();
            _timelineNote = noteKey;
        }
        if (ReferenceEquals(item, _current)) NotifyTimeline();
        else Select(item);
    }

    // 이전/다음은 전체 기록 순서에서 지금 장면 앞뒤의 필터 이벤트로 간다(필터 밖에 있어도 같다).
    private RunSceneEvent? Neighbor(int direction)
    {
        if (_current is null) return null;
        var position = IndexOf(AllEvents, _current);
        return direction < 0
            ? _filtered.LastOrDefault(item => IndexOf(AllEvents, item) < position)
            : _filtered.FirstOrDefault(item => IndexOf(AllEvents, item) > position);
    }

    private void Move(int direction)
    {
        _timelineNote = string.Empty;
        Select(Neighbor(direction));
    }

    private static int IndexOf(IReadOnlyList<RunSceneEvent> list, RunSceneEvent item)
    {
        for (var index = 0; index < list.Count; index++) if (ReferenceEquals(list[index], item)) return index;
        return -1;
    }

    private void ApplyEvent()
    {
        var hasPose = false;
        if (_project is not null && Items.Any(item => item.Component is not null)
            && SelectedEvent is { Scene.ValueKind: JsonValueKind.Object } item)
        {
            try
            {
                var pose = item.Scene.Deserialize<RunScenePose>();
                if (pose is { Axes: not null, Parts: not null, Slots: not null, Robots: not null, Workpieces: not null, Signals: not null }
                    && pose.Parts.All(part => part is not null) && pose.Parts.Select(part => part.Id).Distinct(StringComparer.Ordinal).Count() == pose.Parts.Count
                    && pose.Slots.All(slot => slot is not null) && pose.Slots.Select(slot => slot.UnitId).Distinct(StringComparer.Ordinal).Count() == pose.Slots.Count)
                {
                    Snapshots.Publish(pose.ToSnapshot(item.Tick, item.SimulationSeconds));
                    hasPose = true;
                }
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or OverflowException)
            {
                // The run remains readable when an event lacks a supported pose.
            }
        }
        HasPose = hasPose;
        OnPropertyChanged(nameof(SelectedEvent));
        OnPropertyChanged(nameof(EventHeadingText));
        OnPropertyChanged(nameof(EventMessageText));
        OnPropertyChanged(nameof(SelectedEventTip));
        OnPropertyChanged(nameof(EmptyText));
        BuildTraceCaptures();
        NotifyTimeline();
    }

    // 이 이벤트 시각(틱)까지 기록된 촬영만 고를 수 있다. 기본은 이벤트가 가리킨 촬영, 없으면 가장 최근 촬영(시안 traceInput 기본값).
    private void BuildTraceCaptures()
    {
        var item = _current;
        var secondsPerTick = AllEvents.FirstOrDefault(scene => scene.Tick > 0) is { } sample ? sample.SimulationSeconds / sample.Tick : 0;
        // 카메라 · 스텝 · 촬영 ID 대신 장치 이름 · "#번호 스텝 이름" · "촬영 N"(ScreenNames, 사용자 지시 2026-12-03).
        // _project는 기록의 적용 레시피 문서다(RunAnalysisViewModel이 AppliedRecipeJson을 풀어 넘긴다). 그 배치의 부품 이름을 쓰고 지금 프로젝트 이름은 입히지 않는다.
        string CameraName(string id) => ScreenNames.DeviceName(_project, id);
        string? StepName(RunCaptureSequenceLocation? location) => location is null ? null : ScreenNames.Step(_project, location.SequenceId, location.StepId);
        _traceCaptures = item is null ? [] : _captures.Where(capture => capture.Tick <= item.Tick).OrderBy(capture => capture.Tick)
            .Select(capture =>
            {
                var seconds = AllEvents.FirstOrDefault(scene => scene.AcquisitionId == capture.AcquisitionId)?.SimulationSeconds ?? capture.Tick * secondsPerTick;
                var referenced = item.AcquisitionId is { Length: > 0 } id && id == capture.AcquisitionId;
                var cycle = capture.SequenceLocation?.Cycle;
                var label = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.CaptureOption"), CameraName(capture.CameraId), seconds,
                    cycle?.ToString(CultureInfo.CurrentCulture) ?? "—") + (referenced ? " · " + T("RunHistory.Scene.CaptureStepReference") : string.Empty);
                var step = StepName(capture.SequenceLocation);
                var caption = string.Join(" · ", new[]
                {
                    CameraName(capture.CameraId), step,
                    cycle is { } number ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.CaptureCycle"), number) : null,
                    string.Format(CultureInfo.CurrentCulture, "{0:0.00} s", seconds), ScreenNames.Capture(capture.AcquisitionId)
                }.Where(part => !string.IsNullOrEmpty(part)));
                return new ArchivedSceneCapture(label, caption, capture, referenced);
            }).ToArray();
        // 목록을 바꾸는 동안에는 선택을 비워 둔다. 목록 교체 중 화면이 위치를 다시 읽어도 -1을 받고, 새 선택은 교체가 끝난 뒤 변경으로 전달된다.
        var selected = _traceCaptures.FirstOrDefault(capture => capture.IsStepReference) ?? _traceCaptures.LastOrDefault();
        _traceCapture = null;
        OnPropertyChanged(nameof(TraceCaptures));
        OnPropertyChanged(nameof(HasTraceCaptures));
        _traceCapture = selected;
        OnPropertyChanged(nameof(SelectedTraceCapture));
        OnPropertyChanged(nameof(SelectedTraceIndex));
        NotifyTraceCapture();
    }

    private void NotifyTraceCapture()
    {
        foreach (var name in new[] { nameof(TraceCaptureHeading), nameof(TraceCaptureImage), nameof(TraceCaptureCaption), nameof(TraceCaptureVerdictText), nameof(IsTraceCaptureNg) })
            OnPropertyChanged(name);
    }

    private void NotifyTimeline()
    {
        BuildPins();
        foreach (var name in new[] { nameof(Index), nameof(SliderIndex), nameof(IsOutsideFilter), nameof(FilterCountText), nameof(TimelineStatusText),
            nameof(NormalPins), nameof(VisionPins), nameof(AlertPins), nameof(HasNoPins) }) OnPropertyChanged(name);
        PreviousCommand.RaiseCanExecuteChanged();
        NextCommand.RaiseCanExecuteChanged();
        FirstFilteredCommand.RaiseCanExecuteChanged();
    }

    // 시안 r42TimelinePins: 필터를 통과한 이벤트만 시각(0 ~ 마지막 보관 시각) 비율 위치에 둔다. 가까운 핀은 묶어 개수를 보이고, 누르면 화면이 묶인 이벤트 메뉴를 연다.
    private void BuildPins()
    {
        var duration = AllEvents.Count == 0 ? 0 : Math.Max(0, AllEvents.Max(item => item.SimulationSeconds));
        IReadOnlyList<ArchivedScenePin> Lane(string lane)
        {
            var pins = new List<ArchivedScenePin>();
            List<RunSceneEvent>? group = null;
            var groupPosition = 0.0;
            foreach (var item in _filtered.Where(item => LaneOf(item) == lane).OrderBy(item => item.SimulationSeconds))
            {
                var position = duration > 0 ? Math.Clamp(item.SimulationSeconds / duration, 0, 1) : 0.5;
                if (group is not null && position - groupPosition < PinGroupFraction) { group.Add(item); continue; }
                if (group is not null) pins.Add(CreatePin(lane, groupPosition, group));
                group = [item];
                groupPosition = position;
            }
            if (group is not null) pins.Add(CreatePin(lane, groupPosition, group));
            return pins;
        }

        NormalPins = Lane("normal");
        VisionPins = Lane("vision");
        AlertPins = Lane("alert");
    }

    private ArchivedScenePin CreatePin(string lane, double position, IReadOnlyList<RunSceneEvent> events) =>
        new(lane, position, events, events.Any(item => ReferenceEquals(item, _current)),
            string.Join(Environment.NewLine, events.Select(item => string.Format(CultureInfo.CurrentCulture, "{0:0.##} s · {1}", item.SimulationSeconds, EventText(item)))));

    private static string T(string key) => OpenVisionLanguageService.T(key);
}

/// <summary>알람 시점 단추 하나(시안 r41TraceAlarm). Label은 "알람 5.60 s".</summary>
public sealed record ArchivedSceneAlarmPoint(string Label, RunSceneEvent Event);

/// <summary>당시 상태의 촬영 선택지 하나. Label은 목록 글, Caption은 이미지 아래 설명, IsStepReference는 이 이벤트가 가리킨 촬영.</summary>
// 목록 선택이 값 비교로 흔들리지 않게 참조 비교 클래스로 둔다(이벤트마다 새 목록을 만든다).
public sealed class ArchivedSceneCapture(string label, string caption, RunCaptureRecord capture, bool isStepReference)
{
    public string Label { get; } = label;
    public string Caption { get; } = caption;
    public RunCaptureRecord Capture { get; } = capture;
    public bool IsStepReference { get; } = isStepReference;
    public string AcquisitionId => Capture.AcquisitionId;

    // 고른 촬영만 디코딩한다(이벤트를 옮길 때마다 그 시점까지의 모든 촬영을 디코딩하지 않는다).
    private System.Windows.Media.ImageSource? _image;
    private bool _decoded;
    public System.Windows.Media.ImageSource? Image
    {
        get
        {
            if (!_decoded) (_image, _decoded) = (RunCaptureDisplay.Create(Capture).Image, true);
            return _image;
        }
    }
}

/// <summary>기록 핀 하나. Position은 0~1(보관 시각 비율), Events는 묶인 이벤트(시각 순).</summary>
public sealed record ArchivedScenePin(string Lane, double Position, IReadOnlyList<RunSceneEvent> Events, bool IsSelected, string ToolTip)
{
    public RunSceneEvent First => Events[0];
    public string Label => Events.Count > 1 ? Events.Count.ToString(CultureInfo.CurrentCulture) : "●";
    public GridLength Before => new(Math.Max(Position, 0.0001), GridUnitType.Star);
    public GridLength After => new(Math.Max(1 - Position, 0.0001), GridUnitType.Star);
}
