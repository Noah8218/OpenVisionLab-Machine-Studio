using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record ConveyorLink(string From, string To);

internal static class SceneFlowReview
{
    internal static IReadOnlyList<ConveyorLink> Links(MachineProjectDocument? project, MachineLayoutDefinition? layout)
    {
        if (project is null || layout is null || project.Sequences.Count < 2) return [];
        var links = new HashSet<ConveyorLink>();
        foreach (var sequence in project.Sequences)
        {
            if (sequence.UnitId is not { Length: > 0 } source) continue;
            foreach (var step in sequence.Steps)
            {
                if (step.Action != SequenceStepAction.TransferUnitWorkpiece ||
                    step.DestinationUnitId is not { Length: > 0 } destination || destination == source) continue;
                if (!project.Stations.SelectMany(s => s.Units).Any(u => u.Id == destination && u.ReceiveFromUnitId == source) ||
                    !project.Sequences.Any(s => s.UnitId == destination && s.Steps.Any(r =>
                        r.Action == SequenceStepAction.ReceiveUnitWorkpiece && r.TargetId == destination))) continue;
                var from = layout.Components.FirstOrDefault(p => p.UnitId == source &&
                    p.Kind == LayoutComponentKind.Conveyor && p.Id == step.TargetId);
                var targets = layout.Components.Where(p => p.UnitId == destination && p.Kind == LayoutComponentKind.Conveyor);
                if (from is not null && targets.Take(2).ToArray() is [var to]) links.Add(new(from.Id, to.Id));
            }
        }
        return links.ToArray();
    }

    internal static string? FaultDevice(MachineProjectDocument? project, MachineLayoutDefinition? layout,
        string? sequenceId, string? stepId)
    {
        if (stepId is null || project is null || layout is null) return null;
        var sequence = project.Sequences.FirstOrDefault(s => s.Id == sequenceId);
        var step = sequence?.Steps.FirstOrDefault(s => s.Id == stepId);
        if (step?.TargetId is not { Length: > 0 } target) return null;
        var matches = layout.Components.Where(p => p.Id == target || p.BehaviorBindingId == target ||
            project.Devices.Any(d => d.Id == p.BehaviorBindingId && d.ChannelIds.Contains(target))).Take(2).ToArray();
        if (matches is [var device]) return device.Id;
        if (matches.Length > 1 || sequence!.UnitId != target) return null;
        var parts = layout.Components.Where(p => p.UnitId == target);
        var candidates = step.Action switch
        {
            SequenceStepAction.FeedUnitWorkpiece => parts.Where(p => p.Kind == LayoutComponentKind.FeedPosition),
            SequenceStepAction.ReceiveUnitWorkpiece => parts.Where(p => p.Kind == LayoutComponentKind.Conveyor),
            SequenceStepAction.EjectUnitWorkpiece => parts.Where(p => p.Kind == LayoutComponentKind.ExitPosition &&
                (p.MaterialRoute == step.Parameter || step.Parameter == "auto")),
            _ => []
        };
        return candidates.Take(2).ToArray() is [var part] ? part.Id : null;
    }

    internal static string[] Overlaps(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition part)
    {
        return LayoutClearance.Check(project, layout, part).Comparisons
            .Where(hit => !hit.DuringTravel && hit.Contact == LayoutClearance.Plane.Overlap &&
                !(part.Kind is LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor &&
                  hit.Other.Part.Kind == LayoutComponentKind.Conveyor))
            .Select(hit => hit.Other.Part.Id).ToArray();
    }
}
