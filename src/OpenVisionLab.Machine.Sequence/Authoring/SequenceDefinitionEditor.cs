using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

public enum SequenceEditErrorCode
{
    None,
    DefinitionRequired,
    StepRequired,
    StepIdRequired,
    DuplicateStepId,
    StepNotFound,
    LinearSequenceRequired,
    TerminalStepRequired,
    TerminalStepCannotMove,
    TerminalStepCannotDelete,
    MoveOutsideSequence,
    DeleteWouldCreateSelfLink,
    BranchPathRequired
}

/// <summary>spec5 7.3: 판정 분기 스텝 뒤에 넣을 때 고르는 경로. 분기가 아닌 앵커는 None을 쓴다.</summary>
public enum SequenceInsertBranchPath
{
    None,
    Ok,
    Ng
}

/// <summary>Links a delete rewrites: <see cref="NextLinks"/> steps re-pointed, <see cref="ErrorLinks"/> error/failure targets cleared.</summary>
public sealed record SequenceDeleteReferences(int NextLinks, int ErrorLinks)
{
    /// <summary>True when a confirm dialog is warranted (a plain linear delete has one predecessor and no error links).</summary>
    public bool NeedsConfirmation => ErrorLinks > 0 || NextLinks > 1;
}

public sealed record SequenceEditResult(
    bool IsAccepted,
    SequenceEditErrorCode ErrorCode,
    string Message,
    SequenceStepDefinition? Step = null)
{
    public static SequenceEditResult Accepted(string message, SequenceStepDefinition step) =>
        new(true, SequenceEditErrorCode.None, message, step);

    public static SequenceEditResult Rejected(
        SequenceEditErrorCode errorCode,
        string message,
        SequenceStepDefinition? step = null) =>
        new(false, errorCode, message, step);
}

/// <summary>
/// Deterministic mutations for the first list-style Sequence editor. Structural
/// edits are intentionally limited to a single linear success path; explicit
/// error/failure branches remain editable as fields but are not silently
/// rewritten by list operations.
/// </summary>
public sealed class SequenceDefinitionEditor
{
    public SequenceEditResult InsertBeforeTerminal(
        SequenceDefinition? definition,
        SequenceStepDefinition? step)
    {
        SequenceEditResult? precondition = ValidateLinearEdit(definition, step);
        if (precondition is not null)
        {
            return precondition;
        }

        var steps = definition!.Steps;
        int insertIndex = steps.Count - 1;
        DefaultLoopBack(step!, insertIndex > 0 ? steps[insertIndex - 1] : null);
        steps.Insert(insertIndex, step!);
        RebuildLinearTransitions(steps);
        return SequenceEditResult.Accepted($"Inserted step '{step!.Id}'.", step);
    }

