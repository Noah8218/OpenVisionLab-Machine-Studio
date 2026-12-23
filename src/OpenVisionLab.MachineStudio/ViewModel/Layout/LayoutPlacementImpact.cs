using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record LayoutSceneLink(string SubjectId, string TargetId, string Label, bool ExistingPlanLine);
public sealed record LayoutSceneGuides(bool Dragging, IReadOnlyList<LayoutSceneLink> Links, string Signal);

/// <summary>배치 검토 시점에 실제 연결을 읽는다. 같은 유닛이거나 가깝다는 이유로 연결을 추정하지 않는다.</summary>
internal static class LayoutPlacementImpact
{
    internal static string[] StepLabels(MachineProjectDocument project, IReadOnlyList<(string SequenceId, string StepId)> references) =>
        references.Select(row => $"{ScreenNames.Sequence(project, row.SequenceId)} · {ScreenNames.Step(project, row.SequenceId, row.StepId)}").ToArray();

    internal static string Describe(MachineProjectDocument project, MachineLayoutViewModel layout)
    {
        var item = layout.SelectedItem!;
        var editor = layout.SelectedComponentEditor;
        string Position(double x, double y, double z) =>
            (editor?.ShowEquipmentPlacementX == false ? string.Empty : $"X {x:0.###} mm · ") +
            $"Y {y:0.###} mm" + (item.Component?.Kind == LayoutComponentKind.Camera ? $" · Z {z:0.###} mm" : string.Empty);

        // 컨베이어는 시작점, 카메라는 설치 높이로 표시한다. 속성 칸이 쓰는 기준과 같다.
        var startX = item.CurrentX - (item.Component?.Kind == LayoutComponentKind.Conveyor ? item.Width / 2 : 0);
        var position = Position(startX, item.CurrentY, item.CurrentVerticalBaseElevation + item.VerticalHeight);
        var lines = new List<string> { Name(layout, item), Text("Current", position) };
        if (editor is not null && (editor.IsXDraft || editor.IsYDraft || editor.IsZDraft))
            lines.Add(editor.TryReadPlacementCoordinates(out var x, out var y, out var z)
                ? Text("Draft", Position(x, y, z)) : Text("Invalid"));
        var signals = SignalPaths(project, layout, item).ToArray();
        if (signals.Length > 0) lines.Add(string.Join("\n", signals.Prepend(Text("Signals"))));
        lines.Add(Relationships(project, layout, [item]));
        return string.Join("\n\n", lines);
    }

    // 입력과 출력의 방향은 제어기 기준이다. 카메라의 외부 트리거는 입력을 소비한다.
    internal static IEnumerable<string> SignalPaths(MachineProjectDocument project, MachineLayoutViewModel layout, LayoutItem item)
    {
        if (string.IsNullOrWhiteSpace(item.BehaviorBindingId) ||
            project.Devices.Where(device => device.Id == item.BehaviorBindingId).Take(2).ToArray() is not [var device]) yield break;
        var ids = device.ChannelIds.ToHashSet(StringComparer.Ordinal);
        if (device.Camera is { IsHardwareTrigger: true, TriggerInputChannelId: { Length: > 0 } trigger }) ids.Add(trigger);
        if (ids.Count == 0) yield break;
        var codes = DigitalIoCommissioningViewModel.BuildChannelCodes(project);
        foreach (var id in ids.Where(id => !string.IsNullOrWhiteSpace(id)))
        {
            if (project.Channels.Where(channel => channel.Id == id).Take(2).ToArray() is not [var channel] ||
                project.Devices.Count(owner => owner.ChannelIds.Contains(id)) > 1)
            {
                yield return Text("Unresolved");
                continue;
            }
            var input = channel.Kind is ChannelKind.DigitalInput or ChannelKind.AnalogInput;
            var signal = ScreenNames.Signal(project, id);
            var code = codes.GetValueOrDefault(id, string.Empty);
            var label = string.IsNullOrWhiteSpace(signal) || signal == id ? code : $"{code} {signal}".Trim();
            if (label.Length == 0) { yield return Text("Unresolved"); continue; }
            var target = Name(layout, item);
            if (device.Camera is { IsHardwareTrigger: true } camera && camera.TriggerInputChannelId == id)
            {
                yield return $"{label} → {target}";
                continue;
            }
            var uses = project.Sequences.Select(sequence =>
            {
                var numbers = sequence.Steps.Select((step, index) => step.TargetId == id ? $"#{index + 1:00}" : null)
                    .Where(number => number is not null);
                var text = string.Join(", ", numbers);
                return project.Sequences.Count > 1 && text.Length > 0 ? $"{ScreenNames.Sequence(project, sequence.Id)} · {text}" : text;
            }).Where(text => text.Length > 0).ToArray();
            if (uses.Length == 0) yield return $"{label} · {Text("NoSignalStep")}";
            foreach (var value in uses)
                yield return input ? $"{target} → {label} → {value}" : $"{value} → {label} → {target}";
        }
    }

    internal static string Relationships(MachineProjectDocument project, MachineLayoutViewModel layout, IReadOnlyList<LayoutItem> moved)
    {
        var devices = project.Devices.GroupBy(device => device.Id).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First());
        DeviceDefinition? Device(LayoutItem item) => item.BehaviorBindingId is { Length: > 0 } id ? devices.GetValueOrDefault(id) : null;
        bool RefersTo(LayoutItem source, LayoutItem target)
        {
            var device = Device(source);
            if (source.Component?.MountedOnComponentId == target.Id || source.Component?.MaterialConveyorId == target.Id ||
                device?.Sensor?.TargetComponentId == target.Id) return true;
            if (device?.Camera is not { } camera) return false;
            if (target.Component?.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage &&
                target.BehaviorBindingId is { Length: > 0 } axis &&
                (camera.Geometry?.AxisId == axis || camera.NumericalInput?.AxisId == axis)) return true;
            return camera.IsHardwareTrigger && camera.TriggerInputChannelId is { Length: > 0 } trigger &&
                Device(target)?.ChannelIds.Contains(trigger) == true && project.Devices.Count(owner => owner.ChannelIds.Contains(trigger)) == 1;
        }

