using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>촬영 조건의 조명(gain) · 흔들림 · 블러 · 노이즈를 합성 카메라 설정에 얹는다. 위치(WpDx · WpDz)와 축 오차는 여기서 다루지 않는다.</summary>
internal static class CaptureConditionCameraSettings
{
    public static NumericalCameraSettings Apply(NumericalCameraSettings settings, CaptureConditionValues? c, double placementX = 0, double placementY = 0)
    {
        if (placementX != 0 || placementY != 0) settings = settings with { OffsetX = settings.OffsetX + placementX, OffsetY = settings.OffsetY + placementY };
        // 조건이 없거나 모두 기본값이면 같은 참조를 돌려 기존 레시피와 영상이 같게 한다.
        if (c is null || c.Gain == 1 && c.Noise == 2 && c.Blur == 0 && c.Shake == 0 && c.Yaw == 0 && c.Tilt == 0) return settings;
        return settings with
        {
            // shortcut: 조명이 Validate 상한 4를 넘으면 4로 자른다, 조건 gain 범위가 넓어지면 상한을 다시 본다.
            Light = Math.Clamp(settings.Light * c.Gain, 0, 4),
            Shake = settings.Shake + c.Shake,
            Yaw = settings.Yaw + c.Yaw,
            Tilt = settings.Tilt + c.Tilt,
            // 블러 반경 상한 4는 Validate 한도이며 조건 Blur 범위 0~4px와 같다.
            BlurRadius = Math.Clamp(settings.BlurRadius + (int)Math.Round(c.Blur), 0, 4),
            // 카메라 기본 노이즈가 2라서 단순 합산하면 기본 조건에서 영상이 바뀐다. 기준 2와의 차이만 더한다.
            NoiseSigma = c.Noise == 2 ? settings.NoiseSigma : Math.Clamp((settings.NoiseSigma ?? 2) + (c.Noise - 2), 0, 30),
        };
    }
}
