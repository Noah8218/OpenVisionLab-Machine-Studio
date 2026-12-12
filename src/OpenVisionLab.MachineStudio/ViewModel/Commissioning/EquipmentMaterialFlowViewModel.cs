using OpenVisionLab.Machine.Extensibility;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record EquipmentUnitSlotItem(string UnitId, string Name, string CapacityText, string InstanceId, string StateText, string ActivityText = "")
{
    private static readonly Regex WorkpieceOrdinal = new(@"/WP(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// 자리에 있는 제품의 화면 번호(실행 번호를 모를 때). 실행 제품 경로 키("〈레시피〉/unit-run0001/WP001")는 "WP001", 비어 있으면("—") 빈 글이라 줄을 접는다.
    /// 경로 키 원문은 도움말(InstanceId)에만 둔다(AGENTS.md "사용자 화면에 내부 식별자를 그대로 쓰지 않는다", 시각 QA S-04).
    /// </summary>
    public string InstanceLabel => ProductNumber(InstanceId, null);

    /// <summary>
    /// 제품 번호 규칙(ScreenNames.Product와 같은 R〈실행 번호〉-WP〈순번〉). 실행 번호가 없으면 "WP001"이다.
    /// 여러 제품을 쉼표로 이은 값은 하나씩 바꾼다. 경로 키 모양이 아닌 값(사용자가 정한 이름 · "초기 배치" 문구)은 그대로 둔다.
    /// </summary>
    /// <summary>
    /// 제품 번호에 붙일 실행 번호: 실행 중이면 진행 중 실행이 받을 번호(RunHistory.ActiveRunNumber), 끝난 뒤에는 이번 세션 마지막 실행 번호 글("#3", RunHistory.SessionRunNumberText),
    /// 둘 다 없으면 null. 유닛 자리 카드(SlotProductNumberConverter)와 장면 제품 이름표(MainViewModel.SceneProductRunNumber)가 같은 규칙을 쓴다.
    /// </summary>
    public static int? ProductRunNumber(bool activeRun, int activeRunNumber, string? sessionRunNumberText)
    {
        if (activeRun && activeRunNumber > 0) return activeRunNumber;
        return sessionRunNumberText is { Length: > 0 } session
            && int.TryParse(session.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var finished) && finished > 0 ? finished : null;
    }

    public static string ProductNumber(string? instanceId, int? runNumber)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId == "—") return string.Empty;
        return string.Join(", ", instanceId.Split(", ").Select(part =>
        {
            if (WorkpieceOrdinal.Match(part) is not { Success: true } match
                || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal)) return part;
            var number = "WP" + ordinal.ToString("000", CultureInfo.InvariantCulture);
            return runNumber is > 0 ? $"R{runNumber.Value.ToString(CultureInfo.InvariantCulture)}-{number}" : number;
        }));
    }
}
public sealed record EquipmentUnitActivityItem(string UnitId, string Name, string StateText);

/// <summary>Projects one slot per unit from assigned workpiece snapshots; never owns material or execution state.</summary>
public sealed class EquipmentMaterialFlowViewModel : ViewModelBase
{
    private IReadOnlyList<EquipmentUnitSlotItem> _slots = Array.Empty<EquipmentUnitSlotItem>();
    private IReadOnlyList<EquipmentUnitActivityItem> _unitActivities = Array.Empty<EquipmentUnitActivityItem>();

    public IReadOnlyList<EquipmentUnitSlotItem> Slots => _slots;
    public bool HasSlots => _slots.Count > 0;
    public IReadOnlyList<EquipmentUnitActivityItem> UnitActivities => _unitActivities;

