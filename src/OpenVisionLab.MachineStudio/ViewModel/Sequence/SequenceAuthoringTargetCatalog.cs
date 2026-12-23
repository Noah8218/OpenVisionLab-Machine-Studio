using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record SequenceAuthoringTargetCatalogSnapshot(
    IReadOnlyList<SequenceAuthoringTarget> AuthoringTargets,
    IReadOnlyList<SequenceExpectedStateTarget> ExpectedStateTargets,
    IReadOnlyList<SequenceAuthoringTarget> WorkpieceTargets);

/// <summary>
/// Builds the project-backed target views used by the Sequence editor and
/// compiler. It contains no WPF state or editor selection state.
/// </summary>
internal sealed class SequenceAuthoringTargetCatalog
{
    internal SequenceAuthoringTargetCatalogSnapshot Build(MachineProjectDocument project, string? preferredUnitId = null)
    {
        MachineLayoutDefinition? layout = GetActiveLayout(project);
        return new(
            BuildAuthoringTargets(project, layout, preferredUnitId),
            BuildExpectedStateTargets(project, layout),
            BuildWorkpieceTargets(layout));
    }

    internal IReadOnlyList<SequenceAuthoringTarget> GetTargetsForSequence(
        IReadOnlyList<SequenceAuthoringTarget> targets,
        SequenceDefinition? sequence) =>
        targets
            .Where(target => target.Kind != SequenceAuthoringTargetKind.Subsequence
                || sequence is null
                || !string.Equals(target.Id, sequence.Id, StringComparison.Ordinal))
            .Where(target => target.Kind != SequenceAuthoringTargetKind.Unit || target.Id == sequence?.UnitId)
            .Where(target => target.Kind is not (SequenceAuthoringTargetKind.FeedPosition or SequenceAuthoringTargetKind.ExitPosition) || target.InSequenceUnit)
            .ToArray();

    internal SequenceCompilationTargets BuildCompilationTargets(MachineProjectDocument project)
    {
        var channelKinds = project.Channels
            .GroupBy(channel => channel.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Kind, StringComparer.Ordinal);
        var layout = GetActiveLayout(project);
        return new SequenceCompilationTargets(
            channelKinds,
            project.Axes.Select(axis => axis.Id),
            project.Devices.Where(device => device.Kind == DeviceKind.Camera).Select(device => device.Id),
            project.Sequences.Select(sequence => sequence.Id),
            GetActiveLayout(project)?.Components
                .Where(component => component.Kind == LayoutComponentKind.Workpiece)
                .Select(component => component.Id)
                ?? Enumerable.Empty<string>(),
            project.Stations.SelectMany(station => station.Units).Select(unit => unit.Id),
            GetActiveLayout(project)?.Components.Where(component => component.Kind == LayoutComponentKind.Conveyor).Select(component => component.Id) ?? [],
            layout?.Components.Where(component => component.Kind == LayoutComponentKind.ExitPosition && component.UnitId is not null)
                .GroupBy(component => component.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().UnitId!, StringComparer.Ordinal),
            feedPositionUnits: FeedPositions(layout).GroupBy(component => component.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().UnitId!, StringComparer.Ordinal));
    }

    private static IReadOnlyList<SequenceAuthoringTarget> BuildWorkpieceTargets(
        MachineLayoutDefinition? layout)
    {
        var targets = new List<SequenceAuthoringTarget>
        {
            new SequenceAuthoringTarget(
                string.Empty,
                OpenVisionLanguageService.T(
                    "Sequence.NoWorkpieceAssociation",
                    "작업물 연결 안 함",
                    "No workpiece association"),
                SequenceAuthoringTargetKind.Workpiece)
        };
        if (layout is not null)
        {
            targets.AddRange(layout.Components
                .Where(component => component.Kind == LayoutComponentKind.Workpiece)
                .Select(component => new SequenceAuthoringTarget(
                    component.Id,
                    TargetDisplayName(component.Name, component.Id),
                    SequenceAuthoringTargetKind.Workpiece)));
        }

        return targets;
    }

