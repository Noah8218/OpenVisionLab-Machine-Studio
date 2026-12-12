using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record RunConditionStepChoice(RunConditionStepRecord Step, string TargetId, string Text);

/// <summary>Projects a confirmation criterion over the selected, immutable run record.</summary>
public sealed class RunExecutionConditionReview : ViewModelBase
{
    private RunHistoryEntry? _run;
    private SimulationExecutionConditionEvent? _event;
    private int _criterionIndex;
    private string _limitText = "3000";
    private RunConditionStepChoice? _selectedTarget;

    public int CriterionIndex
    {
        get => _criterionIndex;
        set
        {
            if (!SetProperty(ref _criterionIndex, value)) return;
            OnPropertyChanged(nameof(HasCriterion));
            OnPropertyChanged(nameof(UsesTimeLimit));
            OnPropertyChanged(nameof(Result));
        }
    }

    public bool HasCriterion => CriterionIndex is 1 or 2;
    public bool UsesTimeLimit => CriterionIndex == 1;

    public string LimitText
    {
        get => _limitText;
        set
        {
            if (SetProperty(ref _limitText, value)) OnPropertyChanged(nameof(Result));
        }
    }

    public IReadOnlyList<RunConditionStepChoice> Targets { get; private set; } = [];

    public RunConditionStepChoice? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (SetProperty(ref _selectedTarget, value)) OnPropertyChanged(nameof(Result));
        }
    }

    public string Result
    {
        get
        {
            if (!HasCriterion) return string.Empty;
            int limit = 0;
            if (UsesTimeLimit && (!int.TryParse(LimitText, NumberStyles.Integer, CultureInfo.CurrentCulture, out limit) || limit <= 0))
                return ResultText("Unknown", T("InvalidLimit"));

            if (SelectedTarget is not { } choice)
                return ResultText("Unknown", T(Targets.Count > 0 ? "SelectTarget" : "MissingEvidence"));

            var step = choice.Step;
            if (string.IsNullOrEmpty(step.ProductId) || step.StartTime < TimeSpan.Zero ||
                step.EndTime is not { } end || end < step.StartTime)
                return ResultText("Unknown", choice.Text, T("MissingEvidence"));

            double elapsed = (end - step.StartTime).TotalMilliseconds;
            if (step.End == RunConditionStepEnd.Completed && step.StopTime is null && step.AlarmTargetId is null)
            {
                string timing = Format("Completed", step.StartTime.TotalSeconds, end.TotalSeconds, elapsed);
                if (_run?.Record.Outcome == "Faulted")
                    return ResultText("Failed", choice.Text, timing, T("RunFaulted"));
                return UsesTimeLimit
                    ? ResultText(elapsed <= limit ? "Passed" : "Failed", choice.Text, timing, Format("LimitValue", limit))
                    : ResultText("Failed", choice.Text, timing);
            }

            if (step.End == RunConditionStepEnd.TimedOut && step.AlarmTargetId == choice.TargetId &&
                step.StopTime is { } stop && stop >= end)
            {
                string timing = Format("Stopped", step.StartTime.TotalSeconds, end.TotalSeconds, stop.TotalSeconds, elapsed);
                return UsesTimeLimit ? ResultText("Failed", choice.Text, timing, Format("LimitValue", limit))
                    : ResultText("Passed", choice.Text, timing);
            }

            if (step.End == RunConditionStepEnd.Faulted && step.AlarmTargetId == choice.TargetId
                && step.StopTime is { } faultStop && faultStop >= end)
                return ResultText("Failed", choice.Text, Format("FaultStopped", end.TotalSeconds, faultStop.TotalSeconds));
            if (step.End == RunConditionStepEnd.Faulted && step.AlarmTargetId == choice.TargetId
                && step.FailureCode == "CameraTriggerFailed")
                return ResultText("Failed", choice.Text, Format("CameraTriggerFailed", end.TotalSeconds));

            return ResultText("Unknown", choice.Text, T("MissingEvidence"));
        }
    }

    internal void SelectRun(RunHistoryEntry? run)
    {
        _run = run;
        _event = null;
        RefreshTargets();
    }

    internal void SelectEvent(SimulationExecutionConditionEvent? item)
    {
        _event = item;
        RefreshTargets();
    }

    internal void RefreshTargets()
    {
        var previous = SelectedTarget;
        Targets = BuildTargets();
        OnPropertyChanged(nameof(Targets));
        SelectedTarget = Targets.FirstOrDefault(choice => previous is not null && ReferenceEquals(choice.Step, previous.Step) && choice.TargetId == previous.TargetId)
            ?? (Targets.Count == 1 ? Targets[0] : null);
        OnPropertyChanged(nameof(Result));
    }

    private IReadOnlyList<RunConditionStepChoice> BuildTargets()
    {
        if (_run?.Record.ConditionSteps is not { Count: > 0 } steps) return [];

        var record = _run.Record;
        var recipe = _run.AppliedRecipe;
        if (_event is { } item)
        {
            if (item.Kind is SimulationExecutionConditionKind.CameraTriggerOmission or SimulationExecutionConditionKind.CameraTriggerDelay)
            {
                var trigger = RunEquipmentConditionDetails.FindCameraTriggerStep(record, item);
                if (trigger is null) return [];
                int visit = steps.TakeWhile(step => !ReferenceEquals(step, trigger))
                    .Count(step => step.SequenceId == trigger.SequenceId && step.StepId == trigger.StepId) + 1;
                return [MakeChoice(trigger, item.TargetId, visit, recipe, record, _run.Number)];
            }
            var targetId = item.Phase switch
            {
                "GripFeedback" when item.Kind == SimulationExecutionConditionKind.RobotPickupFailure =>
                    recipe?.Devices.FirstOrDefault(device => device.Id == item.TargetId)?.Robot?.GrippedChannelId,
                "HandoffAcknowledgement" when item.Kind == SimulationExecutionConditionKind.HandoffAcknowledgementOmission => item.TargetId,
                "Source" or "Read" or "MotionAccepted" or "Seated" or "Acquired" => item.TargetId,
                _ => null
            };
            if (item.SequenceId is null || item.StepId is null || string.IsNullOrEmpty(targetId)) return [];

            string? productId = item.InstanceId;
            if (item.Kind == SimulationExecutionConditionKind.ExposureVibration && item.InstanceId is { } acquisition)
            {
                var captures = record.Captures.Where(capture => capture.AcquisitionId == acquisition).Take(2).ToArray();
                if (captures is not [{ ProductId: { } capturedProduct }]) return [];
                productId = capturedProduct;
            }

            bool useExactProduct = item.Phase is "GripFeedback" or "HandoffAcknowledgement";
            if (useExactProduct && productId is null) return [];
            var matching = steps.Where(step => step.SequenceId == item.SequenceId && step.StepId == item.StepId &&
                step.TargetIds.Contains(targetId, StringComparer.Ordinal) && item.SimulationTime >= step.StartTime &&
                (step.EndTime is null || item.SimulationTime <= step.EndTime.Value) &&
                (productId == step.ProductId || !useExactProduct && (productId is null || step.ProductId is null))).Take(2).ToArray();
            if (matching is not [var match]) return [];
            int occurrence = steps.TakeWhile(step => !ReferenceEquals(step, match))
                .Count(step => step.SequenceId == match.SequenceId && step.StepId == match.StepId) + 1;
            return [MakeChoice(match, targetId, occurrence, recipe, record, _run.Number,
                item.Phase == "GripFeedback" ? item.TargetId : null)];
        }

        var occurrences = new Dictionary<(string, string), int>();
        var choices = new List<RunConditionStepChoice>();
        foreach (var step in steps)
        {
            var key = (step.SequenceId, step.StepId);
            int occurrence = occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
            foreach (string target in step.TargetIds)
                choices.Add(MakeChoice(step, target, occurrence, recipe, record, _run.Number));
        }
        return choices;
    }

    private static RunConditionStepChoice MakeChoice(RunConditionStepRecord step, string target, int occurrence,
        MachineProjectDocument? recipe, MachineRunRecord record, int runNumber, string? robotId = null)
    {
        string name = ScreenNames.ConditionTarget(recipe, robotId ?? target) ?? T("MissingTarget");
        var sequence = recipe?.Sequences.FirstOrDefault(item => item.Id == step.SequenceId);
        var definition = sequence?.Steps.FirstOrDefault(item => item.Id == step.StepId);
        string stepName = robotId is not null && sequence is not null && recipe is not null
            ? ScreenNames.RobotConditionStep(recipe, robotId, sequence, step.StepId)
            : definition is not null && definition.Name == definition.Id
                ? ScreenNames.Step(sequence!, definition.Id) : definition?.Name ?? T("MissingStep");
        string product = ScreenNames.Product(record, step.ProductId, runNumber, recipe);
        return new(step, target, Format("TargetLine", name, stepName, occurrence, product, step.StartTime.TotalSeconds));
    }

    private static string ResultText(string status, params string[] evidence) => string.Join(" · ", new[] { T(status) }.Concat(evidence));
    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);
    private static string T(string key) => OpenVisionLanguageService.T("Sim.Conditions.Review." + key);
}
