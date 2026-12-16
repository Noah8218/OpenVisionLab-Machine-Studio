using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Projects;

/// <summary>유닛 하나를 새 ID로 복제할 때 더할 객체들과 확인용 정보. 만든 뒤 대상 프로젝트는 바뀌지 않는다.</summary>
public sealed record UnitClonePlan(
    MachineUnitDefinition Unit,
    string StationId,
    string LayoutId,
    IReadOnlyList<LayoutComponentDefinition> Components,
    IReadOnlyList<LayoutGroupDefinition> Groups,
    IReadOnlyList<VirtualAxisDefinition> Axes,
    IReadOnlyList<DeviceDefinition> Devices,
    IReadOnlyList<ChannelDefinition> Channels,
    IReadOnlyList<SequenceDefinition> Sequences,
    IReadOnlyList<KeyValuePair<string, string>> IdMap,
    IReadOnlyList<string> ExternalReferences,
    IReadOnlyList<string> MissingExternalReferences,
    IReadOnlyList<BlueprintExternalLink> ExternalLinks)
{
    /// <summary>화면의 스텝 수와 같게 끝(완료) 스텝은 세지 않는다.</summary>
    public int StepCount => UnitBlueprintCloner.CountSteps(Sequences);
}

/// <summary>보관용으로 떼어 낸 유닛 하나짜리 프로젝트와, 원래 레시피에서 그 유닛 밖에 있던 ID 목록.</summary>
public sealed record UnitBlueprintSnapshot(MachineProjectDocument Project, IReadOnlyList<string> ExternalIds, int DeviceCount, int StepCount)
{
    public IReadOnlyList<BlueprintLinkTarget>? ExternalTargets { get; init; }
}

public sealed class UnitCloneException(string message) : Exception(message)
{
    public string? UserMessageKey { get; init; }
}

/// <summary>
/// 역할: 유닛 청사진(시안 r43ClonePlan · r43SaveBlueprint)의 순수 계산. 유닛 · 그 유닛의 배치 장치 · 장치가 묶인 축/장치 정의/채널 ·
/// 유닛 시퀀스를 모으고, 모은 객체의 ID를 새로 매긴 뒤 객체 안의 같은 문자열 참조를 모두 새 ID로 바꾼다.
/// 모은 범위 밖 ID를 가리키는 문자열은 외부 참조로 남기고 그대로 둔다(호출자가 사용자 확인을 받는다).
/// 입력 프로젝트는 읽기만 하며, 결과는 JSON 왕복으로 만든 새 객체다. 반영(Apply)도 다시 복사본을 넣으므로 계획을 여러 번 써도 섞이지 않는다.
/// </summary>
public static class UnitBlueprintCloner
{
    public const double PositionLimit = 5000d;
    private const double CenterLimit = 1000d;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // 표시 이름 · 라이브러리 형식 키는 ID와 같은 글자여도 참조가 아니다.
    private static readonly HashSet<string> TextKeys = new(StringComparer.Ordinal)
    {
        "name", "slotName", "nameMode", "preset", "teachingPositionName", "workpieceName", "unit", "engineeringUnit", "kind", "polarity", "schema",
        "markText", "recipeName", "relativePath"
    };

    private static readonly Regex NumberedId = new(@"^(.*)-(\d+)$", RegexOptions.CultureInvariant);

    private sealed class Collected
    {
        public required MachineStationDefinition Station { get; init; }
        public required MachineUnitDefinition Unit { get; init; }
        public required MachineLayoutDefinition Layout { get; init; }
        public required List<LayoutComponentDefinition> Components { get; init; }
        public required List<LayoutGroupDefinition> Groups { get; init; }
        public required List<VirtualAxisDefinition> Axes { get; init; }
        public required List<DeviceDefinition> Devices { get; init; }
        public required List<ChannelDefinition> Channels { get; init; }
        public required List<SequenceDefinition> Sequences { get; init; }
    }

