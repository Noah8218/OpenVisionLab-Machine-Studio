using System.Collections.ObjectModel;
using System.Globalization;
using OpenVisionLab.Wpf.Charts;
using OpenVisionLab;
using OpenVisionLab.Machine.Simulation.Analysis;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics.Timing;

/// <summary>
/// 역할: 타이밍 차트 탭의 파형 줄(태그별 Polyline 좌표)과 캡션 문구를 읽기 전용으로 보여 준다.
/// 흐름: 실행이 끝나면 셸이 엔진의 SimulationTimingTrace를 Apply로 넘기고, Apply가 태그마다 행을 새로 만든다. 시간축(ClockIsReal)·따라가기(FollowLatest)가 바뀌면 보관한 기록으로 행을 다시 만든다.
/// 상태: 마지막 Apply 결과와 시간축·따라가기 선택을 보관하며 UI 스레드에서만 바꾼다. 표본이 없으면 빈 상태이다. 시간축·따라가기는 표시 계산뿐이다.
/// 연관 클래스: SimulationTimingTrace(입력), TimingChartRowViewModel(행), TimingChartView(화면). 셸은 IStudioTimingChart로만 부른다(1-b, 진단 모듈).
/// </summary>
public sealed class TimingChartViewModel : ViewModelBase, IStudioTimingChart
{
    private const double ChartWidth = SignalTraceGeometry.CoordinateWidth;
    private const double FollowWindowSeconds = 10;
    private const double FollowWindowMs = 10000;

    private readonly Func<string?>? _selectSavePath;
    private IReadOnlyList<TimingChartRowViewModel> _rows = [];
    private IReadOnlyList<TimingRulerLabel> _rulerLabels = [];
    private IReadOnlyList<TimingStepBand> _stepBands = [];
    private bool _hasTrace;
    private int _sampleCount;
    private bool _sampleLimitReached;
    private int _unrecordedTagCount;
    private bool _clockIsReal;
    private bool _followLatest = true;
    private double _axisStart;
    private double _axisEnd;
    private double _scrubFraction = 1;
    private TimingTraceSample? _jumpSample;
    private long? _focusedTick;
    private TimingTraceSample? _firstCursor;
    private TimingTraceSample? _secondCursor;
    private IReadOnlyList<TimingChartJump> _jumps = [];
    private string _glossText = string.Empty;
    private readonly LanguageSubscription _languageSubscription;
    private const int MaxVerificationRecords = 8;
    private readonly ObservableCollection<TimingChartRecord> _records;
    private TimingChartRecord _selectedRecord;
    private SimulationTimingTrace? _latestTrace;
    private bool _followBeforeRecord = true;
    private SignalChoice? _selectedSignal;
    private int[] _edges = [];
    private int _edge = -1;
    private int _previous = -1;

    // 줄 이름 · 풀이는 Rebuild 때 만든 문구라, 언어가 바뀌면 보관한 기록으로 다시 만든다.
    // 정적 이벤트에 직접 걸면 이 VM이 수거되지 않으므로 약한 참조로 걸고, Dispose나 수거 후 첫 알림에서 해제한다.
    public TimingChartViewModel(IStudioHost? host = null) : this(host, null) { }

    internal TimingChartViewModel(IStudioHost? host, Func<string?>? selectSavePath)
    {
        Host = host;
        _selectSavePath = selectSavePath;
        _languageSubscription = new LanguageSubscription(this);
        LatestRecord = new TimingChartRecord(string.Empty, null, null, null);
        _records = [LatestRecord];
        _selectedRecord = LatestRecord;
        PreviousEdgeCommand = new RelayCommand(_ => SelectEdge(_previous), _ => _previous >= 0);
        NextEdgeCommand = new RelayCommand(_ => SelectEdge(_edge + 1), _ => _edge + 1 < _edges.Length);
        PinCursorCommand = new RelayCommand(PinCursor);
        JumpToSampleCommand = new RelayCommand(JumpToSample, parameter => parameter is TimingChartJump { Sample: not null });
        SaveJsonCommand = new RelayCommand(_ => SaveJson());
    }

    /// <summary>셸 창구(장치 이름 · 알림 · 기록 ID). 시험처럼 셸 없이 만들면 null이고 줄 이름은 태그 그대로다.</summary>
    internal IStudioHost? Host { get; }

