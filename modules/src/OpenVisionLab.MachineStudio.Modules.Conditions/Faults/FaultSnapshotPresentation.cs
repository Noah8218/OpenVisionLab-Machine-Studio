using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class FaultSnapshotPresentation
{
    internal static IEnumerable<(string Key, string Target, string State, string RecoveryKey)> GetAlarms(SimulationSnapshot snapshot, MachineProjectDocument? project) =>
        snapshot.GetFaults().Select(fault => (
            $"fault:{fault.Kind}:{fault.TargetId}",
            project is null ? fault.TargetId : FaultTargetName(project, snapshot, fault.TargetId),
            FaultStateText(fault.Kind, fault.ForcedValue), "Alarm.Recovery.ClearCondition"));

    internal static string? GetEquipmentState(SimulationSnapshot snapshot, LayoutItem item, MachineProjectDocument project) =>
        snapshot.GetFaults().FirstOrDefault(fault => TargetsItem(fault, item, project)) is { } match
            ? FormatFaultKind(match.Kind) : null;

    // 고장 대상 이름: 레시피(장치 · 부품 · 축 · 유닛) → 실행 스냅샷의 축 · 카메라 이름 → "레시피에 없는 장치". 대상 ID는 쓰지 않는다.
    private static string FaultTargetName(MachineProjectDocument project, SimulationSnapshot snapshot, string targetId)
    {
        if (ScreenNames.TryTarget(project, targetId) is { } name) return name;
        if (snapshot.Axes.FirstOrDefault(axis => axis.Id == targetId)?.Name is { Length: > 0 } axisName) return axisName;
        if (snapshot.Cameras.FirstOrDefault(camera => camera.Id == targetId)?.Name is { Length: > 0 } cameraName) return cameraName;
        return ScreenNames.Target(project, targetId);
    }

    // 이상 조건 행의 상태 칸: "고정 디지털 입력 · 상시 OFF", "서보 알람".
    private static string FaultStateText(SimulationFaultKind kind, bool? forcedValue)
    {
        var name = T(kind == SimulationFaultKind.AnalogInputValue ? "Verify.FaultAnalogValue" : "Fault." + kind);
        return forcedValue is { } value ? $"{name} · {T(value ? "Verify.SegAlwaysOn" : "Verify.SegAlwaysOff")}" : name;
    }

    private static bool TargetsItem(
        SimulationFaultSnapshot fault,
        LayoutItem item,
        MachineProjectDocument project)
    {
        if (string.Equals(fault.TargetId, item.Id, StringComparison.Ordinal))
        {
            return true;
        }

        if (item.Kind is LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage &&
            string.Equals(fault.TargetId, item.BehaviorBindingId, StringComparison.Ordinal))
        {
            return true;
        }

        if (item.Kind != LayoutItemKind.DigitalSensor)
        {
            return false;
        }

        var outputChannelId = project.Devices.FirstOrDefault(device =>
            string.Equals(device.Id, item.BehaviorBindingId, StringComparison.Ordinal))?.Sensor?.OutputChannelId;
        return !string.IsNullOrWhiteSpace(outputChannelId)
            && string.Equals(fault.TargetId, outputChannelId, StringComparison.Ordinal);
    }

    private static string FormatFaultKind(SimulationFaultKind kind) => kind switch
    {
        SimulationFaultKind.StuckDigitalInput => OpenVisionLanguageService.T("Equipment.FaultStuckInput"),
        SimulationFaultKind.CylinderTravelBlocked => OpenVisionLanguageService.T("Equipment.FaultTravelBlocked"),
        SimulationFaultKind.AxisMotionBlocked => OpenVisionLanguageService.T("Equipment.FaultAxisMotionBlocked"),
        SimulationFaultKind.AxisFollowingError => OpenVisionLanguageService.T("Equipment.FaultAxisFollowingError"),
        SimulationFaultKind.CylinderExtendedSensorLost => OpenVisionLanguageService.T("Equipment.FaultCylinderExtendedSensorLost"),
        SimulationFaultKind.AxisServoAlarm => OpenVisionLanguageService.T("Equipment.FaultAxisServoAlarm"),
        _ => kind.ToString().ToUpperInvariant()
    };

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
