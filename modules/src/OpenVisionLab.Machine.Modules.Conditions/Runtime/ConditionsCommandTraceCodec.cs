using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Scenarios;
using static OpenVisionLab.Machine.Simulation.Scenarios.DeterministicSimulationCommandTraceCommandCodec;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class ConditionsCommandTraceCodec : ISimulationCommandTraceCodec
{
    private const string OptionsKey = "executionConditions";

    public bool TrySerialize(SimulationCommand command, out JsonElement arguments)
    {
        switch (command)
        {
            case InjectSimulationFaultCommand inject:
                arguments = inject.AnalogValue is { } analog
                    ? Serialize(new { kind = inject.Kind, targetId = inject.TargetId, forcedValue = inject.ForcedValue, analogValue = analog })
                    : Serialize(new { kind = inject.Kind, targetId = inject.TargetId, forcedValue = inject.ForcedValue });
                return true;
            case ClearSimulationFaultCommand clear:
                arguments = Serialize(new { kind = clear.Kind, targetId = clear.TargetId });
                return true;
            case StartConditionScenarioCommand start:
                arguments = Serialize(new { profileJson = DeterministicConditionScenarioProfile.SaveToJson(start.Profile) });
                return true;
            case StopConditionScenarioCommand:
                arguments = Serialize(new { });
                return true;
            default:
                arguments = default;
                return false;
        }
    }

    public SimulationCommand? Create(string commandType, JsonElement arguments) => commandType switch
    {
        nameof(StopConditionScenarioCommand) => new StopConditionScenarioCommand(),
        nameof(StartConditionScenarioCommand) => new StartConditionScenarioCommand(ReadProfile(RequiredString(arguments, "profileJson"))),
        nameof(InjectSimulationFaultCommand) => new InjectSimulationFaultCommand(RequiredEnum<SimulationFaultKind>(arguments, "kind"),
            RequiredString(arguments, "targetId"), NullableBoolean(arguments, "forcedValue"),
            arguments.TryGetProperty("analogValue", out _) ? NullableDouble(arguments, "analogValue") : null),
        nameof(ClearSimulationFaultCommand) => new ClearSimulationFaultCommand(RequiredEnum<SimulationFaultKind>(arguments, "kind"),
            RequiredString(arguments, "targetId")),
        _ => null
    };

    public bool WriteOptions(object options, IDictionary<string, object?> arguments)
    {
        if (options is not SimulationExecutionConditions conditions) return false;
        if (conditions.Conditions.Count > 0 || conditions.UseLocalExternalResponder) arguments[OptionsKey] = conditions;
        return true;
    }

    public object? ReadOptions(JsonElement arguments) =>
        arguments.TryGetProperty(OptionsKey, out var item) ? item.Deserialize<SimulationExecutionConditions>(JsonOptions) : null;

    private static DeterministicConditionScenarioProfile ReadProfile(string json) =>
        DeterministicConditionScenarioProfile.Normalize(
            JsonSerializer.Deserialize<DeterministicConditionScenarioProfile>(json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                }) ?? throw new JsonException("Condition scenario profile is required."));
}