    /// <summary>복제처럼 기준 스텝 바로 뒤에 넣는다. 기준 스텝이 없거나 종료 스텝이면 거절한다.</summary>
    public SequenceEditResult InsertAfter(
        SequenceDefinition? definition,
        string? afterStepId,
        SequenceStepDefinition? step)
    {
        SequenceEditResult? precondition = ValidateLinearEdit(definition, step);
        if (precondition is not null)
        {
            return precondition;
        }

        var steps = definition!.Steps;
        int index = steps.FindIndex(item => string.Equals(item.Id, afterStepId, StringComparison.Ordinal));
        if (index < 0)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.StepNotFound,
                $"Step '{afterStepId}' was not found.");
        }

        if (IsTerminal(steps[index]))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepCannotMove,
                "A step cannot be inserted after the terminal Complete step.",
                step);
        }

        DefaultLoopBack(step!, steps[index]);
        steps.Insert(index + 1, step!);
        RebuildLinearTransitions(steps);
        return SequenceEditResult.Accepted($"Inserted step '{step!.Id}'.", step);
    }

    public SequenceEditResult Delete(
        SequenceDefinition? definition,
        string? stepId)
    {
        // Non-linear definitions (error/failure links) use link-preserving delete; linear ones keep the original path.
        if (definition is { Steps.Count: > 0 } && IsTerminal(definition.Steps[^1]) && !IsStrictLinear(definition))
        {
            return DeleteKeepingLinks(definition, stepId);
        }

        SequenceEditResult? precondition = ValidateLinearDefinition(definition);
        if (precondition is not null)
        {
            return precondition;
        }

        SequenceStepDefinition? step = definition!.Steps.FirstOrDefault(item =>
            string.Equals(item.Id, stepId, StringComparison.Ordinal));
        if (step is null)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.StepNotFound,
                $"Step '{stepId}' was not found.");
        }

        if (IsTerminal(step))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepCannotDelete,
                "The terminal Complete step cannot be deleted by the list editor.",
                step);
        }

        definition.Steps.Remove(step);
        RebuildLinearTransitions(definition.Steps);
        return SequenceEditResult.Accepted($"Deleted step '{step.Id}'.", step);
    }

    /// <summary>Counts links that a delete of <paramref name="stepId"/> would rewrite: NextStepId links re-pointed to its next step, Error/Failure links cleared.</summary>
    public static SequenceDeleteReferences CollectDeleteReferences(SequenceDefinition? definition, string? stepId)
    {
        if (definition is null || string.IsNullOrEmpty(stepId))
        {
            return new SequenceDeleteReferences(0, 0);
        }

        int next = 0;
        int error = 0;
        foreach (SequenceStepDefinition other in definition.Steps)
        {
            if (string.Equals(other.Id, stepId, StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(other.NextStepId, stepId, StringComparison.Ordinal)) next++;
            if (string.Equals(other.ErrorStepId, stepId, StringComparison.Ordinal)) error++;
            if (string.Equals(other.FailureStepId, stepId, StringComparison.Ordinal)) error++;
        }

        return new SequenceDeleteReferences(next, error);
    }

    // shortcut: BranchInspection steps are not deletable here; the "path after delete" choice comes with the branch delete unit.
    private static SequenceEditResult DeleteKeepingLinks(SequenceDefinition definition, string? stepId)
    {
        SequenceStepDefinition? step = definition.Steps.FirstOrDefault(item =>
            string.Equals(item.Id, stepId, StringComparison.Ordinal));
        if (step is null)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.StepNotFound,
                $"Step '{stepId}' was not found.");
        }

        if (IsTerminal(step))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepCannotDelete,
                "The terminal Complete step cannot be deleted by the list editor.",
                step);
        }

        if (step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.LinearSequenceRequired,
                "Branch steps cannot be deleted from a non-linear sequence yet.",
                step);
        }

        // shortcut: a link that would point back at its own step is rejected instead of choosing a new path; revisit with the branch delete unit.
        List<SequenceStepDefinition> incoming = definition.Steps
            .Where(other => !ReferenceEquals(other, step)
                && string.Equals(other.NextStepId, step.Id, StringComparison.Ordinal))
            .ToList();
        if (string.Equals(step.NextStepId, step.Id, StringComparison.Ordinal)
            || incoming.Any(other => string.Equals(other.Id, step.NextStepId, StringComparison.Ordinal)))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.DeleteWouldCreateSelfLink,
                "Deleting this step would make a step link to itself.",
                step);
        }

        foreach (SequenceStepDefinition other in incoming)
        {
            other.NextStepId = step.NextStepId;
        }

        foreach (SequenceStepDefinition other in definition.Steps)
        {
            if (string.Equals(other.ErrorStepId, step.Id, StringComparison.Ordinal)) other.ErrorStepId = null;
            if (string.Equals(other.FailureStepId, step.Id, StringComparison.Ordinal)) other.FailureStepId = null;
        }

        definition.Steps.Remove(step);
        return SequenceEditResult.Accepted($"Deleted step '{step.Id}'.", step);
    }

    public SequenceEditResult Move(
        SequenceDefinition? definition,
        string? stepId,
        int offset)
    {
        SequenceEditResult? precondition = ValidateLinearDefinition(definition);
        if (precondition is not null)
        {
            return precondition;
        }

        int currentIndex = definition!.Steps.FindIndex(item =>
            string.Equals(item.Id, stepId, StringComparison.Ordinal));
        if (currentIndex < 0)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.StepNotFound,
                $"Step '{stepId}' was not found.");
        }

        SequenceStepDefinition step = definition.Steps[currentIndex];
        if (IsTerminal(step))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepCannotMove,
                "The terminal Complete step remains last in the list editor.",
                step);
        }

        int targetIndex = currentIndex + offset;
        int lastEditableIndex = definition.Steps.Count - 2;
        if (targetIndex < 0 || targetIndex > lastEditableIndex)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.MoveOutsideSequence,
                "The step is already at the requested list boundary.",
                step);
        }

        definition.Steps.RemoveAt(currentIndex);
        definition.Steps.Insert(targetIndex, step);
        RebuildLinearTransitions(definition.Steps);
        return SequenceEditResult.Accepted($"Moved step '{step.Id}'.", step);
    }

    /// <summary>
    /// spec5 7.3 추가 위치: 연결이 있는 공정(분기 · 판정 실패 연결)에서 앵커 뒤에 넣는다. 새 스텝.next = 앵커(또는 고른 분기 경로)의 기존 연결,
    /// 그 연결은 새 스텝을 가리키게 바꾼다. 앵커가 판정 분기면 OK(next) 또는 NG(failure) 경로를 골라야 한다. 목록 순서는 화면 표시용이다.
    /// 한 줄 공정은 기존 <see cref="InsertAfter"/>를 쓴다.
    /// </summary>
    public SequenceEditResult InsertAfterKeepingLinks(
        SequenceDefinition? definition,
        string? afterStepId,
        SequenceStepDefinition? step,
        SequenceInsertBranchPath branchPath = SequenceInsertBranchPath.None)
    {
        SequenceEditResult? precondition = ValidateInsertStep(definition, step);
        if (precondition is not null)
        {
            return precondition;
        }

        var steps = definition!.Steps;
        int index = steps.FindIndex(item => string.Equals(item.Id, afterStepId, StringComparison.Ordinal));
        if (index < 0)
        {
            return SequenceEditResult.Rejected(SequenceEditErrorCode.StepNotFound, $"Step '{afterStepId}' was not found.");
        }

        SequenceStepDefinition anchor = steps[index];
        if (IsTerminal(anchor))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepCannotMove,
                "A step cannot be inserted after the terminal Complete step.",
                step);
        }

        int insertIndex = index + 1;
        if (anchor.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)
        {
            if (branchPath == SequenceInsertBranchPath.None)
            {
                return SequenceEditResult.Rejected(
                    SequenceEditErrorCode.BranchPathRequired,
                    "Choose the OK or NG path to insert after the branch.",
                    step);
            }

            // spec5:880 기존 연결이 비어 있으면 배열상 다음 스텝(없으면 END)을 명시해 이어받는다. null로 두면 OK 쪽 스텝으로 흘러간다.
            string? oldTarget = (branchPath == SequenceInsertBranchPath.Ok ? anchor.NextStepId : anchor.FailureStepId)
                ?? (index + 1 < steps.Count ? steps[index + 1].Id : null);
            step!.NextStepId = oldTarget;
            if (branchPath == SequenceInsertBranchPath.Ok) anchor.NextStepId = step.Id;
            else anchor.FailureStepId = step.Id;
            int targetIndex = steps.FindIndex(item => string.Equals(item.Id, oldTarget, StringComparison.Ordinal));
            if (branchPath == SequenceInsertBranchPath.Ng && targetIndex > index) insertIndex = targetIndex;
        }
        else
        {
            // ErrorStepId는 오류 경로라 그대로 둔다(spec5 7.3은 정상 흐름 연결만 옮긴다).
            string? oldNext = anchor.NextStepId ?? (index + 1 < steps.Count ? steps[index + 1].Id : null);
            step!.NextStepId = oldNext;
            // 판정 대기는 실패 연결이 성공 연결과 같다(FailThroughToNext). 같은 다음 스텝을 가리키면 두 연결 모두 새 스텝으로 잇는다.
            if (string.Equals(anchor.FailureStepId, oldNext, StringComparison.Ordinal)) anchor.FailureStepId = step.Id;
            anchor.NextStepId = step.Id;
        }

        // 조건 분기는 OK/NG 연결이 모두 필요하다. 새로 넣은 분기는 두 경로가 같은 다음 스텝으로 이어지게 시작한다(경로별 스텝은 이후 경로를 골라 넣는다).
        if (step!.Action is SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange && string.IsNullOrWhiteSpace(step.FailureStepId)) step.FailureStepId = step.NextStepId;

        DefaultLoopBack(step, anchor);

        steps.Insert(insertIndex, step);
        return SequenceEditResult.Accepted($"Inserted step '{step.Id}'.", step);
    }

    /// <summary>
    /// spec5:360 "맨 앞(#01 앞)": 새 스텝을 목록 맨 앞에 넣고 그 next를 옛 첫 스텝으로 잇는다. 다른 연결은 건드리지 않는다.
    /// 한 줄 공정과 연결이 있는 공정 모두 같은 규칙이다(둘 다 종료 스텝이 있어야 한다).
    /// </summary>
    public SequenceEditResult InsertAtFront(
        SequenceDefinition? definition,
        SequenceStepDefinition? step)
    {
        SequenceEditResult? precondition = ValidateInsertStep(definition, step);
        if (precondition is not null)
        {
            return precondition;
        }

        var steps = definition!.Steps;
        step!.NextStepId = steps[0].Id;
        steps.Insert(0, step);
        return SequenceEditResult.Accepted($"Inserted step '{step.Id}'.", step);
    }

    /// <summary>Defaults a newly inserted inspection only. A null result requires the author to choose an unambiguous lane.</summary>
    public static string? DefaultInspectionFailureTarget(SequenceDefinition definition, string inspectionId)
    {
        var steps = definition.Steps;
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int at = 0; at < steps.Count; at++)
        {
            var step = steps[at];
            if (step is null || string.IsNullOrWhiteSpace(step.Id) || !byId.TryAdd(step.Id, at)) return null;
        }
        if (!byId.TryGetValue(inspectionId, out int index)) return null;
        string? Next(int at) => steps[at].NextStepId ?? steps.ElementAtOrDefault(at + 1)?.Id;
        string? next = Next(index);
        if (next is null) return null;
        // The aggregate verdict owns NG routing when the new result feeds it directly.
        if (steps.FirstOrDefault(step => step.Id == next)?.Action == SequenceStepAction.BranchInspection) return next;

        // A neighbouring authored inspection describes the same machine state more precisely than an earlier verdict.
        // Across a machine command, use it only to detect conflicting routes: a released product may need another NG pickup path.
        var following = new HashSet<string>(StringComparer.Ordinal);
        string? follow = next;
        string? laterNg = null;
        bool crossedCommand = false;
        while (follow is not null && following.Add(follow) && byId.TryGetValue(follow, out int followIndex))
        {
            var step = steps[followIndex];
            if (step.Action == SequenceStepAction.BranchInspection)
            {
                if (!crossedCommand) return next;
                laterNg = step.FailureStepId;
                break;
            }
            if (step.Action == SequenceStepAction.WaitVisionResult && step.FailureStepId is { } authoredNg && authoredNg != Next(followIndex))
            {
                if (!crossedCommand) return byId.TryGetValue(authoredNg, out int ngIndex) && ngIndex > index ? authoredNg : null;
                laterNg = authoredNg;
                break;
            }
            if (IsTerminal(step)) break;
            if (step.Action is not (SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult or SequenceStepAction.Delay)) crossedCommand = true;
            follow = Next(followIndex);
        }
        int Distance(string? start, string? blockedFrom = null, string? blockedTo = null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<(string? Id, int Distance)>();
            pending.Enqueue((start, 0));
            while (pending.Count > 0)
            {
                var item = pending.Dequeue();
                if (item.Id is null || !seen.Add(item.Id) || !byId.TryGetValue(item.Id, out int at)) continue;
                if (at == index) return item.Distance;
                var step = steps[at];
                if (IsTerminal(step)) continue;
                foreach (var target in new[] { Next(at), step.FailureStepId, step.ErrorStepId })
                    if (step.Id != blockedFrom || target != blockedTo) pending.Enqueue((target, item.Distance + 1));
            }
            return int.MaxValue;
        }

        int nearest = int.MaxValue;
        string? failure = null;
        bool hasSplit = false;
        for (int at = 0; at < steps.Count; at++)
        {
            var step = steps[at];
            if (at == index || step.Action is not (SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)) continue;
            if (step.Action == SequenceStepAction.WaitVisionResult && step.FailureStepId is null) continue;
            string? ok = Next(at);
            if (ok == step.FailureStepId) continue;
            hasSplit = true;
            // A signal's false route is not an inspection NG route.
            if (step.Action is SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange) continue;
            // Authored routes must go forward; a later branch cannot own this insertion.
            if (at > index) continue;
            int okDistance = Distance(ok), ngDistance = Distance(step.FailureStepId);
            int distance = Math.Min(okDistance, ngDistance);
            if (distance == int.MaxValue || distance > nearest) continue;
            string? candidate = ngDistance < int.MaxValue && okDistance == int.MaxValue
                    && Distance(steps[0].Id, step.Id, step.FailureStepId) == int.MaxValue ? next
                : okDistance < int.MaxValue && ngDistance == int.MaxValue
                    && Distance(steps[0].Id, step.Id, ok) == int.MaxValue
                    && step.FailureStepId is { } ng && byId.TryGetValue(ng, out int ngIndex) && ngIndex > index ? ng
                : null;
            if (candidate != next && laterNg is not null && candidate != laterNg) candidate = null;
            failure = distance == nearest && failure != candidate ? null : candidate;
            nearest = distance;
        }
        // Keep the existing fail-through policy for a sequence without a separate verdict lane.
        return nearest == int.MaxValue ? hasSplit ? null : next : failure;
    }

    public static bool IsStrictLinear(SequenceDefinition? definition)
    {
        if (definition?.Steps is not { Count: > 0 } steps
            || !IsTerminal(steps[^1])
            || steps.Take(steps.Count - 1).Any(IsTerminal))
        {
            return false;
        }

        for (var index = 0; index < steps.Count; index++)
        {
            SequenceStepDefinition step = steps[index];
            if (!string.IsNullOrWhiteSpace(step.ErrorStepId)
                || !string.IsNullOrWhiteSpace(step.FailureStepId))
            {
                return false;
            }

            string? expectedNext = index + 1 < steps.Count ? steps[index + 1].Id : null;
            if (!string.IsNullOrWhiteSpace(step.NextStepId)
                && !string.Equals(step.NextStepId, expectedNext, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Keeps editable authored fields compatible with the selected step action
    /// and the currently available project targets.
    /// </summary>
    public static void NormalizeStep(
        SequenceStepDefinition definition,
        SequenceStepTemplateCatalog templateCatalog,
        IReadOnlyList<SequenceAuthoringTarget> authoringTargets)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(templateCatalog);
        ArgumentNullException.ThrowIfNull(authoringTargets);

        if (definition.Action == SequenceStepAction.Complete)
        {
            definition.TargetId = string.Empty;
            definition.Parameter = string.Empty;
            definition.TimeoutMs = 0;
            definition.NextStepId = null;
            definition.ErrorStepId = null;
            definition.FailureStepId = null;
            return;
        }

        IReadOnlyList<SequenceAuthoringTarget> targets = templateCatalog.GetTargets(
            definition.Action,
            authoringTargets);
        bool usesWorkpieceTarget = definition.Action is
            SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece;
        if (usesWorkpieceTarget)
        {
            definition.TargetId = string.Empty;
        }
        else if (targets.Count == 0)
        {
            definition.TargetId = string.Empty;
        }
        else if (!targets.Any(target =>
                     string.Equals(target.Id, definition.TargetId, StringComparison.Ordinal)))
        {
            definition.TargetId = targets[0].Id;
        }

        IReadOnlyList<string> parameterOptions = templateCatalog.GetParameterOptions(definition.Action);
        if (parameterOptions.Count != 0
            && !parameterOptions.Contains(definition.Parameter, StringComparer.OrdinalIgnoreCase))
        {
            definition.Parameter = parameterOptions[0];
        }

        if (definition.Action == SequenceStepAction.MoveAxis
            && (!double.TryParse(
                    definition.Parameter,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double position)
                || !double.IsFinite(position)))
        {
            definition.Parameter = FindDefaultParameter(definition.TargetId, targets) ?? "0";
        }

        if (definition.Action == SequenceStepAction.TriggerCamera
            && string.IsNullOrWhiteSpace(definition.Parameter))
        {
            definition.Parameter = "default";
        }

        if (definition.Action is not (SequenceStepAction.TriggerCamera
            or SequenceStepAction.FeedWorkpiece
            or SequenceStepAction.EjectWorkpiece))
        {
            definition.WorkpieceComponentId = null;
        }

        if (definition.Action is SequenceStepAction.Delay
            or SequenceStepAction.SetSignal
            or SequenceStepAction.TriggerCamera
            or SequenceStepAction.FeedWorkpiece
            or SequenceStepAction.EjectWorkpiece
            or SequenceStepAction.CallSubsequence)
        {
            definition.TimeoutMs = 0;
        }
        if (definition.Action == SequenceStepAction.MoveAxis && !definition.WaitForAxisCompletion) definition.TimeoutMs = 0;
        if (definition.Action != SequenceStepAction.MoveAxis) definition.WaitForAxisCompletion = false;
        if (definition.Action != SequenceStepAction.EjectUnitWorkpiece) definition.EjectionDelayMilliseconds = 0;
        if (definition.Action != SequenceStepAction.TransferUnitWorkpiece) definition.WaitForHandoffAcknowledgement = false;
        if (definition.Action != SequenceStepAction.TriggerCamera || definition.ScanSign is not (-1 or 1)) definition.ScanSign = 0;

        if (definition.Action is SequenceStepAction.WaitAxisDone
            or SequenceStepAction.WaitVisionResult
            or SequenceStepAction.FeedWorkpiece
            or SequenceStepAction.EjectWorkpiece
            or SequenceStepAction.CallSubsequence)
        {
            definition.Parameter = string.Empty;
        }

        if (definition.Action == SequenceStepAction.WaitVisionResult && definition.TimeoutMs <= 0)
        {
            definition.TimeoutMs = 1000;
        }

        if (definition.Action is not (SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.Loop or SequenceStepAction.CorrectPose or SequenceStepAction.BranchAnalogRange))
        {
            definition.FailureStepId = null;
        }
        if (definition.Action != SequenceStepAction.TransferUnitWorkpiece) definition.DestinationUnitId = null;
        if (definition.Action != SequenceStepAction.MarkWorkpiece) definition.MarkText = null;
        if (definition.Action != SequenceStepAction.CorrectPose) { definition.CorrectionCaptureStepId = null; definition.MaxCorrections = null; }
        if (definition.Action != SequenceStepAction.WaitSignal) Extensions.SequenceStepHandlers.ClearWaitOptions(definition);
        if (definition.Action is not (SequenceStepAction.MoveAxis or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece
            or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece)) definition.MaterialPositionId = null;
        if (definition.Action is SequenceStepAction.MarkWorkpiece or SequenceStepAction.CorrectPose) definition.Parameter = string.Empty;
        if (definition.Action == SequenceStepAction.MarkWorkpiece) definition.TimeoutMs = 0;
        if (definition.Action == SequenceStepAction.CorrectPose && definition.TimeoutMs <= 0) definition.TimeoutMs = 5000;
        if (definition.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.BranchInspection) definition.Parameter = string.Empty;
        if (definition.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.TransferUnitWorkpiece && definition.TimeoutMs <= 0) definition.TimeoutMs = 30000;
        if (definition.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.Loop or SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.BranchAnalogRange) definition.TimeoutMs = 0;
        if (definition.Action == SequenceStepAction.WaitAnalogRange && definition.TimeoutMs <= 0) definition.TimeoutMs = 5000;
        if (definition.Action == SequenceStepAction.EjectUnitWorkpiece && definition.Parameter is not ("auto" or "OK" or "NG" or "uninspected")) definition.Parameter = "auto";
    }

    public static string? FindDefaultParameter(
        string? targetId,
        IReadOnlyList<SequenceAuthoringTarget> authoringTargets)
    {
        ArgumentNullException.ThrowIfNull(authoringTargets);
        return authoringTargets.FirstOrDefault(target =>
            string.Equals(target.Id, targetId, StringComparison.Ordinal))?.DefaultParameter;
    }

    private static SequenceEditResult? ValidateLinearEdit(
        SequenceDefinition? definition,
        SequenceStepDefinition? step)
    {
        SequenceEditResult? definitionError = ValidateLinearDefinition(definition);
        if (definitionError is not null)
        {
            return definitionError;
        }

        return ValidateNewStep(definition, step);
    }

    // 연결이 있는 공정용: 한 줄 조건(IsStrictLinear)만 빼고 ValidateLinearEdit와 같다.
    private static SequenceEditResult? ValidateInsertStep(
        SequenceDefinition? definition,
        SequenceStepDefinition? step)
    {
        if (definition is null)
        {
            return SequenceEditResult.Rejected(SequenceEditErrorCode.DefinitionRequired, "A sequence definition is required.");
        }

        if (definition.Steps.Count == 0 || !IsTerminal(definition.Steps[^1]))
        {
            return SequenceEditResult.Rejected(SequenceEditErrorCode.TerminalStepRequired, "The list editor requires a final Complete step.");
        }

        return ValidateNewStep(definition, step);
    }

    private static SequenceEditResult? ValidateNewStep(
        SequenceDefinition? definition,
        SequenceStepDefinition? step)
    {
        if (step is null)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.StepRequired,
                "A step definition is required.");
        }

        if (string.IsNullOrWhiteSpace(step.Id))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.StepIdRequired,
                "The new step requires a stable id.",
                step);
        }

        if (definition!.Steps.Any(item => string.Equals(item.Id, step.Id, StringComparison.Ordinal)))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.DuplicateStepId,
                $"Step id '{step.Id}' already exists.",
                step);
        }

        if (IsTerminal(step))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepRequired,
                "The existing terminal Complete step is retained; add a non-terminal step.",
                step);
        }

        if (!string.IsNullOrWhiteSpace(step.ErrorStepId)
            || !string.IsNullOrWhiteSpace(step.FailureStepId))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.LinearSequenceRequired,
                "A new list step cannot introduce an error or failure branch during insertion.",
                step);
        }

        return null;
    }

    private static SequenceEditResult? ValidateLinearDefinition(SequenceDefinition? definition)
    {
        if (definition is null)
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.DefinitionRequired,
                "A sequence definition is required.");
        }

        if (definition.Steps.Count == 0 || !IsTerminal(definition.Steps[^1]))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.TerminalStepRequired,
                "The list editor requires a final Complete step.");
        }

        if (!IsStrictLinear(definition))
        {
            return SequenceEditResult.Rejected(
                SequenceEditErrorCode.LinearSequenceRequired,
                "Structural list edits require one linear success path without error/failure branches.");
        }

        return null;
    }

    // spec5:884 반복은 바로 앞 스텝으로 되돌아가도록 시작한다. 앞 스텝이 없으면(첫 스텝) 비워 두고 사용자가 고른다.
    private static void DefaultLoopBack(SequenceStepDefinition step, SequenceStepDefinition? previous)
    {
        if (step.Action == SequenceStepAction.Loop && string.IsNullOrWhiteSpace(step.FailureStepId) && previous is not null) step.FailureStepId = previous.Id;
    }

    private static void RebuildLinearTransitions(IReadOnlyList<SequenceStepDefinition> steps)
    {
        for (var index = 0; index < steps.Count; index++)
        {
            SequenceStepDefinition step = steps[index];
            step.NextStepId = IsTerminal(step)
                ? null
                : steps[index + 1].Id;
        }
    }

    private static bool IsTerminal(SequenceStepDefinition step) =>
        step.Action is SequenceStepAction.Complete or SequenceStepAction.None;
}