    public static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument project) =>
        project.Layouts.FirstOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();

    /// <summary>[현재 유닛 청사진 보관]: 유닛 하나만 남긴 프로젝트 사본. 레시피 파일 형식과 같은 문서이므로 ProjectDocumentStore로 저장 · 읽기 한다.</summary>
    public static UnitBlueprintSnapshot Extract(MachineProjectDocument project, string unitId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var collected = Collect(project, unitId);
        var included = IncludedIds(collected);
        var station = new MachineStationDefinition { Id = collected.Station.Id, Name = collected.Station.Name, Units = [Copy(collected.Unit)] };
        var layout = new MachineLayoutDefinition
        {
            Id = collected.Layout.Id,
            Name = collected.Layout.Name,
            GridSize = collected.Layout.GridSize,
            SnapToGrid = collected.Layout.SnapToGrid,
            Components = collected.Components.Select(item => Copy(item)).ToList(),
            Groups = collected.Groups.Count > 0 ? collected.Groups.Select(item => Copy(item)).ToList() : null
        };
        var blueprint = new MachineProjectDocument
        {
            Name = collected.Unit.Name,
            Simulation = new SimulationDefinition { ActiveLayoutId = layout.Id },
            Stations = [station],
            Layouts = [layout],
            Axes = collected.Axes.Select(item => Copy(item)).ToList(),
            Devices = collected.Devices.Select(item => Copy(item)).ToList(),
            Channels = collected.Channels.Select(item => Copy(item)).ToList(),
            Sequences = collected.Sequences.Select(item => Copy(item)).ToList()
        };
        var known = AllIds(project).Where(id => !included.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var external = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in CloneObjects(collected))
            CollectExternalReferences(value, new Dictionary<string, string>(), known, external);
        var targets = BlueprintExternalLinks.Targets(project).ToDictionary(target => target.Id, StringComparer.Ordinal);
        return new UnitBlueprintSnapshot(blueprint, external.ToList(), collected.Components.Count, CountSteps(collected.Sequences))
        {
            ExternalTargets = external.Where(targets.ContainsKey).Select(id => targets[id]).ToArray()
        };
    }

    /// <summary>
    /// source의 unitId 유닛을 target에 넣을 복제 계획. source가 target과 같으면 현재 레시피 복제, 다르면 보관 청사진(스탬프)이다.
    /// blueprintExternalIds: 청사진을 보관할 때 그 유닛 밖에 있던 ID. 이 ID를 가리키는 참조가 target에 없으면 MissingExternalReferences에 담는다.
    /// 위치 편차가 범위를 넘거나 유닛을 찾지 못하면 UnitCloneException(사용자에게 보일 문구)을 던진다.
    /// </summary>
    public static UnitClonePlan Plan(MachineProjectDocument target, MachineProjectDocument source, string unitId, double dx, double dy, string? stationId,
        IReadOnlyCollection<string>? blueprintExternalIds = null,
        IReadOnlyList<BlueprintLinkTarget>? blueprintExternalTargets = null,
        IReadOnlyDictionary<string, string>? externalMappings = null) =>
        Plan(target, source, unitId, dx, dy, stationId, blueprintExternalIds, blueprintExternalTargets, externalMappings, name => name + " 복제");

    public static UnitClonePlan Plan(MachineProjectDocument target, MachineProjectDocument source, string unitId, double dx, double dy,
        string? stationId, IReadOnlyCollection<string>? blueprintExternalIds, IReadOnlyList<BlueprintLinkTarget>? blueprintExternalTargets,
        IReadOnlyDictionary<string, string>? externalMappings, Func<string, string> copyName)
    {
        ArgumentNullException.ThrowIfNull(copyName);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || Math.Abs(dx) > PositionLimit || Math.Abs(dy) > PositionLimit)
            throw new UnitCloneException("위치 편차는 ±5000 mm, 최종 배치도 ±5000 mm 범위여야 합니다.");

        var collected = Collect(source, unitId);
        var targetLayout = ActiveLayout(target) ?? throw new UnitCloneException("레시피에 배치가 없어 복제할 수 없습니다. 장치를 하나 이상 배치한 뒤 다시 시도하세요.");
        var station = (stationId is null ? null : target.Stations.FirstOrDefault(item => item.Id == stationId))
            ?? target.Stations.FirstOrDefault(item => item.Id == collected.Station.Id)
            ?? target.Stations.FirstOrDefault()
            ?? throw new UnitCloneException("레시피에 스테이션이 없어 복제할 수 없습니다. 유닛을 하나 추가한 뒤 다시 시도하세요.");

        var used = AllIds(target).ToHashSet(StringComparer.Ordinal);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new List<string>();
        var componentMap = new Dictionary<string, string>(StringComparer.Ordinal);
        // 장치 · 축 ID는 그 ID를 마디로 품은 장치 정의 · 채널 ID("device.camera-1", "di.axis-1.homed")의 새 이름에도 쓴다.
        var segmentMap = new Dictionary<string, string>(StringComparer.Ordinal);
        void Map(string id, bool component = false, bool segment = false)
        {
            if (string.IsNullOrEmpty(id) || map.ContainsKey(id)) return;
            var next = Allocate(id, used, segmentMap);
            map[id] = next;
            order.Add(id);
            if (component) componentMap[id] = next;
            if (component || segment) segmentMap[id] = next;
        }

        foreach (var component in collected.Components) Map(component.Id, component: true);
        Map(collected.Unit.Id);
        foreach (var axis in collected.Axes) Map(axis.Id, segment: true);
        foreach (var device in collected.Devices) Map(device.Id);
        foreach (var channel in collected.Channels) Map(channel.Id);
        foreach (var sequence in collected.Sequences)
        {
            Map(sequence.Id);
            foreach (var step in sequence.Steps) Map(step.Id);
        }
        foreach (var step in collected.Unit.SequenceGeneration?.Baseline ?? []) Map(step.Id);
        foreach (var group in collected.Groups) Map(group.Id);

        // 외부 참조 판정에 쓰는 "알려진 ID": 원본 레시피의 모든 ID와 보관 당시 유닛 밖 ID.
        var known = AllIds(source).ToHashSet(StringComparer.Ordinal);
        if (blueprintExternalIds is not null) known.UnionWith(blueprintExternalIds);
        var external = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in CloneObjects(collected))
            CollectExternalReferences(value, map, known, external);

        var links = BlueprintExternalLinks.Resolve(target, source, external, collected.Sequences, collected.Unit, blueprintExternalTargets);
        if (externalMappings is not null)
        {
            foreach (var link in links)
            {
                if (!externalMappings.TryGetValue(link.Id, out var mappedId)) continue;
                if (link.Options.All(option => option.Id != mappedId))
                    throw new UnitCloneException("An external target is no longer compatible.") { UserMessageKey = "Blueprint.MappingRequired" };
                map.Add(link.Id, mappedId);
            }

            var duplicateWriter = links.Where(link => link.IsWrite && map.ContainsKey(link.Id))
                .GroupBy(link => map[link.Id], StringComparer.Ordinal).Any(group => group.Count() > 1);
            if (duplicateWriter)
                throw new UnitCloneException("Two written links use the same destination.") { UserMessageKey = "Blueprint.WriteConflict" };
        }

        T Rewrite<T>(T value) where T : class
        {
            var node = JsonSerializer.SerializeToNode(value, Options) ?? throw new UnitCloneException("복제할 객체를 읽지 못했습니다.");
            node = RewriteNode(node, null, map, known, external);
            return node.Deserialize<T>(Options) ?? throw new UnitCloneException("복제한 객체를 만들지 못했습니다.");
        }

        var unit = Rewrite(collected.Unit);
        var components = collected.Components.Select(item => Rewrite(item)).ToList();
        var axes = collected.Axes.Select(item => Rewrite(item)).ToList();
        var devices = collected.Devices.Select(item => Rewrite(item)).ToList();
        var channels = collected.Channels.Select(item => Rewrite(item)).ToList();
        var sequences = collected.Sequences.Select(item => Rewrite(item)).ToList();
        var groups = collected.Groups.Select(item => Rewrite(item)).Select(group =>
        {
            group.Members = group.Members.Where(member => componentMap.ContainsValue(member)).ToList();
            group.Name += " 복제";
            return group;
        }).Where(group => group.Members.Count > 0 && componentMap.ContainsValue(group.Root)).ToList();

        // 이름: 시안처럼 유닛 · 장치 이름 뒤에 " 복제"를 붙이고, 장치 이름으로 시작하는 축 · 장치 정의 · 채널 이름은 새 장치 이름으로 바꾼다.
        var renames = new List<(string From, string To)>();
        var sourceUnitName = unit.Name;
        unit.Name = copyName(sourceUnitName);
        if (unit.SlotName == sourceUnitName + " 자리") unit.SlotName = unit.Name + " 자리";
        foreach (var component in components)
        {
            var from = component.Name;
            component.Name = copyName(from);
            if (from.Length > 0) renames.Add((from, component.Name));
        }
        renames.Sort((left, right) => right.From.Length.CompareTo(left.From.Length));
        string Rename(string name)
        {
            foreach (var (from, to) in renames)
                if (name.StartsWith(from, StringComparison.Ordinal) && !name.StartsWith(to, StringComparison.Ordinal)) return to + name[from.Length..];
            return name;
        }
        foreach (var axis in axes) axis.Name = Rename(axis.Name);
        foreach (var device in devices) device.Name = Rename(device.Name);
        foreach (var channel in channels) channel.Name = Rename(channel.Name);
        foreach (var sequence in sequences)
            sequence.Name = sourceUnitName.Length > 0 && sequence.Name.Contains(sourceUnitName, StringComparison.Ordinal)
                ? sequence.Name.Replace(sourceUnitName, unit.Name, StringComparison.Ordinal)
                : copyName(sequence.Name);

        // 위치: 장치 자리와 그 장치가 쓰는 월드 좌표(축 위치 · 장착 위치 · 감지 중심 Y · 카메라가 보는 Y)를 같은 편차로 옮긴다.
        foreach (var component in components)
        {
            component.Transform.X += dx;
            component.Transform.Y += dy;
            if (Math.Abs(component.Transform.X) > PositionLimit || Math.Abs(component.Transform.Y) > PositionLimit)
                throw new UnitCloneException("위치 편차는 ±5000 mm, 최종 배치도 ±5000 mm 범위여야 합니다.");
        }
        foreach (var axis in axes) axis.Position = axis.Position with { X = axis.Position.X + dx, Y = axis.Position.Y + dy };
        // 중심만 한도에 고정하면 복제한 장치와 감지·촬영 위치가 어긋난다. X 전용 복제는 저장된 Y를 그대로 유지한다.
        double ShiftCenter(double value, string messageKey)
        {
            double moved = value + dy;
            if (!double.IsFinite(moved) || Math.Abs(moved) > CenterLimit)
                throw new UnitCloneException("The shifted center must stay within ±1000 mm. Adjust the Y offset.") { UserMessageKey = messageKey };
            return moved;
        }
        foreach (var device in devices)
        {
            device.MountPosition = device.MountPosition with { X = device.MountPosition.X + dx, Y = device.MountPosition.Y + dy };
            if (dy == 0) continue;
            if (device.Sensor is { DetectionCenterY: { } centerY } sensor)
                sensor.DetectionCenterY = ShiftCenter(centerY, "Blueprint.SensorCenterRange");
            if (device.Camera is { Geometry: { } geometry } camera)
                camera.Geometry = geometry with { CenterY = ShiftCenter(geometry.CenterY, "Blueprint.CameraCenterRange") };
        }
        if (unit.BaseOrigin is { } origin) unit.BaseOrigin = origin with { X = origin.X + dx, Y = origin.Y + dy };
        if (unit.FixedProductX is { } productX) unit.FixedProductX = productX + dx;
        if (unit.FixedProductY is { } productY) unit.FixedProductY = productY + dy;

        var targetIds = AllIds(target).ToHashSet(StringComparer.Ordinal);
        var missing = links.Where(link => !map.ContainsKey(link.Id)
                && (!targetIds.Contains(link.Id) && !targetIds.Contains(Head(link.Id)) || link.IsWrite))
            .Select(link => link.Id)
            .ToList();

        return new UnitClonePlan(unit, station.Id, targetLayout.Id, components, groups, axes, devices, channels, sequences,
            order.Select(id => new KeyValuePair<string, string>(id, map[id])).ToList(), external.ToList(), missing, links);
    }

    /// <summary>
    /// 계획을 target에 넣어도 되는지 본다. IdConflict: 새 ID가 이미 있거나 서로 겹친다(그 사이 레시피가 바뀐 경우).
    /// RuleError: 넣은 뒤 새로 생기는 첫 배치 검증 오류(원래 있던 오류는 빼고 본다). target은 바꾸지 않는다.
    /// </summary>
    public static (bool IdConflict, MachineProjectLayoutValidationError? RuleError) Validate(MachineProjectDocument target, UnitClonePlan plan) =>
        Validate(target, plan, out _);

    /// <summary>후속 검증용으로 복제 후의 독립된 문서를 돌려준다. 충돌 또는 배치 검증 실패 시 preview는 null이다.</summary>
    public static (bool IdConflict, MachineProjectLayoutValidationError? RuleError) Validate(
        MachineProjectDocument target, UnitClonePlan plan, out MachineProjectDocument? preview)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(plan);
        preview = null;
        var existing = AllIds(target).ToHashSet(StringComparer.Ordinal);
        var incoming = plan.IdMap.Select(pair => pair.Value).ToList();
        if (incoming.Count != incoming.Distinct(StringComparer.Ordinal).Count() || incoming.Any(existing.Contains)
            || target.Stations.All(station => station.Id != plan.StationId) || target.Layouts.All(layout => layout.Id != plan.LayoutId))
            return (true, null);

        var store = new ProjectDocumentStore();
        var copy = store.Load(store.Serialize(target));
        var validator = new MachineProjectLayoutValidator();
        var before = validator.Validate(copy).Errors.Select(Describe).ToHashSet(StringComparer.Ordinal);
        Apply(copy, plan);
        var ruleError = validator.Validate(copy).Errors.FirstOrDefault(error => !before.Contains(Describe(error)));
        if (ruleError is null) preview = copy;
        return (false, ruleError);
    }

    /// <summary>계획의 복사본을 target에 더한다. 호출자가 편집 이력 한 건 안에서 부른다.</summary>
    public static void Apply(MachineProjectDocument target, UnitClonePlan plan)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(plan);
        var station = target.Stations.First(item => item.Id == plan.StationId);
        var layout = target.Layouts.First(item => item.Id == plan.LayoutId);
        station.Units.Add(Copy(plan.Unit));
        layout.Components.AddRange(plan.Components.Select(item => Copy(item)));
        if (plan.Groups.Count > 0) (layout.Groups ??= []).AddRange(plan.Groups.Select(item => Copy(item)));
        target.Axes.AddRange(plan.Axes.Select(item => Copy(item)));
        target.Devices.AddRange(plan.Devices.Select(item => Copy(item)));
        target.Channels.AddRange(plan.Channels.Select(item => Copy(item)));
        target.Sequences.AddRange(plan.Sequences.Select(item => Copy(item)));
    }

    public static int CountSteps(IEnumerable<SequenceDefinition> sequences) =>
        sequences.Sum(sequence => sequence.Steps.Count(step => step.Action != SequenceStepAction.Complete));

    private static string Describe(MachineProjectLayoutValidationError error) => $"{error.Code}|{error.LayoutId}|{error.ComponentId}|{error.Message}";

    private static string Head(string value) => value.IndexOf('.') is var dot and > 0 ? value[..dot] : value;

    private static T Copy<T>(T value) where T : class =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;

    private static Collected Collect(MachineProjectDocument project, string unitId)
    {
        MachineStationDefinition? station = null;
        MachineUnitDefinition? unit = null;
        foreach (var candidate in project.Stations)
        {
            unit = candidate.Units.FirstOrDefault(item => item.Id == unitId);
            if (unit is not null) { station = candidate; break; }
        }
        if (station is null || unit is null) throw new UnitCloneException("복제할 유닛이 없습니다.");
        var layout = ActiveLayout(project) ?? throw new UnitCloneException("복제할 유닛에 배치가 없습니다.");
        var components = layout.Components.Where(component => component.UnitId == unitId).ToList();
        var componentIds = components.Select(component => component.Id).ToHashSet(StringComparer.Ordinal);
        var bindings = components.Select(component => component.BehaviorBindingId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var axes = project.Axes.Where(axis => bindings.Contains(axis.Id)).ToList();

        // 장치 정의: 장치가 직접 묶인 것과, 이 유닛 장치를 가리키는 정의(회전 테이블 · 정렬기처럼 장치 ID로 연결되는 것).
        var devices = project.Devices.Where(device => bindings.Contains(device.Id)
            || StringValues(JsonSerializer.SerializeToNode(device, Options)).Any(componentIds.Contains)).ToList();
        var channelIds = new HashSet<string>(bindings, StringComparer.Ordinal);
        foreach (var device in devices)
        {
            channelIds.UnionWith(device.ChannelIds);
            channelIds.UnionWith(StringValues(JsonSerializer.SerializeToNode(device, Options)));
        }
        // 축 신호 채널("di.axis-1.homed" 등)은 장치 정의 없이 이름 마디로만 축과 이어진다.
        var owners = new HashSet<string>(componentIds.Concat(axes.Select(axis => axis.Id)), StringComparer.Ordinal);
        var outsideChannels = project.Devices.Except(devices).SelectMany(device => device.ChannelIds)
            .Concat(layout.Components.Where(component => component.UnitId != unitId).Select(component => component.BehaviorBindingId).OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        var channels = project.Channels.Where(channel => bindings.Contains(channel.Id)
            || !outsideChannels.Contains(channel.Id) && (channelIds.Contains(channel.Id) || channel.Id.Split('.').Any(owners.Contains))).ToList();
        var sequences = project.Sequences.Where(sequence => sequence.UnitId == unitId).ToList();
        var groups = (layout.Groups ?? []).Where(group => componentIds.Contains(group.Root)).ToList();
        return new Collected
        {
            Station = station, Unit = unit, Layout = layout, Components = components, Groups = groups,
            Axes = axes, Devices = devices, Channels = channels, Sequences = sequences
        };
    }

    private static HashSet<string> IncludedIds(Collected collected)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { collected.Unit.Id };
        ids.UnionWith(collected.Components.Select(item => item.Id));
        ids.UnionWith(collected.Axes.Select(item => item.Id));
        ids.UnionWith(collected.Devices.Select(item => item.Id));
        ids.UnionWith(collected.Channels.Select(item => item.Id));
        ids.UnionWith(collected.Groups.Select(item => item.Id));
        foreach (var sequence in collected.Sequences)
        {
            ids.Add(sequence.Id);
            ids.UnionWith(sequence.Steps.Select(step => step.Id));
        }
        return ids;
    }

    private static IEnumerable<string> AllIds(MachineProjectDocument project)
    {
        foreach (var station in project.Stations)
        {
            yield return station.Id;
            foreach (var unit in station.Units)
            {
                yield return unit.Id;
                foreach (var step in unit.SequenceGeneration?.Baseline ?? []) yield return step.Id;
            }
        }
        foreach (var layout in project.Layouts)
        {
            foreach (var component in layout.Components) yield return component.Id;
            foreach (var group in layout.Groups ?? []) yield return group.Id;
        }
        foreach (var axis in project.Axes) yield return axis.Id;
        foreach (var device in project.Devices) yield return device.Id;
        foreach (var channel in project.Channels) yield return channel.Id;
        foreach (var sequence in project.Sequences)
        {
            yield return sequence.Id;
            foreach (var step in sequence.Steps) yield return step.Id;
        }
    }

    // 새 ID: 장치 ID를 마디로 품은 ID("device.camera-1", "di.sensor-1.det")는 그 마디만 새 장치 ID로 바꾼다. 그 밖에는 "접두-번호"의 다음 빈 번호.
    private static string Allocate(string id, HashSet<string> used, IReadOnlyDictionary<string, string> componentMap)
    {
        if (componentMap.Count > 0 && id.Contains('.'))
        {
            var segments = id.Split('.');
            var replaced = false;
            for (var index = 0; index < segments.Length; index++)
            {
                if (componentMap.TryGetValue(segments[index], out var next)) { segments[index] = next; replaced = true; }
            }
            var candidate = string.Join('.', segments);
            if (replaced && used.Add(candidate)) return candidate;
        }

        var match = NumberedId.Match(id);
        var prefix = match.Success ? match.Groups[1].Value : id;
        var width = match.Success ? match.Groups[2].Value.Length : 2;
        var highest = 0;
        foreach (var existing in used)
        {
            var other = NumberedId.Match(existing);
            if (other.Success && other.Groups[1].Value == prefix
                && int.TryParse(other.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                highest = Math.Max(highest, number);
        }
        for (var number = Math.Max(highest + 1, 2); ; number++)
        {
            var candidate = prefix + "-" + number.ToString(new string('0', width), CultureInfo.InvariantCulture);
            if (used.Add(candidate)) return candidate;
        }
    }

    private static JsonNode RewriteNode(JsonNode node, string? key, IReadOnlyDictionary<string, string> map, HashSet<string> known, ISet<string> external)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToList())
                {
                    if (property.Value is null) continue;
                    var rewritten = RewriteNode(property.Value, property.Key, map, known, external);
                    if (!ReferenceEquals(rewritten, property.Value)) obj[property.Key] = rewritten;
                }
                return obj;
            case JsonArray array:
                for (var index = 0; index < array.Count; index++)
                {
                    if (array[index] is not { } item) continue;
                    var rewritten = RewriteNode(item, key, map, known, external);
                    if (!ReferenceEquals(rewritten, item)) array[index] = rewritten;
                }
                return array;
            case JsonValue value when value.TryGetValue<string>(out var text) && text.Length > 0 && (key is null || !TextKeys.Contains(key)):
                if (map.TryGetValue(text, out var mapped)) return JsonValue.Create(mapped)!;
                var dot = text.IndexOf('.');
                if (dot > 0 && map.TryGetValue(text[..dot], out var head)) return JsonValue.Create(head + text[dot..])!;
                if (known.Contains(text) || (dot > 0 && known.Contains(text[..dot]))) external.Add(text);
                return node;
            default:
                return node;
        }
    }

    private static void CollectExternalReferences(object value, IReadOnlyDictionary<string, string> map, HashSet<string> known, ISet<string> external)
    {
        if (JsonSerializer.SerializeToNode(value, Options) is { } node)
            RewriteNode(node, null, map, known, external);
    }

    private static IEnumerable<object> CloneObjects(Collected collected) => collected.Components.Cast<object>().Concat(collected.Axes)
        .Concat(collected.Devices).Concat(collected.Channels).Concat(collected.Sequences).Concat(collected.Groups).Append(collected.Unit);

    private static IEnumerable<string> StringValues(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj)
                    foreach (var text in StringValues(property.Value)) yield return text;
                break;
            case JsonArray array:
                foreach (var item in array)
                    foreach (var text in StringValues(item)) yield return text;
                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                yield return text;
                break;
        }
    }
}