    private static IReadOnlyList<SequenceAuthoringTarget> BuildAuthoringTargets(
        MachineProjectDocument project,
        MachineLayoutDefinition? layout,
        string? preferredUnitId)
    {
        var targets = new List<SequenceAuthoringTarget>();
        targets.AddRange(project.Stations.SelectMany(station => station.Units).Select(unit =>
            new SequenceAuthoringTarget(unit.Id, TargetDisplayName(UnitName(project, unit), unit.Id), SequenceAuthoringTargetKind.Unit)));
        var signalNames = BuildSignalNames(project, layout);
        var channelTags = DeviceDisplayTag.ForChannels(project);
        targets.AddRange(project.Channels
            .Where(channel => channel.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput)
            .Select(channel => new SequenceAuthoringTarget(
                channel.Id,
                TargetDisplayName(RobotSignalDisplayName.TryGet(project, channel.Id) ?? ChannelDisplayName(project, layout, channel, signalNames), channel.Id),
                channel.Kind == ChannelKind.DigitalInput
                    ? SequenceAuthoringTargetKind.DigitalInput
                    : SequenceAuthoringTargetKind.DigitalOutput,
                CylinderName: channel.Kind == ChannelKind.DigitalOutput ? CylinderNameOf(project, layout, channel.Id) : string.Empty,
                SignalName: signalNames.TryGetValue(channel.Id, out var signalName) ? signalName : string.Empty,
                ExtendedSensorId: CylinderOf(project, channel)?.ExtendedSensorChannelId ?? string.Empty,
                RetractedSensorId: CylinderOf(project, channel)?.RetractedSensorChannelId ?? string.Empty,
                DisplayTag: channelTags.TryGetValue(channel.Id, out var channelTag) ? channelTag : string.Empty,
                OutputName: OutputNameOf(project, layout, channel))));
        targets.AddRange(project.Channels.Where(channel => channel.Kind == ChannelKind.AnalogInput)
            .Select(channel => new SequenceAuthoringTarget(channel.Id, ScreenNames.ChannelName(project, channel.Id),
                SequenceAuthoringTargetKind.AnalogInput, EngineeringUnit: channel.EngineeringUnit)));
        // 시안 카드 부제 "카메라 이송 축 AX-01": 축은 project.Axes 순번, 카메라는 장치 꼬리표(CAM/HMS).
        var deviceTags = DeviceDisplayTag.ForDevices(project);
        targets.AddRange(project.Axes.Select(axis => new SequenceAuthoringTarget(
            axis.Id,
            TargetDisplayName(BoundPartName(layout, axis.Id, axis.Name, SequenceAuthoringTargetKind.Axis), axis.Id),
            SequenceAuthoringTargetKind.Axis,
            axis.HomePosition.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DisplayTag: DeviceDisplayTag.ForAxis(project, axis.Id))));
        targets.AddRange(project.Devices
            .Where(device => device.Kind == DeviceKind.Camera)
            .Select(device => new SequenceAuthoringTarget(
                device.Id,
                TargetDisplayName(BoundPartName(layout, device.Id, device.Name, SequenceAuthoringTargetKind.Camera), device.Id),
                SequenceAuthoringTargetKind.Camera,
                DisplayTag: deviceTags.TryGetValue(device.Id, out var cameraTag) ? cameraTag : string.Empty)));
        if (layout is not null)
        {
            targets.AddRange(layout.Components.Where(component => component.Kind == LayoutComponentKind.Conveyor).Select(component =>
                new SequenceAuthoringTarget(component.Id, TargetDisplayName(component.Name, component.Id), SequenceAuthoringTargetKind.Conveyor)));
            targets.AddRange(FeedPositions(layout).Select(component =>
                new SequenceAuthoringTarget(component.Id, TargetDisplayName(component.Name, component.Id), SequenceAuthoringTargetKind.FeedPosition)));
            // 배출 스텝(초안 · 삽입 메뉴 · 템플릿)은 유닛의 배출 위치를 대상으로 쓴다. 목록에 없으면 실행은 되지만 카드에 "미연결 대상"이 보였다.
            targets.AddRange(layout.Components.Where(component => component.Kind == LayoutComponentKind.ExitPosition && component.UnitId is not null).Select(component =>
                new SequenceAuthoringTarget(component.Id, TargetDisplayName(component.Name, component.Id), SequenceAuthoringTargetKind.ExitPosition)));
            targets.AddRange(layout.Components
                .Where(component => component.Kind == LayoutComponentKind.Workpiece)
                .Select(component => new SequenceAuthoringTarget(
                    component.Id,
                    TargetDisplayName(component.Name, component.Id),
                    SequenceAuthoringTargetKind.Workpiece)));
        }
        targets.AddRange(project.Sequences.Select(sequence => new SequenceAuthoringTarget(
            sequence.Id,
            TargetDisplayName(sequence.Name, sequence.Id),
            SequenceAuthoringTargetKind.Subsequence)));
        if (layout is not null && !string.IsNullOrEmpty(preferredUnitId))
        {
            HashSet<string> preferredTargets = layout.Components
                .Where(component => component.UnitId == preferredUnitId)
                .SelectMany(component => new[] { component.Id, component.BehaviorBindingId ?? string.Empty })
                .ToHashSet(StringComparer.Ordinal);
            preferredTargets.UnionWith(project.Devices.Where(device => preferredTargets.Contains(device.Id)).SelectMany(device => device.ChannelIds));
            return targets.Select(target => preferredTargets.Contains(target.Id) ? target with { InSequenceUnit = true } : target)
                .OrderByDescending(target => target.InSequenceUnit).ToArray();
        }
        return targets;
    }

