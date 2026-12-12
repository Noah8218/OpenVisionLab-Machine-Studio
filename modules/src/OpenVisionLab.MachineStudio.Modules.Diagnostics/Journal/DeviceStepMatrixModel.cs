using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>한 칸. IsTarget이 true이면 그 스텝이 장치 또는 장치의 동작 채널을 대상으로 한다(번호 버튼).</summary>
public sealed record DeviceStepMatrixCell(int StepNumber, bool IsTarget);

/// <summary>유닛 안의 장치 한 줄. Cells는 스텝 번호 1..유닛의 MaxStep 순서다.</summary>
public sealed record DeviceStepMatrixDeviceRow(string DeviceId, string Name, IReadOnlyList<DeviceStepMatrixCell> Cells);

/// <summary>유닛 한 블록. StepNumbers는 스텝 줄(1..MaxStep)이고, MaxStep은 이 유닛 시퀀스의 스텝 수(시퀀스가 없으면 0)다.</summary>
public sealed record DeviceStepMatrixUnit(string UnitId, string Name, int MaxStep, IReadOnlyList<int> StepNumbers, IReadOnlyList<DeviceStepMatrixDeviceRow> Devices);

/// <summary>표 전체. ColumnCount는 범위 안 유닛들의 MaxStep 중 최댓값이다(표의 열 수).</summary>
public sealed record DeviceStepMatrix(int ColumnCount, IReadOnlyList<DeviceStepMatrixUnit> Units)
{
    public static DeviceStepMatrix Empty { get; } = new(0, []);
}

/// <summary>
/// 4단계 하단 패널 "장치 × 스텝" 표(spec5:1629)의 순수 계산. 화면·UI 스레드와 무관하며 프로젝트 문서만 읽는다(문서는 바꾸지 않는다).
/// 흐름: 범위(scope, scopeId)로 유닛을 고른다 → 유닛마다 그 유닛 시퀀스의 스텝 번호(시퀀스 안 순서, 1부터)와 장치 행을 만든다.
/// 소속 규칙(새로 만들지 않고 재사용): 장치 = 활성 배치(Simulation.ActiveLayoutId, 없으면 배치가 하나뿐일 때 그 배치)의 구성 요소 중
/// 작업물(Workpiece)이 아니고 UnitId가 유닛 Id인 것(MainViewModel.IsUnitDevice). 시퀀스 = 유닛 Id가 같은 첫 시퀀스(MainViewModel.SequenceNavigationItems).
/// 스텝의 대상 = 구성 요소 Id, 동작 바인딩 Id 또는 장치 정의에 연결된 현재 읽기/쓰기 채널.
/// 상태: 없음(호출마다 새 결과). 분기·반복 목적지는 보지 않는다 — 열은 시퀀스 안 순서일 뿐이다.
/// 연관: DeviceStepMatrixViewModel(표시), DeviceStepMatrixView(화면).
/// </summary>
public static class DeviceStepMatrixBuilder
{
    /// <summary>scopeId는 Unit이면 유닛 Id, Station이면 스테이션 Id이고 AllLines에서는 무시한다. 알 수 없는 Id이면 빈 표를 돌려준다.</summary>
    public static DeviceStepMatrix Build(MachineProjectDocument project, DeviceStepMatrixScope scope, string? scopeId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var units = scope switch
        {
            DeviceStepMatrixScope.AllLines => project.Stations.SelectMany(station => station.Units),
            DeviceStepMatrixScope.Station => project.Stations.Where(station => station.Id == scopeId).SelectMany(station => station.Units),
            _ => project.Stations.SelectMany(station => station.Units).Where(unit => unit.Id == scopeId)
        };
        var components = ResolveLayout(project)?.Components ?? [];
        var blocks = units.Select(unit => BuildUnit(project, components, unit)).ToArray();
        return new DeviceStepMatrix(blocks.Length == 0 ? 0 : blocks.Max(block => block.MaxStep), blocks);
    }