    public void Update(MachineProjectDocument project, IEnumerable<LayoutItem> items, SimulationSnapshot snapshot, int? productRunNumber = null)
    {
        var layoutItems = items.ToArray();
        var units = project.Stations.SelectMany(station => station.Units)
            .OrderBy(unit => unit.BaseOrigin?.X ?? 0).ThenBy(unit => unit.BaseOrigin?.Y ?? 0).ToArray();
        var partsByUnit = layoutItems.ToLookup(item => item.UnitId, StringComparer.Ordinal);
        var unitActivities = units.Select(unit =>
        {
            var parts = partsByUnit[unit.Id].ToArray();
            var targets = snapshot.Sequences.Select(sequence => (Sequence: sequence, Step: project.Sequences
                .FirstOrDefault(definition => definition.Id == (sequence.ActiveSequenceId ?? sequence.SequenceId))?.Steps
                .FirstOrDefault(step => step.Id == sequence.CurrentStepId)))
                .Where(entry => entry.Step is not null && (entry.Sequence.UnitId == unit.Id || parts.Any(part => (!string.IsNullOrWhiteSpace(entry.Step.TargetId) && entry.Step.TargetId is { } target
                    && (part.Id == target || part.BehaviorBindingId == target))
                    || (entry.Step.WorkpieceComponentId is { } workpiece && part.Id == workpiece))))
                .Select(entry => Format("Equipment.UnitCurrentTarget", string.IsNullOrWhiteSpace(entry.Step!.Name) ? entry.Step.Id : entry.Step.Name,
                    OpenVisionLanguageService.T($"Equipment.State.{entry.Sequence.Status}")
                        + (entry.Sequence.UnitId is null ? "" : " · " + Format("Equipment.UnitCycleCount", entry.Sequence.CompletedCycles, entry.Sequence.RepeatCount)))).ToArray();
            var equipment = parts.Where(part => part.Kind is LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage
                    or LayoutItemKind.PneumaticCylinder or LayoutItemKind.Conveyor)
                .Select(part => EquipmentStatusPresentation.Create(part, snapshot, project))
                .Where(state => state.IsActive || state.IsFaulted).Select(state => $"{state.Name} / {state.StateText}");
            var cameras = parts.Where(part => part.Kind == LayoutItemKind.Camera)
                .Select(part => snapshot.Cameras.FirstOrDefault(camera => camera.Id == part.BehaviorBindingId))
                .Where(camera => camera?.State is VirtualCameraState.Exposing or VirtualCameraState.Transferring
                    or VirtualCameraState.AwaitingExternalResult or VirtualCameraState.Faulted)
                .Select(camera => $"{camera!.Name} / {OpenVisionLanguageService.T($"Equipment.State.{camera.State}")}");
            var observed = targets.Concat(equipment).Concat(cameras).ToArray();
            var activity = observed.Length == 0 ? OpenVisionLanguageService.T("Equipment.UnitNoCurrentTarget") : string.Join(" / ", observed);
            return new EquipmentUnitActivityItem(unit.Id, unit.Name, activity);
        }).ToArray();
        if (!_unitActivities.SequenceEqual(unitActivities))
        {
            _unitActivities = unitActivities;
            OnPropertyChanged(nameof(UnitActivities));
        }
        var components = snapshot.LayoutComponents.ToDictionary(component => component.Id, StringComparer.Ordinal);
        var steps = project.Sequences.SelectMany(sequence => sequence.Steps).ToArray();
        var workpieces = layoutItems.Where(item => item.Kind == LayoutItemKind.Workpiece).ToLookup(item => item.UnitId, StringComparer.Ordinal);
        var slots = units.Where(_ => project.MaterialFlow.Enabled || workpieces.Count > 0).Select(unit =>
        {
            if (project.MaterialFlow.Enabled)
            {
                var slot = snapshot.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == unit.Id);
                // 2026-12-05(qa-fix-b 후속): 자리 상태 글을 카탈로그 키로 옮겼다(EN 화면에 한국어가 남았다). 이송 목적지는 유닛 키 대신 자리 이름이다.
                var destination = slot is null ? null : units.FirstOrDefault(target => target.Id == slot.DestinationUnitId);
                string slotState = slot?.State switch
                {
                    "Moving" => Format("Equipment.SlotMovingTo", destination is null ? "—" : SlotName(destination)),
                    "Reserved" => OpenVisionLanguageService.T("Equipment.SlotArrivalWait"),
                    "Occupied" when slot.Verdict is not null => Format("Equipment.SlotFinalVerdict", slot.Verdict),
                    "Occupied" when slot.RequiredInspectionCount > 0 => Format("Equipment.SlotInspectionCount", slot.InspectionCount, slot.RequiredInspectionCount),
                    "Occupied" => OpenVisionLanguageService.T("Equipment.SlotWorkpiecePresent"),
                    _ => OpenVisionLanguageService.T("Equipment.SlotEmpty")
                };
                return new EquipmentUnitSlotItem(unit.Id, SlotName(unit),
                    OpenVisionLanguageService.T("Equipment.SlotCapacity"), slot?.InstanceId ?? "—", slotState,
                    unitActivities.First(activity => activity.UnitId == unit.Id).StateText);
            }
            var positions = workpieces[unit.Id].Select(item => components.GetValueOrDefault(item.Id)).ToArray();
            var occupied = positions.Where(position => position?.IsWorkpiecePresent == true).ToArray();
            var name = Format("Equipment.MaterialSlot", unit.Name);
            var instance = occupied.Length == 0 ? "—" : string.Join(", ", occupied.Select(position => position!.WorkpieceInstanceId ?? OpenVisionLanguageService.T("Equipment.SlotInitialInstance")));
            var state = OpenVisionLanguageService.T("Equipment.SlotEmpty");
            if (occupied.Length > 1)
            {
                state = Format("Equipment.SlotCapacityExceeded", occupied.Length);
            }
            else if (positions.Any(position => position?.IsWorkpiecePresent is null))
            {
                state = OpenVisionLanguageService.T("Equipment.NoRuntimeData");
            }
            else if (occupied.Length == 1)
            {
                var runtime = occupied[0]!;
                var cameras = steps.Where(step => step.Action == SequenceStepAction.TriggerCamera && step.WorkpieceComponentId == runtime.Id)
                    .Select(step => step.TargetId).Distinct(StringComparer.Ordinal).ToArray();
                var associated = snapshot.Cameras.Where(camera => cameras.Contains(camera.Id, StringComparer.Ordinal)).ToArray();
                var results = associated.Where(camera => runtime.WorkpieceInstanceId is not null &&
                    camera.Result is { } result && result.WorkpieceComponentId == runtime.Id && result.WorkpieceInstanceId == runtime.WorkpieceInstanceId).ToArray();
                state = cameras.Length == 0 ? OpenVisionLanguageService.T("Equipment.SlotOccupied") : Format("Equipment.SlotInspectionProgress", results.Length, cameras.Length);
                if (runtime.WorkpieceInstanceId is null) state = OpenVisionLanguageService.T(cameras.Length == 0 ? "Equipment.SlotInitialPlacement" : "Equipment.SlotBeforeInspection");
                if (cameras.Length > 0 && results.Length == cameras.Length)
                {
                    state = OpenVisionLanguageService.T(results.Any(camera => camera.Result!.Decision == PlaceholderInspectionDecision.Fail)
                        ? "Equipment.SlotInspectionFailed" : "Equipment.SlotInspectionPassed");
                }
                // An active camera is attributable only when the recipe gives it a single workpiece target.
                var active = associated.Where(camera => steps.Where(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == camera.Id)
                    .Select(step => step.WorkpieceComponentId).Distinct(StringComparer.Ordinal).SequenceEqual(new[] { runtime.Id })).ToArray();
                if (active.Any(camera => camera.State == VirtualCameraState.AwaitingExternalResult)) state = OpenVisionLanguageService.T("Equipment.SlotWaitingResult");
                else if (active.Any(camera => camera.State is VirtualCameraState.Exposing or VirtualCameraState.Transferring)) state = OpenVisionLanguageService.T("Equipment.SlotInspecting");
                else if (active.Any(camera => camera.State == VirtualCameraState.Faulted)) state = OpenVisionLanguageService.T("Equipment.SlotInspectionError");
                if (runtime.CarrierComponentId is { } carrier && components.TryGetValue(carrier, out var conveyor) && conveyor.ConveyorRunning == true)
                    state = OpenVisionLanguageService.T("Equipment.SlotMoving") + " / " + state;
            }
            return new EquipmentUnitSlotItem(unit.Id, name, OpenVisionLanguageService.T("Equipment.SlotCapacity"), instance, state,
                unitActivities.First(activity => activity.UnitId == unit.Id).StateText);
        }).ToArray();
        if (MachineModules.Current.Get<IMaterialHandlingShellModule>() is { } materialHandling)
            slots = [.. slots, .. materialHandling.DescribePositions(snapshot, productRunNumber)];
        if (_slots.SequenceEqual(slots)) return;
        _slots = slots;
        OnPropertyChanged(nameof(Slots));
        OnPropertyChanged(nameof(HasSlots));
    }

    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);

    // 흐름 켠 자리 이름: 사용자가 정한 자리 이름, 없으면 "〈유닛 이름〉 자리"(Equipment.MaterialSlot).
    private static string SlotName(MachineUnitDefinition unit) =>
        string.IsNullOrWhiteSpace(unit.SlotName) ? Format("Equipment.MaterialSlot", unit.Name) : unit.SlotName;
}
