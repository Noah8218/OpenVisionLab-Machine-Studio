using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.Machine.Vision.Contracts;

public enum Gray8AreaJudgmentOutcome { Pass, Fail, ProductNotFound, ProductAtImageEdge, RoiDimensionsMismatch, RoiFormatMismatch, RoiInvalid }

/// <summary>ProductNotFound and ProductAtImageEdge are "not measurable", never NG.</summary>
public sealed record Gray8AreaJudgment(Gray8AreaJudgmentOutcome Outcome, double DefectAreaSquareMillimeters, int DefectPixels,
    int ProductLeft, int ProductTop, int ProductWidth, int ProductHeight)
{
    /// <summary>제품 경계 상자 중심의 영상 중심 대비 X 어긋남(mm). 합격·불합격으로 잰 경우에만 값이 있다.</summary>
    public double? ProductOffsetXMillimeters { get; init; }
    /// <summary>제품 경계 상자 중심의 영상 중심 대비 Y 어긋남(mm, 아래쪽이 양수). 합격·불합격으로 잰 경우에만 값이 있다.</summary>
    public double? ProductOffsetYMillimeters { get; init; }
}

/// <summary>
/// 역할: Gray8 픽셀 버퍼 하나에서 제품 영역 안의 어두운 결함 면적을 재어 합격·불합격·측정 불가를 판정한다.
/// 흐름: 입력 검증 → 제품 밝기(97 % 지점) → 밝은 픽셀 경계 상자 → 가장자리 확인 → 안쪽 상자의 결함 픽셀 수 → 면적 비교.
/// 상태: 없음(호출 한 번이 수명), 입력 버퍼를 바꾸지 않는다.
/// 연관 클래스: Gray8AreaJudgment(판정 결과), Gray8AreaJudgmentOutcome(판정 종류).
/// </summary>
public static class Gray8AreaJudge
{
    // shortcut: 시안 judge2D 면적 규칙의 고정 비율 — 현장 판정 기준이 정해지면 화면 값으로 옮긴다.
    // 공개 상수는 ROI 없는 합성 입력 판정(NumericalCameraInput)도 같은 결함 밝기 대역 · 안쪽 여백을 쓰게 하려는 것이다.
    public const long ProductPercentile = 97;
    private const double ProductBrightRatio = 0.66;
    public const double DefectLowRatio = 0.26;
    public const double DefectHighRatio = 0.47;
    public const int InnerMarginPixels = 3;

    public static Gray8AreaJudgment Judge(ReadOnlySpan<byte> pixels, int width, int height,
        double millimetersPerPixelX, double millimetersPerPixelY, double maxDefectAreaSquareMillimeters) =>
        Judge(pixels, width, height, millimetersPerPixelX, millimetersPerPixelY, maxDefectAreaSquareMillimeters, null);

    public static Gray8AreaJudgment Judge(ReadOnlySpan<byte> pixels, int width, int height,
        double millimetersPerPixelX, double millimetersPerPixelY, double maxDefectAreaSquareMillimeters, CameraImageRoi? roi)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (pixels.Length != checked(width * height))
        {
            throw new ArgumentException("Pixel buffer length must equal width * height.", nameof(pixels));
        }

        RequirePositiveFinite(millimetersPerPixelX, nameof(millimetersPerPixelX));
        RequirePositiveFinite(millimetersPerPixelY, nameof(millimetersPerPixelY));
        RequirePositiveFinite(maxDefectAreaSquareMillimeters, nameof(maxDefectAreaSquareMillimeters));

        if (roi is not null)
        {
            if (roi.PixelFormat != "Gray8") return NotMeasurable(Gray8AreaJudgmentOutcome.RoiFormatMismatch, 0, 0, 0, 0);
            if (!roi.IsValid()) return NotMeasurable(Gray8AreaJudgmentOutcome.RoiInvalid, 0, 0, 0, 0);
            if (roi.FrameWidth != width || roi.FrameHeight != height)
                return NotMeasurable(Gray8AreaJudgmentOutcome.RoiDimensionsMismatch, 0, 0, 0, 0);
        }