    /// <summary>도크 칸 화면. 처음 읽을 때 UI 스레드에서 만든다.</summary>
    public System.Windows.FrameworkElement View => DiagnosticsModule.TimingChartViewFor(this);

    public void Dispose()
    {
        _languageSubscription.Detach();
        DiagnosticsModule.ReleaseTimingChartView(this);
    }

    // 셸은 모듈 화면 모델의 문구를 다시 읽게 하지 않으므로 언어가 바뀌면 스스로 바인딩 · 기록 이름 · 줄을 다시 만든다.
    private void OnLanguageChanged()
    {
        RaiseAllPropertiesChanged();
        RefreshLocalization();
        Rebuild();
    }

    /// <summary>[기록 JSON 저장]. 기록이 없으면 대화상자 없이 알림만 띄운다. revision · wallOrigin은 앱에 값이 없어 0 · 빈 글이다.</summary>
    public RelayCommand SaveJsonCommand { get; }

    private void SaveJson()
    {
        if (!HasTrace || LastTrace is not { } trace)
        {
            Host?.Notify(OpenVisionLanguageService.T("Seq.Trace.NoRecordToast"));
            return;
        }

        if (_selectSavePath?.Invoke() is not { } path) return;
        var json = TimingTraceJsonExporter.Build(trace, Host?.LatestRunId ?? string.Empty, Host?.CurrentProject.Id ?? string.Empty, 0, string.Empty);
        if (!TimingTraceJsonExporter.TryWrite(path, json))
            Host?.Notify(OpenVisionLanguageService.T("Seq.Trace.SaveFailedToast", "기록 JSON을 저장하지 못했습니다.", "Could not save the record JSON."));
    }

    private sealed class LanguageSubscription
    {
        private readonly WeakReference<TimingChartViewModel> _target;

        public LanguageSubscription(TimingChartViewModel target)
        {
            _target = new WeakReference<TimingChartViewModel>(target);
            OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
        }

