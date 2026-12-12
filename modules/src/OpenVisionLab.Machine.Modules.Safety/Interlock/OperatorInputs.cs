using System.Text.Json;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Sequence.Runtime;

namespace OpenVisionLab.Machine.Modules.Safety.Interlock;

internal sealed class OperatorInputs : IWaitSignalExtension
{
    public object CreateEditor(SequenceStepDefinition source, Action changed) => new OperatorInputEditor(source, changed);

    public IWaitSignalCondition Compile(SequenceStepCompileContext context, WaitSignalStep step)
    {
        var fields = new OperatorInputEditor(context.Source, null);
        string? additional = fields.AdditionalSignalId;
        string? interlock = fields.InterlockSignalId;
        string? reset = fields.ResetSignalId;
        var inputs = new[] { step.SignalId, additional, interlock, reset }.OfType<string>().ToArray();
        if (inputs.Any(string.IsNullOrWhiteSpace))
            context.AddError(SequenceCompilationErrorCode.UnexpectedTargetId, "Optional operator input IDs must be omitted or nonempty.");
        if (inputs.Distinct(StringComparer.Ordinal).Count() != inputs.Length)
            context.AddError(SequenceCompilationErrorCode.UnexpectedTargetId, "Operator input, interlock and reset signals must be different.",
                "Sequence.StepIssue.OperatorInputConflict");
        if ((interlock is null) != (reset is null))
            context.AddError(SequenceCompilationErrorCode.UnexpectedTargetId, "A simulated interlock requires its explicit reset input.");
        if (!step.ExpectedValue)
            context.AddError(SequenceCompilationErrorCode.InvalidBooleanParameter, "Simulated operator inputs require ON (true).");
        if (inputs.Any(id => !context.IsDigitalInput(id)))
            context.AddError(SequenceCompilationErrorCode.InvalidSignalKind, "Simulated operator inputs must be digital inputs.");
        return new OperatorInputCondition(additional, interlock, reset);
    }
}

public sealed class OperatorInputEditor(SequenceStepDefinition source, Action? changed)
{
    public string? AdditionalSignalId
    {
        get => Read("additionalSignalId");
        set => Write("additionalSignalId", value);
    }

    public string? InterlockSignalId
    {
        get => Read("interlockSignalId");
        set => Write("interlockSignalId", value);
    }

    public string? ResetSignalId
    {
        get => Read("resetSignalId");
        set => Write("resetSignalId", value);
    }

    private string? Read(string key)
    {
        if (source.ExtensionData?.TryGetValue(key, out var value) != true || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;
    }

    private void Write(string key, string? value)
    {
        string? id = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (Read(key) == id) return;
        if (id is null) source.ExtensionData?.Remove(key);
        else (source.ExtensionData ??= new())[key] = JsonSerializer.SerializeToElement(id);
        changed?.Invoke();
    }
}

internal sealed record OperatorInputCondition(string? AdditionalSignalId, string? InterlockSignalId, string? ResetSignalId)
    : IWaitSignalCondition
{
    public bool Reads(string signalId) => AdditionalSignalId == signalId;
    public bool Reserves(string signalId) => InterlockSignalId == signalId || ResetSignalId == signalId;

    public SequenceExecutionResult? Tick(WaitSignalStep step, ISequenceStepExecution execution, ISequenceRuntimeContext context)
    {
        if (AdditionalSignalId is not { } additional) return null;
        var first = context.ReadSignal(step.SignalId);
        var second = context.ReadSignal(additional);
        if (!first.IsSuccess || !second.IsSuccess)
            return execution.RouteOrFault(step, SequenceExecutionErrorCode.SignalReadFailed, "Operator input read failed.", first.Error ?? second.Error);
        if (context.ReadSignalSourceFault(step.SignalId) is not null || context.ReadSignalSourceFault(additional) is not null)
            return execution.RouteOrFault(step, SequenceExecutionErrorCode.SignalReadFailed, "Operator input source is faulted.");
        return first.Value && second.Value ? execution.Advance(step) : execution.Wait(step);
    }
}
