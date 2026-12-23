using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>호환 장치의 교체 또는 촬영 대상 변경을 검토하고 한 건의 편집으로 적용한다.</summary>
internal sealed class DeviceReplacement
{
    private bool _reviewing;

    internal async Task<bool> ReviewAsync(MainViewModel main, Func<PlacementReview, PlacementDecision> choose, Func<bool> canEdit)
    {
        if (_reviewing || !canEdit() || !main._layoutAuthoring.CanApplyDefinitionChange) return false;
        _reviewing = true;
        try
        {
            var title = Text("Title");
            bool Reject(string reason)
            {
                choose(new(title, Text(reason), 0));
                return false;
            }
            var layout = main.Layout;
            var project = main.CurrentProject;
            if (layout.SelectedItems is not [{ Component: { } part }] || layout.Definition is not { } definition
                || !definition.Components.Contains(part) || part.Kind is not (LayoutComponentKind.DigitalSensor
                    or LayoutComponentKind.Conveyor or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.Camera)) return Reject("Unsupported");
            if (part.Kind == LayoutComponentKind.Camera)
                return await ReviewCameraAsync(main, project, definition, part, choose, canEdit);

            if (string.IsNullOrWhiteSpace(part.BehaviorBindingId)
                || project.Layouts.SelectMany(item => item.Components).Count(item => item.BehaviorBindingId == part.BehaviorBindingId) != 1
                || project.Devices.Where(item => item.Id == part.BehaviorBindingId).ToArray() is not [var device]
                || !HasCompatibleSignals(project, part.Kind, device)) return Reject("Conflict");
            var models = Models(project, part.Kind);
            var current = LayoutComponentPresetCatalog.Find(part.Preset ?? "")?.IsDefault == true ? null : part.Preset;
            if (models.Where(model => model.Id == current).ToArray() is not [var original]) return Reject("Unsupported");
            var options = models.Where(model => model != original).ToArray();
            if (options.Length == 0) return Reject("Unsupported");

            var store = new ProjectDocumentStore();
            var before = store.Serialize(project);
            var revision = main._projectLifecycle.Revision;
            var edit = layout.EditRevision;
            var scope = layout.ViewOptions.SimulationViewScopeVersion;
            var impact = LayoutPlacementImpact.Describe(project, layout);
            for (int i = 0; ; i = (i + 1) % options.Length)
            {
                var option = options[i];
                var defaults = new MachineProjectDocument
                {
                    Simulation = { FixedStepMilliseconds = project.Simulation.FixedStepMilliseconds },
                    CustomEquipmentTypes = project.CustomEquipmentTypes
                };
                var candidate = new LayoutComponentAuthoringFactory().TryCreate(defaults, new MachineLayoutDefinition(), part.Kind, null,
                    out _, unitId: part.UnitId ?? "preview", presetId: option.Id);
                if (candidate is null || defaults.Devices is not [var replacement] || !HasCompatibleSignals(defaults, part.Kind, replacement))
                    return Reject("Conflict");

                var message = string.Join("\n\n", Text("Choice", i + 1, options.Length, original.Name, option.Name),
                    Describe(part, device, candidate, replacement), impact, Text("Preserve"));
                var decision = choose(new(title, message, options.Length));
                if (decision == PlacementDecision.Cancel) return false;
                if (!canEdit() || !main._layoutAuthoring.CanApplyDefinitionChange || main.CurrentProject != project
                    || main._projectLifecycle.Revision != revision || layout.EditRevision != edit || layout.Definition != definition
                    || layout.ViewOptions.SimulationViewScopeVersion != scope || layout.SelectedItems.Count != 1
                    || layout.SelectedItem?.Component != part || !project.Devices.Contains(device) || before != store.Serialize(project))
                    return Reject("Changed");
                if (decision == PlacementDecision.Next) continue;
                if (decision != PlacementDecision.Apply) return false;

                var preview = store.Load(before);
                var previewPart = preview.Layouts.Single(item => item.Id == definition.Id).Components.Single(item => item.Id == part.Id);
                Apply(previewPart, preview.Devices.Single(item => item.Id == device.Id), candidate, replacement);
                if (!new MachineProjectLayoutValidator().Validate(preview).IsValid) return Reject("Invalid");
                using (main.Layout.EditHistory.BeginEdit(title))
                {
                    if (!main._layoutAuthoring.TryApplyStationChangeWithoutGeneration(() => Apply(part, device, candidate, replacement))) return false;
                }
                main.MarkProjectChanged();
                main.RefreshDefinitionPresentation(part.Id);
                main.InvalidateCommands();
                main.ShowToast(Text("Done", option.Name));
                return true;
            }
        }
        finally { _reviewing = false; }
    }

