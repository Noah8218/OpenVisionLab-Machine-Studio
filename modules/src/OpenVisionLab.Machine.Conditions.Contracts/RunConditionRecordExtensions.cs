using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.History;

public static class RunConditionRecordExtensions
{
    private const string EventsKey = "executionConditionEvents";
    private const string ConditionsKey = "executionConditions";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static IReadOnlyList<SimulationExecutionConditionEvent>? GetExecutionConditionEvents(this MachineRunRecord record) =>
        Read<IReadOnlyList<SimulationExecutionConditionEvent>>(record, EventsKey, "ExecutionConditionEvents");

    public static SimulationExecutionConditions? GetExecutionConditions(this MachineRunRecord record) =>
        Read<SimulationExecutionConditions>(record, ConditionsKey, "ExecutionConditions");

    public static Dictionary<string, JsonElement>? Create(
        SimulationExecutionConditions? conditions, IReadOnlyList<SimulationExecutionConditionEvent>? events)
    {
        if (conditions is null && events is null) return null;
        var data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (events is not null) data[EventsKey] = JsonSerializer.SerializeToElement(events, Options);
        if (conditions is not null) data[ConditionsKey] = JsonSerializer.SerializeToElement(conditions, Options);
        return data;
    }

    private static T? Read<T>(MachineRunRecord record, string key, string legacyKey) where T : class
    {
        if (record.ExtensionData is not { } data || !data.TryGetValue(key, out var value) && !data.TryGetValue(legacyKey, out value))
            return null;
        return value.Deserialize<T>(Options);
    }
}
