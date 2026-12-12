using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;

namespace OpenVisionLab.Machine.Simulation.History;

internal sealed class RunTimingRecorder(TimeSpan started, IReadOnlyList<SortDeadlineDefinition> deadlines) : IRunTimingRecorder
{
    // ponytail: cap evidence in long continuous runs and withhold a verdict if the stream is incomplete.
    private const int MaximumEvents = 20_000;
    private readonly Dictionary<string, RunTimingProduct> _products = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _laneCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Camera, string Acquisition), RunTimingEvent> _captures = [];
    private readonly HashSet<(string Camera, string Acquisition)> _applied = [];
    private readonly List<RunTimingEvent> _events = [];
    private bool _truncated;

    public void Step(CompiledSequenceStep step, string sequenceId, string? unitId, string? productBefore, string? productAfter,
        SequenceExecutionResult result, long tick, TimeSpan time)
    {
        if (_truncated || !result.Transitioned) return;
        if (result.Error is null && step is UnitOperationStep { Action: SequenceStepAction.FeedUnitWorkpiece } feed
            && productAfter is not null && !_products.ContainsKey(productAfter))
        {
            int number = _laneCounts.GetValueOrDefault(feed.UnitId) + 1;
            _laneCounts[feed.UnitId] = number;
            _products.Add(productAfter, new(productAfter, feed.UnitId, number, _products.Count + 1));
        }

        var product = productBefore ?? productAfter;
        if (result.Error is null)
            Add(tick, time, RunTimingEventKind.StepCompleted, sequenceId, step.Id, unitId, product);
        // A branch that follows its configured missing-result route has made a sorting decision as well.
        if ((result.Error is null || result.Error.Code == SequenceExecutionErrorCode.BranchInspectionMissing)
            && deadlines.Any(rule => rule.SequenceId == sequenceId && rule.StepId == step.Id))
            Add(tick, time, RunTimingEventKind.SortDecision, sequenceId, step.Id, unitId, product);
    }

    public void Capture(string camera, string acquisition, string? unit, string sequence, string step, string? product, long tick, TimeSpan time)
    {
        if (Add(tick, time, RunTimingEventKind.CaptureAccepted, sequence, step, unit, product, camera, acquisition) is { } observed)
            _captures.TryAdd((camera, acquisition), observed);
    }

    public void Apply(string camera, string acquisition, string? product, string? request, long tick, TimeSpan time)
    {
        var key = (camera, acquisition);
        if (_captures.TryGetValue(key, out var capture) && product is not null && product == capture.ProductId && _applied.Add(key))
            Add(tick, time, RunTimingEventKind.ResultApplied, capture.SequenceId, capture.StepId, capture.UnitId, product, camera, acquisition, request);
    }

    public void AcceptResponse(string camera, string acquisition, string? product, string request, long tick, TimeSpan time)
    {
        if (_captures.TryGetValue((camera, acquisition), out var capture) && product is not null && product == capture.ProductId)
            Add(tick, time, RunTimingEventKind.ResponseAccepted, capture.SequenceId, capture.StepId, capture.UnitId, product, camera, acquisition, request);
    }

    internal RunTimingEvidence Finish() => new(_products.Values.ToArray(), _events.ToArray(), deadlines, _truncated);

    private RunTimingEvent? Add(long tick, TimeSpan time, RunTimingEventKind kind, string sequence, string step, string? unit,
        string? product, string? camera = null, string? acquisition = null, string? request = null)
    {
        if (_events.Count >= MaximumEvents)
        {
            _truncated = true;
            return null;
        }
        var item = new RunTimingEvent(tick, (time - started).Ticks, _events.Count + 1, kind, sequence, step, unit, product, camera, acquisition, request);
        _events.Add(item);
        return item;
    }
}
