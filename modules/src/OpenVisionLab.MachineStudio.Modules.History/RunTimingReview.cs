using System.Globalization;
using System.Text.Json.Nodes;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record RunTimingTargetChoice(RunTimingTarget Target, string Name);

public sealed class RunTimingReview : ViewModelBase
{
    private RunHistoryEntry? _baseline, _candidate;
    private RunTimingTargetChoice? _target;
    private string _tolerance = "100", _rerunNotice = string.Empty;

    public IReadOnlyList<RunTimingTargetChoice> Targets { get; private set; } = [];
    public IReadOnlyList<string> DeadlineRows { get; private set; } = [];
    public string RerunNotice { get => _rerunNotice; internal set => SetProperty(ref _rerunNotice, value); }
    public string Tolerance
    {
        get => _tolerance;
        set { if (SetProperty(ref _tolerance, value)) OnPropertyChanged(nameof(Comparison)); }
    }

    public RunTimingTargetChoice? Target
    {
        get => _target;
        set { if (SetProperty(ref _target, value)) OnPropertyChanged(nameof(Comparison)); }
    }

    public string TestResult
    {
        get
        {
            if (_candidate is not { Record: var record } run || record.GetExecutionConditions()?.TestExpectation is not { } expected)
                return string.Empty;
            var result = ExecutionTestEvidence.Evaluate(record);
            var step = ScreenNames.Step(run.AppliedRecipe, expected.SequenceId, expected.StepId);
            var line = expected.ProductNumber is { } product
                ? Format("TestResult", expected.Name, T(result.Verdict.ToString()), step, product, expected.Visit, expected.WaitMilliseconds)
                : Format("TestResultWithoutProduct", expected.Name, T(result.Verdict.ToString()), step, expected.Visit, expected.WaitMilliseconds);
            if (result.Step is { EndTime: { } end } observed)
                line += " · " + Format("MeasuredWait", (end - observed.StartTime).TotalMilliseconds);
            if (expected.Material is not { } material)
                return record.FinalProductLedger is null ? line + "\n" + T("LegacyMaterialUnobserved") : line;

            line += "\n" + Format("StepCriterion", T(result.StepVerdict.ToString()));
            string? location = material.HeldLocationId is { } id
                ? material.IsUnitLocation ? Format("UnitHoldLocation", ScreenNames.UnitOrSequence(run.AppliedRecipe, id, null))
                    : ScreenNames.TryTarget(run.AppliedRecipe, id) ?? T("HoldUnknownLocation")
                : null;
            if (material.HeldCount is { } count)
                line += "\n" + Format("HoldCountEvidence", location ?? T("HoldUnknownLocation"), count, Observed(result.HeldCount),
                    Check(result.HeldCount is { } held ? held == count : null));
            if (material.HeldProductNumber is { } heldProduct)
                line += "\n" + Format("HoldProductEvidence", location ?? T("HoldUnknownLocation"), heldProduct,
                    T(result.ProductHeld is true ? "ProductHeld" : result.ProductHeld is false ? "ProductElsewhere" : "NotObserved"),
                    Check(result.ProductHeld));
            if (material.ExitedCount is { } exited)
                line += "\n" + Format("ExitCountEvidence", exited, Observed(result.ExitedCount),
                    Check(result.ExitedCount is { } exits ? exits == exited : null));
            return line;
        }
    }

    public string Comparison
    {
        get
        {
            if (_candidate is null || _baseline is null || Target is not { } choice) return T("SelectComparison");
            if (!int.TryParse(Tolerance, NumberStyles.None, CultureInfo.CurrentCulture, out int tolerance))
                return T("InvalidTolerance");
            var result = RunEvidenceEvaluation.Compare(_baseline.Record, _candidate.Record, choice.Target, tolerance);
            var status = T(result.Verdict.ToString());
            if (result.Baseline is not { } baseline) return status;
            var left = Format("BaselineTime", Describe(_baseline, baseline));
            if (result.Candidate is not { } candidate) return status + " · " + left;
            var right = Format("CandidateTime", Describe(_candidate, candidate));
            var difference = Format("Difference", TimeSpan.FromTicks(result.Difference!.Value).TotalMilliseconds);
            return $"{status} · {difference}\n{left}\n{right}"
                + (result.SimultaneousViolations > 1 ? "\n" + Format("SameTick", result.SimultaneousViolations) : string.Empty);
        }
    }