        public void Detach() => OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (_target.TryGetTarget(out var viewModel)) viewModel.OnLanguageChanged();
            else Detach();
        }
    }

    /// <summary>기록 선택 목록의 첫 항목. 엔진의 최근 실행(실행 중이면 실시간) 기록을 보여 준다.</summary>
    public TimingChartRecord LatestRecord { get; }

    public IReadOnlyList<TimingChartRecord> Records => _records;

    public void RefreshLocalization() { foreach (var record in _records) record.RaiseNameChanged(); }

    public TimingChartRecord SelectedRecord
    {
        get => _selectedRecord;
        set
        {
            if (value is null || !_records.Contains(value) || ReferenceEquals(_selectedRecord, value))
            {
                OnPropertyChanged(nameof(SelectedRecord));
                return;
            }

            var leavingLatest = ReferenceEquals(_selectedRecord, LatestRecord);
            _selectedRecord = value;
            OnPropertyChanged(nameof(SelectedRecord));
            if (ReferenceEquals(value, LatestRecord))
            {
                _followLatest = _followBeforeRecord;
                OnPropertyChanged(nameof(FollowLatest));
                ApplyCore(_latestTrace, recordChanged: true);
                return;
            }

            // 저장된 기록은 전체 길이를 보여야 하므로 따라가기를 끄고, 최근 실행으로 돌아가면 직전 선택을 되돌린다.
            if (leavingLatest) _followBeforeRecord = _followLatest;
            _followLatest = false;
            OnPropertyChanged(nameof(FollowLatest));
            ApplyCore(value.Trace, recordChanged: true);
            if (value.FocusTick is { } tick) FocusOnTick(tick);
        }
    }

    /// <summary>검증 시험 기록을 목록에 등록한다. 같은 키는 교체하고 최근 8건만 남긴다. 선택은 바꾸지 않는다.</summary>
    public void AddVerificationRecord(string key, string label, SimulationTimingTrace trace, long? focusTick)
    {
        if (_records.FirstOrDefault(record => record.Key == key && record.Trace is not null) is { } existing)
        {
            if (ReferenceEquals(_selectedRecord, existing)) SelectedRecord = LatestRecord;
            _records.Remove(existing);
        }
        _records.Add(new TimingChartRecord(key, label, trace, focusTick));
        while (_records.Count - 1 > MaxVerificationRecords)
        {
            if (ReferenceEquals(_records[1], _selectedRecord)) SelectedRecord = LatestRecord;
            _records.RemoveAt(1);
        }
    }

    /// <summary>키에 맞는 검증 기록을 선택한다. 없으면 false이며 화면은 그대로다.</summary>
    public bool SelectRecord(string key)
    {
        if (_records.FirstOrDefault(record => record.Key == key && record.Trace is not null) is not { } record) return false;
        if (ReferenceEquals(_selectedRecord, record))
        {
            if (record.FocusTick is { } tick) FocusOnTick(tick);
            return true;
        }
        SelectedRecord = record;
        return true;
    }

    public void ClearVerificationRecords()
    {
        if (_records.Count == 1) return;
        if (!ReferenceEquals(_selectedRecord, LatestRecord)) SelectedRecord = LatestRecord;
        while (_records.Count > 1) _records.RemoveAt(1);
    }

    // 실패 틱 이하의 마지막 표본을 찾는다. 그 뒤의 표본은 실패 시각의 값으로 보여 주지 않는다.
    private void FocusOnTick(long tick)
    {
        if (LastTrace?.Samples is not { Count: > 0 } samples) return;
        TimingTraceSample? target = null;
        foreach (var sample in samples)
        {
            if (sample.TickIndex > tick) break;
            target = sample;
        }
        SetScrubPosition(CursorLineX(target) / ChartWidth, target, tick);
    }

    public bool HasTrace { get => _hasTrace; private set => SetProperty(ref _hasTrace, value); }

    public sealed record SignalChoice(int Column, string Tag, string Name);
    public IReadOnlyList<SignalChoice> DigitalSignals { get; private set; } = [];
    public bool HasDigitalSignals => DigitalSignals.Count > 0;
    public RelayCommand PreviousEdgeCommand { get; }
    public RelayCommand NextEdgeCommand { get; }
    public SignalChoice? SelectedSignal
    {
        get => _selectedSignal;
        set
        {
            if (value is null || !DigitalSignals.Contains(value) || !SetProperty(ref _selectedSignal, value)) return;
            ReadEdges();
            if (_edges.Length > 0) SelectEdge(0);
        }
    }

    public string EdgeText { get; private set; } = string.Empty;

    private void UpdateSignals()
    {
        var choices = Rows.Select((row, i) => (row, i)).Where(pair => pair.row.IsDigital)
            .Select(pair =>
            {
                var name = Host?.SignalDisplayName(pair.row.Tag);
                if (string.IsNullOrWhiteSpace(name) || name == pair.row.Tag) name = pair.row.NameText;
                return new SignalChoice(pair.i, pair.row.Tag, $"{pair.i + 1:00} · {(!string.IsNullOrWhiteSpace(name) ? name : OpenVisionLanguageService.T("Debugger.Kind.Signal"))}");
            }).ToArray();
        if (!DigitalSignals.SequenceEqual(choices))
        {
            DigitalSignals = choices;
            _selectedSignal = choices.FirstOrDefault(choice => choice.Tag == _selectedSignal?.Tag) ?? choices.FirstOrDefault();
            OnPropertyChanged(nameof(DigitalSignals));
            OnPropertyChanged(nameof(HasDigitalSignals));
            OnPropertyChanged(nameof(SelectedSignal));
        }
        ReadEdges();
    }

    private void ReadEdges()
    {
        _edges = [];
        _edge = -1;
        if (LastTrace?.Samples is { Count: > 0 } samples && SelectedSignal is { } signal)
        {
            var edges = new List<int>();
            for (int i = 1; i < samples.Count; i++)
            {
                var previous = BitAt(samples[i - 1], signal.Column);
                var current = BitAt(samples[i], signal.Column);
                if (previous.HasValue && current.HasValue && previous != current) edges.Add(i);
            }
            _edges = edges.ToArray();
        }
        RefreshEdges();
    }

    private static bool? BitAt(TimingTraceSample sample, int index) =>
        index < sample.Values.Count ? sample.Values[index] switch { 0 => false, 1 => true, _ => null } : null;

    private void SelectEdge(int index)
    {
        if (LastTrace is not { } trace || index < 0 || index >= _edges.Length) return;
        var sample = trace.Samples[_edges[index]];
        if (XOf(sample) < _axisStart) FollowLatest = false;
        SetScrubPosition(CursorLineX(sample) / ChartWidth, sample);
    }

    private void RefreshEdges()
    {
        bool couldGoBack = _previous >= 0;
        bool couldGoForward = _edge + 1 < _edges.Length;
        var text = string.Empty;
        _edge = -1;
        _previous = -1;
        if (SelectedSignal is { } signal && LastTrace is { Samples.Count: > 0 } trace && ScrubSample is { } cursor)
        {
            var samples = trace.Samples;
            int lo = 0, hi = _edges.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (samples[_edges[mid]].TickIndex <= cursor.TickIndex) lo = mid + 1;
                else hi = mid;
            }
            _edge = lo - 1;
            _previous = _edge >= 0 && samples[_edges[_edge]].TickIndex == cursor.TickIndex ? _edge - 1 : _edge;
            var bit = BitAt(cursor, signal.Column);
            text = bit is null ? OpenVisionLanguageService.T("Shell.Unavailable") : bit.Value ? "ON" : "OFF";
            if (_edge >= 0 && bit.HasValue)
            {
                int first = _edges[_edge], end = first + 1;
                while (end < samples.Count && BitAt(samples[end], signal.Column) == bit) end++;
                var start = samples[first];
                if (BitAt(start, signal.Column) == bit && (end == samples.Count || samples[end].TickIndex > cursor.TickIndex))
                {
                    var width = end < samples.Count && BitAt(samples[end], signal.Column).HasValue
                        ? XOf(samples[end]) - XOf(start) : double.NaN;
                    string Time(double n) => ClockIsReal ? $"{n:0.###} ms" : $"{n:0.######} s";
                    var steps = start.StepIndexes.Count > 0 ? string.Join(" / ", start.StepIndexes.Select(n => n < 0 ? "—" : $"#{n + 1:00}")) : "—";
                    text += $" · {Time(XOf(start) - XOf(samples[0]))} · {steps} · " + string.Format(CultureInfo.CurrentCulture,
                        OpenVisionLanguageService.T("Seq.Trace.Interval"), double.IsFinite(width) && width >= 0 ? Time(width) : "—");
                }
            }
        }
        if (EdgeText != text) { EdgeText = text; OnPropertyChanged(nameof(EdgeText)); }
        if (couldGoBack != (_previous >= 0) || couldGoForward != (_edge + 1 < _edges.Length))
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    public RelayCommand PinCursorCommand { get; }

    public RelayCommand JumpToSampleCommand { get; }

    public IReadOnlyList<TimingChartJump> Jumps { get => _jumps; private set => SetProperty(ref _jumps, value); }

    public double ScrubFraction
    {
        get => _scrubFraction;
        set => SetScrubPosition(value, null);
    }

    internal TimingTraceSample? ScrubSample
    {
        get
        {
            if (LastTrace?.Samples is not { Count: > 0 } samples) return null;
            if (_focusedTick is not null) return _jumpSample;
            if (_jumpSample is { } jump) return jump;
            var x = _axisStart + (_axisEnd - _axisStart) * ScrubFraction;
            var lo = 0;
            var hi = samples.Count - 1;
            while (lo < hi)
            {
                var mid = lo + (hi - lo + 1) / 2;
                if (XOf(samples[mid]) <= x) lo = mid;
                else hi = mid - 1;
            }
            return samples[lo];
        }
    }

    public string ScrubReadout
    {
        get
        {
            if (ScrubSample is not { } sample)
                return _focusedTick is null ? string.Empty : OpenVisionLanguageService.T("Seq.Trace.FocusUnrecorded");
            var steps = sample.StepIndexes.Count == 0 ? "—" : string.Join(" / ",
                sample.StepIndexes.Select(step => step < 0 ? "—" : (step + 1).ToString("00", CultureInfo.CurrentCulture)));
            var readout = string.Format(OpenVisionLanguageService.T("Seq.Trace.ScrubReadout"),
                FormatTime(XOf(sample) - XOf(LastTrace!.Samples[0])), FormatTime(_axisEnd - XOf(LastTrace.Samples[0])),
                steps);
            return _focusedTick is { } tick && sample.TickIndex < tick
                ? string.Format(OpenVisionLanguageService.T("Seq.Trace.FocusPrevious"), readout)
                : readout;
        }
    }

    public string FirstCursorText => CursorText("Seq.Trace.PinT1", _firstCursor);
    public string SecondCursorText => CursorText("Seq.Trace.PinT2", _secondCursor);
    public string CursorDifferenceText => _firstCursor is { } first && _secondCursor is { } second
        ? "Δt = " + FormatTime(Math.Abs(XOf(second) - XOf(first)))
        : "Δt = —";

    public double ScrubLineX => _focusedTick is not null ? CursorLineX(_jumpSample) : ScrubFraction * ChartWidth;
    public double FirstCursorLineX => CursorLineX(_firstCursor);
    public double SecondCursorLineX => CursorLineX(_secondCursor);

    private void PinCursor(object? parameter)
    {
        if (ScrubSample is not { } sample) return;
        if (parameter is "1") _firstCursor = sample;
        else if (parameter is "2") _secondCursor = sample;
        RefreshCursors();
    }

    private void JumpToSample(object? parameter)
    {
        if (parameter is not TimingChartJump { Sample: { } sample } jump || !Jumps.Contains(jump)) return;
        if (XOf(sample) < _axisStart) FollowLatest = false;
        SetScrubPosition(CursorLineX(sample) / ChartWidth, sample);
    }

    private void SetScrubPosition(double fraction, TimingTraceSample? jump, long? focusedTick = null)
    {
        var sampleChanged = !ReferenceEquals(_jumpSample, jump) || _focusedTick != focusedTick;
        _jumpSample = jump;
        _focusedTick = focusedTick;
        if (SetProperty(ref _scrubFraction, Math.Clamp(fraction, 0, 1), nameof(ScrubFraction)) || sampleChanged)
            RefreshCursors();
    }

    private IReadOnlyList<TimingChartJump> BuildJumps(SimulationTimingTrace trace)
    {
        var samples = trace.Samples;
        var jumps = new List<TimingChartJump>(5);

        void Add(string key, TimingTraceSample? sample)
        {
            var time = sample is null ? "—" : FormatTime(XOf(sample) - XOf(samples[0]));
            jumps.Add(new TimingChartJump(string.Format(OpenVisionLanguageService.T(key), time), sample));
        }

        TimingTraceSample? FirstRisingEdge(params string[] suffixes)
        {
            var tags = Enumerable.Range(0, trace.Tags.Count)
                .Where(i => suffixes.Contains(SuffixOf(trace.Tags[i]), StringComparer.Ordinal)).ToArray();
            if (tags.Length == 0) return null;
            for (var sampleIndex = 1; sampleIndex < samples.Count; sampleIndex++)
            {
                foreach (var i in tags)
                {
                    if (BitAt(samples[sampleIndex - 1], i) != false || BitAt(samples[sampleIndex], i) != true) continue;
                    return samples[sampleIndex];
                }
            }
            return null;
        }

        Add("Seq.Trace.JumpSensor", FirstRisingEdge("det"));
        var captured = trace.Captures.FirstOrDefault();
        var captureSample = captured is null ? null : samples.FirstOrDefault(sample => sample.TickIndex == captured.TickIndex);
        if (captureSample is null) Add("Seq.Trace.JumpCaptureSignal", FirstRisingEdge("capture"));
        else Add("Seq.Trace.JumpCapture", captureSample);
        Add("Seq.Trace.JumpCylinder", FirstRisingEdge("ext", "extended"));
        Add("Seq.Trace.JumpAlarm", FirstRisingEdge("alarm"));
        Add("Seq.Trace.JumpEnd", samples[^1]);
        return jumps;
    }

    private double CursorLineX(TimingTraceSample? sample)
    {
        if (sample is null || XOf(sample) < _axisStart || XOf(sample) > _axisEnd) return -10;
        return _axisEnd > _axisStart ? (XOf(sample) - _axisStart) / (_axisEnd - _axisStart) * ChartWidth : 0;
    }

    private string CursorText(string key, TimingTraceSample? sample) =>
        string.Format(OpenVisionLanguageService.T(key),
            sample is null ? "—" : FormatTime(XOf(sample) - XOf(LastTrace!.Samples[0])));

    private string FormatTime(double value) => ClockIsReal
        ? value.ToString("0", CultureInfo.CurrentCulture) + " ms"
        : value.ToString("0.00", CultureInfo.CurrentCulture) + " s";

    private void RefreshCursors()
    {
        RefreshEdges();
        OnPropertyChanged(nameof(ScrubReadout));
        OnPropertyChanged(nameof(FirstCursorText));
        OnPropertyChanged(nameof(SecondCursorText));
        OnPropertyChanged(nameof(CursorDifferenceText));
        OnPropertyChanged(nameof(ScrubLineX));
        OnPropertyChanged(nameof(FirstCursorLineX));
        OnPropertyChanged(nameof(SecondCursorLineX));
    }

    public int SampleCount { get => _sampleCount; private set => SetProperty(ref _sampleCount, value); }

    public bool SampleLimitReached { get => _sampleLimitReached; private set => SetProperty(ref _sampleLimitReached, value); }

    public IReadOnlyList<TimingChartRowViewModel> Rows { get => _rows; private set => SetProperty(ref _rows, value); }

    // 시간축 눈금 문구 6개(축을 5등분한 지점). 추적이 없으면 빈 목록.
    public IReadOnlyList<TimingRulerLabel> RulerLabels { get => _rulerLabels; private set => SetProperty(ref _rulerLabels, value); }

    // 첫 순서의 스텝 번호가 바뀌는 구간마다 한 칸. 최대 40칸.
    public IReadOnlyList<TimingStepBand> StepBands { get => _stepBands; private set => SetProperty(ref _stepBands, value); }

    // 차트 위 작은 글자: 첫 줄은 줄 이름 규칙, 이어서 이 차트에 나온 신호 끝말만 한 줄씩 푼다. 추적이 없으면 빈 문자열.
    public string GlossText { get => _glossText; private set => SetProperty(ref _glossText, value); }

    public string CaptionText
    {
        get
        {
            var text = string.Format(OpenVisionLanguageService.T("Diagnostics.TimingChartSamplesFormat"), SampleCount);
            if (_unrecordedTagCount > 0)
                text += " · " + string.Format(OpenVisionLanguageService.T("Diagnostics.TimingChartUnrecordedTagsFormat"), _unrecordedTagCount);
            return SampleLimitReached ? text + " · " + OpenVisionLanguageService.T("Diagnostics.TimingChartLimitReached") : text;
        }
    }

    // 기록 JSON 저장용으로 Apply가 받은 원본을 보관한다. Apply(null)이면 null이다.
    internal SimulationTimingTrace? LastTrace { get; private set; }

    // 시간축 기준. false면 시뮬레이션 s, true면 실시간 ms(WallMs). 표시 계산 전용이며 저장 형식에 영향이 없다.
    public bool ClockIsReal
    {
        get => _clockIsReal;
        set
        {
            if (!SetProperty(ref _clockIsReal, value)) return;
            OnPropertyChanged(nameof(FollowText));
            Rebuild();
        }
    }

    // 켜면 마지막 표본에서 거슬러 최근 10 s(실시간이면 10,000 ms) 표본만 가로 폭 전체에 편다.
    public bool FollowLatest
    {
        get => _followLatest;
        set
        {
            if (SetProperty(ref _followLatest, value)) Rebuild();
        }
    }

    public string FollowText => OpenVisionLanguageService.T(ClockIsReal ? "Seq.Trace.FollowReal" : "Seq.Trace.Follow");

    // 엔진의 실행 기록은 항상 "최근 실행" 항목으로 들어온다. 새 실행이 시작되거나 끝나면 저장된 검증 기록 대신 그 실행을 보여 준다.
    public void Apply(SimulationTimingTrace? trace)
    {
        _latestTrace = trace;
        var recordChanged = !ReferenceEquals(_selectedRecord, LatestRecord);
        if (recordChanged)
        {
            _selectedRecord = LatestRecord;
            _followLatest = _followBeforeRecord;
            OnPropertyChanged(nameof(SelectedRecord));
            OnPropertyChanged(nameof(FollowLatest));
        }
        ApplyCore(trace, recordChanged);
    }

    private void ApplyCore(SimulationTimingTrace? trace, bool recordChanged)
    {
        var resetCursors = trace?.Samples is not { Count: > 0 } samples
            || LastTrace?.Samples is not { Count: > 0 } previous
            || !ReferenceEquals(samples[0], previous[0]);
        if (resetCursors)
        {
            _firstCursor = _secondCursor = _jumpSample = null;
            _focusedTick = null;
            _scrubFraction = 1;
        }
        else if (recordChanged && _focusedTick is not null)
        {
            _focusedTick = null;
            _jumpSample = null;
        }
        LastTrace = trace;
        Rebuild();
        if (resetCursors) OnPropertyChanged(nameof(ScrubFraction));
    }

    private void Rebuild()
    {
        var trace = LastTrace;
        if (trace is null || trace.Samples.Count == 0)
        {
            Rows = [];
            RulerLabels = [];
            StepBands = [];
            Jumps = [];
            GlossText = string.Empty;
            HasTrace = false;
            SampleCount = 0;
            SampleLimitReached = false;
            _unrecordedTagCount = 0;
        }
        else
        {
            var all = trace.Samples;
            var lastX = XOf(all[^1]);
            var firstIndex = 0;
            var axisFrom = XOf(all[0]);
            if (FollowLatest)
            {
                // shortcut: 창 직전 표본 1개만 더해 창 시작점(x=0)에서 이어 그린다. 그 앞의 값 변화는 버리며 눈금·시간 표기는 아직 없다.
                axisFrom = Math.Max(axisFrom, lastX - (ClockIsReal ? FollowWindowMs : FollowWindowSeconds));
                while (firstIndex < all.Count && XOf(all[firstIndex]) < axisFrom) firstIndex++;
                if (firstIndex > 0) firstIndex--;
            }

            var span = lastX - axisFrom;
            _axisStart = axisFrom;
            _axisEnd = lastX;
            if (_jumpSample is { } jump)
            {
                var cursorX = CursorLineX(jump);
                if (cursorX < 0 && _focusedTick is null) _jumpSample = null;
                else SetProperty(ref _scrubFraction, Math.Max(0, cursorX) / ChartWidth, nameof(ScrubFraction));
            }
            var selected = new List<TimingTraceSample>(all.Count - firstIndex);
            var xs = new List<double>(all.Count - firstIndex);
            for (var i = firstIndex; i < all.Count; i++)
            {
                selected.Add(all[i]);
                xs.Add(span <= 0 ? 0 : Math.Max(0, (XOf(all[i]) - axisFrom) / span) * ChartWidth);
            }

            var rows = new List<TimingChartRowViewModel>(trace.Tags.Count);
            for (var tagIndex = 0; tagIndex < trace.Tags.Count; tagIndex++)
                rows.Add(CreateRow(trace.Tags[tagIndex], tagIndex, selected, xs));
            Rows = rows;
            RulerLabels = BuildRuler(all[0], axisFrom, span);
            StepBands = BuildStepBands(selected, xs);
            Jumps = BuildJumps(trace);
            GlossText = BuildGloss(trace.Tags);
            SampleCount = trace.Samples.Count;
            SampleLimitReached = trace.SampleLimitReached;
            _unrecordedTagCount = trace.UnrecordedTagCount;
            HasTrace = true;
        }

        UpdateSignals();
        OnPropertyChanged(nameof(CaptionText));
        RefreshCursors();
    }

    private IReadOnlyList<TimingRulerLabel> BuildRuler(TimingTraceSample first, double axisFrom, double span)
    {
        var origin = XOf(first);
        var labels = new List<TimingRulerLabel>(6);
        for (var i = 0; i < 6; i++)
        {
            var value = axisFrom + span * i / 5 - origin;
            labels.Add(new TimingRulerLabel(ClockIsReal
                ? value.ToString("0", CultureInfo.InvariantCulture) + " ms"
                : value.ToString("0.00", CultureInfo.InvariantCulture) + " s"));
        }

        return labels;
    }

    private const int MaxStepBands = 40;

    private static IReadOnlyList<TimingStepBand> BuildStepBands(IReadOnlyList<TimingTraceSample> samples, IReadOnlyList<double> xs)
    {
        var starts = new List<(int Index, double Left)>();
        for (var i = 0; i < samples.Count && starts.Count <= MaxStepBands; i++)
        {
            var steps = samples[i].StepIndexes;
            if (steps is null || steps.Count == 0) continue;
            if (starts.Count == 0 || starts[^1].Index != steps[0]) starts.Add((steps[0], xs[i] / ChartWidth));
        }

        var count = Math.Min(starts.Count, MaxStepBands);
        var bands = new List<TimingStepBand>(count);
        for (var i = 0; i < count; i++)
        {
            var right = i + 1 < starts.Count ? starts[i + 1].Left : 1;
            bands.Add(new TimingStepBand((starts[i].Index + 1).ToString("00", CultureInfo.InvariantCulture), starts[i].Left, Math.Max(0, right - starts[i].Left)));
        }

        return bands;
    }

    // 끝말은 줄 이름(장치 ID.신호)의 마지막 '.' 뒤이다. 풀이가 없는 끝말(out, in, 사용자 I/O 점 이름)은 이름·풀이를 붙이지 않는다.
    private static readonly string[] GlossSuffixes = ["run", "det", "ext", "extended", "retracted", "pos", "moving", "capture", "visionBusy", "eject", "servo", "inpos", "alarm", "homed"];

    private static string SuffixOf(string tag) => tag[(tag.LastIndexOf('.') + 1)..];

    private static string NameOf(string tag)
    {
        var suffix = SuffixOf(tag);
        return Array.IndexOf(GlossSuffixes, suffix) < 0 ? string.Empty : OpenVisionLanguageService.T("Seq.Trace.Name." + suffix);
    }

    private static string BuildGloss(IReadOnlyList<string> tags)
    {
        var lines = new List<string> { OpenVisionLanguageService.T("Seq.Trace.Gloss.Head") };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            var suffix = SuffixOf(tag);
            if (Array.IndexOf(GlossSuffixes, suffix) >= 0 && seen.Add(suffix))
                lines.Add(OpenVisionLanguageService.T("Seq.Trace.Gloss." + suffix));
        }

        return string.Join("\n", lines);
    }

    private double XOf(TimingTraceSample sample) => ClockIsReal ? sample.WallMs : sample.SimulationTime.TotalSeconds;

    private static TimingChartRowViewModel CreateRow(string tag, int tagIndex, IReadOnlyList<TimingTraceSample> samples, IReadOnlyList<double> xs)
    {
        // Values가 Tags보다 짧은 표본과 NaN/무한대 값은 그 태그에서만 건너뛴다.
        var points = new List<(double X, double Value)>(samples.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            if (tagIndex >= sample.Values.Count) continue;
            var value = sample.Values[tagIndex];
            if (!double.IsFinite(value)) continue;
            points.Add((xs[i], value));
        }

        if (points.Count == 0) return new TimingChartRowViewModel(tag, false, string.Empty, string.Empty, NameOf(tag));
        if (points.All(point => point.Value == 0 || point.Value == 1)) return new TimingChartRowViewModel(tag, true, string.Empty, SignalTraceGeometry.DigitalPoints(points), NameOf(tag));

        var min = points.Min(point => point.Value);
        var max = points.Max(point => point.Value);
        var range = $"{min.ToString("0.##", CultureInfo.InvariantCulture)} ~ {max.ToString("0.##", CultureInfo.InvariantCulture)}";
        return new TimingChartRowViewModel(tag, false, range, SignalTraceGeometry.AnalogPoints(points, min, max), NameOf(tag));
    }


}

