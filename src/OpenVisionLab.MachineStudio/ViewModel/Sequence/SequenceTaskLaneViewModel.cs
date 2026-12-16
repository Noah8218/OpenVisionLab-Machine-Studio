using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record InspectionExit(string Route, SequenceStepEditorItem Branch, SequenceStepEditorItem Step, IReadOnlySet<string> Path);

public sealed record SequenceTaskRoute(SequenceStepEditorItem Source, SequenceTaskGroupViewModel? Target, string Label, string TargetId, bool IsValid, bool IsTerminal)
{
    public string PropertyName { get; init; } = string.Empty;
    public bool IsBackwardDisplay { get; init; }
    public bool IsInvalidDisplay => !IsValid || IsBackwardDisplay;
    public string DisplayLabel => IsBackwardDisplay ? $"{OpenVisionLanguageService.T("Seq.Flow.Backward")} · {Label}" : Label;
    // 시안 20 dom i323 등: 기본 다음 경로의 이음 점은 "●"만, 분기 경로(OK · NG)만 "OK ●" · "NG ●"(i428 · i429).
    public string DotText => Label == OpenVisionLanguageService.T("Sequence.Next") ? "●" : Label + " ●";
    public string Caption => IsTerminal ? Label : $"{DisplayLabel} → {(Target is null ? TargetId : Target.RangeText + ". " + Target.Title)}"
        + (IsValid ? string.Empty : " · " + OpenVisionLanguageService.T("Process.InvalidRoute"));
}

public sealed class SequenceTaskLaneViewModel
{
    internal SequenceTaskLaneViewModel(SequenceDefinition? sequence, string name, IReadOnlyList<SequenceStepEditorItem> steps,
        IReadOnlyList<SequenceTaskGroupViewModel> groups, IReadOnlyList<SequenceValidationIssue> issues, ISet<string>? foldedTableStages = null)
    {
        Definition = sequence;
        Name = name;
        Steps = steps;
        Groups = groups;
        Issues = issues;
        bool uniqueIds = steps.All(step => !string.IsNullOrWhiteSpace(step.Id)) && steps.Select(step => step.Id).Distinct(StringComparer.Ordinal).Count() == steps.Count;
        InspectionExits = uniqueIds ? FindInspectionExits(steps) : [];
        foreach (var group in groups)
        {
            var routes = new List<SequenceTaskRoute>();
            foreach (var step in group.Steps)
            {
                bool terminal = step.Action is SequenceStepAction.Complete or SequenceStepAction.None;
                if (terminal)
                {
                    routes.Add(new(step, null, OpenVisionLanguageService.T("R24.CycleEnd"), string.Empty, true, true));
                    if (!string.IsNullOrWhiteSpace(step.NextStepId)) Add(step, step.NextStepId, OpenVisionLanguageService.T("Sequence.Next"), nameof(SequenceStepEditorItem.NextStepId));
                    if (!string.IsNullOrWhiteSpace(step.ErrorStepId)) Add(step, step.ErrorStepId, OpenVisionLanguageService.T("R24.Inspector.AlarmRoute"), nameof(SequenceStepEditorItem.ErrorStepId));
                    if (!string.IsNullOrWhiteSpace(step.FailureStepId)) Add(step, step.FailureStepId, "NG", nameof(SequenceStepEditorItem.FailureStepId));
                    continue;
                }
                bool inspection = step.Action is SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal;
                bool analog = step.Action == SequenceStepAction.BranchAnalogRange;
                Add(step, !string.IsNullOrWhiteSpace(step.NextStepId) ? step.NextStepId : steps.ElementAtOrDefault(step.Order)?.Id ?? string.Empty,
                    analog ? OpenVisionLanguageService.T("Sequence.AnalogInRange") : inspection ? "OK" : OpenVisionLanguageService.T("Sequence.Next"), nameof(SequenceStepEditorItem.NextStepId));
                if (step.HasLoopRoute)
                {
                    if (step.FailureStepId.Length > 0)
                        Add(step, step.FailureStepId, string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Loop.Route"), step.Parameter?.Trim()), nameof(SequenceStepEditorItem.FailureStepId));
                }
                else if (analog || inspection || step.FailureStepId.Length > 0)
                    Add(step, step.FailureStepId, analog ? OpenVisionLanguageService.T("Sequence.AnalogOutsideRange") : "NG", nameof(SequenceStepEditorItem.FailureStepId));
                if (step.ErrorStepId.Length > 0) Add(step, step.ErrorStepId, OpenVisionLanguageService.T("R24.Inspector.AlarmRoute"), nameof(SequenceStepEditorItem.ErrorStepId));
            }
            group.Routes = routes;

            void Add(SequenceStepEditorItem source, string targetId, string label, string propertyName)
            {
                targetId = targetId.Trim();
                var target = uniqueIds ? groups.FirstOrDefault(candidate => candidate.Steps.Any(step => step.Id == targetId)) : null;
                if (ReferenceEquals(target, group) && group.Steps.Count > 1) return;
                bool valid = target is not null && source.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)
                    && (propertyName != nameof(SequenceStepEditorItem.FailureStepId) || source.HasFailureRoute || source.HasLoopRoute);
                var destination = target?.Steps.FirstOrDefault(step => step.Id == targetId);
                bool isLoopReturn = source.HasLoopRoute && propertyName == nameof(SequenceStepEditorItem.FailureStepId);
                bool backward = destination is not null && destination.Order <= source.Order && !isLoopReturn &&
                    propertyName is nameof(SequenceStepEditorItem.NextStepId) or nameof(SequenceStepEditorItem.FailureStepId);
                routes.Add(new(source, target, label, targetId, valid, false)
                    { PropertyName = propertyName, IsBackwardDisplay = backward });
            }
        }
        HasTopologyWarning = Routes.Any(route => route.IsBackwardDisplay ||
            !route.IsValid && route.TargetId.Length > 0 && route.PropertyName is
                nameof(SequenceStepEditorItem.NextStepId) or nameof(SequenceStepEditorItem.FailureStepId));
        Columns = SequenceFlowColumnBuilder.Build(groups, HasTopologyWarning);
        TableStages = Columns.Select(column => new SequenceProcessTableStage(sequence?.Id, column, issues, foldedTableStages)).ToArray();
    }

