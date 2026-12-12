using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.History;

public enum RunTimingEventKind { StepCompleted, CaptureAccepted, ResultApplied, SortDecision, ResponseAccepted }

public sealed record RunTimingProduct(string Id, string FeedUnitId, int FeedNumber, int RunProductNumber);

/// <summary>Time is in 100 ns ticks since run start. Order is the one-based dispatcher order within this run.</summary>
public sealed record RunTimingEvent(long Tick, long Time, long Order, RunTimingEventKind Kind, string SequenceId,
    string StepId, string? UnitId, string? ProductId, string? CameraId = null, string? AcquisitionId = null, string? RequestId = null);

public sealed record RunTimingEvidence(IReadOnlyList<RunTimingProduct> Products, IReadOnlyList<RunTimingEvent> Events,
    IReadOnlyList<SortDeadlineDefinition> Deadlines, bool Truncated);

public enum RunEvidenceVerdict { Unconfirmed, Passed, Failed, TargetMissing, RequiredEventMissing }

public sealed record RunTimingTarget(RunTimingEventKind Kind, string SequenceId, string StepId, string? CameraId);

public sealed record TimingDifference(RunEvidenceVerdict Verdict, RunTimingEvent? Baseline = null, RunTimingEvent? Candidate = null,
    long? Difference = null, int SimultaneousViolations = 0);

public sealed record SortDeadlineResult(RunEvidenceVerdict Verdict, RunTimingEvent? Decision = null, RunTimingEvent? Application = null);

public static class RunEvidenceEvaluation
{
    public static TimingDifference Compare(MachineRunRecord baseline, MachineRunRecord candidate, RunTimingTarget target, int toleranceMilliseconds)
    {
        if (toleranceMilliseconds < 0 || baseline.Id == candidate.Id || baseline.RecipeId != candidate.RecipeId
            || baseline.TimingEvidence is not { Truncated: false } baselineEvidence
            || candidate.TimingEvidence is not { Truncated: false } candidateEvidence)
            return new(RunEvidenceVerdict.Unconfirmed);

        var left = SelectEvents(baselineEvidence, target);
        var right = SelectEvents(candidateEvidence, target);
        if (left is null || right is null || left.Count == 0)
            return new(RunEvidenceVerdict.Unconfirmed);
        if (right.Count > 0 && left.Keys.Any(key => key.Product == 0) != right.Keys.Any(key => key.Product == 0))
            return new(RunEvidenceVerdict.Unconfirmed);

        var violations = new List<(RunTimingEvent Baseline, RunTimingEvent Candidate, long Difference)>();
        RunTimingEvent? missing = null;
        foreach (var (identity, reference) in left)
        {
            if (!right.TryGetValue(identity, out var observed))
            {
                missing ??= reference;
                continue;
            }
            long difference = observed.Time - reference.Time;
            long tolerance = TimeSpan.FromMilliseconds(toleranceMilliseconds).Ticks;
            if (difference < -tolerance || difference > tolerance)
                violations.Add((reference, observed, difference));
        }
        var first = violations.OrderBy(item => item.Candidate.Tick).ThenBy(item => item.Candidate.Order).FirstOrDefault();
        if (first.Candidate is not null && (missing is null || missing.Time >= first.Candidate.Time))
            return new(RunEvidenceVerdict.Failed, first.Baseline, first.Candidate, first.Difference,
                violations.Count(item => item.Candidate.Tick == first.Candidate.Tick));
        bool complete = baseline.Outcome == "Completed" && candidate.Outcome == "Completed";
        return missing is not null
            ? new(complete ? RunEvidenceVerdict.RequiredEventMissing : RunEvidenceVerdict.Unconfirmed, missing)
            : new(complete ? RunEvidenceVerdict.Passed : RunEvidenceVerdict.Unconfirmed);
    }

    public static IReadOnlyList<SortDeadlineResult> EvaluateDeadlines(MachineRunRecord record, string? cameraId = null)
    {
        if (record.TimingEvidence is not { Truncated: false } evidence)
            return [new(RunEvidenceVerdict.Unconfirmed)];
        var results = new List<SortDeadlineResult>();
        foreach (var rule in evidence.Deadlines.Where(rule => cameraId is null || rule.CameraId == cameraId))
        {
            var decisions = evidence.Events.Where(item => item.Kind == RunTimingEventKind.SortDecision
                && item.SequenceId == rule.SequenceId && item.StepId == rule.StepId).ToArray();
            if (decisions.Length == 0)
            {
                results.Add(new(RunEvidenceVerdict.Unconfirmed));
                continue;
            }
            foreach (var decision in decisions)
            {
                var capture = decision.ProductId is null ? null : evidence.Events.LastOrDefault(item =>
                    item.Kind == RunTimingEventKind.CaptureAccepted && item.CameraId == rule.CameraId
                    && item.ProductId == decision.ProductId && item.Order < decision.Order);
                var applications = capture is null ? [] : evidence.Events.Where(item =>
                    item.Kind == RunTimingEventKind.ResultApplied && item.CameraId == rule.CameraId
                    && item.AcquisitionId == capture.AcquisitionId && item.ProductId == decision.ProductId
                    && item.Order > capture.Order).Take(2).ToArray();
                var application = applications is [var only] ? only : null;
                if (application?.RequestId is { } request && evidence.Events.Count(item =>
                        item.Kind == RunTimingEventKind.ResponseAccepted && item.Order > capture!.Order && item.Order < application.Order
                        && item.CameraId == application.CameraId && item.AcquisitionId == application.AcquisitionId
                        && item.ProductId == application.ProductId && item.RequestId == request) != 1)
                    application = null;
                results.Add(new(application is null ? RunEvidenceVerdict.Unconfirmed
                    : application.Order < decision.Order ? RunEvidenceVerdict.Passed : RunEvidenceVerdict.Failed, decision, application));
            }
        }
        return results.Count == 0 ? [new(RunEvidenceVerdict.Unconfirmed)] : results;
    }

    private static Dictionary<(string Lane, int Product, int Visit), RunTimingEvent>? SelectEvents(
        RunTimingEvidence evidence, RunTimingTarget target)
    {
        var subjects = new Dictionary<string, RunTimingProduct>(StringComparer.Ordinal);
        var known = new HashSet<(string, int)>();
        foreach (var item in evidence.Products)
            if (!subjects.TryAdd(item.Id, item) || !known.Add((item.FeedUnitId, item.FeedNumber))) return null;
        var selected = new Dictionary<(string, int, int), RunTimingEvent>();
        var visits = new Dictionary<(string, int), int>();
        var events = evidence.Events.Where(item => item.Kind == target.Kind && item.SequenceId == target.SequenceId
            && item.StepId == target.StepId && item.CameraId == target.CameraId).ToArray();
        if (events.Any(item => item.Time < 0)) return null;
        if (events is [{ ProductId: null } equipmentStep])
        {
            selected.Add((equipmentStep.UnitId ?? string.Empty, 0, 1), equipmentStep);
            return selected;
        }
        foreach (var item in events)
        {
            if (item.ProductId is null || !subjects.TryGetValue(item.ProductId, out var subject)) return null;
            var key = (subject.FeedUnitId, subject.FeedNumber);
            int visit = visits.GetValueOrDefault(key) + 1;
            visits[key] = visit;
            selected.Add((key.FeedUnitId, key.FeedNumber, visit), item);
        }
        return selected;
    }
}
