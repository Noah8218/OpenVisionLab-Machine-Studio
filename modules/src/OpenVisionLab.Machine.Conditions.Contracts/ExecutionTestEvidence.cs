using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.History;

public sealed record ExecutionTestEvidenceResult(RunEvidenceVerdict Verdict, RunConditionStepRecord? Step = null)
{
    public RunEvidenceVerdict StepVerdict { get; init; } = Verdict;
    public int? HeldCount { get; init; }
    public bool? ProductHeld { get; init; }
    public int? ExitedCount { get; init; }
}

public static class ExecutionTestEvidence
{
    public static ExecutionTestEvidenceResult Evaluate(MachineRunRecord record)
    {
        var authored = record.GetExecutionConditions();
        var step = EvaluateTestStep(record, authored);
        if (authored?.TestExpectation?.Material is not { } expected)
            return step;

        var ledger = record.FinalProductLedger is { IsObserved: true } final ? final : null;
        var location = ledger?.Locations.Where(location => location.Id == expected.HeldLocationId
            && location.IsUnit == expected.IsUnitLocation).Take(2).ToArray();
        var held = location is [var observed] && ledger?.RunProductIds.Count > 0 ? observed.ProductIds : null;
        int? heldCount = held?.Count;
        int? exitedCount = ledger?.ExitedProductIds.Count;
        bool? productHeld = null;
        if (expected.HeldProductNumber is { } number && held is not null && record.TimingEvidence is { Truncated: false } timing)
        {
            var matches = timing.Products.Where(product => product.RunProductNumber == number).Take(2).ToArray();
            if (matches is [var product] && ledger!.RunProductIds.Contains(product.Id)) productHeld = held.Contains(product.Id);
            else if (matches.Length == 0 && held.All(id => timing.Products.Count(product => product.Id == id) == 1))
                productHeld = false;
        }

        bool failed = step.Verdict == RunEvidenceVerdict.Failed
            || expected.HeldCount is { } count && heldCount is { } actualHeld && count != actualHeld
            || expected.ExitedCount is { } exits && exitedCount is { } actualExited && exits != actualExited
            || expected.HeldProductNumber is not null && productHeld == false;
        bool observedAll = step.Verdict == RunEvidenceVerdict.Passed
            && (expected.HeldCount is null || heldCount is not null)
            && (expected.ExitedCount is null || exitedCount is not null)
            && (expected.HeldProductNumber is null || productHeld is not null);
        return step with
        {
            Verdict = failed ? RunEvidenceVerdict.Failed : observedAll ? RunEvidenceVerdict.Passed : RunEvidenceVerdict.Unconfirmed,
            HeldCount = heldCount,
            ProductHeld = productHeld,
            ExitedCount = exitedCount
        };
    }

    private static ExecutionTestEvidenceResult EvaluateTestStep(MachineRunRecord record, SimulationExecutionConditions? authoredConditions)
    {
        if (authoredConditions?.TestExpectation is not { } expected || expected.ProductNumber < 1
            || expected.Visit < 1 || expected.WaitMilliseconds < 0 || !Enum.IsDefined(expected.End))
            return new(RunEvidenceVerdict.Unconfirmed);
        if (record.ConditionSteps is not { } steps || record.TimingEvidence is not { Truncated: false } timing
            || record.GetExecutionConditionEvents() is not { } conditions)
            return new(RunEvidenceVerdict.Unconfirmed);

        var targetSteps = steps.Where(item => item.SequenceId == expected.SequenceId && item.StepId == expected.StepId).ToArray();
        string? product = null;
        if (expected.ProductNumber is { } number)
        {
            var products = timing.Products.Where(item => item.RunProductNumber == number).Take(2).ToArray();
            if (products.Length > 1) return new(RunEvidenceVerdict.Unconfirmed);
            product = products.FirstOrDefault()?.Id;
        }
        else
        {
            if (targetSteps.Any(item => item.ProductId is not null)
                || timing.Events.Any(item => item.SequenceId == expected.SequenceId && item.StepId == expected.StepId && item.ProductId is not null))
                return new(RunEvidenceVerdict.Unconfirmed);
            var ordered = targetSteps.OrderBy(item => item.StartTime).ToArray();
            if (ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.EndTime is null || pair.First.EndTime > pair.Second.StartTime))
                return new(RunEvidenceVerdict.Unconfirmed);
        }

        var visits = expected.ProductNumber is not null && product is null ? []
            : targetSteps.Where(item => item.ProductId == product).Take(expected.Visit).ToArray();
        var step = visits.Length == expected.Visit ? visits[^1] : null;
        if (record.Outcome == "Faulted" && (expected.End != ExecutionTestExpectedEnd.TimeoutStop
                || record.FaultSequenceId != expected.SequenceId || record.FaultStepId != expected.StepId))
            return new(RunEvidenceVerdict.Failed, step);
        if (step is null)
            return new(record.Outcome is "Completed" or "Faulted" ? RunEvidenceVerdict.Failed : RunEvidenceVerdict.Unconfirmed);
        var previousEnd = visits.Length > 1 ? visits[^2].EndTime : null;
        if (step.EndTime is not { } end || end < step.StartTime)
            return new(record.Outcome is "Completed" or "Faulted" ? RunEvidenceVerdict.Failed : RunEvidenceVerdict.Unconfirmed, step);
        var applied = conditions.Where(item => item.Applied && item.InstanceId == product && item.SimulationTime <= end
            && item.Phase is not ("Released" or "FaultReleased" or "AnalogRestored")
            && (previousEnd is null || item.SimulationTime > previousEnd)
            && (product is not null || item.SequenceId == expected.SequenceId
                && (item.StepId == expected.StepId || step.TargetIds.Contains(item.TargetId)))
            && authoredConditions.Conditions.Any(authored => authored.Id == item.ConditionId
                && authored.Kind == item.Kind && authored.TargetId == item.TargetId)).ToArray();
        if (product is null && applied.Select(item => (item.StepId, item.TargetId)).Distinct().Count() != 1)
            return new(RunEvidenceVerdict.Unconfirmed, step);
        if (applied.Length == 0)
            return new(record.Outcome is "Completed" or "Faulted" ? RunEvidenceVerdict.Failed : RunEvidenceVerdict.Unconfirmed, step);

        bool matched = expected.End switch
        {
            ExecutionTestExpectedEnd.TimeoutStop => record.Outcome == "Faulted" && step.End == RunConditionStepEnd.TimedOut
                && step.StopTime == end && end - step.StartTime == TimeSpan.FromMilliseconds(expected.WaitMilliseconds),
            ExecutionTestExpectedEnd.StepCompleted => step.End == RunConditionStepEnd.Completed
                && end - step.StartTime <= TimeSpan.FromMilliseconds(expected.WaitMilliseconds),
            _ => false
        };
        return new(matched ? RunEvidenceVerdict.Passed : RunEvidenceVerdict.Failed, step);
    }
}
