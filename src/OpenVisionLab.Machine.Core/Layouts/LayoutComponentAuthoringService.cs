using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Layouts;

public enum LayoutComponentAuthoringFailureKind
{
    InvalidCoordinates,
    ActiveLayoutNotFound,
    ActiveLayoutRequired,
    SensorTargetRequired,
    WorkpieceCarrierRequired,
    CameraDeviceRequired,
    UnsupportedComponentKind,
    InvalidDefinition
}

public sealed record LayoutComponentAuthoringFailure(
    LayoutComponentAuthoringFailureKind Kind,
    string? ActiveLayoutId = null,
    MachineProjectLayoutValidationError? ValidationError = null);

public sealed record LayoutComponentAddResult(
    MachineLayoutDefinition? Layout,
    LayoutComponentDefinition? Component,
    LayoutComponentAuthoringFailure? Failure)
{
    public bool IsSuccess => Layout is not null && Component is not null && Failure is null;
}

public enum LayoutComponentRemovalFailureKind
{
    NotFound,
    SensorDependency,
    WorkpieceDependency,
    MaterialPositionDependency,
    MountedComponentDependency
}

public sealed record LayoutComponentRemovalResult(
    LayoutComponentDefinition? RemovedComponent,
    LayoutComponentDefinition? BlockingComponent,
    LayoutComponentRemovalFailureKind? Failure)
{
    public bool IsSuccess => RemovedComponent is not null && Failure is null;
}

public enum LayoutComponentRemovalReferenceKind
{
    Target,
    Workpiece,
    ExpectedTarget,
    /// <summary>삭제할 장치에 장착된 장치. DependentComponentName에 그 장치 이름이 들어가고 스텝 필드는 비어 있다.</summary>
    MountedDevice,
    /// <summary>삭제할 장치에 소속된 장치(투입 컨베이어 등). DependentComponentName에 그 장치 이름이 들어가고 스텝 필드는 비어 있다.</summary>
    OwnedDevice,
    /// <summary>삭제할 장치(축)를 완료 목표로 쓰는 유닛. DependentComponentName에 그 유닛 이름이 들어가고 스텝 필드는 비어 있다.</summary>
    UnitGoal,
    /// <summary>삭제할 장치의 신호를 트리거 입력으로 쓰는 카메라. DependentComponentName에 그 카메라 이름이 들어가고 스텝 필드는 비어 있다.</summary>
    CameraTrigger,
    /// <summary>삭제할 장치의 신호를 조명 채널로 쓰는 카메라. DependentComponentName에 그 카메라 이름이 들어가고 스텝 필드는 비어 있다.</summary>
    CameraLight,
    SensorDependency,
    WorkpieceDependency,
    PusherExit
}

public sealed record LayoutComponentRemovalImpact(
    string SequenceId,
    string SequenceName,
    string StepId,
    string StepName,
    string ComponentId,
    LayoutComponentRemovalReferenceKind ReferenceKind,
    int StepNumber = 0,
    string? DependentComponentName = null);

public sealed record LayoutComponentsRemovalResult(
    IReadOnlyList<LayoutComponentDefinition> RemovedComponents,
    LayoutComponentDefinition? BlockingComponent,
    LayoutComponentRemovalFailureKind? Failure)
{
    public bool IsSuccess => RemovedComponents.Count > 0 && Failure is null;
}

