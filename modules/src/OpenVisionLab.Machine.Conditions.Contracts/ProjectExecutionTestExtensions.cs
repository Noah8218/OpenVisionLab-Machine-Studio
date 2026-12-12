using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

public static class ProjectExecutionTestExtensions
{
    private const string Key = "executionTests";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static IReadOnlyList<SimulationExecutionTest>? GetExecutionTests(this MachineProjectDocument project) =>
        project.ExtensionData?.TryGetValue(Key, out var value) == true ? value.Deserialize<IReadOnlyList<SimulationExecutionTest>>(Options) : null;

    public static void SetExecutionTests(this MachineProjectDocument project, IReadOnlyList<SimulationExecutionTest> tests) =>
        (project.ExtensionData ??= new(StringComparer.Ordinal))[Key] = JsonSerializer.SerializeToElement(tests, Options);
}
