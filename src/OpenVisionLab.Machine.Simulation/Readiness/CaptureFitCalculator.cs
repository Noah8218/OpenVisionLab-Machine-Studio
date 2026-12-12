namespace OpenVisionLab.Machine.Simulation.Readiness;

public sealed record CaptureFitRange(double Min, double Max, double Value);

/// <summary>
/// 고칠 값 계산의 자리. 제품 전체가 시야에 들어오는 축 목표 · 이송 시간 · 카메라 X · 시야 크기를 계산해 [고치기] 단추의 값으로 쓴다.
/// 구현은 확장 모듈이 등록한다(<see cref="CaptureFitCalculator.UseValues"/>). 메서드마다 값을 낼 수 없으면 null이다.
/// </summary>
public interface ICaptureFitValues
{
    CaptureFitRange? AxisTarget(double productX, double productLength, double stageX, double cameraOffsetX,
        double fovWidth, int resolutionWidth, double? softLimitMin, double? softLimitMax, double currentValue);

    CaptureFitRange? AxisTargetAtPose(CaptureObservation observation, double fovWidth, double fovHeight, int resolutionWidth,
        (double X, double Y) direction, double? softLimitMin, double? softLimitMax, double currentValue);

    CaptureFitRange? TransportSeconds(double productStartX, double speed, double productLength, double fovCenterX,
        double fovWidth, int resolutionWidth, double currentSeconds);

    CaptureFitRange? CameraX(double productX, double productLength, double fovWidth, int resolutionWidth);

    double? FovWidthFor(double productLength, int resolutionWidth, double offset = 0);

    double? ScanLengthFor(double productLength, double offset, double fovWidth, int resolutionWidth);
}

/// <summary>
/// 역할: 시야 가장자리 여유(Margin)와 "축 범위가 제품에 닿는지" 판단은 코어가 계산하고, 고칠 값(범위 · 추천 값) 계산은 등록된 구현에 맡긴다.
/// Margin은 실행 엔진(촬영 판정)과 원인 판단이 쓰므로 코어에 둔다. 고칠 값 계산이 등록되지 않았으면(공개판) 값 메서드는 모두 null을 돌려주고,
/// 호출 쪽(RunAlarmItemBuilder · 촬영 자리 점검(ICaptureFitCheck) · 시퀀스 생성 안내)은 원인만 보이고 값 고치기 단추를 만들지 않는다.
/// 상태: 등록된 구현 하나(static). 앱 시작 때 MachineModules.Use가 한 번 정한다. 계산 자체는 상태가 없다.
/// </summary>
public static class CaptureFitCalculator
{
    private const double MinimumMarginMm = 2;
    private const double MarginPixels = 3;
    private static ICaptureFitValues? _values;

    /// <summary>고칠 값 계산이 등록돼 있으면 true(전체판).</summary>
    public static bool HasValues => Volatile.Read(ref _values) is not null;

    public static void UseValues(ICaptureFitValues? values) => Volatile.Write(ref _values, values);

    public static double Margin(double fovWidth, int resolutionWidth) =>
        resolutionWidth <= 0 ? MinimumMarginMm : Math.Max(MinimumMarginMm, MarginPixels * fovWidth / resolutionWidth);

    // 0.1 단위 반올림 전 구간이 축 범위와 겹치는지(R5P1). 원인 판단(축 이동 값이 아니라 카메라 오프셋이 원인인지)에 쓴다.
    public static bool AxisRangeReachesProduct(double productX, double productLength, double stageX, double cameraOffsetX,
        double fovWidth, int resolutionWidth, double? softLimitMin, double? softLimitMax)
    {
        double half = (fovWidth - productLength) / 2 - Margin(fovWidth, resolutionWidth);
        if (!double.IsFinite(half) || half < 0) return false;
        double center = productX - stageX - cameraOffsetX, lo = center - half, hi = center + half;
        if (softLimitMin is { } low) lo = Math.Max(lo, low);
        if (softLimitMax is { } high) hi = Math.Min(hi, high);
        return lo <= hi + 1e-9;
    }

    public static CaptureFitRange? AxisTarget(double productX, double productLength, double stageX, double cameraOffsetX,
        double fovWidth, int resolutionWidth, double? softLimitMin, double? softLimitMax, double currentValue) =>
        Volatile.Read(ref _values)?.AxisTarget(productX, productLength, stageX, cameraOffsetX, fovWidth, resolutionWidth, softLimitMin, softLimitMax, currentValue);

    public static CaptureFitRange? AxisTargetAtPose(CaptureObservation observation, double fovWidth, double fovHeight, int resolutionWidth,
        (double X, double Y) direction, double? softLimitMin, double? softLimitMax, double currentValue) =>
        Volatile.Read(ref _values)?.AxisTargetAtPose(observation, fovWidth, fovHeight, resolutionWidth, direction, softLimitMin, softLimitMax, currentValue);

    public static CaptureFitRange? TransportSeconds(double productStartX, double speed, double productLength, double fovCenterX,
        double fovWidth, int resolutionWidth, double currentSeconds) =>
        Volatile.Read(ref _values)?.TransportSeconds(productStartX, speed, productLength, fovCenterX, fovWidth, resolutionWidth, currentSeconds);

    public static CaptureFitRange? CameraX(double productX, double productLength, double fovWidth, int resolutionWidth) =>
        Volatile.Read(ref _values)?.CameraX(productX, productLength, fovWidth, resolutionWidth);

    public static double? FovWidthFor(double productLength, int resolutionWidth, double offset = 0) =>
        Volatile.Read(ref _values)?.FovWidthFor(productLength, resolutionWidth, offset);

    public static double? ScanLengthFor(double productLength, double offset, double fovWidth, int resolutionWidth) =>
        Volatile.Read(ref _values)?.ScanLengthFor(productLength, offset, fovWidth, resolutionWidth);
}
