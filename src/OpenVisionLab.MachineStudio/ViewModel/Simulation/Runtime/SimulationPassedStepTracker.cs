using OpenVisionLab.Machine.Simulation.Events;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 이번 사이클에서 실제로 지나간 시퀀스 스텝을 모아 진행 카드의 ✓ · "m개 지나감"에 쓴다.
/// 흐름: 엔진이 낸 SequenceStepTransition 이벤트를 Apply로 받아 이전 스텝(prev)만 지나간 것으로 넣고, 시퀀스의 첫 스텝이 다시 현재(cur)로 나오면 비운다.
/// 마지막 스텝은 전환 이벤트가 없으므로 SequenceCompleted(정상 완료)를 받을 때 마지막 전환의 현재 스텝(cur)을 지나간 것으로 넣는다. AutomaticRunStarted(자동 실행 시작)를 받으면 Reset한다.
/// 상태: 지나간 스텝 순서 목록, 마지막 전환의 cur 스텝, 마지막으로 본 틱을 lock으로 보호한다(엔진 스레드가 Apply, UI 스레드가 조회). 틱이 줄어들면 새 실행으로 보고 Reset한다.
/// 연관 클래스: MainViewModel(OnCanonicalEvent에서 Apply, 진행 카드 투영에서 조회), SimulationEvent.
/// </summary>
internal sealed class SimulationPassedStepTracker
{
    private const string TransitionCode = "SequenceStepTransition";
    private const string SequenceCompletedCode = "SequenceCompleted";
    private const string AutomaticRunStartedCode = "AutomaticRunStarted";
    private readonly object _gate = new();
    private readonly List<(string SequenceId, string StepId)> _order = [];
    private (string SequenceId, string StepId)[]? _previousCycle;
    private (string SequenceId, string StepId)? _current;
    private long _lastTick = long.MinValue;

    public bool HasAny { get { lock (_gate) return _order.Count > 0; } }

    public (string SequenceId, string StepId)? LastPassed
    {
        get { lock (_gate) return _order.Count > 0 ? _order[^1] : null; }
    }

    public void Reset()
    {
        lock (_gate) { _order.Clear(); _previousCycle = null; _current = null; _lastTick = long.MinValue; }
    }

    public IReadOnlyList<(string SequenceId, string StepId)> Snapshot()
    {
        lock (_gate) return _order.ToArray();
    }

    public bool IsPassed(string sequenceId, string stepId)
    {
        lock (_gate) return _order.Contains((sequenceId, stepId));
    }

    public int CountPassed(IEnumerable<(string SequenceId, string StepId)> steps)
    {
        lock (_gate) return steps.Count(step => _order.Contains(step));
    }

    public void Apply(SimulationEvent e)
    {
        if (e.Code is AutomaticRunStartedCode or "AutomaticRunCycleRestarted")
        {
            lock (_gate) { _order.Clear(); _previousCycle = null; _current = null; _lastTick = e.TickIndex; }
            return;
        }
        if (e.Code == SequenceCompletedCode)
        {
            lock (_gate)
            {
                if (e.TickIndex < _lastTick) _order.Clear();
                if (_current is { } last && !_order.Contains(last)) _order.Add(last);
                _previousCycle = null;
                _lastTick = e.TickIndex;
            }
            return;
        }
        if (e.Code != TransitionCode) return;
        if (!TryParse(e.Message, out var prev, out var cur)) return;
        lock (_gate)
        {
            if (e.TickIndex < _lastTick)
            {
                _order.Clear();
                _previousCycle = null;
            }
            // Exhausted material supply can complete at the entry without starting another product.
            // The engine reports an entry-to-entry transition immediately before SequenceCompleted.
            if (prev == cur && _current == cur && _previousCycle is { } previous)
            {
                _order.AddRange(previous);
                _previousCycle = null;
                _lastTick = e.TickIndex;
                return;
            }
            _current = cur;
            // 현재 스텝이 그 시퀀스에서 가장 먼저 지나간 스텝이면 한 바퀴를 돈 것이므로 새 사이클로 본다.
            int first = _order.FindIndex(p => p.SequenceId == cur.SequenceId);
            bool restarted = first >= 0 && _order[first] == cur;
            _previousCycle = restarted ? [.. _order, prev] : null;
            if (restarted) _order.Clear();
            // 새 사이클의 첫 전환에서 prev는 이전 사이클의 마지막 스텝이므로 새 사이클에는 넣지 않는다.
            else if (!_order.Contains(prev)) _order.Add(prev);
            _lastTick = e.TickIndex;
        }
    }

    // shortcut: 시퀀스·스텝 id에 ':' 또는 " -> "가 없다고 가정한다, 그런 id를 허용하면 엔진 메시지 대신 구조화된 이벤트 필드로 바꾼다.
    // 형식: "{seq}: {prev} -> {cur}." 또는 시퀀스가 바뀔 때 "{prevSeq}:{prev} -> {curSeq}:{cur}.".
    private static bool TryParse(string? message, out (string SequenceId, string StepId) prev, out (string SequenceId, string StepId) cur)
    {
        prev = cur = default;
        if (string.IsNullOrEmpty(message)) return false;
        int arrow = message.IndexOf(" -> ", StringComparison.Ordinal);
        if (arrow < 0) return false;
        string left = message[..arrow].Trim();
        string right = message[(arrow + 4)..].Trim().TrimEnd('.').Trim();
        int leftColon = left.IndexOf(':');
        if (leftColon <= 0) return false;
        string prevSeq = left[..leftColon].Trim(), prevStep = left[(leftColon + 1)..].Trim();
        int rightColon = right.IndexOf(':');
        string curSeq = rightColon > 0 ? right[..rightColon].Trim() : prevSeq;
        string curStep = rightColon > 0 ? right[(rightColon + 1)..].Trim() : right;
        if (prevSeq.Length == 0 || prevStep.Length == 0 || curSeq.Length == 0 || curStep.Length == 0) return false;
        prev = (prevSeq, prevStep);
        cur = (curSeq, curStep);
        return true;
    }
}