/// <summary>
/// Owns project-level composition policy for authored layout components.
/// It is stateless and has no dependency on WPF or the Machine Studio shell.
/// </summary>
public sealed class LayoutComponentAuthoringService
{
    public static bool IsMaterialCarrier(LayoutComponentDefinition part, string? unitId, IEnumerable<DeviceDefinition> devices) =>
        part.UnitId == unitId && (part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.LinearStage
            || part.Kind == LayoutComponentKind.RotaryStage && devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id));

    private readonly LayoutComponentAuthoringFactory _componentFactory = new();
    private readonly LayoutComponentPlacementService _placementService = new();

    public LayoutComponentAddResult TryAdd(
        MachineProjectDocument project,
        LayoutComponentKind kind,
        string? selectedComponentId = null,
        double? worldX = null,
        double? worldY = null,
        string? unitId = null,
        NumericalCameraInputKind? cameraInputKind = null,
        string? presetId = null)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (cameraInputKind is { } inputKind && (kind != LayoutComponentKind.Camera || !Enum.IsDefined(inputKind)))
            return new(null, null, new(LayoutComponentAuthoringFailureKind.UnsupportedComponentKind));

        if (worldX.HasValue != worldY.HasValue ||
            worldX is { } x && !double.IsFinite(x) ||
            worldY is { } y && !double.IsFinite(y))
        {
            return new(null, null, new(LayoutComponentAuthoringFailureKind.InvalidCoordinates));
        }

        var previousActiveLayoutId = project.Simulation.ActiveLayoutId;
        var previousLayoutCount = project.Layouts.Count;
        var previousAxisCount = project.Axes.Count;
        var previousDeviceCount = project.Devices.Count;
        var previousChannelCount = project.Channels.Count;
        var layout = GetOrCreateActiveLayout(project, out var layoutFailure);
        if (layout is null)
        {
            return new(null, null, layoutFailure);
        }

        var previousComponentCount = layout.Components.Count;
        var component = _componentFactory.TryCreate(
            project,
            layout,
            kind,
            selectedComponentId,
            out var componentFailure,
            cameraInputKind,
            unitId,
            presetId, worldX, worldY);
        if (component is null)
        {
            RollBackAddition(
                project,
                layout,
                previousActiveLayoutId,
                previousLayoutCount,
                previousComponentCount,
                previousAxisCount,
                previousDeviceCount,
                previousChannelCount);
            return new(
                null,
                null,
                componentFailure ?? new(LayoutComponentAuthoringFailureKind.UnsupportedComponentKind));
        }

        bool useUnitDefault = false;
        if (unitId is not null)
        {
            component.UnitId = unitId;
            if (!worldX.HasValue && project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.BaseOrigin is { } origin)
                useUnitDefault = _placementService.ApplyUnitDefault(component, origin)
                    && !layout.Components.Any(existing => existing.UnitId == unitId && existing.Kind == kind);
        }

        if (worldX is { } dropX && worldY is { } dropY)
        {
            _placementService.Place(project, layout, component, dropX, dropY);
        }
        else if (_placementService.UsesIndependentDefaultPlacement(component.Kind))
        {
            var position = useUnitDefault ? (X: component.Transform.X, Y: component.Transform.Y) : _placementService.FindNearestAvailablePosition(layout, component);
            _placementService.Place(project, layout, component, position.X, position.Y, snapToGrid: !useUnitDefault);
        }

        layout.Components.Add(component);
        var validation = new MachineProjectLayoutValidator().Validate(project);
        if (!validation.IsValid)
        {
            RollBackAddition(
                project,
                layout,
                previousActiveLayoutId,
                previousLayoutCount,
                previousComponentCount,
                previousAxisCount,
                previousDeviceCount,
                previousChannelCount);
            return new(
                null,
                null,
                new(
                    LayoutComponentAuthoringFailureKind.InvalidDefinition,
                    ValidationError: validation.Errors[0]));
        }

        return new(layout, component, null);
    }

    public LayoutComponentRemovalResult TryRemove(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        string componentId)
    {
        var result = TryRemove(project, layout, new[] { componentId });
        return new(
            result.RemovedComponents.FirstOrDefault(),
            result.BlockingComponent,
            result.Failure);
    }

    public IReadOnlyList<LayoutComponentRemovalImpact> GetRemovalImpacts(
        MachineProjectDocument project,
        IReadOnlyCollection<string> componentIds)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(componentIds);

        var ids = componentIds.ToHashSet(StringComparer.Ordinal);
        var references = BuildReferences(project, ids);

        var impacts = new List<LayoutComponentRemovalImpact>();
        foreach (var sequence in project.Sequences)
        {
            for (var index = 0; index < sequence.Steps.Count; index++)
            {
                var step = sequence.Steps[index];
                var number = index + 1;
                var target = step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal
                    ? FindSignalOwner(project, references, step.TargetId) ?? step.TargetId
                    : step.TargetId;
                AddRemovalImpact(
                    impacts,
                    references,
                    sequence.Id,
                    sequence.Name,
                    step.Id,
                    step.Name,
                    target,
                    LayoutComponentRemovalReferenceKind.Target,
                    number);
                AddRemovalImpact(
                    impacts,
                    references,
                    sequence.Id,
                    sequence.Name,
                    step.Id,
                    step.Name,
                    step.WorkpieceComponentId,
                    LayoutComponentRemovalReferenceKind.Workpiece,
                    number);
                AddRemovalImpact(
                    impacts,
                    references,
                    sequence.Id,
                    sequence.Name,
                    step.Id,
                    step.Name,
                    step.ExpectedTargetId,
                    LayoutComponentRemovalReferenceKind.ExpectedTarget,
                    number);
            }
        }

        foreach (var dependent in project.Layouts.SelectMany(layout => layout.Components).Where(component => !ids.Contains(component.Id)))
        {
            if (BlockingTarget(project, dependent) is { } targetId && ids.Contains(targetId))
            {
                var kind = dependent.Kind == LayoutComponentKind.DigitalSensor
                    ? LayoutComponentRemovalReferenceKind.SensorDependency : LayoutComponentRemovalReferenceKind.WorkpieceDependency;
                impacts.Add(new(string.Empty, string.Empty, string.Empty, string.Empty, targetId, kind, DependentComponentName: dependent.Name));
            }
            if (PusherDevice(project, dependent)?.Properties?.GetValueOrDefault("materialPushExitId") is { } exitId && ids.Contains(exitId))
                impacts.Add(new(string.Empty, string.Empty, string.Empty, string.Empty, exitId, LayoutComponentRemovalReferenceKind.PusherExit, DependentComponentName: dependent.Name));
            if (MountParentId(project, dependent) is { } parentId && ids.Contains(parentId))
                impacts.Add(new(string.Empty, string.Empty, string.Empty, string.Empty, parentId, LayoutComponentRemovalReferenceKind.MountedDevice, DependentComponentName: dependent.Name));
            if (dependent.MaterialConveyorId is { } conveyorId && ids.Contains(conveyorId))
                impacts.Add(new(string.Empty, string.Empty, string.Empty, string.Empty, conveyorId, LayoutComponentRemovalReferenceKind.OwnedDevice, DependentComponentName: dependent.Name));
        }

        foreach (var (unit, componentId) in FindGoalReferences(project, references))
            impacts.Add(new(string.Empty, string.Empty, string.Empty, string.Empty, componentId, LayoutComponentRemovalReferenceKind.UnitGoal, DependentComponentName: unit.Name));
        foreach (var (device, isTrigger, componentId) in FindCameraSignalReferences(project, references))
        {
            var name = project.Layouts.SelectMany(layout => layout.Components)
                .FirstOrDefault(component => string.Equals(component.BehaviorBindingId, device.Id, StringComparison.Ordinal))?.Name ?? device.Name;
            impacts.Add(new(string.Empty, string.Empty, string.Empty, string.Empty, componentId,
                isTrigger ? LayoutComponentRemovalReferenceKind.CameraTrigger : LayoutComponentRemovalReferenceKind.CameraLight, DependentComponentName: name));
        }

        return impacts;
    }

    private static string? BlockingTarget(MachineProjectDocument project, LayoutComponentDefinition part)
    {
        if (part.Kind is not (LayoutComponentKind.DigitalSensor or LayoutComponentKind.Workpiece)) return null;
        var device = project.Devices.FirstOrDefault(candidate => candidate.Id == part.BehaviorBindingId);
        return part.Kind == LayoutComponentKind.DigitalSensor ? device?.Sensor?.TargetComponentId : device?.Workpiece?.ConveyorComponentId;
    }

    private static DeviceDefinition? PusherDevice(MachineProjectDocument project, LayoutComponentDefinition part) =>
        part.Kind == LayoutComponentKind.PneumaticCylinder ? project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId) : null;

    // LayoutMountResolver와 같은 순서로 이전 레시피의 축 장착도 찾는다.
    private static string? MountParentId(MachineProjectDocument project, LayoutComponentDefinition part)
    {
        if (part.MountedOnComponentId is not null || part.Kind != LayoutComponentKind.Camera) return part.MountedOnComponentId;
        var camera = project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera;
        var axisId = camera?.Geometry is { } geometry ? geometry.AxisId : camera?.NumericalInput?.AxisId;
        return axisId is null ? null : project.Layouts.SelectMany(layout => layout.Components)
            .FirstOrDefault(stage => stage.Kind == LayoutComponentKind.LinearStage && stage.BehaviorBindingId == axisId)?.Id;
    }

    // 완료 목표가 삭제 대상 축(장치 Id 또는 BehaviorBindingId)인 유닛.
    private static IEnumerable<(MachineUnitDefinition Unit, string ComponentId)> FindGoalReferences(
        MachineProjectDocument project,
        IReadOnlyDictionary<string, string> references)
    {
        foreach (var unit in project.Stations.SelectMany(station => station.Units))
        {
            if (unit.Goal is { Kind: "axis", Axis: { } axis } && references.TryGetValue(axis, out var componentId))
                yield return (unit, componentId);
        }
    }

    // 트리거 입력·조명 채널이 삭제 대상 장치의 신호인 카메라. 카메라 자신이 삭제 대상이면 건너뛴다.
    private static IEnumerable<(DeviceDefinition Device, bool IsTrigger, string ComponentId)> FindCameraSignalReferences(
        MachineProjectDocument project,
        IReadOnlyDictionary<string, string> references)
    {
        foreach (var device in project.Devices)
        {
            if (device.Camera is not { } camera || references.ContainsKey(device.Id)) continue;
            if (FindSignalOwner(project, references, camera.TriggerInputChannelId) is { } triggerOwner)
                yield return (device, true, triggerOwner);
            if (FindSignalOwner(project, references, camera.LightChannelId) is { } lightOwner)
                yield return (device, false, lightOwner);
        }
    }

    // 채널 ID가 "〈장치Id〉."로 시작하거나 삭제 대상 장치의 ChannelIds에 있으면 그 삭제 대상 부품 Id를 돌려준다.
    private static string? FindSignalOwner(
        MachineProjectDocument project,
        IReadOnlyDictionary<string, string> references,
        string? channelId)
    {
        if (string.IsNullOrEmpty(channelId)) return null;
        foreach (var (key, componentId) in references)
        {
            if (channelId.StartsWith(key + ".", StringComparison.Ordinal)) return componentId;
        }

        foreach (var owner in project.Devices)
        {
            if (owner.ChannelIds.Contains(channelId) && references.TryGetValue(owner.Id, out var componentId)) return componentId;
        }

        return null;
    }

    private static Dictionary<string, string> BuildReferences(MachineProjectDocument project, IReadOnlyCollection<string> ids)
    {
        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var component in project.Layouts.SelectMany(layout => layout.Components).Where(component => ids.Contains(component.Id)))
        {
            references.TryAdd(component.Id, component.Id);
            if (!string.IsNullOrWhiteSpace(component.BehaviorBindingId))
                references.TryAdd(component.BehaviorBindingId, component.Id);
        }

        return references;
    }

    public LayoutComponentsRemovalResult TryRemove(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        IReadOnlyCollection<string> componentIds) => TryRemove(project, layout, componentIds, removeReferences: false);

    /// <summary>
    /// 장치를 쓰는 스텝을 함께 지우고, 남은 스텝의 다음·오류·실패 연결을 지운 스텝 뒤 첫 남은 스텝(없으면 null=END)으로 다시 잇는다.
    /// 장착·소속(투입 컨베이어) 장치는 지우지 않고 연결만 비운다. 센서·제품 의존은 그대로 거부한다.
    /// </summary>
    public LayoutComponentsRemovalResult TryRemoveWithReferences(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        IReadOnlyCollection<string> componentIds) => TryRemove(project, layout, componentIds, removeReferences: true);

    private LayoutComponentsRemovalResult TryRemove(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        IReadOnlyCollection<string> componentIds,
        bool removeReferences)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(componentIds);

        var ids = componentIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        var components = layout.Components.Where(component => ids.Contains(component.Id)).ToArray();
        if (ids.Count == 0 || components.Length != ids.Count)
        {
            return new(Array.Empty<LayoutComponentDefinition>(), null, LayoutComponentRemovalFailureKind.NotFound);
        }

        var dependents = project.Layouts.SelectMany(definition => definition.Components).Where(candidate => !ids.Contains(candidate.Id));
        foreach (var kind in new[] { LayoutComponentKind.DigitalSensor, LayoutComponentKind.Workpiece })
        {
            var blocker = dependents.FirstOrDefault(part => part.Kind == kind && BlockingTarget(project, part) is { } target && ids.Contains(target));
            if (blocker is not null)
                return new(Array.Empty<LayoutComponentDefinition>(), blocker, kind == LayoutComponentKind.DigitalSensor
                    ? LayoutComponentRemovalFailureKind.SensorDependency : LayoutComponentRemovalFailureKind.WorkpieceDependency);
        }

        if (!removeReferences)
        {
            var dependentPosition = project.Layouts.SelectMany(candidate => candidate.Components)
                .FirstOrDefault(component => !ids.Contains(component.Id) && component.MaterialConveyorId is { } conveyorId && ids.Contains(conveyorId));
            if (dependentPosition is not null)
                return new(Array.Empty<LayoutComponentDefinition>(), dependentPosition, LayoutComponentRemovalFailureKind.MaterialPositionDependency);

            var mountedComponent = project.Layouts.SelectMany(candidate => candidate.Components)
                .FirstOrDefault(component => !ids.Contains(component.Id) && component.MountedOnComponentId is { } parentId && ids.Contains(parentId));
            if (mountedComponent is not null)
                return new(Array.Empty<LayoutComponentDefinition>(), mountedComponent, LayoutComponentRemovalFailureKind.MountedComponentDependency);
        }
        else
        {
            DetachReferences(project, ids);
        }

        layout.Components.RemoveAll(component => ids.Contains(component.Id));
        LayoutGroupNormalizer.RemoveMembers(layout, ids);
        // The index table device has no meaning without its rotary stage; its channels are left like other removals.
        project.Devices.RemoveAll(device => device.IndexTable is { } table && ids.Contains(table.RotaryStageComponentId));
        return new(components, null, null);
    }

    private void DetachReferences(MachineProjectDocument project, HashSet<string> ids)
    {
        var stepImpacts = GetRemovalImpacts(project, ids)
            .Where(impact => impact.ReferenceKind <= LayoutComponentRemovalReferenceKind.ExpectedTarget)
            .Select(impact => (impact.SequenceId, impact.StepId))
            .ToHashSet();
        foreach (var sequence in project.Sequences)
        {
            var removed = sequence.Steps.Where(step => stepImpacts.Contains((sequence.Id, step.Id))).ToDictionary(step => step.Id, StringComparer.Ordinal);
            if (removed.Count == 0) continue;

            // 지운 스텝의 다음 연결을 따라가 첫 남은 스텝을 찾는다. 끝(null)이거나 순환이면 END.
            string? Resolve(string? stepId)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                while (stepId is not null && removed.TryGetValue(stepId, out var gone))
                {
                    if (!visited.Add(stepId)) return null;
                    stepId = string.IsNullOrWhiteSpace(gone.NextStepId) ? null : gone.NextStepId;
                }

                return stepId;
            }

            sequence.Steps.RemoveAll(step => removed.ContainsKey(step.Id));
            foreach (var step in sequence.Steps)
            {
                step.NextStepId = Resolve(step.NextStepId);
                step.ErrorStepId = Resolve(step.ErrorStepId);
                step.FailureStepId = Resolve(step.FailureStepId);
            }

            // 역할 실습 R2(2026-12-06): 지운 스텝을 건너 다시 이은 생성 스텝의 연결은 사용자가 바꾼 연결이 아니다. 자동 생성 기준선에도 같은 정리를 해 두지 않으면
            // 이어지는 자동 다시 만들기가 이 스텝들을 "직접 연결을 바꾼 스텝"으로 보고 보류해, 지운 장치가 남긴 판정 분기 · 이송 대기 · 배출 스텝이 시퀀스에 남았다.
            if (sequence.UnitId is { Length: > 0 } unitId
                && project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.SequenceGeneration is { Baseline.Count: > 0 } generation)
                DetachBaselineSteps(generation.Baseline, removed.Keys);
        }

        var allComponents = project.Layouts.SelectMany(layout => layout.Components).ToArray();
        var remaining = allComponents.Where(component => !ids.Contains(component.Id)).ToArray();
        // 장착을 풀기 전에 모두 계산한다(장착 사슬이 서로 겹쳐도 풀기 전 상태 기준).
        var fixedX = remaining
            .Where(component => MountParentId(project, component) is { } parentId && ids.Contains(parentId))
            .Select(component => (Component: component, X: MountedWorldX(project, allComponents, component)))
            .ToArray();
        foreach (var (component, x) in fixedX)
        {
            component.Transform.X = x;
            component.MountedOnComponentId = null;
            if (component.Kind == LayoutComponentKind.Camera && project.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId)?.Camera is { } camera)
            {
                if (camera.Geometry is { } geometry) camera.Geometry = geometry with { AxisId = null };
                if (camera.NumericalInput is { } input) camera.NumericalInput = input with { AxisId = null };
            }
        }

        foreach (var component in remaining)
        {
            if (component.MaterialConveyorId is { } conveyorId && ids.Contains(conveyorId)) component.MaterialConveyorId = null;
            var properties = PusherDevice(project, component)?.Properties;
            if (properties?.GetValueOrDefault("materialPushExitId") is { } exitId && ids.Contains(exitId)) properties.Remove("materialPushExitId");
        }

        // 완료 목표는 "공통"으로 바꾸고, 카메라의 트리거 입력·조명 연결은 비운다. 다른 카메라 설정은 건드리지 않는다.
        var references = BuildReferences(project, ids);
        foreach (var (unit, _) in FindGoalReferences(project, references))
            unit.Goal = new UnitProcessGoalDefinition { Kind = "common" };
        foreach (var (device, isTrigger, _) in FindCameraSignalReferences(project, references).ToArray())
        {
            if (isTrigger) device.Camera!.TriggerInputChannelId = null;
            else device.Camera!.LightChannelId = null;
        }
    }

    // 기준선에서 같은 ID의 스텝을 빼고, 빠진 스텝을 가리키던 연결을 빠진 스텝의 다음으로 잇는다(시퀀스 쪽과 같은 규칙). 사용자가 바꾼 연결은 기준선과 달라 그대로 사용자 연결로 남는다.
    private static void DetachBaselineSteps(List<SequenceStepDefinition> baseline, ICollection<string> removedIds)
    {
        var gone = baseline.Where(step => step is not null && removedIds.Contains(step.Id)).GroupBy(step => step.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        if (gone.Count == 0) return;

        string? Resolve(string? stepId)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (stepId is not null && gone.TryGetValue(stepId, out var step))
            {
                if (!visited.Add(stepId)) return null;
                stepId = string.IsNullOrWhiteSpace(step.NextStepId) ? null : step.NextStepId;
            }

            return stepId;
        }

        baseline.RemoveAll(step => step is not null && gone.ContainsKey(step.Id));
        foreach (var step in baseline.Where(step => step is not null))
        {
            step.NextStepId = Resolve(step.NextStepId);
            step.ErrorStepId = Resolve(step.ErrorStepId);
            step.FailureStepId = Resolve(step.FailureStepId);
        }
    }

    // 장착을 풀면 런타임은 카메라 X를 transform.X(unmountedX)로 읽으므로 풀기 전 월드 X를 transform.X에 넣는다. Y는 장착 해제 뒤 CenterY(카메라) 또는 transform.Y라 건드리지 않는다.
    // shortcut: LayoutMountResolver.ResolveCameraPosition · ResolveWorldPosition과 같은 식(축은 HomePosition 기준) — 그쪽이 바뀌면 함께 바꾼다. Core는 Simulation을 참조할 수 없다.
    private static double MountedWorldX(MachineProjectDocument project, LayoutComponentDefinition[] components, LayoutComponentDefinition part)
    {
        var camera = part.Kind == LayoutComponentKind.Camera
            ? project.Devices.FirstOrDefault(device => string.Equals(device.Id, part.BehaviorBindingId, StringComparison.Ordinal))?.Camera
            : null;
        var parentId = MountParentId(project, part);
        var parent = components.FirstOrDefault(component => component.Id == parentId);
        if (camera is null) return part.Transform.X + ChainMoveX(project, components, parent);

        // 카메라: 장착 부모가 리니어 스테이지일 때만 스테이지 위치 + OffsetX × 방향.
        if (parent is not { Kind: LayoutComponentKind.LinearStage }) return part.Transform.X;
        return parent.Transform.X + ChainMoveX(project, components, parent) + (camera.Geometry?.OffsetX ?? 0) * StageDirectionX(parent.Transform.RotationDegrees);
    }

    private static double StageDirectionX(double rotationDegrees)
    {
        var turn = rotationDegrees % 360;
        if (turn < 0) turn += 360;
        return turn switch { 0 => 1, 90 => 0, 180 => -1, 270 => 0, _ => Math.Cos(turn * Math.PI / 180) };
    }

    private static double ChainMoveX(MachineProjectDocument project, LayoutComponentDefinition[] components, LayoutComponentDefinition? start)
    {
        double x = 0;
        // 순환은 검증기가 막지만 잘못된 입력에서 무한 루프가 되지 않게 깊이를 제한한다.
        var current = start;
        for (var depth = 0; current is not null && depth <= components.Length; depth++)
        {
            if (current.Kind == LayoutComponentKind.LinearStage
                && project.Axes.FirstOrDefault(axis => axis.Id == current.BehaviorBindingId) is { } axis)
                x += axis.HomePosition * StageDirectionX(current.Transform.RotationDegrees);
            var parentId = current.MountedOnComponentId;
            current = parentId is null ? null : components.FirstOrDefault(component => component.Id == parentId);
        }

        return x;
    }

    private static void AddRemovalImpact(
        ICollection<LayoutComponentRemovalImpact> impacts,
        IReadOnlyDictionary<string, string> componentIds,
        string sequenceId,
        string sequenceName,
        string stepId,
        string stepName,
        string? referencedComponentId,
        LayoutComponentRemovalReferenceKind referenceKind,
        int stepNumber)
    {
        if (referencedComponentId is not null && componentIds.TryGetValue(referencedComponentId, out var componentId))
        {
            impacts.Add(new(sequenceId, sequenceName, stepId, stepName, componentId, referenceKind, stepNumber));
        }
    }

    private static void RollBackAddition(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        string? previousActiveLayoutId,
        int previousLayoutCount,
        int previousComponentCount,
        int previousAxisCount,
        int previousDeviceCount,
        int previousChannelCount)
    {
        RemoveAddedItems(layout.Components, previousComponentCount);
        RemoveAddedItems(project.Axes, previousAxisCount);
        RemoveAddedItems(project.Devices, previousDeviceCount);
        RemoveAddedItems(project.Channels, previousChannelCount);
        RemoveAddedItems(project.Layouts, previousLayoutCount);
        project.Simulation.ActiveLayoutId = previousActiveLayoutId;
    }

    private static void RemoveAddedItems<T>(List<T> items, int originalCount)
    {
        if (items.Count > originalCount)
        {
            items.RemoveRange(originalCount, items.Count - originalCount);
        }
    }

    private static MachineLayoutDefinition? GetOrCreateActiveLayout(
        MachineProjectDocument project,
        out LayoutComponentAuthoringFailure? failure)
    {
        failure = null;
        var activeLayoutId = project.Simulation.ActiveLayoutId;
        if (!string.IsNullOrWhiteSpace(activeLayoutId))
        {
            var active = project.Layouts.FirstOrDefault(layout =>
                string.Equals(layout.Id, activeLayoutId, StringComparison.Ordinal));
            if (active is not null)
            {
                return active;
            }

            failure = new(LayoutComponentAuthoringFailureKind.ActiveLayoutNotFound, activeLayoutId);
            return null;
        }

        if (project.Layouts.Count == 1)
        {
            var existing = project.Layouts[0];
            project.Simulation.ActiveLayoutId = existing.Id;
            return existing;
        }

        if (project.Layouts.Count > 1)
        {
            failure = new(LayoutComponentAuthoringFailureKind.ActiveLayoutRequired);
            return null;
        }

        var layout = new MachineLayoutDefinition
        {
            Id = "main-cell",
            Name = "Main Cell",
            GridSize = 10,
            SnapToGrid = true
        };
        project.Layouts.Add(layout);
        project.Simulation.ActiveLayoutId = layout.Id;
        return layout;
    }
}