    private static DeviceStepMatrixUnit BuildUnit(MachineProjectDocument project, IReadOnlyList<LayoutComponentDefinition> components, MachineUnitDefinition unit)
    {
        var definedSteps = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id)?.Steps ?? [];
        IReadOnlyList<SequenceStepDefinition> steps = definedSteps.Take(definedSteps.FindLastIndex(step => step.Action != SequenceStepAction.Complete) + 1).ToArray();
        var rows = components
            .Where(component => component.Kind != LayoutComponentKind.Workpiece && component.UnitId == unit.Id)
            .Select(component =>
            {
                var targets = new HashSet<string> { component.Id };
                if (!string.IsNullOrEmpty(component.BehaviorBindingId)) targets.Add(component.BehaviorBindingId);
                var (readChannels, writeChannels) = SignalTargets(project, component);
                var cells = steps.Select((step, index) => new DeviceStepMatrixCell(index + 1,
                    targets.Contains(step.TargetId) || (step.Action switch
                    {
                        SequenceStepAction.SetSignal or SequenceStepAction.SetChannel => writeChannels.Contains(step.TargetId),
                        SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal => readChannels.Contains(step.TargetId),
                        // SequenceCompiler's legacy Wait uses a signal only when the parameter isn't empty or axisDone.
                        SequenceStepAction.Wait when !string.IsNullOrWhiteSpace(step.Parameter)
                            && !string.Equals(step.Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase) =>
                            readChannels.Contains(step.TargetId),
                        _ => false,
                    }))).ToArray();
                return new DeviceStepMatrixDeviceRow(component.Id, component.Name, cells);
            }).ToArray();
        return new DeviceStepMatrixUnit(unit.Id, unit.Name, steps.Count, Enumerable.Range(1, steps.Count).ToArray(), rows);
    }

    private static (HashSet<string> Read, HashSet<string> Write) SignalTargets(
        MachineProjectDocument project, LayoutComponentDefinition component)
    {
        if (string.IsNullOrWhiteSpace(component.BehaviorBindingId)) return ([], []);
        var devices = project.Devices.Where(device => device.Id == component.BehaviorBindingId).Take(2).ToArray();
        if (devices is not [var device]) return ([], []);

        // Typed device settings take precedence over old ChannelIds on sensors, cylinders and conveyors.
        (IEnumerable<string> Read, IEnumerable<string> Write) candidates = (component.Kind, device) switch
        {
            (LayoutComponentKind.DigitalSensor, { Kind: DeviceKind.Sensor, Sensor: { } sensor }) =>
                ([sensor.OutputChannelId], []),
            (LayoutComponentKind.PneumaticCylinder, { Kind: DeviceKind.Cylinder, Cylinder: { } cylinder }) =>
                ([cylinder.ExtendedSensorChannelId, cylinder.RetractedSensorChannelId], [cylinder.ExtendCommandChannelId]),
            (LayoutComponentKind.Conveyor, { Kind: DeviceKind.Conveyor, Conveyor: { } conveyor }) =>
                ([], [conveyor.RunCommandChannelId, conveyor.ReverseCommandChannelId]),
            (LayoutComponentKind.DigitalIo, { Kind: DeviceKind.IoBlock } block) =>
                (block.ChannelIds ?? [], block.ChannelIds ?? []),
            _ => ([], []),
        };
        return (Declared(candidates.Read, ChannelKind.DigitalInput), Declared(candidates.Write, ChannelKind.DigitalOutput));

        HashSet<string> Declared(IEnumerable<string> ids, ChannelKind kind) => ids
            .Where(id => !string.IsNullOrWhiteSpace(id)
                && project.Channels.Where(channel => channel.Id == id).Take(2).ToArray() is [var declaration]
                && declaration.Kind == kind)
            .ToHashSet(StringComparer.Ordinal);
    }

    // MachineLayoutViewModel.ResolveDefinition과 같은 규칙(그 메서드는 private이라 같은 판정을 한 번 더 둔다).
    private static MachineLayoutDefinition? ResolveLayout(MachineProjectDocument project)
    {
        var activeLayoutId = project.Simulation.ActiveLayoutId;
        if (!string.IsNullOrWhiteSpace(activeLayoutId))
            return project.Layouts.FirstOrDefault(layout => string.Equals(layout.Id, activeLayoutId, StringComparison.Ordinal));
        return project.Layouts.Count == 1 ? project.Layouts[0] : null;
    }
}
