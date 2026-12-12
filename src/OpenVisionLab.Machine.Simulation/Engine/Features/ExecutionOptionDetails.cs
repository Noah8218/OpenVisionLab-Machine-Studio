using System.Text.Json;

namespace OpenVisionLab.Machine.Simulation.Engine;

internal sealed record ExecutionOptionDetails(
    bool HasRules,
    bool RequestsLocalResponder,
    bool UsesCamera,
    bool UsesConveyorSlip,
    bool OmitsHandoff,
    IReadOnlyList<(string Id, string TargetId)> ForcedInputs,
    ExecutionOptionRecording Recording);

internal sealed record ExecutionOptionRecording(
    string? ExpectedSequenceId,
    string? ExpectedStepId,
    Func<IReadOnlyList<object>?, Dictionary<string, JsonElement>?> CreateExtensionData);
