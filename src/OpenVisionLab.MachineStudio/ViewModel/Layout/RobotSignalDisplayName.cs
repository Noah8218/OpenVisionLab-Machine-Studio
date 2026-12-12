using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 진공 로봇의 집기·확인 채널을 신호 목록에 보여 줄 때만 쓰는 표시 이름(저장 이름은 바꾸지 않는다).
/// 사용: <c>RobotSignalDisplayName.TryGet(project, channel.Id) ?? channel.Name</c>
/// </summary>
internal static class RobotSignalDisplayName
{
    public static string? TryGet(MachineProjectDocument project, string channelId)
    {
        foreach (DeviceDefinition device in project.Devices)
        {
            if (device.Kind != DeviceKind.Robot || device.Robot is not { IsVacuum: true } robot)
            {
                continue;
            }

            if (string.Equals(channelId, robot.GripCommandChannelId, StringComparison.Ordinal))
            {
                return $"{ScreenNames.DeviceName(project, device.Id)} · {OpenVisionLanguageService.T("S1J.RobotVacuumOn")}";
            }

            if (string.Equals(channelId, robot.GrippedChannelId, StringComparison.Ordinal))
            {
                return $"{ScreenNames.DeviceName(project, device.Id)} · {OpenVisionLanguageService.T("S1J.RobotVacuumConfirm")}";
            }
        }

        return null;
    }
}