        var histogram = new int[256];
        foreach (var value in pixels)
        {
            histogram[value]++;
        }

        // 정수 올림: 0.97 × N을 부동소수로 올림하면 경계에서 1 어긋날 수 있다.
        var requiredCount = (ProductPercentile * pixels.Length + 99) / 100;
        var productBrightness = 0;
        for (long cumulative = histogram[0]; cumulative < requiredCount; cumulative += histogram[++productBrightness])
        {
        }

        if (productBrightness == 0)
        {
            return NotMeasurable(Gray8AreaJudgmentOutcome.ProductNotFound, 0, 0, 0, 0);
        }

        var brightThreshold = ProductBrightRatio * productBrightness;
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (pixels[y * width + x] > brightThreshold)
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        if (right < 0)
        {
            return NotMeasurable(Gray8AreaJudgmentOutcome.ProductNotFound, 0, 0, 0, 0);
        }

        var boxWidth = right - left + 1;
        var boxHeight = bottom - top + 1;
        if (left == 0 || top == 0 || right == width - 1 || bottom == height - 1)
        {
            return NotMeasurable(Gray8AreaJudgmentOutcome.ProductAtImageEdge, left, top, boxWidth, boxHeight);
        }

        var defectLow = DefectLowRatio * productBrightness;
        var defectHigh = DefectHighRatio * productBrightness;
        var defectPixels = 0;
        int countLeft = left + InnerMarginPixels, countTop = top + InnerMarginPixels;
        int countRight = right - InnerMarginPixels, countBottom = bottom - InnerMarginPixels;
        if (roi is not null)
        {
            countLeft = Math.Max(countLeft, roi.X);
            countTop = Math.Max(countTop, roi.Y);
            countRight = Math.Min(countRight, roi.X + roi.Width - 1);
            countBottom = Math.Min(countBottom, roi.Y + roi.Height - 1);
        }
        for (var y = countTop; y <= countBottom; y++)
        {
            for (var x = countLeft; x <= countRight; x++)
            {
                var value = pixels[y * width + x];
                if (value >= defectLow && value <= defectHigh)
                {
                    defectPixels++;
                }
            }
        }

        var area = defectPixels * millimetersPerPixelX * millimetersPerPixelY;
        var outcome = area >= maxDefectAreaSquareMillimeters ? Gray8AreaJudgmentOutcome.Fail : Gray8AreaJudgmentOutcome.Pass;
        var offset = ProductCenterOffsetMillimeters(left, top, boxWidth, boxHeight, width, height, millimetersPerPixelX, millimetersPerPixelY);
        return new Gray8AreaJudgment(outcome, area, defectPixels, left, top, boxWidth, boxHeight)
        {
            ProductOffsetXMillimeters = offset.X,
            ProductOffsetYMillimeters = offset.Y
        };
    }

    /// <summary>
    /// 제품 경계 상자 중심이 영상 중심에서 벗어난 양(mm). 시안 judge2D의 (cx - W/2 + .5) × 픽셀 간격과 같은 식이며
    /// 오른쪽·아래쪽이 양수다. 경계 상자가 영상 가장자리에 걸리면 잘린 상자라 호출하는 쪽이 값을 쓰지 않는다.
    /// </summary>
    public static (double X, double Y) ProductCenterOffsetMillimeters(int left, int top, int boxWidth, int boxHeight,
        int frameWidth, int frameHeight, double millimetersPerPixelX, double millimetersPerPixelY)
    {
        double centerX = left + (boxWidth - 1) / 2.0, centerY = top + (boxHeight - 1) / 2.0;
        return ((centerX - frameWidth / 2.0 + .5) * millimetersPerPixelX, (centerY - frameHeight / 2.0 + .5) * millimetersPerPixelY);
    }

    private static Gray8AreaJudgment NotMeasurable(Gray8AreaJudgmentOutcome outcome, int left, int top, int width, int height)
    {
        return new Gray8AreaJudgment(outcome, 0, 0, left, top, width, height);
    }

    private static void RequirePositiveFinite(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "Value must be a finite positive number.");
        }
    }
}