    private static IEnumerable<LayoutComponentDefinition> FeedPositions(MachineLayoutDefinition? layout) =>
        layout?.Components.Where(component => component.Kind == LayoutComponentKind.FeedPosition && component.UnitId is not null
            && (component.MaterialSlots is not null || layout.Components.Any(carrier => carrier.Id == component.MaterialConveyorId
                && carrier.Kind == LayoutComponentKind.Conveyor && carrier.UnitId == component.UnitId))) ?? [];

    private static IReadOnlyList<SequenceExpectedStateTarget> BuildExpectedStateTargets(
        MachineProjectDocument project,
        MachineLayoutDefinition? layout)
    {
        var targets = project.Axes
            .Select(axis => new SequenceExpectedStateTarget(
                axis.Id,
                TargetDisplayName(BoundPartName(layout, axis.Id, axis.Name, SequenceAuthoringTargetKind.Axis), axis.Id),
                Enum.GetNames<AxisState>()))
            .ToList();
        if (layout is null)
        {
            return targets;
        }

        foreach (LayoutComponentDefinition component in layout.Components)
        {
            IReadOnlyList<string>? states = component.Kind switch
            {
                LayoutComponentKind.PneumaticCylinder => Enum.GetNames<PneumaticCylinderState>(),
                LayoutComponentKind.Conveyor => ["Stopped", "ForwardRunning", "ReverseRunning"],
                LayoutComponentKind.DigitalSensor => ["Clear", "Detected"],
                LayoutComponentKind.Workpiece => Enum.GetNames<WorkpieceInspectionState>(),
                _ => null
            };
            if (states is not null)
            {
                targets.Add(new SequenceExpectedStateTarget(
                    component.Id,
                    TargetDisplayName(component.Name, component.Id),
                    states));
            }
        }

        return targets;
    }

