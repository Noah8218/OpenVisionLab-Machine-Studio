using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

/// <summary>Recognizes generated graphs restored by Undo or Redo in the current document instance.</summary>
public static class RecentGeneratedGraphs
{
    private const int Limit = 30;
    private static readonly ConditionalWeakTable<MachineProjectDocument, Dictionary<string, List<string>>> Documents = new();

    public static bool Matches(MachineProjectDocument project, string unitId, IReadOnlyList<SequenceStepDefinition> steps)
    {
        var state = project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.SequenceGeneration;
        if (state is not { Enabled: true }) return false;
        var key = GraphKey(steps);
        if (key == GraphKey(state.Baseline)) return true;
        if (!Documents.TryGetValue(project, out var units)) return false;
        lock (units) return units.TryGetValue(unitId, out var recent) && recent.Contains(key);
    }

    public static void Remember(MachineProjectDocument project, string unitId, IReadOnlyList<SequenceStepDefinition> baseline)
    {
        var key = GraphKey(baseline);
        var units = Documents.GetOrCreateValue(project);
        lock (units)
        {
            if (!units.TryGetValue(unitId, out var recent)) units[unitId] = recent = [];
            recent.Remove(key);
            recent.Add(key);
            if (recent.Count > Limit) recent.RemoveAt(0);
        }
    }

    private static string GraphKey(IReadOnlyList<SequenceStepDefinition> steps) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(steps)));
}
