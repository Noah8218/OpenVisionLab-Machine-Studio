using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.History;

public sealed record RunExitEvidence(string? PositionId, string? Name, string? Route, IReadOnlyList<string> ProductIds);

/// <summary>Product verdicts and physical disposition are independently derived from archived run evidence.</summary>
public sealed record RunOutcomeEvidence(bool? InspectionConfigured, int InspectionTargets, int Ok, int Ng,
    IReadOnlyList<string> MissingVerdicts, IReadOnlyList<RunExitEvidence> Exits, bool LedgerObserved,
    IReadOnlyList<string> Remaining, IReadOnlyList<string> Unlocated)
{
    public int Exited => Exits.Sum(exit => exit.ProductIds.Count);
    public bool HasArchivedOkWithoutEvidence { get; init; }

    public static (int Ok, int Ng) CountVerdicts(MachineRunRecord record)
    {
        int ok = record.FixedCycleOk ?? 0, ng = record.FixedCycleNg ?? 0;
        var scope = record.FinalProductLedger is { IsObserved: true } ledger
            ? ledger.RunProductIds.ToHashSet(StringComparer.Ordinal) : null;
        foreach (var product in record.Products.Where(product => product.IdentityKind == "Instance" &&
                     (scope is null || scope.Contains(product.Id))).DistinctBy(product => product.Id))
        {
            if (product.Verdict == "OK") ok++;
            else if (product.Verdict == "NG") ng++;
        }
        return (ok, ng);
    }

    public static RunOutcomeEvidence From(MachineRunRecord record, MachineProjectDocument? appliedRecipe)
    {
        var products = record.Products.Where(product => product.IdentityKind == "Instance")
            .DistinctBy(product => product.Id).ToDictionary(product => product.Id, StringComparer.Ordinal);
        var ledger = record.FinalProductLedger is { IsObserved: true } observed ? observed : null;
        var productIds = ledger?.RunProductIds.ToHashSet(StringComparer.Ordinal) ?? products.Keys.ToHashSet(StringComparer.Ordinal);
        var exited = (ledger?.ExitedProductIds ?? products.Values.Where(product => product.State == "Exited").Select(product => product.Id).ToArray())
            .ToHashSet(StringComparer.Ordinal);
        var remaining = ledger?.Locations.SelectMany(location => location.ProductIds).Where(id => !exited.Contains(id))
            .ToHashSet(StringComparer.Ordinal) ?? [];
        var exits = (appliedRecipe?.Layouts ?? []).SelectMany(layout => layout.Components)
            .Where(component => component.Kind == LayoutComponentKind.ExitPosition).ToLookup(component => component.Id, StringComparer.Ordinal);
        var groups = exited.GroupBy(id =>
        {
            var product = products.GetValueOrDefault(id);
            var position = product?.ExitPositionId is { } positionId ? exits[positionId].FirstOrDefault() : null;
            var name = product?.ExitRoute;
            if (position is { } && position.Name != position.Id &&
                (string.IsNullOrWhiteSpace(name) || name is "OK" or "NG" or "COMMON" || name == position.Id))
                name = position.Name;
            else if (name == product?.ExitPositionId)
                name = null;
            // Use the executed route or its recorded position, even if the product was judged differently.
            var route = position?.MaterialRoute;
            if (route is null && product?.ExitPositionId is null && appliedRecipe?.MaterialFlow is { } flow && name is { Length: > 0 })
                route = name == flow.OkRoute && name != flow.NgRoute ? "OK" : name == flow.NgRoute && name != flow.OkRoute ? "NG" : null;
            return (product?.ExitPositionId, Name: string.IsNullOrWhiteSpace(name) ? null : name, Route: route);
        }).Select(group => new RunExitEvidence(group.Key.ExitPositionId, group.Key.Name, group.Key.Route, group.ToArray()))
            .OrderBy(exit => exit.Route == "NG").ThenBy(exit => exit.Name, StringComparer.Ordinal).ToArray();

        var inspectionUnits = InspectionUnits(record, appliedRecipe);
        var (ok, ng) = CountVerdicts(record);
        var archivedOk = appliedRecipe is not null && ok > 0 && ng == 0 && inspectionUnits.Count == 0
            && record.Captures.Count == 0 && record.Inspections.Count == 0
            && (record.FixedCycleOk ?? 0) == 0 && (record.FixedCycleNg ?? 0) == 0
            && record.Requests is not { Count: > 0 } && record.InspectionWaits is not { Count: > 0 }
            && products.Values.Where(product => product.Verdict == "OK" && productIds.Contains(product.Id))
                .All(product => exited.Contains(product.Id))
            && (record.Scope?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [])
                .All(id => appliedRecipe.Sequences.Any(sequence => sequence.Id == id));
        var captured = record.Captures.Where(capture => capture.ProductId is not null &&
                (capture.Verdict is "OK" or "NG" || inspectionUnits.Contains(capture.SequenceLocation?.UnitId ?? string.Empty)))
            .Select(capture => capture.ProductId!).ToHashSet(StringComparer.Ordinal);
        var inspectedHandoffs = (record.MaterialHandoffs ?? []).Where(handoff => inspectionUnits.Contains(handoff.SourceUnitId)
                || inspectionUnits.Contains(handoff.DestinationUnitId)).Select(handoff => handoff.ProductId).ToHashSet(StringComparer.Ordinal);
        var targets = productIds.Where(id => captured.Contains(id) || inspectedHandoffs.Contains(id) || inspectionUnits.Contains(string.Empty)
            || products.TryGetValue(id, out var product) && (!archivedOk && (product.Verdict is "OK" or "NG")
                || product.UnitId is { } unitId && inspectionUnits.Contains(unitId)))
            .ToArray();
        var fixedOk = record.FixedCycleOk ?? 0;
        var fixedNg = record.FixedCycleNg ?? 0;
        if (archivedOk) ok = 0;
        var missingVerdicts = targets.Where(id => products.TryGetValue(id, out var product) && product.Verdict is not ("OK" or "NG")).ToArray();
        var unlocated = productIds.Except(exited).Except(remaining).ToArray();
        var hasInspection = inspectionUnits.Count > 0 || targets.Length > 0 || ok + ng > 0
            || record.Captures.Any(capture => capture.Verdict is "OK" or "NG");
        return new(hasInspection ? true : appliedRecipe is null ? null : false,
            targets.Length + fixedOk + fixedNg, ok, ng, missingVerdicts, groups, ledger is not null, remaining.ToArray(), unlocated)
        {
            HasArchivedOkWithoutEvidence = archivedOk,
        };
    }

    /// <summary>Units whose participating sequences request a judgment. Empty string represents an unbound sequence.</summary>
    public static IReadOnlySet<string> InspectionUnits(MachineRunRecord record, MachineProjectDocument? recipe)
    {
        var units = new HashSet<string>(StringComparer.Ordinal);
        if (recipe is null) return units;
        var sequences = recipe.Sequences.ToLookup(sequence => sequence.Id, StringComparer.Ordinal);
        var scope = record.Scope?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var explicitInspectionUnits = recipe.Stations.SelectMany(station => station.Units)
            .Where(unit => unit.Goal is { UserSet: true, Kind: "sort" or "common" })
            .Select(unit => unit.Id).ToHashSet(StringComparer.Ordinal);
        if (scope is not { Length: > 0 }) units.UnionWith(explicitInspectionUnits);
        var cameras = recipe.Devices.Where(device => device.Camera is { } camera &&
                camera.Inspection?.Provider != CameraInspectionProvider.None)
            .Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var visited = new HashSet<(string Sequence, string Unit)>();
        foreach (var sequence in scope is { Length: > 0 } ? scope.SelectMany(id => sequences[id]) : recipe.Sequences)
            Visit(sequence, sequence.UnitId ?? string.Empty);
        return units;

        void Visit(SequenceDefinition sequence, string unit)
        {
            if (!visited.Add((sequence.Id, unit))) return;
            if (explicitInspectionUnits.Contains(unit)) units.Add(unit);
            foreach (var step in sequence.Steps)
            {
                if (step.Action == SequenceStepAction.BranchInspection ||
                    (step.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult && cameras.Contains(step.TargetId)))
                    units.Add(unit);
                if (step.Action == SequenceStepAction.CallSubsequence)
                    foreach (var called in sequences[step.TargetId]) Visit(called, called.UnitId ?? unit);
            }
        }
    }
}
