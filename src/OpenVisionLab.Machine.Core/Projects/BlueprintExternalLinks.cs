using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed record BlueprintLinkTarget(string Id, string Name, string Contract);

public sealed record BlueprintExternalLink(string Id, string? SourceName, bool IsWrite, IReadOnlyList<BlueprintLinkTarget> Options);

internal static class BlueprintExternalLinks
{
    internal static IEnumerable<BlueprintLinkTarget> Targets(MachineProjectDocument project) => project.Channels
        .Select(channel => new BlueprintLinkTarget(channel.Id, channel.Name, $"channel:{channel.Kind}:{channel.EngineeringUnit?.Trim()}"))
        .Concat(project.Devices.Select(device => new BlueprintLinkTarget(device.Id, device.Name,
            $"device:{device.Kind}:{device.Camera?.NumericalInput?.InputKind}:{device.Camera?.ScanLength is not null}")))
        .Concat(project.Axes.Select(axis => new BlueprintLinkTarget(axis.Id, axis.Name, $"axis:{axis.Kind}:{axis.Unit}")))
        .Concat((UnitBlueprintCloner.ActiveLayout(project)?.Components ?? []).Select(component =>
            new BlueprintLinkTarget(component.Id, component.Name, $"part:{component.Kind}:{component.MaterialSlots?.Kind}")))
        .Concat(project.Stations.SelectMany(station => station.Units).Select(unit => new BlueprintLinkTarget(unit.Id, unit.Name, "unit")))
        .Concat(project.Sequences.Select(sequence => new BlueprintLinkTarget(sequence.Id, sequence.Name, $"sequence:{sequence.UnitId is null}")))
        .DistinctBy(target => target.Id, StringComparer.Ordinal);

    internal static IReadOnlyList<BlueprintExternalLink> Resolve(MachineProjectDocument target, MachineProjectDocument source,
        IEnumerable<string> externalIds, IEnumerable<SequenceDefinition> sequences, MachineUnitDefinition unit,
        IReadOnlyList<BlueprintLinkTarget>? storedTargets)
    {
        var candidates = Targets(target).ToArray();
        var known = (storedTargets ?? Targets(source).ToArray()).ToDictionary(item => item.Id, StringComparer.Ordinal);
        var sourceWrites = Writes(sequences.SelectMany(sequence => sequence.Steps).Concat(unit.SequenceGeneration?.Baseline ?? []));
        var occupied = Writes(target.Sequences.SelectMany(sequence => sequence.Steps));
        return externalIds.Select(id =>
        {
            var original = known.GetValueOrDefault(id) ?? candidates.FirstOrDefault(item => item.Id == id);
            var writes = sourceWrites.Contains(id);
            var options = candidates.Where(item => original is not null && item.Contract == original.Contract && (!writes || !occupied.Contains(item.Id))).ToArray();
            return new BlueprintExternalLink(id, original?.Name, writes, options);
        }).ToArray();
    }

    private static HashSet<string> Writes(IEnumerable<SequenceStepDefinition> steps) => steps.SelectMany(step => step.Action switch
    {
        SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.MoveAxis or SequenceStepAction.TriggerCamera
            or SequenceStepAction.CorrectPose or SequenceStepAction.CallSubsequence => [step.TargetId],
        SequenceStepAction.TransferUnitWorkpiece => new[] { step.TargetId, step.MaterialPositionId, step.DestinationUnitId },
        _ => []
    }).OfType<string>().ToHashSet(StringComparer.Ordinal);
}
