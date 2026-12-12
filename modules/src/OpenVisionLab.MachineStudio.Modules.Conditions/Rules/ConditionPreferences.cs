using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SimulationConditionSetting(SimulationExecutionCondition Rule, bool Enabled);
public sealed record SimulationConditionBundle(string Name, int Seed, IReadOnlyList<SimulationConditionSetting> Conditions);
public sealed record SimulationRecipeConditionPreferences(SimulationConditionBundle Current, IReadOnlyList<SimulationConditionBundle> Bundles);

internal static class ConditionPreferences
{
    private const string Key = "simulationConditions";
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static SimulationRecipeConditionPreferences? GetConditionPreferences(this StudioUiPreferences preferences, string projectId) =>
        preferences.ExtensionData?.TryGetValue(Key, out var recipes) == true
        && recipes.ValueKind == JsonValueKind.Object
        && recipes.TryGetProperty(projectId, out var recipe)
            ? recipe.Deserialize<SimulationRecipeConditionPreferences>(Options)
            : null;

    internal static StudioUiPreferences WithConditionPreferences(
        this StudioUiPreferences preferences, string projectId, SimulationRecipeConditionPreferences? recipe)
    {
        var data = preferences.ExtensionData is { } existing
            ? new Dictionary<string, JsonElement>(existing, existing.Comparer)
            : new(StringComparer.Ordinal);
        var recipes = data.TryGetValue(Key, out var value) && value.ValueKind == JsonValueKind.Object
            ? value.Deserialize<Dictionary<string, JsonElement>>(Options)!
            : new(StringComparer.Ordinal);
        if (recipe is null) recipes.Remove(projectId);
        else recipes[projectId] = JsonSerializer.SerializeToElement(recipe, Options);
        data[Key] = JsonSerializer.SerializeToElement(recipes, Options);
        return preferences with { ExtensionData = data };
    }
}