    private static async Task<bool> ReviewCameraAsync(MainViewModel main, MachineProjectDocument project, MachineLayoutDefinition layout,
        LayoutComponentDefinition part, Func<PlacementReview, PlacementDecision> choose, Func<bool> canEdit)
    {
        var title = Text("CameraTitle");
        bool Reject(string key)
        {
            choose(new(title, Text(key), 0));
            return false;
        }

        if (!CameraTargetReplacement.TryPlan(project, layout, part, out var plan, out var reason))
            return Reject(reason);

        var store = new ProjectDocumentStore();
        var before = store.Serialize(project);
        var projectPath = main.CurrentProjectPath;
        var session = main._projectLifecycle.SessionId;
        var revision = main._projectLifecycle.Revision;
        var edit = main.Layout.EditRevision;
        var scope = main.Layout.ViewOptions.SimulationViewScopeVersion;
        bool IsCurrent() => canEdit() && main._layoutAuthoring.CanApplyDefinitionChange && main.CurrentProject == project
            && main._projectLifecycle.SessionId == session && main._projectLifecycle.Revision == revision
            && main.Layout.EditRevision == edit && main.Layout.Definition == layout
            && main.Layout.ViewOptions.SimulationViewScopeVersion == scope && main.Layout.SelectedItems is [{ Component: var selected }]
            && selected == part && main.CurrentProjectPath == projectPath && before == store.Serialize(project);

        if (plan.ImageSet is { } imageSet)
        {
            bool filesValid = await imageSet.VerifyAsync(projectPath);
            if (!IsCurrent()) return Reject("Changed");
            if (!filesValid) return Reject("CameraImageSetInvalid");
        }

        var original = ScreenNames.Device(project, part.BehaviorBindingId);
        var steps = string.Join(Environment.NewLine, plan.Steps.Select(step =>
            Text("CameraStep", ScreenNames.Sequence(project, step.SequenceId), ScreenNames.Step(project, step.SequenceId, step.StepId),
                ScreenNames.StepAction(step.Action))));
        for (int i = 0; ; i = (i + 1) % plan.CandidateIds.Count)
        {
            var candidateId = plan.CandidateIds[i];
            var candidate = ScreenNames.Device(project, candidateId);
            var message = string.Join("\n\n", Text("Choice", i + 1, plan.CandidateIds.Count, original, candidate),
                $"{Text("CameraSteps")}{Environment.NewLine}{steps}", Text("CameraPreserve"), Text("CameraVerify"));
            var decision = choose(new(title, message, plan.CandidateIds.Count));
            if (decision == PlacementDecision.Cancel) return false;
            if (!IsCurrent()) return Reject("Changed");
            if (decision == PlacementDecision.Next) continue;
            if (decision != PlacementDecision.Apply) return false;

            if (plan.ImageSet is { } imageSetToApply)
            {
                bool filesValid = await imageSetToApply.VerifyAsync(projectPath);
                if (!IsCurrent()) return Reject("Changed");
                if (!filesValid) return Reject("CameraImageSetInvalid");
            }

            var preview = store.Load(before);
            plan.Apply(preview, candidateId);
            if (!new MachineProjectLayoutValidator().Validate(preview).IsValid) return Reject("Invalid");
            if (!main._layoutAuthoring.TryApplyStationChangeWithoutGeneration(() => plan.Apply(project, candidateId), title))
                return false;
            main.MarkProjectChanged();
            main.RefreshDefinitionPresentation(part.Id);
            main.InvalidateCommands();
            main.ShowToast(Text("CameraDone", candidate));
            return true;
        }
    }

    private static List<(string? Id, string Name)> Models(MachineProjectDocument project, LayoutComponentKind kind)
    {
        var models = MachineLayoutViewModel.DeviceCardCatalog.Where(card => card.Kind == kind
                && card.PresetId is null or "sens-prox" or "sens-fiber" or "conv-roller" or "conv-timing" or "cyl-electric")
            .Select(card => (Id: card.PresetId, Name: card.DisplayName)).ToList();
        foreach (var type in project.CustomEquipmentTypes ?? [])
            if (type.IsUsable && type.Kind == kind && project.CustomEquipmentTypes!.Count(other => other.Id == type.Id) == 1)
                models.Add((type.Id, type.Name));
        return models;
    }

