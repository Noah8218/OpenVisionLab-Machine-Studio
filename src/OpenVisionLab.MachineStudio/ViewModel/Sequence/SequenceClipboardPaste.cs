using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using System.Globalization;
using System.Text.Json;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Stages an in-memory paste against the current recipe and keeps the clipboard snapshot reusable.</summary>
internal static class SequenceClipboardPaste
{
    internal static bool TryCreate(MachineProjectDocument project, SequenceDefinition sequence, string? anchorId,
        IReadOnlyList<SequenceStepDefinition> copied, string? copiedTerminalId, long revision,
        out SequenceDraftInsertion? plan, out string status)
    {
        plan = null;
        var store = new ProjectDocumentStore();
        string source = store.Serialize(project);
        var candidate = store.Load(source);
        var graph = candidate.Sequences.Single(item => item.Id == sequence.Id);
        var anchor = graph.Steps.FirstOrDefault(step => step.Id == anchorId);
        if (anchor is null || anchor.Action is SequenceStepAction.Complete or SequenceStepAction.None)
            anchor = graph.Steps.LastOrDefault(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None));
        if (anchor is not null && SequenceDraftInsertion.IsBranch(anchor))
        {
            status = OpenVisionLanguageService.T("Seq.PasteAfterBranch");
            return false;
        }

        var foreignTargets = SequenceAuthoringTargetCatalog.FindForeignTargetIds(project, sequence.UnitId);
        var skipped = copied.ToDictionary(step => step.Id, step => new[] { step.TargetId, step.ExpectedTargetId }
            .Concat((step.AdditionalSignals ?? []).Select(signal => signal.SignalId))
            .Where(id => id is not null && foreignTargets.Contains(id)).Select(id => id!).ToArray(), StringComparer.Ordinal);
        var denied = skipped.Values.Where(ids => ids.Length > 0).ToArray();
        string skippedMessage = denied.Length == 0 ? string.Empty : string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Seq.PasteSkipped"), denied.Length, string.Join(", ", denied.SelectMany(ids => ids).Distinct(StringComparer.Ordinal)));
        var kept = copied.Where(step => skipped[step.Id].Length == 0 && step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)).ToArray();
        if (kept.Length == 0)
        {
            status = skippedMessage.Length == 0 ? OpenVisionLanguageService.T("Seq.PasteNone") : skippedMessage;
            return false;
        }

        if (graph.Steps.Count == 0)
            graph.Steps.Add(new() { Id = "complete", Name = OpenVisionLanguageService.T("Sequence.Complete"), Action = SequenceStepAction.Complete });
        var terminal = graph.Steps.LastOrDefault(step => step.Action == SequenceStepAction.Complete);

        int insertAt = anchor is not null ? graph.Steps.IndexOf(anchor) + 1 : terminal is null ? graph.Steps.Count : graph.Steps.IndexOf(terminal);
        string? continuation = anchor?.NextStepId ?? graph.Steps.ElementAtOrDefault(insertAt)?.Id;
        var reserved = graph.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        var newIds = new Dictionary<string, string>(StringComparer.Ordinal);
        int ordinal = 1;
        foreach (var step in kept)
        {
            while (!reserved.Add($"step-{ordinal}")) ordinal++;
            newIds.Add(step.Id, $"step-{ordinal++}");
        }

        var byId = copied.ToDictionary(step => step.Id, StringComparer.Ordinal);
        string? Remap(string? id, bool bypassSkipped, bool fallbackToTerminal, bool preserveTerminal = false)
        {
            if (bypassSkipped && id is not null && skipped.TryGetValue(id, out var targets) && targets.Length > 0)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                while (id is not null && skipped.TryGetValue(id, out targets) && targets.Length > 0)
                {
                    if (!visited.Add(id)) return null;
                    id = byId[id].NextStepId ?? copiedTerminalId;
                }
            }
            if (id is null) return null;
            if (newIds.TryGetValue(id, out var mapped)) return mapped;
            return (preserveTerminal && id == copiedTerminalId) || (fallbackToTerminal && !newIds.ContainsKey(id)) ? terminal?.Id : null;
        }

        var added = JsonSerializer.Deserialize<List<SequenceStepDefinition>>(JsonSerializer.Serialize(kept))!;
        foreach (var step in added)
        {
            bool branch = SequenceDraftInsertion.IsBranch(step);
            step.Id = newIds[step.Id];
            if (step.ArrayMove is { } grid)
            {
                if (!newIds.TryGetValue(grid.LoopId, out var loop))
                {
                    status = OpenVisionLanguageService.T("Process.GridSelection");
                    return false;
                }
                step.ArrayMove = grid with { LoopId = loop };
            }
            step.NextStepId = Remap(step.NextStepId, bypassSkipped: true, fallbackToTerminal: branch, preserveTerminal: true);
            step.FailureStepId = Remap(step.FailureStepId, bypassSkipped: branch, fallbackToTerminal: branch);
            step.ErrorStepId = Remap(step.ErrorStepId, bypassSkipped: false, fallbackToTerminal: false);
            if (step.CorrectionCaptureStepId is { } capture && newIds.TryGetValue(capture, out var mappedCapture))
                step.CorrectionCaptureStepId = mappedCapture;
        }
        added[^1].NextStepId = continuation;
        // 시간값은 복사본에서 그대로 물려받고, 새로 연결된 경로만 작성 제한을 적용한다.
        if (SequenceDraftInsertion.NewStepError(graph, insertAt, added, validateTiming: false) is { } inputError)
        {
            status = inputError;
            return false;
        }

        if (anchor is not null) anchor.NextStepId = added[0].Id;
        graph.Steps.InsertRange(insertAt, added);
        if (SequenceDraftInsertion.IntroducedError(project, candidate) is { } validationError)
        {
            status = validationError;
            return false;
        }

        status = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.PasteDone"), added.Count);
        if (skippedMessage.Length > 0) status += Environment.NewLine + skippedMessage;
        plan = new(project, source, revision, graph, added, CreatesSequence: false);
        return true;
    }
}
