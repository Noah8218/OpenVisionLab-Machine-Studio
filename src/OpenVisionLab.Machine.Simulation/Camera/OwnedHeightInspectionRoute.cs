using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>One fixed registered-height camera and its directly owned blocking sequence boundary.</summary>
public sealed record OwnedHeightInspectionRoute(string UnitId, string SequenceId, string TriggerStepId,
    string WaitStepId, string CameraId, string CameraRecipe)
{
    public static IReadOnlyList<OwnedHeightInspectionRoute> Resolve(MachineProjectDocument project)
    {
        var units = project.Stations.SelectMany(station => station.Units).Select(unit => unit.Id).ToArray();
        if (units.Length != 2 || units.Distinct(StringComparer.Ordinal).Count() != 2
            || project.Sequences.Count != 2 || !project.MaterialFlow.Enabled || project.MaterialFlow.TotalFeedCount is null
            || project.Simulation.AutomaticRun is not { } automatic
            || !project.Sequences.Any(sequence => sequence.Id == automatic.SequenceId && units.Contains(sequence.UnitId)))
            return [];

        var layout = project.Layouts.FirstOrDefault(candidate => candidate.Id == project.Simulation.ActiveLayoutId)
            ?? (project.Layouts.Count == 1 ? project.Layouts[0] : null);
        if (layout is null) return [];

        var routes = new List<OwnedHeightInspectionRoute>(2);
        foreach (var unit in units)
        {
            if (project.Sequences.Where(sequence => sequence.UnitId == unit).ToArray() is not [var sequence]
                || sequence.Steps.Where(step => step.Action == SequenceStepAction.TriggerCamera).ToArray() is not [var trigger]
                || sequence.Steps.Where(step => step.Action == SequenceStepAction.WaitVisionResult).ToArray() is not [var wait]
                || trigger.TargetId != wait.TargetId || string.IsNullOrWhiteSpace(trigger.Parameter) || wait.TimeoutMs <= 0
                || (string.IsNullOrWhiteSpace(trigger.NextStepId)
                    ? sequence.Steps.IndexOf(wait) != sequence.Steps.IndexOf(trigger) + 1 : trigger.NextStepId != wait.Id)
                || project.Devices.Where(device => device.Id == trigger.TargetId).ToArray() is not [var device]
                || device.Camera is not { ImageSetId: { Length: > 0 }, Inspection:
                    { Provider: CameraInspectionProvider.External3D, Mode: CameraInspectionResultMode.Block } }
                || !Compilation.MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device)
                || layout.Components.Where(part => part.Kind == LayoutComponentKind.Camera
                    && part.BehaviorBindingId == device.Id).ToArray() is not [var mount] || mount.UnitId != unit
                || layout.Components.Where(part => part.Kind == LayoutComponentKind.Conveyor && part.UnitId == unit)
                    .ToArray() is not [{ BehaviorBindingId: { } conveyorId }]
                || !project.Devices.Any(item => item.Id == conveyorId && item.Conveyor is not null
                    && item.Properties.GetValueOrDefault("materialIndependentFeed") == "true")
                || routes.Any(route => route.CameraId == device.Id))
                return [];

            routes.Add(new(unit, sequence.Id, trigger.Id, wait.Id, device.Id, trigger.Parameter.Trim()));
        }

        return routes.ToArray();
    }
}

public sealed record OwnedHeightInspectionArm(OwnedHeightInspectionRoute Route, string ProjectSchema,
    string RecipeSha256, ExternalInspectionConsumerIdentity Consumer);

public sealed record OwnedHeightInspectionAcquisition(OwnedHeightInspectionRoute Route, string ProductId,
    string AcquisitionId, string FrameId, string InputSha256);