    private static bool HasCompatibleSignals(MachineProjectDocument project, LayoutComponentKind kind, DeviceDefinition device)
    {
        (string Id, ChannelKind Direction)[] signals = kind switch
        {
            LayoutComponentKind.DigitalSensor when device is { Kind: DeviceKind.Sensor, Sensor: { } sensor } =>
                [(sensor.OutputChannelId, ChannelKind.DigitalInput)],
            LayoutComponentKind.Conveyor when device is { Kind: DeviceKind.Conveyor, Conveyor: { } belt } =>
                [(belt.RunCommandChannelId, ChannelKind.DigitalOutput), (belt.ReverseCommandChannelId, ChannelKind.DigitalOutput)],
            LayoutComponentKind.PneumaticCylinder when device is { Kind: DeviceKind.Cylinder, Cylinder: { } cylinder }
                && string.IsNullOrEmpty(device.Properties?.GetValueOrDefault("materialPushExitId")) =>
                [(cylinder.ExtendCommandChannelId, ChannelKind.DigitalOutput), (cylinder.ExtendedSensorChannelId, ChannelKind.DigitalInput),
                    (cylinder.RetractedSensorChannelId, ChannelKind.DigitalInput)],
            _ => []
        };
        return signals.Length > 0 && device.ChannelIds.Count == signals.Length && signals.Select(signal => signal.Id).Distinct().Count() == signals.Length
            && signals.All(signal => !string.IsNullOrWhiteSpace(signal.Id) && device.ChannelIds.Contains(signal.Id)
                && project.Devices.Count(owner => owner.ChannelIds.Contains(signal.Id)) == 1
                && project.Channels.Where(channel => channel.Id == signal.Id).ToArray() is [var channel] && channel.Kind == signal.Direction);
    }

    private static string Describe(LayoutComponentDefinition part, DeviceDefinition device, LayoutComponentDefinition candidate, DeviceDefinition replacement)
    {
        var changes = new List<string>();
        if (device.Sensor is { } sensor && replacement.Sensor is { } next)
        {
            if (part.Size.Width != candidate.Size.Width) changes.Add(Text("Width", part.Size.Width, candidate.Size.Width));
            if (sensor.OnDelayMilliseconds != next.OnDelayMilliseconds || sensor.OffDelayMilliseconds != next.OffDelayMilliseconds)
                changes.Add(Text("Delay", sensor.OnDelayMilliseconds, sensor.OffDelayMilliseconds, next.OnDelayMilliseconds, next.OffDelayMilliseconds));
        }
        if (device.Conveyor is { } belt && replacement.Conveyor is { } other && belt.SpeedUnitsPerSecond != other.SpeedUnitsPerSecond)
            changes.Add(Text("Speed", belt.SpeedUnitsPerSecond, other.SpeedUnitsPerSecond));
        if (device.Cylinder is { } cylinder && replacement.Cylinder is { } actuator)
        {
            if (cylinder.Stroke != actuator.Stroke) changes.Add(Text("Stroke", cylinder.Stroke, actuator.Stroke));
            if (cylinder.ExtendDurationMilliseconds != actuator.ExtendDurationMilliseconds || cylinder.RetractDurationMilliseconds != actuator.RetractDurationMilliseconds)
                changes.Add(Text("Travel", cylinder.ExtendDurationMilliseconds, cylinder.RetractDurationMilliseconds,
                    actuator.ExtendDurationMilliseconds, actuator.RetractDurationMilliseconds));
        }
        return changes.Count == 0 ? Text("Same") : string.Join(Environment.NewLine, changes);
    }

    private static void Apply(LayoutComponentDefinition part, DeviceDefinition device, LayoutComponentDefinition candidate, DeviceDefinition replacement)
    {
        part.Preset = candidate.Preset;
        if (device.Sensor is { } sensor && replacement.Sensor is { } next)
        {
            part.Size.Width = candidate.Size.Width;
            sensor.OnDelayMilliseconds = next.OnDelayMilliseconds;
            sensor.OffDelayMilliseconds = next.OffDelayMilliseconds;
            sensor.UseMillisecondDelays = next.UseMillisecondDelays;
        }
        if (device.Conveyor is { } belt && replacement.Conveyor is { } other) belt.SpeedUnitsPerSecond = other.SpeedUnitsPerSecond;
        if (device.Cylinder is { } cylinder && replacement.Cylinder is { } actuator)
        {
            cylinder.Stroke = actuator.Stroke;
            cylinder.ExtendDurationMilliseconds = actuator.ExtendDurationMilliseconds;
            cylinder.RetractDurationMilliseconds = actuator.RetractDurationMilliseconds;
        }
    }

    private static string Text(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Replace." + key), values);
}
