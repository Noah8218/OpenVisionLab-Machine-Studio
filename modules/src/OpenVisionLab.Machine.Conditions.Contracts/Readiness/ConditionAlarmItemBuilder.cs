using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Faults;
using static OpenVisionLab.Machine.Simulation.Readiness.RunAlarmItemBuilder;

namespace OpenVisionLab.Machine.Simulation.Readiness;

public static class ConditionAlarmItemBuilder
{
    public static RunCheckItem FromFault(MachineProjectDocument project, SimulationFaultKind kind, string targetId)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(targetId);
        var part = FaultPart(project, targetId);
        string name = PartName(part, targetId);
        // 고장 시뮬레이션은 레시피가 아니라 세션 값이라 끄는 길을 먼저 둔다.
        var fixes = new List<RunCheckFix> { new(RunCheckFixKind.OpenSettings, "ClearFaultCondition", [name], new RunCheckTarget(RunCheckTargetKind.Setting, $"{kind}:{targetId}")) };
        return FaultItem($"Alarm.Fault.{kind}", part, targetId, name, fixes, $"Fault {kind} on {targetId}");
    }
}
