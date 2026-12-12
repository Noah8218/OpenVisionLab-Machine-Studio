using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.Machine.Modules.Analysis.Readiness;

/// <summary>
/// 역할: 제품 전체가 시야에 들어와 촬영되는 축 목표 · 이송 시간 · 카메라 X의 범위와, 지금 값에 가장 가까운 고칠 값을 계산한다.
/// 흐름: 시야 반폭(시야 − 제품 길이의 절반 − 여유) 계산 → 값 범위 → 0.1 단위 안쪽 반올림 → 지금 값을 범위로 자름. 제품이 시야에 안 들어가거나 범위가 비면 null.
/// 상태: 없음(순수 계산). 프로젝트를 읽지 않고 값을 바꾸지 않는다. 코어 CaptureFitCalculator가 이 구현을 고칠 값 자리로 쓰고, 여유(Margin)는 코어 계산을 쓴다.
/// 연관 클래스: RunCauseStepResolver(기준값: 스테이지 원점 · 리밋), RunCheckItemBuilder(고칠 값을 쓰는 호출부), UnitSequenceGenerator(같은 시야 · 축 위치 식).
/// </summary>
public sealed class CaptureFitValues : ICaptureFitValues
{
    private const double MinimumMarginMm = 2;
    private const double MaximumSeconds = 120;
    private const double CameraXLimit = 5000;
    private const int MinimumFovWidth = 10;
    private const int MaximumFovWidth = 2000;

    public CaptureFitRange? AxisTarget(double productX, double productLength, double stageX, double cameraOffsetX,
        double fovWidth, int resolutionWidth, double? softLimitMin, double? softLimitMax, double currentValue)
    {
        if (HalfWidth(productLength, fovWidth, resolutionWidth) is not { } half) return null;
        double center = productX - stageX - cameraOffsetX;
        return Fit(center - half, center + half, softLimitMin, softLimitMax, currentValue);
    }

    public CaptureFitRange? AxisTargetAtPose(CaptureObservation observation, double fovWidth, double fovHeight, int resolutionWidth,
        (double X, double Y) direction, double? softLimitMin, double? softLimitMax, double currentValue)
    {
        if (observation.CameraX is not { } x || observation.CameraY is not { } y || !double.IsFinite(currentValue)
            || HalfWidth(observation.ProductLength, fovWidth, resolutionWidth) is not { } halfX) return null;
        double halfY = (fovHeight - observation.ProductWidth) / 2;
        if (halfY < 0) return null;
        double min = double.NegativeInfinity, max = double.PositiveInfinity;
        foreach (var (relative, half, movement) in new[] { (observation.ProductX - x, halfX, direction.X), (observation.ProductY - y, halfY, direction.Y) })
        {
            if (movement == 0)
            {
                if (Math.Abs(relative) > half) return null;
                continue;
            }
            double a = currentValue + (relative - half) / movement, b = currentValue + (relative + half) / movement;
            min = Math.Max(min, Math.Min(a, b));
            max = Math.Min(max, Math.Max(a, b));
        }
        return Fit(min, max, softLimitMin, softLimitMax, currentValue);
    }

    public CaptureFitRange? TransportSeconds(double productStartX, double speed, double productLength, double fovCenterX,
        double fovWidth, int resolutionWidth, double currentSeconds)
    {
        if (speed == 0 || !double.IsFinite(speed) || HalfWidth(productLength, fovWidth, resolutionWidth) is not { } half) return null;
        double first = (fovCenterX - half - productStartX) / speed, second = (fovCenterX + half - productStartX) / speed;
        return Fit(Math.Min(first, second), Math.Max(first, second), 0, MaximumSeconds, currentSeconds);
    }

    // 값은 제품 가운데(R307)이고, 범위 밖이면 null.
    public CaptureFitRange? CameraX(double productX, double productLength, double fovWidth, int resolutionWidth)
    {
        if (HalfWidth(productLength, fovWidth, resolutionWidth) is not { } half) return null;
        var range = Fit(productX - half, productX + half, -CameraXLimit, CameraXLimit, productX);
        double value = Math.Round(productX, 1);
        return range is { } fit && value >= fit.Min && value <= fit.Max ? fit with { Value = value } : null;
    }

    // 시야를 넓히면 픽셀 크기와 여유도 커지므로 n마다 여유를 다시 계산해 n ≥ 길이 + 2 × 여유를 만족하는 최소 정수를 찾는다.
    // offset은 제품 가운데와 시야 가운데의 어긋남(R5Z1): 시야 가운데를 그대로 두면 n ≥ 2 × (|offset| + 길이 / 2 + 여유)여야 한다.
    public double? FovWidthFor(double productLength, int resolutionWidth, double offset = 0)
    {
        if (!double.IsFinite(productLength) || productLength < 0 || !double.IsFinite(offset)) return null;
        double extent = productLength + 2 * Math.Abs(offset);
        if (extent + 2 * MinimumMarginMm > MaximumFovWidth) return null;
        if (resolutionWidth <= 6) return Bound(Math.Ceiling(Math.Round(extent + 2 * MinimumMarginMm, 9)));
        for (double n = Math.Ceiling(Math.Round(extent + 2 * MinimumMarginMm, 9)); n <= MaximumFovWidth; n++)
            if (n >= extent + 2 * CaptureFitCalculator.Margin(n, resolutionWidth)) return Bound(n);
        return null;
    }

    // 라인스캔 카메라: 가로 범위가 스캔 길이이고 픽셀 크기는 그대로라 여유는 지금 시야 · 해상도로 고정해 계산한다(R5Z1).
    public double? ScanLengthFor(double productLength, double offset, double fovWidth, int resolutionWidth)
    {
        if (!double.IsFinite(productLength) || productLength < 0 || !double.IsFinite(offset)) return null;
        return Bound(Math.Ceiling(Math.Round(productLength + 2 * Math.Abs(offset) + 2 * CaptureFitCalculator.Margin(fovWidth, resolutionWidth), 9)));
    }

    private static double? Bound(double n) => n is >= MinimumFovWidth and <= MaximumFovWidth ? n : null;

    private static double? HalfWidth(double productLength, double fovWidth, int resolutionWidth)
    {
        double half = (fovWidth - productLength) / 2 - CaptureFitCalculator.Margin(fovWidth, resolutionWidth);
        return double.IsFinite(half) && half >= 0 ? half : null;
    }

    // 0.1 단위 안쪽 반올림. 부동소수 오차(372.00000000001 등)는 9자리에서 먼저 털어 올림이 한 칸 밀리지 않게 한다.
    private static CaptureFitRange? Fit(double min, double max, double? limitMin, double? limitMax, double current)
    {
        if (limitMin is { } low) min = Math.Max(min, low);
        if (limitMax is { } high) max = Math.Min(max, high);
        double inner = Math.Round(Math.Ceiling(Math.Round(min * 10, 9)) / 10, 1), outer = Math.Round(Math.Floor(Math.Round(max * 10, 9)) / 10, 1);
        if (!double.IsFinite(inner) || !double.IsFinite(outer) || inner > outer) return null;
        double value = double.IsFinite(current) ? Math.Round(Math.Clamp(current, inner, outer), 1) : inner;
        return new CaptureFitRange(inner, outer, value);
    }
}
