using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Simulation.Commands;

/// <summary>내장 카메라의 비전 응답 조건을 바꾼다. 기본값을 보내면 조건이 해제된다.</summary>
public sealed class SetVisionResponseConditionsCommand : SimulationCommand
{
    public SetVisionResponseConditionsCommand(VirtualCameraResponseConditions conditions)
    {
        Conditions = conditions;
    }

    public VirtualCameraResponseConditions Conditions { get; }
}