    internal void SelectRuns(RunHistoryEntry? candidate, RunHistoryEntry? baseline)
    {
        if (!ReferenceEquals(candidate, _candidate)) RerunNotice = string.Empty;
        _candidate = candidate;
        _baseline = baseline;
        var prior = Target?.Target;
        Targets = (baseline?.Record.TimingEvidence?.Events ?? []).Select(item => new RunTimingTarget(item.Kind,
                item.SequenceId, item.StepId, item.CameraId)).Distinct()
            .Select(target => new RunTimingTargetChoice(target, $"{T(target.Kind.ToString())} · " +
                $"{ScreenNames.Step(baseline?.AppliedRecipe, target.SequenceId, target.StepId)}" +
                (target.CameraId is { } camera ? $" · {ScreenNames.Device(baseline?.AppliedRecipe, camera)}" : string.Empty)))
            .ToArray();
        OnPropertyChanged(nameof(Targets));
        Target = prior is null ? null : Targets.FirstOrDefault(item => item.Target == prior);
        DeadlineRows = candidate?.Record.TimingEvidence is { Deadlines.Count: 0 } ? []
            : candidate is null ? [] : RunEvidenceEvaluation.EvaluateDeadlines(candidate.Record).Select(result => DescribeDeadline(candidate, result)).ToArray();
        OnPropertyChanged(nameof(DeadlineRows));
        OnPropertyChanged(nameof(Comparison));
        OnPropertyChanged(nameof(TestResult));
    }

    internal static bool SameTestRecipe(MachineProjectDocument project, MachineProjectDocument? recorded)
    {
        if (recorded is null) return false;
        var store = new ProjectDocumentStore();
        JsonObject Snapshot(MachineProjectDocument document)
        {
            var value = JsonNode.Parse(store.SerializeForEvidence(document))!.AsObject();
            value.Remove("revision");
            value.Remove("history");
            value.Remove("executionTests");
            return value;
        }
        return JsonNode.DeepEquals(Snapshot(project), Snapshot(recorded));
    }

    private static string DescribeDeadline(RunHistoryEntry run, SortDeadlineResult result)
    {
        string state = T(result.Verdict.ToString());
        if (result.Decision is not { } decision) return state;
        string decisionText = Format("DecisionTime", Describe(run, decision), decision.Order);
        if (result.Application is not { } application) return $"{state} · {decisionText}";
        string applied = Format("ApplicationTime", Describe(run, application), application.Order,
            ScreenNames.Capture(application.AcquisitionId));
        double difference = TimeSpan.FromTicks(application.Time - decision.Time).TotalMilliseconds;
        string differenceText = difference == 0 ? T("DecisionSameTick")
            : Format(difference > 0 ? "LateBy" : "Margin", Math.Abs(difference));
        return $"{state} · {differenceText}\n{decisionText}\n{applied}";
    }

    private static string Describe(RunHistoryEntry run, RunTimingEvent item) =>
        Format("TimedProductStep", run.RunLabel, TimeSpan.FromTicks(item.Time).TotalSeconds,
            item.ProductId is null ? T("EquipmentStep") : ScreenNames.Product(run.Record, item.ProductId, run.Number, run.AppliedRecipe),
            ScreenNames.Step(run.AppliedRecipe, item.SequenceId, item.StepId));

    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
    private static string T(string key) => OpenVisionLanguageService.T($"Sim.RunEvidence.{key}");
    private static string Observed(int? value) => value?.ToString(CultureInfo.CurrentCulture) ?? T("NotObserved");
    private static string Check(bool? value) => T(value is true ? "Passed" : value is false ? "Failed" : "NotObserved");
}
