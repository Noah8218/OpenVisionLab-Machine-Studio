using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class ConveyorHandoffPlan(string before, MachineProjectDocument trial, string source, string receiver, string route, string impact)
{
    internal string Route => route;
    internal string Impact => impact;
    internal string ReceiverId => receiver;

    internal static ConveyorHandoffPlan? Create(MachineProjectDocument project, string source, string receiver)
    {
        if (!UnitSequenceGenerationWorkflow.CanSetReceiveFrom(project, receiver, source)) return null;
        var units = project.Stations.SelectMany(s => s.Units).ToArray();
        var layout = project.Layouts.FirstOrDefault(l => l.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        bool Eligible(string id) => units.FirstOrDefault(u => u.Id == id) is { SequenceGeneration.Enabled: true, FixedJigEnabled: not true }
            && project.Sequences.Count(s => s.UnitId == id) == 1 && LibraryDefaultSteps.Untouched(project, id)
            && layout?.Components.Count(p => p.UnitId == id && p.Kind == LayoutComponentKind.Conveyor) == 1;
        if (!Eligible(source) || !Eligible(receiver) || units.Any(u => u.ReceiveFromUnitId == source) ||
            !string.IsNullOrEmpty(units.Single(u => u.Id == receiver).ReceiveFromUnitId)) return null;

        var store = new ProjectDocumentStore();
        var snapshot = store.Serialize(project);
        var copy = store.Load(snapshot);
        copy.Stations.SelectMany(s => s.Units).Single(u => u.Id == receiver).ReceiveFromUnitId = source;
        // The edit owns sequences and their input, never newly generated equipment.
        string Hardware() => System.Text.Json.JsonSerializer.Serialize(new { copy.Layouts, copy.Devices, copy.Axes, copy.Channels });
        var hardware = Hardware();
        var outcome = UnitSequenceGenerationWorkflow.Apply(copy, null, id => id != source && id != receiver);
        if (hardware != Hardware()) return null;
        if (outcome.RejectedUnits?.Count > 0) return null;
        var send = copy.Sequences.Single(s => s.UnitId == source);
        var take = copy.Sequences.Single(s => s.UnitId == receiver);
        if (!send.Steps.Any(s => s.Action == SequenceStepAction.TransferUnitWorkpiece && s.DestinationUnitId == receiver) ||
            !take.Steps.Any(s => s.Action == SequenceStepAction.ReceiveUnitWorkpiece) ||
            take.Steps.Any(s => s.Action == SequenceStepAction.FeedUnitWorkpiece)) return null;

        string Changes(SequenceDefinition sequence)
        {
            var original = project.Sequences.Single(s => s.UnitId == sequence.UnitId);
            var beforeIds = original.Steps.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var afterIds = sequence.Steps.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var removed = original.Steps.Where(s => !afterIds.Contains(s.Id)).Select(s => "− " + s.Name);
            var added = sequence.Steps.Where(s => !beforeIds.Contains(s.Id)).Select(s => "+ " + s.Name);
            var details = added.Concat(removed).Concat(UnitSequenceGenerationWorkflow.CompareRoutes(original, sequence));
            return string.Join(Environment.NewLine, details.Prepend(sequence.Name));
        }
        var from = units.Single(u => u.Id == source).Name;
        var to = units.Single(u => u.Id == receiver).Name;
        var inspection = take.Steps.FirstOrDefault(s => s.Action == SequenceStepAction.TriggerCamera);
        var route = $"{from} → {to}" + (inspection is null ? "" : " → " + inspection.Name);
        return new(snapshot, copy, source, receiver, route, string.Join(Environment.NewLine, Changes(send), Changes(take)));
    }

    internal bool IsCurrent(MachineProjectDocument project) => new ProjectDocumentStore().Serialize(project) == before;

    internal void Apply(MachineProjectDocument project)
    {
        foreach (var id in new[] { source, receiver })
        {
            var unit = project.Stations.SelectMany(s => s.Units).Single(u => u.Id == id);
            var planned = trial.Stations.SelectMany(s => s.Units).Single(u => u.Id == id);
            unit.ReceiveFromUnitId = planned.ReceiveFromUnitId;
            unit.SequenceGeneration = planned.SequenceGeneration;
            project.Sequences[project.Sequences.FindIndex(s => s.UnitId == id)] = trial.Sequences.Single(s => s.UnitId == id);
        }
    }
}
