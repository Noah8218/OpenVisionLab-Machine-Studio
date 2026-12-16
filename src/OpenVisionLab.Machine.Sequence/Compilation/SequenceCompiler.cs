using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Compilation;

public sealed class SequenceCompiler
{
    public SequenceCompilationResult Compile(
        SequenceDefinition? definition,
        SequenceCompilationTargets? targets = null,
        int repeatCount = 1)
    {
        if (definition is null)
        {
            return Failure(SequenceCompilationErrorCode.DefinitionRequired, null, "Sequence definition is required.");
        }

        var errors = new List<SequenceCompilationError>();
        if (repeatCount is < 1 or > 100)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, null, "Unit repeat count must be between 1 and 100.");
        }
        if (definition.UnitId is { } unitId && (string.IsNullOrWhiteSpace(unitId) || targets is not null && !targets.ContainsUnit(unitId)))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, null, $"Sequence unit '{unitId}' is not declared.");
        }
        if (string.IsNullOrWhiteSpace(definition.Id))
        {
            AddError(errors, SequenceCompilationErrorCode.SequenceIdRequired, null, "Sequence id is required.");
        }
        if (definition.WatchdogTimeoutMs < 0)
        {
            AddError(
                errors,
                SequenceCompilationErrorCode.InvalidWatchdogTimeout,
                null,
                "Sequence watchdogTimeoutMs cannot be negative; use 0 for unlimited execution.");
        }

        if (definition.Steps is null || definition.Steps.Count == 0)
        {
            AddError(errors, SequenceCompilationErrorCode.NoSteps, null, "Sequence must contain at least one step.");
            return new SequenceCompilationResult(null, errors.AsReadOnly());
        }

        var sourceSteps = definition.Steps;
        var knownStepIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sourceSteps)
        {
            if (source is null || string.IsNullOrWhiteSpace(source.Id))
            {
                AddError(errors, SequenceCompilationErrorCode.StepIdRequired, source?.Id, "Every sequence step requires an id.");
                continue;
            }

            if (!knownStepIds.Add(source.Id))
            {
                AddError(errors, SequenceCompilationErrorCode.DuplicateStepId, source.Id, $"Step id '{source.Id}' is duplicated.");
            }
        }

        var compiledSteps = new List<CompiledSequenceStep>(sourceSteps.Count);
        for (var index = 0; index < sourceSteps.Count; index++)
        {
            var source = sourceSteps[index];
            if (source is null || string.IsNullOrWhiteSpace(source.Id))
            {
                continue;
            }

            var nextStepId = NormalizeId(source.NextStepId);
            var errorStepId = NormalizeId(source.ErrorStepId);
            var failureStepId = NormalizeId(source.FailureStepId);
            var actionName = OpenVisionLab.Machine.Core.Kinds.OpenEnum<SequenceStepAction>.NameOf(source.Action);
            var isComplete = string.Equals(actionName, "Complete", StringComparison.Ordinal)
                || source.Action == SequenceStepAction.None;
            var isWaitVisionResult = source.Action is SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.Loop or SequenceStepAction.CorrectPose or SequenceStepAction.BranchAnalogRange;

            if (source.Action == SequenceStepAction.CorrectPose && !sourceSteps.Take(index).Any(candidate => candidate.Id == source.CorrectionCaptureStepId
                && candidate.Action == SequenceStepAction.TriggerCamera && candidate.TargetId == source.TargetId))
                AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Pose correction requires an earlier capture step of the same camera.");

            if (isComplete)
            {
                if (nextStepId is not null || errorStepId is not null || failureStepId is not null)
                {
                    AddError(errors, SequenceCompilationErrorCode.CompleteStepHasTransition, source.Id, "Complete step cannot declare a transition.");
                }
            }
            else if (nextStepId is null)
            {
                nextStepId = index + 1 < sourceSteps.Count ? NormalizeId(sourceSteps[index + 1]?.Id) : null;
                if (nextStepId is null)
                {
                    AddError(errors, SequenceCompilationErrorCode.MissingSuccessor, source.Id, "Non-terminal step requires a successor.");
                }
            }

            ValidateTransitionTarget(source.Id, nextStepId, knownStepIds, SequenceCompilationErrorCode.NextStepNotFound, "next", errors);
            ValidateTransitionTarget(source.Id, errorStepId, knownStepIds, SequenceCompilationErrorCode.ErrorStepNotFound, "error", errors);
            ValidateTransitionTarget(source.Id, failureStepId, knownStepIds, SequenceCompilationErrorCode.FailureStepNotFound, "failure", errors);

            if (isWaitVisionResult && failureStepId is null)
            {
                AddError(errors, SequenceCompilationErrorCode.FailureStepRequired, source.Id, $"{actionName} requires failureStepId.");
            }
            else if (!isWaitVisionResult && failureStepId is not null)
            {
                AddError(errors, SequenceCompilationErrorCode.FailureStepNotAllowed, source.Id, "This step does not support an alternate result path.");
            }

            // 반복의 failureStepId는 되돌아갈 스텝이다. 배열에서 반복 스텝보다 앞에 있어야 한다.
            if (source.Action == SequenceStepAction.Loop && failureStepId is not null && knownStepIds.Contains(failureStepId)
                && sourceSteps.FindIndex(item => string.Equals(item?.Id, failureStepId, StringComparison.Ordinal)) >= index)
            {
                AddError(errors, SequenceCompilationErrorCode.FailureStepNotFound, source.Id, "Loop must return to a step before the loop step.");
            }

            ValidateExpectedStateCheckpoint(source, errors);
            if (source.ArrayMove is { } grid)
            {
                int loopIndex = sourceSteps.FindIndex(s => s?.Id == grid.LoopId && s.Action == SequenceStepAction.Loop);
                int first = loopIndex > index ? sourceSteps.FindIndex(s => s?.Id == sourceSteps[loopIndex].FailureStepId) : -1;
                if (source.Action != SequenceStepAction.MoveAxis || source.MaterialPositionId is not null ||
                    first < 0 || first > index || grid.Columns is < 1 or > 1000 || !double.IsFinite(grid.Pitch) ||
                    !int.TryParse(sourceSteps[loopIndex].Parameter, out int count) || count % grid.Columns != 0)
                    AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "Array motion requires a containing loop and a complete grid.");
            }

            var compiled = CompileStep(source, actionName, nextStepId, errorStepId, failureStepId, targets, errors, definition.UnitId);
            if (compiled is not null)
            {
                if (source.AdditionalSignals is { Count: > 0 } conditions)
                {
                    var signals = new List<ProcessSignal>();
                    switch (compiled)
                    {
                        case WaitSignalStep wait when !Extensions.SequenceStepHandlers.HasWaitOptions(source):
                            signals.Add(new(wait.SignalId, wait.ExpectedValue));
                            break;
                        case IfSignalStep branch:
                            signals.Add(new(branch.SignalId, branch.ExpectedValue));
                            break;
                        case LoopStep:
                            break;
                        default:
                            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "This step cannot combine signal conditions.");
                            break;
                    }
                    var ids = signals.Select(signal => signal.SignalId).ToHashSet(StringComparer.Ordinal);
                    foreach (var signal in conditions)
                    {
                        if (string.IsNullOrWhiteSpace(signal?.SignalId) || !ids.Add(signal.SignalId))
                        {
                            AddError(errors, SequenceCompilationErrorCode.UnknownSignal, source.Id, "Each condition requires a distinct signal.");
                            continue;
                        }
                        ValidateReadableDigitalSignal(source.Id, signal.SignalId, targets, errors);
                        signals.Add(signal);
                    }
                    compiled = compiled with { Signals = signals.AsReadOnly(), AnySignal = source.AnySignal };
                }
                compiledSteps.Add(compiled);
            }
        }

        if (errors.Count != 0 || compiledSteps.Count != sourceSteps.Count)
        {
            return new SequenceCompilationResult(null, errors.AsReadOnly());
        }

        return new SequenceCompilationResult(
            new CompiledSequence(
                definition.Id,
                definition.Name,
                TimeSpan.FromMilliseconds(definition.WatchdogTimeoutMs),
                compiledSteps.AsReadOnly(), definition.UnitId, repeatCount),
            Array.Empty<SequenceCompilationError>());
    }

    private static CompiledSequenceStep? CompileStep(
        SequenceStepDefinition source,
        string actionName,
        string? nextStepId,
        string? errorStepId,
        string? failureStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors,
        string? unitId)
    {
        var name = string.IsNullOrWhiteSpace(source.Name) ? source.Id : source.Name;

        if (source.Action != SequenceStepAction.WaitSignal && Extensions.SequenceStepHandlers.HasWaitOptions(source))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Extended inputs are only valid for WaitSignal.");
        if (source.MaterialPositionId is not null && (string.IsNullOrWhiteSpace(source.MaterialPositionId) || source.Action is not (SequenceStepAction.MoveAxis
            or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece)))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Material position requires an axis or material operation.");

        if (!string.IsNullOrWhiteSpace(source.WorkpieceComponentId)
            && actionName is not (nameof(SequenceStepAction.TriggerCamera)
                or nameof(SequenceStepAction.FeedWorkpiece)
                or nameof(SequenceStepAction.EjectWorkpiece)))
        {
            AddError(
                errors,
                SequenceCompilationErrorCode.UnexpectedWorkpieceComponentId,
                source.Id,
                "workpieceComponentId is only valid for TriggerCamera, FeedWorkpiece, or EjectWorkpiece.");
            return null;
        }

        if (source.WaitForHandoffAcknowledgement && source.Action != SequenceStepAction.TransferUnitWorkpiece)
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "Handoff acknowledgement waiting is only valid for material transfer.");
            return null;
        }

        return actionName switch
        {
            "WaitSignal" => CompileWaitSignal(source, name, nextStepId, errorStepId, targets, errors),
            "SetSignal" => CompileSetSignal(source, name, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.SetChannel) => CompileSetSignal(source, name, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.MoveAxis) => CompileMoveAxis(source, name, nextStepId, errorStepId, targets, errors),
            "WaitAxisDone" => CompileWaitAxisDone(source, name, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.TriggerCamera) => CompileTriggerCamera(source, name, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.FeedWorkpiece) => CompileWorkpieceOperation(source, name, SequenceStepAction.FeedWorkpiece, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.EjectWorkpiece) => CompileWorkpieceOperation(source, name, SequenceStepAction.EjectWorkpiece, nextStepId, errorStepId, targets, errors),
            "WaitVisionResult" => CompileWaitVisionResult(source, name, nextStepId, errorStepId, failureStepId, targets, errors),
            nameof(SequenceStepAction.CallSubsequence) => CompileCallSubsequence(source, name, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.Wait) => CompileLegacyWait(source, name, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.Delay) => CompileDelay(source, name, nextStepId, errorStepId, errors),
            nameof(SequenceStepAction.FeedUnitWorkpiece) or nameof(SequenceStepAction.ReceiveUnitWorkpiece)
                or nameof(SequenceStepAction.TransferUnitWorkpiece) or nameof(SequenceStepAction.EjectUnitWorkpiece)
                => CompileUnitOperation(source, name, unitId, nextStepId, errorStepId, targets, errors),
            nameof(SequenceStepAction.Loop) => CompileLoop(source, name, nextStepId, errorStepId, failureStepId, errors),
            nameof(SequenceStepAction.IfSignal) => CompileIfSignal(source, name, nextStepId, errorStepId, failureStepId, targets, errors),
            nameof(SequenceStepAction.BranchInspection) => CompileInspectionBranch(source, name, unitId, nextStepId, errorStepId, failureStepId, targets, errors),
            "Complete" => CompileComplete(source, name, errors),
            nameof(SequenceStepAction.None) => CompileComplete(source, name, errors),
            // 코어 switch에 없는 종류는 등록된 모듈의 단계 처리기가 맡는다.
            _ when Extensions.SequenceStepHandlers.TryGet(source.Action, out var handler) =>
                handler.Compile(new Extensions.SequenceStepCompileContext(source, name, unitId, nextStepId, errorStepId, failureStepId, targets, errors)),
            _ when Extensions.AcquisitionRequiredStep.Handles(source.Action) =>
                new Extensions.AcquisitionRequiredStep(source.Id, name, source.Action, nextStepId, failureStepId),
            _ => Unsupported(source, errors)
        };
    }

    /// <summary>
    /// Compatibility entry point; composition graph validation lives in
    /// <see cref="SequenceCompositionValidator"/>.
    /// </summary>
    public static IReadOnlyList<SequenceCompositionError> ValidateComposition(
        IEnumerable<CompiledSequence> sequences) =>
        SequenceCompositionValidator.Validate(sequences);

    private static void ValidateExpectedStateCheckpoint(
        SequenceStepDefinition source,
        List<SequenceCompilationError> errors)
    {
        bool hasTarget = !string.IsNullOrWhiteSpace(source.ExpectedTargetId);
        bool hasState = !string.IsNullOrWhiteSpace(source.ExpectedState);
        if (hasState && !hasTarget)
        {
            AddError(
                errors,
                SequenceCompilationErrorCode.ExpectedTargetIdRequired,
                source.Id,
                "expectedTargetId is required when expectedState is set.");
        }
        if (hasTarget && !hasState)
        {
            AddError(
                errors,
                SequenceCompilationErrorCode.ExpectedStateRequired,
                source.Id,
                "expectedState is required when expectedTargetId is set.");
        }
    }

    private static CompiledSequenceStep? CompileWaitSignal(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var targetId = RequireTarget(source, errors);
        var expectedValue = ParseBoolean(source, errors);
        var timeout = ParseWaitTimeout(source, errors);
        if (targetId is not null)
        {
            ValidateReadableDigitalSignal(source.Id, targetId, targets, errors);
        }

        if (targetId is null || !expectedValue.HasValue || !timeout.HasValue) return null;
        var step = new WaitSignalStep(source.Id, name, targetId, expectedValue.Value, nextStepId, errorStepId, timeout.Value);
        if (!Extensions.SequenceStepHandlers.HasWaitOptions(source)) return step;
        if (Extensions.SequenceStepHandlers.WaitSignal is not { } extension) return step with { MissingExtension = true };
        var context = new Extensions.SequenceStepCompileContext(source, name, null, nextStepId, errorStepId, null, targets, errors);
        return step with { Condition = extension.Compile(context, step) };
    }

    private static CompiledSequenceStep? CompileIfSignal(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        string? failureStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var targetId = RequireTarget(source, errors);
        var expectedValue = ParseBoolean(source, errors);
        ValidateNoTimeout(source, errors);
        if (targetId is not null) ValidateReadableDigitalSignal(source.Id, targetId, targets, errors);

        return targetId is not null && expectedValue.HasValue && failureStepId is not null
            ? new IfSignalStep(source.Id, name, targetId, expectedValue.Value, failureStepId, nextStepId, errorStepId)
            : null;
    }

    private static CompiledSequenceStep? CompileLoop(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        string? failureStepId,
        List<SequenceCompilationError> errors)
    {
        // spec5 1875: 반복 횟수는 1~1000 정수.
        bool validCount = int.TryParse(source.Parameter, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count) && count is >= 1 and <= 1000;
        if (!validCount) AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, source.Id, "Loop count must be an integer between 1 and 1000.");
        if (!string.IsNullOrWhiteSpace(source.TargetId)) AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Loop does not accept a target.");
        ValidateNoTimeout(source, errors);
        return validCount && string.IsNullOrWhiteSpace(source.TargetId) && source.TimeoutMs == 0 && failureStepId is not null
            ? new LoopStep(source.Id, name, count, failureStepId, nextStepId, errorStepId) : null;
    }

    private static CompiledSequenceStep? CompileSetSignal(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var targetId = RequireTarget(source, errors);
        var value = ParseBoolean(source, errors);
        var timeout = ParseWaitTimeout(source, errors); // 장치 응답 대기 시간(0 = 기다리지 않음)
        if (targetId is not null)
        {
            ValidateWritableDigitalSignal(source.Id, targetId, targets, errors);
            if (source.TimeoutMs != 0 && targets?.IsResponselessSignal(targetId) == true)
            {
                AddError(errors, SequenceCompilationErrorCode.InvalidTimeout, source.Id, "Immediate step timeoutMs must be zero.");
                return null;
            }
        }

        return targetId is not null && value.HasValue && timeout.HasValue
            ? new SetSignalStep(source.Id, name, targetId, value.Value, nextStepId, errorStepId, timeout.Value)
            : null;
    }

    private static CompiledSequenceStep? CompileMoveAxis(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var targetId = RequireTarget(source, errors);
        var materialPositionId = NormalizeId(source.MaterialPositionId);
        var targetPosition = materialPositionId is null ? ParseFiniteDouble(source, errors) : 0d;
        var timeout = source.WaitForAxisCompletion ? ParseWaitTimeout(source, errors) : TimeSpan.Zero;
        if (!source.WaitForAxisCompletion) ValidateNoTimeout(source, errors);
        if (targetId is not null)
        {
            ValidateAxis(source.Id, targetId, targets, errors);
        }

        return targetId is not null && targetPosition.HasValue && timeout.HasValue && (source.WaitForAxisCompletion || source.TimeoutMs == 0)
            ? new MoveAxisStep(source.Id, name, targetId, targetPosition.Value, nextStepId, errorStepId, source.WaitForAxisCompletion, timeout.Value)
                { MaterialPositionId = materialPositionId, TeachingPositionName = materialPositionId is null ? source.TeachingPositionName : null, ArrayMove = source.ArrayMove }
            : null;
    }

    private static CompiledSequenceStep? CompileWaitAxisDone(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var targetId = RequireTarget(source, errors);
        if (!string.IsNullOrWhiteSpace(source.Parameter)
            && !string.Equals(source.Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "WaitAxisDone parameter must be empty or 'axisDone'.");
        }

        var timeout = ParseWaitTimeout(source, errors);
        if (targetId is not null)
        {
            ValidateAxis(source.Id, targetId, targets, errors);
        }

        return targetId is not null
            && timeout.HasValue
            && (string.IsNullOrWhiteSpace(source.Parameter) || string.Equals(source.Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase))
                ? new WaitAxisDoneStep(source.Id, name, targetId, nextStepId, errorStepId, timeout.Value)
                : null;
    }

    private static CompiledSequenceStep? CompileUnitOperation(SequenceStepDefinition source, string name, string? unitId, string? nextStepId,
        string? errorStepId, SequenceCompilationTargets? targets, List<SequenceCompilationError> errors)
    {
        int errorCount = errors.Count;
        bool transfer = source.Action == SequenceStepAction.TransferUnitWorkpiece;
        var materialPositionId = NormalizeId(source.MaterialPositionId);
        bool eject = source.Action == SequenceStepAction.EjectUnitWorkpiece;
        bool exitTarget = eject && unitId is not null && source.TargetId is not null && targets is not null && targets.ContainsExitPosition(source.TargetId, unitId);
        bool feedTarget = source.Action == SequenceStepAction.FeedUnitWorkpiece && unitId is not null
            && source.TargetId is { } feedId && targets?.ContainsFeedPosition(feedId, unitId) == true;
        if (string.IsNullOrWhiteSpace(unitId) || targets is not null && !targets.ContainsUnit(unitId))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Material steps require a declared owning unit.");
        if (transfer)
        {
            if (materialPositionId is null && (string.IsNullOrWhiteSpace(source.TargetId) || targets is not null && !targets.ContainsConveyor(source.TargetId)))
                AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Transfer requires an active-layout conveyor target.");
            if (string.IsNullOrWhiteSpace(source.DestinationUnitId) || source.DestinationUnitId == unitId
                || targets is not null && !targets.ContainsUnit(source.DestinationUnitId))
                AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Transfer requires a different declared destination unit.");
        }
        else if (eject && source.TargetId != unitId && !exitTarget)
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Ejection target must be its owning unit or one of its exit positions.");
        else if (!string.IsNullOrWhiteSpace(source.DestinationUnitId) || !eject && !feedTarget && source.TargetId != unitId)
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "The step target must match its owning unit and have no destination.");
        double? seconds = transfer && materialPositionId is null ? ParseFiniteDouble(source, errors) : eject ? source.EjectionDelayMilliseconds / 1000d : 0;
        if (source.EjectionDelayMilliseconds is < 0 or > 86400000 || !eject && source.EjectionDelayMilliseconds != 0)
            AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, source.Id, "Ejection delay is only valid for ejection, between 0 and 86400000 ms.");
        if (seconds is < 0 or > 86400)
            AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, source.Id, "Transfer duration must be between 0 and 86400 seconds.");
        if (eject && source.Parameter is not ("auto" or "OK" or "NG" or "uninspected"))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "Ejection route must be auto, OK, NG, or uninspected.");
        if (eject && source.Parameter == "uninspected" && !exitTarget
            && (targets is not null || string.IsNullOrWhiteSpace(source.TargetId) || source.TargetId == unitId))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Uninspected ejection requires a named exit owned by the unit.");
        if (!transfer && !eject && !string.IsNullOrWhiteSpace(source.Parameter))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "Feed and receive do not accept a parameter.");
        var timeout = ParseWaitTimeout(source, errors);
        return errorCount == errors.Count && seconds.HasValue && timeout.HasValue
            ? new UnitOperationStep(source.Id, name, source.Action, unitId!, source.DestinationUnitId, transfer && materialPositionId is null ? source.TargetId : null,
                eject ? source.Parameter : "", TimeSpan.FromSeconds(seconds.Value), nextStepId, errorStepId, timeout.Value, exitTarget ? source.TargetId : null)
                {
                    FeedPositionId = feedTarget ? source.TargetId : null,
                    MaterialPositionId = materialPositionId,
                    WaitForHandoffAcknowledgement = source.WaitForHandoffAcknowledgement
                } : null;
    }

    private static CompiledSequenceStep? CompileInspectionBranch(SequenceStepDefinition source, string name, string? unitId, string? nextStepId,
        string? errorStepId, string? failureStepId, SequenceCompilationTargets? targets, List<SequenceCompilationError> errors)
    {
        if (string.IsNullOrWhiteSpace(unitId) || source.TargetId != unitId || targets is not null && !targets.ContainsUnit(unitId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Inspection branch requires its declared owning unit.");
            return null;
        }
        if (!string.IsNullOrWhiteSpace(source.Parameter))
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "Inspection branch does not accept a parameter.");
        ValidateNoTimeout(source, errors);
        return failureStepId is not null && string.IsNullOrWhiteSpace(source.Parameter) && source.TimeoutMs == 0
            ? new BranchInspectionStep(source.Id, name, unitId, failureStepId, nextStepId, errorStepId) : null;
    }

    private static CompiledSequenceStep? CompileDelay(SequenceStepDefinition source, string name, string? nextStepId, string? errorStepId, List<SequenceCompilationError> errors)
    {
        double? seconds = ParseFiniteDouble(source, errors);
        if (seconds is < 0 or > 86400)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, source.Id, "Delay duration must be between 0 and 86400 seconds.");
            seconds = null;
        }
        if (!string.IsNullOrWhiteSpace(source.TargetId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Delay does not accept a target.");
        }
        ValidateNoTimeout(source, errors);
        return seconds.HasValue && string.IsNullOrWhiteSpace(source.TargetId) && source.TimeoutMs == 0
            ? new DelayStep(source.Id, name, TimeSpan.FromSeconds(seconds.Value), nextStepId, errorStepId) : null;
    }

    private static CompiledSequenceStep? CompileLegacyWait(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        return string.IsNullOrWhiteSpace(source.Parameter)
            || string.Equals(source.Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase)
                ? CompileWaitAxisDone(source, name, nextStepId, errorStepId, targets, errors)
                : CompileWaitSignal(source, name, nextStepId, errorStepId, targets, errors);
    }

    private static CompiledSequenceStep? CompileTriggerCamera(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var cameraId = RequireTarget(source, errors);
        var recipeId = source.Parameter?.Trim();
        var workpieceComponentId = string.IsNullOrWhiteSpace(source.WorkpieceComponentId)
            ? null
            : source.WorkpieceComponentId;
        if (string.IsNullOrWhiteSpace(recipeId))
        {
            AddError(errors, SequenceCompilationErrorCode.RecipeIdRequired, source.Id, "TriggerCamera requires a recipe id parameter.");
            recipeId = null;
        }

        ValidateNoTimeout(source, errors);
        if (source.ScanSign is not (-1 or 0 or 1))
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, source.Id, "TriggerCamera scanSign must be -1, 0 or 1.");
        }
        if (cameraId is not null)
        {
            ValidateCamera(source.Id, cameraId, targets, errors);
        }
        if (workpieceComponentId is not null)
        {
            ValidateWorkpieceComponent(source.Id, workpieceComponentId, targets, errors);
        }

        return cameraId is not null && recipeId is not null && source.TimeoutMs == 0 && source.ScanSign is -1 or 0 or 1
            ? new TriggerCameraStep(
                source.Id,
                name,
                cameraId,
                recipeId,
                nextStepId,
                errorStepId,
                workpieceComponentId,
                source.ScanSign)
            : null;
    }

    private static CompiledSequenceStep? CompileWorkpieceOperation(
        SequenceStepDefinition source,
        string name,
        SequenceStepAction action,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        string? workpieceComponentId = string.IsNullOrWhiteSpace(source.WorkpieceComponentId)
            ? null
            : source.WorkpieceComponentId.Trim();
        if (workpieceComponentId is null)
        {
            AddError(
                errors,
                SequenceCompilationErrorCode.WorkpieceComponentIdRequired,
                source.Id,
                $"{action} requires a workpieceComponentId.");
        }
        else
        {
            ValidateWorkpieceComponent(source.Id, workpieceComponentId, targets, errors);
        }

        if (!string.IsNullOrWhiteSpace(source.TargetId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, $"{action} does not accept targetId.");
        }
        if (!string.IsNullOrWhiteSpace(source.Parameter))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, $"{action} does not accept a parameter.");
        }
        ValidateNoTimeout(source, errors);

        return workpieceComponentId is not null
            && string.IsNullOrWhiteSpace(source.TargetId)
            && string.IsNullOrWhiteSpace(source.Parameter)
            && source.TimeoutMs == 0
                ? action == SequenceStepAction.FeedWorkpiece
                    ? new FeedWorkpieceStep(source.Id, name, workpieceComponentId, nextStepId, errorStepId)
                    : new EjectWorkpieceStep(source.Id, name, workpieceComponentId, nextStepId, errorStepId)
                : null;
    }

    private static CompiledSequenceStep? CompileWaitVisionResult(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        string? failureStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var cameraId = RequireTarget(source, errors);
        var parameterIsEmpty = string.IsNullOrWhiteSpace(source.Parameter);
        if (!parameterIsEmpty)
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "WaitVisionResult parameter must be empty.");
        }

        var timeout = ParsePositiveTimeout(source, errors);
        if (cameraId is not null)
        {
            ValidateCamera(source.Id, cameraId, targets, errors);
        }

        return cameraId is not null
            && failureStepId is not null
            && parameterIsEmpty
            && timeout.HasValue
                ? new WaitVisionResultStep(
                    source.Id,
                    name,
                    cameraId,
                    failureStepId,
                    nextStepId,
                    errorStepId,
                    timeout.Value) { GeneratedVisionAggregation = source.GeneratedVisionAggregation }
                : null;
    }

    private static CompiledSequenceStep? CompileCallSubsequence(
        SequenceStepDefinition source,
        string name,
        string? nextStepId,
        string? errorStepId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        var sequenceId = RequireTarget(source, errors);
        if (!string.IsNullOrWhiteSpace(source.Parameter))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "CallSubsequence parameter must be empty; use targetId for the child Sequence.");
        }

        ValidateNoTimeout(source, errors);
        if (sequenceId is not null && targets is not null && !targets.ContainsSequence(sequenceId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnknownSubsequence, source.Id, $"Subsequence '{sequenceId}' is not declared by the project.");
        }

        return sequenceId is not null
            && string.IsNullOrWhiteSpace(source.Parameter)
            && source.TimeoutMs == 0
            ? new CallSubsequenceStep(source.Id, name, sequenceId, nextStepId, errorStepId)
            : null;
    }

    private static CompiledSequenceStep? CompileComplete(
        SequenceStepDefinition source,
        string name,
        List<SequenceCompilationError> errors)
    {
        var valid = true;
        if (!string.IsNullOrWhiteSpace(source.TargetId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedTargetId, source.Id, "Complete step cannot declare targetId.");
            valid = false;
        }

        if (!string.IsNullOrWhiteSpace(source.Parameter))
        {
            AddError(errors, SequenceCompilationErrorCode.UnexpectedParameter, source.Id, "Complete step cannot declare parameter.");
            valid = false;
        }

        if (source.TimeoutMs != 0)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidTimeout, source.Id, "Complete step timeoutMs must be zero.");
            valid = false;
        }

        return valid ? new CompleteStep(source.Id, name) : null;
    }

    private static CompiledSequenceStep? Unsupported(
        SequenceStepDefinition source,
        List<SequenceCompilationError> errors)
    {
        AddError(errors, SequenceCompilationErrorCode.UnsupportedAction, source.Id, $"Action '{source.Action}' is not supported by the embedded runtime.");
        return null;
    }

    internal static string? RequireTarget(SequenceStepDefinition source, List<SequenceCompilationError> errors)
    {
        if (string.IsNullOrWhiteSpace(source.TargetId))
        {
            AddError(errors, SequenceCompilationErrorCode.TargetIdRequired, source.Id, "Step targetId is required.");
            return null;
        }

        return source.TargetId;
    }

    private static bool? ParseBoolean(SequenceStepDefinition source, List<SequenceCompilationError> errors)
    {
        var parameter = source.Parameter?.Trim();
        if (bool.TryParse(parameter, out var value))
        {
            return value;
        }

        if (string.Equals(parameter, "1", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(parameter, "0", StringComparison.Ordinal))
        {
            return false;
        }

        AddError(errors, SequenceCompilationErrorCode.InvalidBooleanParameter, source.Id, "Parameter must be 'true', 'false', '1', or '0'.");
        return null;
    }

    private static double? ParseFiniteDouble(SequenceStepDefinition source, List<SequenceCompilationError> errors)
    {
        if (double.TryParse(
                source.Parameter?.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value)
            && double.IsFinite(value))
        {
            return value;
        }

        AddError(errors, SequenceCompilationErrorCode.InvalidNumericParameter, source.Id, "Parameter must be a finite invariant-culture number.");
        return null;
    }

    internal static TimeSpan? ParseWaitTimeout(SequenceStepDefinition source, List<SequenceCompilationError> errors)
    {
        if (source.TimeoutMs < 0)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidTimeout, source.Id, "timeoutMs cannot be negative; zero disables the timeout.");
            return null;
        }

        return TimeSpan.FromMilliseconds(source.TimeoutMs);
    }

    internal static TimeSpan? ParsePositiveTimeout(SequenceStepDefinition source, List<SequenceCompilationError> errors)
    {
        if (source.TimeoutMs <= 0)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidTimeout, source.Id, $"{source.Action} timeoutMs must be positive.");
            return null;
        }

        return TimeSpan.FromMilliseconds(source.TimeoutMs);
    }

    internal static void ValidateNoTimeout(SequenceStepDefinition source, List<SequenceCompilationError> errors)
    {
        if (source.TimeoutMs != 0)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidTimeout, source.Id, "Immediate step timeoutMs must be zero.");
        }
    }

    private static void ValidateReadableDigitalSignal(
        string stepId,
        string signalId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        if (targets is null)
        {
            return;
        }

        if (!targets.TryGetChannelKind(signalId, out var kind))
        {
            AddError(errors, SequenceCompilationErrorCode.UnknownSignal, stepId, $"Signal '{signalId}' is not declared by the project.");
        }
        else if (kind is not ChannelKind.DigitalInput and not ChannelKind.DigitalOutput)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidSignalKind, stepId, $"Signal '{signalId}' is not digital.");
        }
    }

    private static void ValidateWritableDigitalSignal(
        string stepId,
        string signalId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        if (targets is null)
        {
            return;
        }

        if (!targets.TryGetChannelKind(signalId, out var kind))
        {
            AddError(errors, SequenceCompilationErrorCode.UnknownSignal, stepId, $"Signal '{signalId}' is not declared by the project.");
        }
        else if (kind != ChannelKind.DigitalOutput)
        {
            AddError(errors, SequenceCompilationErrorCode.InvalidSignalKind, stepId, $"Signal '{signalId}' is not a digital output.");
        }
    }

    private static void ValidateAxis(
        string stepId,
        string axisId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        if (targets is not null && !targets.ContainsAxis(axisId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnknownAxis, stepId, $"Axis '{axisId}' is not declared by the project.");
        }
    }

    internal static void ValidateCamera(
        string stepId,
        string cameraId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        if (targets is not null && !targets.ContainsCamera(cameraId))
        {
            AddError(errors, SequenceCompilationErrorCode.UnknownCamera, stepId, $"Camera '{cameraId}' is not declared by the project.");
        }
    }

    private static void ValidateWorkpieceComponent(
        string stepId,
        string workpieceComponentId,
        SequenceCompilationTargets? targets,
        List<SequenceCompilationError> errors)
    {
        if (targets is not null && !targets.ContainsWorkpieceComponent(workpieceComponentId))
        {
            AddError(
                errors,
                SequenceCompilationErrorCode.UnknownWorkpieceComponent,
                stepId,
                $"Workpiece component '{workpieceComponentId}' is not declared by the active layout.");
        }
    }

    private static void ValidateTransitionTarget(
        string sourceStepId,
        string? targetStepId,
        HashSet<string> knownStepIds,
        SequenceCompilationErrorCode code,
        string label,
        List<SequenceCompilationError> errors)
    {
        if (targetStepId is not null && !knownStepIds.Contains(targetStepId))
        {
            AddError(errors, code, sourceStepId, $"The {label} step '{targetStepId}' does not exist.");
        }
    }

    private static string? NormalizeId(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static SequenceCompilationResult Failure(
        SequenceCompilationErrorCode code,
        string? stepId,
        string message)
    {
        return new SequenceCompilationResult(null, new[] { new SequenceCompilationError(code, stepId, message) });
    }

    private static void AddError(
        List<SequenceCompilationError> errors,
        SequenceCompilationErrorCode code,
        string? stepId,
        string message)
    {
        errors.Add(new SequenceCompilationError(code, stepId, message));
    }
}