    internal SequenceDefinition? Definition { get; }
    internal IReadOnlyList<InspectionExit> InspectionExits { get; }

    // 열의 위치나 장치 이름은 판정 근거가 아니다. 다음 분기는 자체 시작점으로 처리하고 공통 배출은 제외한다.
    private static IReadOnlyList<InspectionExit> FindInspectionExits(IReadOnlyList<SequenceStepEditorItem> steps)
    {
        var found = new List<InspectionExit>();
        var index = steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        foreach (var branch in steps)
        {
            if (branch.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.WaitVisionResult)
                || branch.IsUnreachable || branch.NextStepId == branch.FailureStepId
                || !index.ContainsKey(branch.NextStepId) || !index.ContainsKey(branch.FailureStepId)) continue;
            var ok = Trace(branch, branch.NextStepId, "OK");
            var ng = Trace(branch, branch.FailureStepId, "NG");
            if (ok?.Step == ng?.Step) continue;
            if (ok is not null) found.Add(ok);
            if (ng is not null) found.Add(ng);
        }
        return found;

        InspectionExit? Trace(SequenceStepEditorItem branch, string id, string route)
        {
            var path = new HashSet<string>(StringComparer.Ordinal) { branch.Id };
            while (index.TryGetValue(id, out var step) && path.Add(id))
            {
                if (step.Action == SequenceStepAction.EjectUnitWorkpiece) return new(route, branch, step, path);
                if (step.Action is SequenceStepAction.Complete or SequenceStepAction.None
                    || step.HasFailureRoute && step.FailureStepId.Length > 0 && step.NextStepId != step.FailureStepId) break;
                id = step.NextStepId;
            }
            return null;
        }
    }
    internal IReadOnlyList<SequenceValidationIssue> Issues { get; }
    public string Name { get; }
    public string SequenceText => Definition is null ? string.Empty : Definition.Name;
    public IReadOnlyList<SequenceStepEditorItem> Steps { get; }
    public IReadOnlyList<SequenceTaskGroupViewModel> Groups { get; }
    public IReadOnlyList<SequenceFlowColumn> Columns { get; }
    public IReadOnlyList<SequenceProcessTableStage> TableStages { get; }
    public IEnumerable<SequenceTaskRoute> Routes => Groups.SelectMany(group => group.Routes);
    public bool HasTopologyWarning { get; }
    public bool IsEmpty => Groups.Count == 0;
    public string EmptyText => OpenVisionLanguageService.T(Definition is null ? "Sequence.NoSequenceSelected" : "R24.EmptyUnitSteps");
    public string StepCountText => string.Format(OpenVisionLanguageService.T("R24.StepCount"), Steps.Count);
}

public sealed class SequenceProcessTableStage : ViewModelBase
{
    private bool _isExpanded;
    private bool _hasPendingEdit;

    internal SequenceProcessTableStage(string? sequenceId, SequenceFlowColumn column, IReadOnlyList<SequenceValidationIssue> issues,
        ISet<string>? foldedStages)
    {
        Title = column.Name;
        Steps = column.Groups.SelectMany(group => group.Steps).OrderBy(step => step.Order).ToArray();
        Key = sequenceId + "\n" + string.Join("\n", Steps.Select(step => step.Id));
        _isExpanded = foldedStages?.Contains(Key) != true;
        var stepIds = Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        ProblemCount = issues.Count(issue => issue.StepId is { } id && stepIds.Contains(id)) + Steps.Count(step => step.IsUnreachable);
    }

    internal string Key { get; }
    public string Title { get; }
    public IReadOnlyList<SequenceStepEditorItem> Steps { get; }
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public bool HasPendingEdit { get => _hasPendingEdit; internal set => SetProperty(ref _hasPendingEdit, value); }
    public int ProblemCount { get; }
    public bool HasProblems => ProblemCount > 0;
    public string CountAndNumbers => string.Format(OpenVisionLanguageService.T("Seq.Table.StageSteps"), Steps.Count,
        string.Join(", ", Steps.Select(step => $"#{step.Order:00}")));
    public string Problems => string.Format(OpenVisionLanguageService.T("Seq.Table.StageProblems"), ProblemCount);
}
