using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.Analysis;

/// <summary>
/// 역할: 시뮬레이션 스냅숏을 받는 대로 태그 값 · 스텝 위치 표본과 촬영 시점만 남긴다(스냅숏 목록은 쌓지 않는다).
/// 흐름: Reset(벽시계 기준 0) → 첫 Observe에서 태그 · 시퀀스 목록 확정 → Observe마다 값 · 스텝 변화, 시뮬레이션 0.02 s 경과, 또는 실제 100 ms 경과 시 표본 추가(WallMs 기록) → ToTrace로 복사본 반환.
/// 상태: 시뮬레이션 워커 스레드 하나가 소유, 잠금 없음. 표본 · 촬영 목록과 본 촬영 id, 벽시계 기준을 Reset까지 보관한다. 벽시계는 일시정지 중에도 흐르며 표시·내보내기 전용이다.
/// 연관 클래스: SimulationSnapshot(입력), SimulationTimingTrace(결과), SimulationSignalTimelineAnalyzer(사후 분석, 별개).
/// </summary>
public sealed class SimulationTimingTraceRecorder(int maxTags = 128, int maxSamples = 12000, Func<TimeSpan>? wallClock = null) : History.ISimulationTimingTraceRecorder
{
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(0.02);
    public static readonly TimeSpan RealInterval = TimeSpan.FromMilliseconds(100);

    // 기본 시계는 Stopwatch 경과이다. 시험은 가짜 시계를 주입해 결정론을 유지한다.
    private readonly Func<TimeSpan> _wallClock = wallClock ?? StopwatchClock();
    private TimeSpan _wallOrigin = wallClock?.Invoke() ?? TimeSpan.Zero;

    private readonly List<TimingTraceSample> _samples = [];
    private readonly List<TimingTraceCapture> _captures = [];
    private readonly List<TimingTraceForce> _forces = [];
    private readonly HashSet<string> _seenAcquisitionIds = new(StringComparer.Ordinal);
    private string[] _tags = [];
    private string[] _sequenceIds = [];
    private bool _initialized;
    private int _unrecordedTagCount;
    private bool _sampleLimitReached;

    // 엔진 스레드가 쓰고 UI 스레드가 실행 중 ToTrace로 읽으므로(실시간 따라가기) 네 진입점은 같은 잠금을 쓴다.
    private readonly object _gate = new();

    public void Reset() { lock (_gate) ResetCore(); }

    private void ResetCore()
    {
        _samples.Clear();
        _captures.Clear();
        _forces.Clear();
        _seenAcquisitionIds.Clear();
        _tags = [];
        _sequenceIds = [];
        _initialized = false;
        _unrecordedTagCount = 0;
        _sampleLimitReached = false;
        _wallOrigin = _wallClock();
    }

    public void Observe(SimulationSnapshot snapshot) { lock (_gate) ObserveCore(snapshot); }

    private void ObserveCore(SimulationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var last = _samples.Count > 0 ? _samples[^1] : null;
        if (last is not null && snapshot.TickIndex <= last.TickIndex) return;

        var current = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var signal in snapshot.Signals) current[signal.Id] = signal.Value ? 1 : 0;
        foreach (var axis in snapshot.Axes) current[$"{axis.Id}.pos"] = axis.Position;
        if (!_initialized) Initialize(snapshot);

        var values = new double[_tags.Length];
        for (var i = 0; i < values.Length; i++) values[i] = current.TryGetValue(_tags[i], out var value) ? value : last?.Values[i] ?? double.NaN;
        var steps = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sequence in snapshot.Sequences) steps[sequence.SequenceId] = sequence.CurrentStepIndex;
        var stepIndexes = new int[_sequenceIds.Length];
        for (var i = 0; i < stepIndexes.Length; i++) stepIndexes[i] = steps.TryGetValue(_sequenceIds[i], out var step) ? step : -1;

        // double.Equals treats NaN as equal to NaN, so a never-seen tag does not force a sample every tick.
        var wallMs = (_wallClock() - _wallOrigin).TotalMilliseconds;
        var changed = last is null || snapshot.SimulationTime - last.SimulationTime >= SampleInterval
            || wallMs - last.WallMs >= RealInterval.TotalMilliseconds
            || !values.SequenceEqual(last.Values) || !stepIndexes.SequenceEqual(last.StepIndexes);
        if (changed)
        {
            if (_samples.Count >= maxSamples) _sampleLimitReached = true;
            else _samples.Add(new TimingTraceSample(snapshot.TickIndex, snapshot.SimulationTime, values, stepIndexes, wallMs));
        }

        // shortcut: any axis counts as moving, switch to the camera's mount axis once snapshots expose it.
        var axisMoving = snapshot.Axes.Any(axis => axis.State == AxisState.Moving);
        foreach (var camera in snapshot.Cameras)
        {
            if (camera.CurrentAcquisitionId is not { } acquisitionId || _seenAcquisitionIds.Contains(acquisitionId)) continue;
            if (_captures.Count >= maxSamples) _sampleLimitReached = true;
            else
            {
                _seenAcquisitionIds.Add(acquisitionId);
                _captures.Add(new TimingTraceCapture(snapshot.TickIndex, snapshot.SimulationTime, camera.Id, acquisitionId, axisMoving));
            }
        }
    }

    public void RecordForce(long tickIndex, TimeSpan simulationTime, string channelId, bool value) { lock (_gate) RecordForceCore(tickIndex, simulationTime, channelId, value); }

    private void RecordForceCore(long tickIndex, TimeSpan simulationTime, string channelId, bool value)
    {
        if (_forces.Count >= maxSamples) _sampleLimitReached = true;
        else _forces.Add(new TimingTraceForce(tickIndex, simulationTime, channelId, value));
    }

    public SimulationTimingTrace ToTrace() { lock (_gate) return ToTraceCore(); }

    private SimulationTimingTrace ToTraceCore() => new(_tags.ToArray(), _sequenceIds.ToArray(), _samples.ToArray(), _captures.ToArray(), _unrecordedTagCount, _sampleLimitReached, _forces.ToArray());

    private static Func<TimeSpan> StopwatchClock()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        return () => stopwatch.Elapsed;
    }

    private void Initialize(SimulationSnapshot snapshot)
    {
        var all = snapshot.Signals.Select(signal => signal.Id).OrderBy(id => id, StringComparer.Ordinal)
            .Concat(snapshot.Axes.Select(axis => axis.Id).OrderBy(id => id, StringComparer.Ordinal).Select(id => $"{id}.pos")).ToArray();
        _tags = all.Take(maxTags).ToArray();
        _unrecordedTagCount = all.Length - _tags.Length;
        _sequenceIds = snapshot.Sequences.Select(sequence => sequence.SequenceId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        _initialized = true;
    }
}