        var related = layout.Items.Where(item => !moved.Contains(item) &&
            moved.Any(source => RefersTo(source, item) || RefersTo(item, source))).ToArray();
        var references = layout.StepReferencesFor([.. moved, .. related]);
        var devicesText = related.Length == 0 ? Text("NoLinks") : Text("Links", string.Join(", ", related.Select(item => Name(layout, item))));
        return string.Join("\n", new[] { devicesText, Text("Steps", references.Count) }.Concat(StepLabels(project, references)));
    }

    internal static IReadOnlyList<LayoutSceneLink> Connections(MachineProjectDocument project, IReadOnlyList<LayoutItem> items,
        HashSet<string>? connected = null, MachineLayoutViewModel? selection = null)
    {
        var byId = items.GroupBy(item => item.Id).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First());
        var devices = project.Devices.GroupBy(device => device.Id).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First());
        var byBinding = items.Where(item => !string.IsNullOrEmpty(item.BehaviorBindingId)).GroupBy(item => item.BehaviorBindingId!)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First());
        var channels = project.Channels.GroupBy(channel => channel.Id).Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet();
        var owners = project.Devices.SelectMany(device => device.ChannelIds.Select(id => (id, device.Id)))
            .Where(pair => channels.Contains(pair.id)).GroupBy(pair => pair.id).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Id);
        var links = new List<LayoutSceneLink>();
        foreach (var item in byId.Values)
        {
            if (item.Component is not { } part) continue;
            var device = item.BehaviorBindingId is { Length: > 0 } id && byBinding.ContainsKey(id) ? devices.GetValueOrDefault(id) : null;
            if (device?.ChannelIds.Any(owners.ContainsKey) == true) connected?.Add(item.Id);
            void Add(LayoutItem? target, string key, bool existing = false, string? signal = null)
            {
                if (target is null || target == item || !byId.ContainsKey(target.Id)) return;
                connected?.Add(item.Id);
                connected?.Add(target.Id);
                if (selection?.SelectedItem is not { } selected || selected.Id != item.Id && selected.Id != target.Id) return;
                var other = item.Id == selected.Id ? target : item;
                var name = key == "V4Line.Mount" ? Name(selection, other) : NameForScene(selection, other);
                var caption = OpenVisionLanguageService.T(key);
                if (signal is not null && ScreenNames.Signal(project, signal) is { Length: > 0 } label && label != signal)
                    caption += " · " + label;
                links.Add(new(item.Id, target.Id, caption + " · " + name, existing));
            }
            void Channel(string? channel, string key)
            {
                if (channel is { Length: > 0 } && owners.TryGetValue(channel, out var owner))
                    Add(byBinding.GetValueOrDefault(owner), key, true, channel);
            }
            if (part.MaterialConveyorId is { Length: > 0 } carrier && byId.TryGetValue(carrier, out var conveyor) &&
                conveyor.UnitId == item.UnitId && LayoutComponentAuthoringService.IsMaterialCarrier(conveyor.Component!, item.UnitId, project.Devices))
                Add(conveyor, "R24.Field.materialCarrier", part.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition);
            if (device?.Sensor is { DetectAllProducts: not true, TargetComponentId.Length: > 0 } sensor)
                Add(byId.GetValueOrDefault(sensor.TargetComponentId), "Layout.Connection.Detect");
            if (part is { Kind: LayoutComponentKind.PneumaticCylinder, MountedOnComponentId: null } &&
                device?.Properties.GetValueOrDefault("materialPushExitId") is { Length: > 0 } exitId &&
                byId.GetValueOrDefault(exitId) is { Component: { Kind: LayoutComponentKind.ExitPosition, MaterialRoute: "NG" } } exit &&
                exit.UnitId == item.UnitId) Add(exit, "MaterialSlots.PushExit");
            LayoutItem? axis = null;
            if (device?.Camera is { } camera)
            {
                if (camera.IsHardwareTrigger) Channel(camera.TriggerInputChannelId, "V4Line.TriggerInput");
                Channel(camera.LightChannelId, "V4Line.Light");
                if ((camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId) is { Length: > 0 } axisId &&
                    byBinding.GetValueOrDefault(axisId) is { Component.Kind: LayoutComponentKind.LinearStage } stage)
                {
                    axis = stage;
                    Add(axis, "V4Line.Mount", true);
                }
            }
            if (part.MountedOnComponentId is { Length: > 0 } mounted && axis?.Id != mounted)
                Add(byId.GetValueOrDefault(mounted), "V4Line.Mount");
        }
        return links;
    }

    private static string NameForScene(MachineLayoutViewModel layout, LayoutItem item) =>
        string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Id || item.Name == item.BehaviorBindingId
            ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : layout.PartLabel(item);

    internal static string Name(MachineLayoutViewModel layout, LayoutItem item)
    {
        var tag = layout.SceneChannelCodeResolver(item);
        var name = NameForScene(layout, item);
        return tag.Length == 0 ? name : $"{name} · {tag}";
    }

    private static string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Impact." + key), args);
}
