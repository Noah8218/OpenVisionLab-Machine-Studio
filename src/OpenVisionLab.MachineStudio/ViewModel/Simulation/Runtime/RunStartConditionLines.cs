using System.Globalization;

namespace OpenVisionLab.MachineStudio.ViewModel;

public static class RunStartConditionLines
{
    /// <summary>
    /// spec5 R499 ①: 켜 둔 응답 지연이 응답 제한(insp.timeout) 이상인 외부 검사 카메라를 찾는다. 촬영 스텝 대상 카메라 중 스텝 순서로 처음 하나만 본다.
    /// LimitFix는 [응답 제한을 (올림(지연)+1) s로](null = 120 s를 넘거나 카메라 구성요소가 없어 단추 없음), CanResetDelay는 기본 지연이 응답 제한 미만일 때만 true다.
    /// </summary>
    // shortcut: 응답 제한을 넘는 카메라가 여럿이어도 첫 하나만 다룬다. 고친 뒤 다음 카메라는 실행 전 점검 · 알람 띠가 다시 잡는다.
    public static RunStartDelayLimit? DelayLimit(OpenVisionLab.Machine.Core.Projects.MachineProjectDocument project, double delaySeconds, double defaultDelaySeconds)
    {
        if (!double.IsFinite(delaySeconds) || delaySeconds <= defaultDelaySeconds) return null;
        foreach (var cameraId in RunStartEachNoteBuilder.CameraIds(project))
        {
            if (project.Devices.FirstOrDefault(device => device.Id == cameraId)?.Camera?.Inspection is not
                { Provider: OpenVisionLab.Machine.Core.Devices.CameraInspectionProvider.External2D or OpenVisionLab.Machine.Core.Devices.CameraInspectionProvider.External3D, Mode: not OpenVisionLab.Machine.Core.Devices.CameraInspectionResultMode.Record } inspection
                || delaySeconds < inspection.EffectiveTimeoutSeconds) continue;
            return new RunStartDelayLimit(cameraId, delaySeconds, inspection.EffectiveTimeoutSeconds,
                OpenVisionLab.Machine.Simulation.Readiness.RunAlarmItemBuilder.ResponseLimitFix(project, cameraId, delaySeconds), defaultDelaySeconds < inspection.EffectiveTimeoutSeconds);
        }
        return null;
    }

    /// <summary>"응답 지연 {지연} s가 응답 제한 {제한} s 이상입니다".</summary>
    public static string DelayLimitText(RunStartDelayLimit limit) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R499.DelayOverLimit"),
        limit.DelaySeconds.ToString("0.#", CultureInfo.CurrentCulture), limit.LimitSeconds.ToString(CultureInfo.CurrentCulture));
}
