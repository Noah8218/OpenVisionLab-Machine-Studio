using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Compilation;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Stages a complete graph change against a captured recipe. The editor applies a verified plan in one history entry.</summary>
internal sealed record SequenceDraftInsertion(
    MachineProjectDocument Project, string Source, long Revision, SequenceDefinition Definition, IReadOnlyList<SequenceStepDefinition> Added,
    bool CreatesSequence)
{
    internal static bool TryCreate(MachineProjectDocument project, SequenceDefinition sequence, string? anchorId,
        SequenceInsertBranchPath path, IReadOnlyList<SequenceStepDefinition> added, out SequenceDraftInsertion? plan, out string error,
        long revision = 0, bool allowNewSequence = false)
    {
        plan = null;
        error = string.Empty;
        if (added.Count is 0 or > 320) return Report("Seq.Draft.Count", out error);
        var store = new ProjectDocumentStore();
        var source = store.Serialize(project);
        var candidate = store.Load(source);
        var graph = candidate.Sequences.FirstOrDefault(item => item.Id == sequence.Id);
        bool createsSequence = graph is null;
        if (graph is null)
        {
            if (!allowNewSequence || sequence.UnitId is null || candidate.Sequences.Any(item => item.UnitId == sequence.UnitId))
                return Report("Seq.Draft.Stale", out error);
            graph = new() { Id = sequence.Id, UnitId = sequence.UnitId, Name = sequence.Name, WatchdogTimeoutMs = sequence.WatchdogTimeoutMs };
            candidate.Sequences.Add(graph);
        }
        var anchor = graph.Steps.FirstOrDefault(step => step.Id == anchorId);
        if (anchorId is not null && anchor is null) return Report("Seq.Draft.Stale", out error);
        if (anchor is null && graph.Steps.Any(IsBranch)) return Report("Seq.Insert.AnchorRequired", out error);
        if (anchor is not null && IsBranch(anchor) && path == SequenceInsertBranchPath.None)
            return Report("Seq.Insert.BranchPathRequired", out error);

        var ids = graph.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        if (graph.Steps.Count == 0)
        {
            graph.Steps.Add(new() { Id = "complete", Name = OpenVisionLanguageService.T("Sequence.Complete"), Action = SequenceStepAction.Complete });
            ids.Add("complete");
        }
        var terminal = graph.Steps.LastOrDefault(step => step.Action is SequenceStepAction.Complete or SequenceStepAction.None);
        var linker = new SequenceDefinitionEditor();
        var ordinal = 1;
        foreach (var step in added)
        {
            while (!ids.Add($"step-{ordinal}")) ordinal++;
            step.Id = $"step-{ordinal++}";
            step.NameMode ??= SequenceStepNameMode.Auto;
        }
        int insertionIndex = anchor is null ? graph.Steps.Count - 1 : graph.Steps.IndexOf(anchor) + 1;
        if (NewStepError(graph, insertionIndex, added) is { } authoringError)
        {
            error = authoringError;
            return false;
        }
        foreach (var step in added)
        {
            var result = anchor is null ? linker.InsertBeforeTerminal(graph, step) : linker.InsertAfterKeepingLinks(graph, anchor.Id, step, path);
            if (!result.IsAccepted) { error = result.Message; return false; }
            anchor = step;
            path = SequenceInsertBranchPath.None;
        }
        foreach (var step in added)
        {
            if (step.Action == SequenceStepAction.WaitVisionResult && step.FailureStepId is null)
            {
                step.FailureStepId = SequenceDefinitionEditor.DefaultInspectionFailureTarget(graph, step.Id);
                if (step.FailureStepId is null) return Report("Seq.Insert.InspectionNgPathRequired", out error);
            }
            if (step.Action == SequenceStepAction.BranchInspection && step.FailureStepId is null)
            {
                if (terminal is null) return Report("Seq.Draft.TerminalRequired", out error);
                step.FailureStepId = terminal.Id;
            }
        }

        if (IntroducedError(project, candidate) is { } validationError)
        {
            error = validationError;
            return false;
        }

        plan = new(project, source, revision, graph, added, createsSequence);
        return true;
    }

    internal static string? IntroducedError(MachineProjectDocument project, MachineProjectDocument candidate)
    {
        var compiler = new MachineProjectRuntimeCompiler(TimeSpan.FromMilliseconds(project.Simulation.FixedStepMilliseconds));
        var errors = compiler.Compile(candidate).Errors;
        if (errors.Count == 0) return null;

        var prior = compiler.Compile(project).Errors.ToHashSet();
        var introduced = errors.Where(issue => !prior.Contains(issue)).ToArray();
        return introduced.Length == 0 ? null : string.Join(Environment.NewLine, introduced.Select(issue => issue.Message));
    }

    internal static string? NewStepError(SequenceDefinition sequence, int insertionIndex, IReadOnlyList<SequenceStepDefinition> added, bool validateTiming = true)
    {
        var order = sequence.Steps.Select(step => step.Id).ToList();
        order.InsertRange(insertionIndex, added.Select(step => step.Id));
        for (int i = 0; i < added.Count; i++)
        {
            var step = added[i];
            int sourceOrder = insertionIndex + i + 1;
            if (validateTiming && !SequenceStepEditorItem.IsAuthoringTimeoutValid(step.Action, step.TimeoutMs))
                return SequenceStepEditorItem.AuthoringTimeoutError;
            if (validateTiming && step.Action == SequenceStepAction.Delay && !SequenceStepEditorItem.IsAuthoringDelayValid(step.Parameter))
                return SequenceStepEditorItem.AuthoringDelayError;
            if (!SequenceStepEditorItem.IsAuthoringRouteValid(step.Action, false, sourceOrder, order.IndexOf(step.NextStepId?.Trim() ?? string.Empty) + 1))
                return SequenceStepEditorItem.AuthoringRouteError(step.Action, false);
            if (!SequenceStepEditorItem.IsAuthoringRouteValid(step.Action, true, sourceOrder, order.IndexOf(step.FailureStepId?.Trim() ?? string.Empty) + 1))
                return SequenceStepEditorItem.AuthoringRouteError(step.Action, true);
        }
        return null;
    }

    internal static bool IsBranch(SequenceStepDefinition step) => step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange;

    private static bool Report(string key, out string error)
    {
        error = OpenVisionLanguageService.T(key);
        return false;
    }
}