    internal static HashSet<string> FindForeignTargetIds(MachineProjectDocument project, string? unitId)
    {
        var foreign = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(unitId) || GetActiveLayout(project) is not { } layout) return foreign;
        var local = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in layout.Components)
        {
            if (string.IsNullOrEmpty(part.UnitId)) continue;
            var targets = part.UnitId == unitId ? local : foreign;
            targets.Add(part.Id);
            if (string.IsNullOrEmpty(part.BehaviorBindingId)) continue;
            targets.Add(part.BehaviorBindingId);
            foreach (var device in project.Devices.Where(device => device.Id == part.BehaviorBindingId))
                targets.UnionWith(device.ChannelIds);
        }
        foreign.ExceptWith(local);
        return foreign;
    }

    // 활성 배치 · 묶인 부품 이름 규칙의 원본은 ScreenNames다(장치 목록 · 장면 · 속성 열과 같은 이름).
    private static MachineLayoutDefinition? GetActiveLayout(MachineProjectDocument project) => ScreenNames.ActiveLayout(project);

    // 장치가 하나인 부품 이름(레이아웃 부품 이름 우선, 없으면 장치 이름).
    private static string DeviceDisplayName(MachineLayoutDefinition? layout, DeviceDefinition device) =>
        ScreenNames.BoundPartName(layout, device.Id) ?? (string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name);

    // 역할 실습(웨이퍼 · 렌즈, 2026-12-06): 채널 이름("Cylinder 1 Extend Command" · "Pick-and-place robot 1 Move To P1")은 장치를 넣을 때의
    // 기본 장치 이름으로 만들어져, 장비 배치에서 장치 이름을 바꿔도 스텝 표 대상 칸에 옛 이름이 남았다. 채널 이름이 소유 장치의 정의 이름으로
    // 시작하면 그 앞부분만 장치의 화면 이름(묶인 부품 이름)으로 바꿔 보인다. 채널 이름이 다른 기본 이름("Vacuum pad 1"의 "Cylinder 1 Extend Command")이면
    // 장치 신호 이름(BuildSignalNames: "장치 화면 이름 · 라벨")을 쓴다. 장치 화면 이름이 정의 이름과 같으면(이름을 바꾸지 않음) 예전처럼 채널 이름이다. 채널 정의 이름은 바꾸지 않는다.
    private static string? ChannelDisplayName(MachineProjectDocument project, MachineLayoutDefinition? layout, ChannelDefinition channel, IReadOnlyDictionary<string, string> signalNames)
    {
        var owner = project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(channel.Id, StringComparer.Ordinal));
        // 장치에 묶이지 않은 축 구동 신호("Transfer Axis 1 In Position")도 같은 화면 이름 규칙으로 보인다.
        if (owner is null || string.IsNullOrWhiteSpace(owner.Name)) return string.IsNullOrWhiteSpace(channel.Name) ? channel.Name : ScreenNames.ChannelName(project, channel.Id);
        var shown = DeviceDisplayName(layout, owner);
        // 역할 실습 R1(트레이, 2026-12-06): 뒤쪽 영어 말("Move To P4" · "In Position" · "Run")은 ScreenNames.ChannelName이 현재 언어로 바꾼다.
        if (channel.Name?.StartsWith(owner.Name, StringComparison.Ordinal) == true) return ScreenNames.ChannelName(channel.Name, owner.Name, shown);
        if (string.Equals(shown, owner.Name, StringComparison.Ordinal)) return channel.Name;
        return signalNames.TryGetValue(channel.Id, out var signalName) ? signalName : channel.Name;
    }

    // 역할 검증 3회차(비전 얼라인, 2026-12-06): I/O 출력 스텝의 자동 이름이 채널 이름 + "출력 ON"이라 "NG 부저 Buzzer On 출력 ON"처럼 말이 겹쳤다.
    // I/O 블록 출력은 동작(ON · OFF) 앞에 둘 이름만 돌려준다: 출력이 하나면 장치 화면 이름, 타워램프는 장치 이름 + 색(적색 · 황색 · 녹색, 팝업 단추와 같은 말),
    // 그 밖에는 장치 이름 + 점 이름(ScreenNames.ChannelTail). I/O 블록 출력이 아니면 빈 글이고, 자동 이름은 예전 규칙("〈대상〉 출력 ON")을 쓴다.
    private static readonly string[] TowerColorKeys = ["Seq.AutoName.LampRed", "Seq.AutoName.LampYellow", "Seq.AutoName.LampGreen"];

    private static string OutputNameOf(MachineProjectDocument project, MachineLayoutDefinition? layout, ChannelDefinition channel)
    {
        if (channel.Kind != ChannelKind.DigitalOutput) return string.Empty;
        var owner = project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IoBlock && device.ChannelIds.Contains(channel.Id, StringComparer.Ordinal));
        if (owner is null) return string.Empty;
        var shown = DeviceDisplayName(layout, owner);
        int outputs = owner.ChannelIds.Count(id => project.Channels.Any(candidate => candidate.Id == id && candidate.Kind == ChannelKind.DigitalOutput));
        if (outputs == 1) return shown;
        int index = owner.ChannelIds.IndexOf(channel.Id);
        if (index is >= 0 and < 3 && layout?.Components.Any(part => part.BehaviorBindingId == owner.Id && part.Preset == "tower") == true)
            return $"{shown} {OpenVisionLanguageService.T(TowerColorKeys[index])}";
        var prefix = owner.Name + " ";
        if (string.IsNullOrWhiteSpace(owner.Name) || channel.Name?.StartsWith(prefix, StringComparison.Ordinal) != true) return string.Empty;
        var tail = channel.Name[prefix.Length..];
        return $"{shown} {ScreenNames.ChannelTail(tail) ?? tail}";
    }

    // 전진 명령 출력 채널이면 그 실린더(전진/후진 완료 센서 채널을 찾는 데 쓴다).
    private static PneumaticCylinderDefinition? CylinderOf(MachineProjectDocument project, ChannelDefinition channel) =>
        channel.Kind != ChannelKind.DigitalOutput ? null
            : project.Devices.Select(device => device.Cylinder).FirstOrDefault(cylinder => cylinder is not null
                && string.Equals(cylinder.ExtendCommandChannelId, channel.Id, StringComparison.Ordinal));

    // 실린더 전진 명령(.ext) 출력이면 그 실린더 이름, 아니면 빈 문자열. spec5 7.10 자동 이름의 "전진 명령"/"후진 명령"에 쓴다.
    private static string CylinderNameOf(MachineProjectDocument project, MachineLayoutDefinition? layout, string channelId)
    {
        var device = project.Devices.FirstOrDefault(item => item.Cylinder is { } cylinder
            && string.Equals(cylinder.ExtendCommandChannelId, channelId, StringComparison.Ordinal));
        return device is null ? string.Empty : DeviceDisplayName(layout, device);
    }

    /// <summary>현재 배치 기준 신호 이름(채널 ID → "장치 이름 · 라벨"). 장치에 묶인 채널만 들어 있다. 장치별 스텝 표의 [신호] 보기가 쓴다(시안 signalsOf).</summary>
    internal static IReadOnlyDictionary<string, string> SignalNames(MachineProjectDocument project, string? onlyChannel = null) =>
        BuildSignalNames(project, GetActiveLayout(project), onlyChannel);

    /// <summary>
    /// 시안 v26 R04: 타이밍 차트 줄 이름. 기록 태그(신호 채널 ID, 축은 "축 ID.pos")를 장치 이름으로 바꾼다(예: 검사 컨베이어 · 카메라 이송 축).
    /// 끝말 풀이(이송 명령 · 위치 …)는 차트가 둘째 줄에 따로 보이므로 여기서는 장치 이름만 돌려준다. 모르는 태그는 null.
    /// </summary>
    internal static string? TraceTagDeviceName(MachineProjectDocument project, string tag)
    {
        var layout = GetActiveLayout(project);
        if (tag.EndsWith(".pos", StringComparison.Ordinal) && project.Axes.FirstOrDefault(axis => axis.Id == tag[..^4]) is { } axis)
            return BoundPartName(layout, axis.Id, axis.Name, SequenceAuthoringTargetKind.Axis);
        if (project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(tag, StringComparer.Ordinal)) is { } device)
            return DeviceDisplayName(layout, device);
        return project.Channels.FirstOrDefault(channel => channel.Id == tag)?.Name is { Length: > 0 } name ? name : null;
    }

    // spec5:1856 신호 이름 = 장치 이름 + " · " + 라벨(실행 · 전진 명령 · 전진 완료 · 후진 완료 · 감지 · 출력 · 입력). 신호 대기 자동 이름에 쓴다.
    private static Dictionary<string, string> BuildSignalNames(MachineProjectDocument project, MachineLayoutDefinition? layout, string? onlyChannel = null)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string? channelId, DeviceDefinition device, string labelKey)
        {
            if (!string.IsNullOrEmpty(channelId) && (onlyChannel is null || channelId == onlyChannel))
                names.TryAdd(channelId, $"{DeviceDisplayName(layout, device)} · {OpenVisionLanguageService.T(labelKey)}");
        }
        foreach (var device in project.Devices)
        {
            Add(device.Conveyor?.RunCommandChannelId, device, "Seq.SignalLabel.Run");
            // 역할 실습 R1(웨이퍼, 2026-12-06) D4: 진공 흡착(프리셋 vacuum)은 같은 신호를 진공 ON 명령 · 흡착 확인 · 해제 확인으로 부른다.
            bool vacuum = device.Cylinder is { } cylinder &&
                (onlyChannel is null || onlyChannel == cylinder.ExtendCommandChannelId || onlyChannel == cylinder.ExtendedSensorChannelId || onlyChannel == cylinder.RetractedSensorChannelId) &&
                layout?.Components.Any(part => part.BehaviorBindingId == device.Id && part.Kind == LayoutComponentKind.PneumaticCylinder && part.Preset == "vacuum") == true;
            Add(device.Cylinder?.ExtendCommandChannelId, device, vacuum ? "Seq.SignalLabel.VacuumOn" : "Seq.SignalLabel.CylinderExtend");
            Add(device.Cylinder?.ExtendedSensorChannelId, device, vacuum ? "Seq.SignalLabel.VacuumHeld" : "Seq.SignalLabel.Extended");
            Add(device.Cylinder?.RetractedSensorChannelId, device, vacuum ? "Seq.SignalLabel.VacuumReleased" : "Seq.SignalLabel.Retracted");
            Add(device.Sensor?.OutputChannelId, device, "Seq.SignalLabel.Detect");
            if (device.Kind == DeviceKind.IoBlock)
                foreach (string channelId in device.ChannelIds)
                    if (onlyChannel is null || onlyChannel == channelId)
                        Add(channelId, device, project.Channels.FirstOrDefault(channel => channel.Id == channelId)?.Kind == ChannelKind.DigitalInput ? "Seq.SignalLabel.Input" : "Seq.SignalLabel.Output");
            if (onlyChannel is not null && names.Count > 0) break;
        }
        return names;
    }

    // 사용자 화면에는 내부 키를 붙이지 않는다(2026-12-03 사용자 지시). 같은 이름의 구분은 화면 태그(DisplayTag)로 한다.
    private static string TargetDisplayName(string? name, string id) =>
        string.IsNullOrWhiteSpace(name) ? id : name;

    internal static string GetName(SequenceAuthoringTarget target)
    {
        string suffix = $" ({target.Id})";
        return target.Name.EndsWith(suffix, StringComparison.Ordinal) ? target.Name[..^suffix.Length] : target.Name;
    }

    private static string UnitName(MachineProjectDocument project, MachineUnitDefinition unit)
    {
        var name = ScreenNames.ExampleLabel(project, "Unit", unit.Id, unit.Name);
        if (string.IsNullOrWhiteSpace(unit.SlotName)) return name;
        return string.IsNullOrWhiteSpace(name) ? unit.SlotName : $"{name} / {unit.SlotName}";
    }

    private static string BoundPartName(MachineLayoutDefinition? layout, string id, string fallback, SequenceAuthoringTargetKind kind) =>
        ScreenNames.BoundPartName(layout, id, kind == SequenceAuthoringTargetKind.Axis
            ? partKind => partKind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
            : partKind => partKind == LayoutComponentKind.Camera) ?? fallback;
}