/// <summary>타이밍 차트 기록 선택 목록의 한 항목. Trace가 null이면 엔진의 최근 실행이다. FocusTick은 열 때 시간 커서를 둘 틱이다.</summary>
public sealed record TimingChartRecord(string Key, string? Label, SimulationTimingTrace? Trace, long? FocusTick) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Name => Label ?? OpenVisionLanguageService.T("Seq.Trace.Latest");
    /// <summary>언어를 바꾸면 최근 실행 항목의 이름("현재/최근 실행")을 목록 선택 칸이 다시 읽게 한다.</summary>
    internal void RaiseNameChanged() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));
}

public sealed record TimingChartJump(string Text, TimingTraceSample? Sample);

/// <summary>
/// 역할: 타이밍 차트 한 줄(태그 이름, 값 범위, 파형 좌표)을 담는다.
/// 흐름: TimingChartViewModel.Apply가 태그마다 한 건씩 만들어 Rows에 넣고, 화면 템플릿이 Polyline에 Points를 바인딩한다.
/// 상태: 값만 가진 불변 객체이며 변경 알림이 없다.
/// 연관 클래스: TimingChartViewModel이 생성하고 TimingChartView의 행 템플릿이 표시한다.
/// </summary>
public sealed class TimingChartRowViewModel(string tag, bool isDigital, string rangeText, string points, string nameText = "")
{
    public string Tag { get; } = tag;

    public bool IsDigital { get; } = isDigital;

    // 끝말별 짧은 한국어 이름. 풀이가 없는 신호는 빈 문자열이다.
    public string NameText { get; } = nameText;

    public string RangeText { get; } = rangeText;

    public string Points { get; } = points;
}

/// <summary>시간축 눈금 문구 한 칸이다. 값만 가진 불변 객체.</summary>
public sealed record TimingRulerLabel(string Text);

/// <summary>스텝 띠 한 칸이다. Left·Width는 차트 폭 대비 0..1 비율이고 WidthPx는 ChartWidth(1000)를 곱한 값이다.</summary>
public sealed record TimingStepBand(string Text, double Left, double Width)
{
    public double WidthPx => Width * 1000;
}
