using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Persistence.Projects;

public sealed record ProcessPort(string Id, string Label, string Kind, string? Role = null, string? Owner = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AxisKind { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EngineeringUnit { get; init; }
}
public sealed record ProcessBlock(string Name, string Recipe, string? Terminal, List<SequenceStepDefinition> Steps, List<ProcessPort> Ports);

/// <summary>User-local templates contain only selected steps and their reconnectable target roles.</summary>
public sealed class ProcessBlockStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "process-blocks.json");

    public IReadOnlyList<ProcessBlock> Load()
    {
        if (!File.Exists(_path)) return [];
        var blocks = JsonSerializer.Deserialize<List<ProcessBlock>>(File.ReadAllText(_path)) ?? throw new JsonException();
        foreach (var block in blocks)
        {
            if (block is null || string.IsNullOrWhiteSpace(block.Name) || block.Steps is not { Count: > 0 } || block.Ports is null ||
                block.Steps.Any(s => s is null || string.IsNullOrWhiteSpace(s.Id) || s.TargetId is null || s.Parameter is null ||
                    s.AdditionalSignals?.Any(signal => string.IsNullOrWhiteSpace(signal?.SignalId)) == true) ||
                block.Ports.Any(p => p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Kind)) ||
                block.Steps.DistinctBy(s => s.Id).Count() != block.Steps.Count ||
                block.Ports.DistinctBy(p => p.Id).Count() != block.Ports.Count) throw new JsonException();
        }
        return blocks;
    }

    public bool Add(ProcessBlock block)
    {
        var blocks = Load().ToList();
        if (blocks.Any(item => string.Equals(item.Name, block.Name, StringComparison.OrdinalIgnoreCase))) return false;
        blocks.Add(block);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(blocks));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
