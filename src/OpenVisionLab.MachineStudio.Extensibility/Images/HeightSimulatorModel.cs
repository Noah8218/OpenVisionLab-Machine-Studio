using System.Globalization;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum HeightVerdictKind { Ok, Ng, Unmeasurable }

/// <summary>원본 높이맵(mm). Heights는 행 우선(Width × Height)이고 NaN·비유한 값은 무효 칸이다.</summary>
public sealed record HeightSimSource(double[] Heights, int Width, int Height, double PitchMm);

/// <summary>시뮬레이터 입력 한 벌: 슬라이더 3개 + 내장 높이 판정 기준 3개.</summary>
public sealed record HeightSimParameters(double Dz, double TiltDeg, double ExtraInvalidPercent, double Nominal, double Tol, double MaxInvalidRatio);

public sealed record HeightSimResult(
    double[] Heights, int ValidCount, int InvalidCount, double InvalidRatio,
    double MaxDeviation, double MeanHeight, HeightVerdictKind Verdict);

/// <summary>
/// 역할: 3D 높이맵 편차 · 판정 시뮬레이터의 순수 계산(높이 변형 · 판정 · 색 범위 · 그림 바이트). WPF에 의존하지 않는다.
/// 상태: 정적 · 입력을 바꾸지 않는다(변형 결과는 새 배열).
/// 연관 클래스: CameraHeightSimulatorViewModel(BitmapSource로 감싸 화면에 낸다).
/// </summary>
public static class HeightSimulatorModel
{
    public const int PlaneWidth = 80;
    public const int PlaneHeight = 60;
    public const double PlanePitchMm = 1.25;
    public const double PlaneHeightMm = 5;
    public const double TopRangeHalfSpan = 1.5;
    private const double GoldenRatio = 0.6180339887;

    /// <summary>기준 평면: 80 × 60 px · 1.25 mm/px 5 mm 평탄면(엔진 기본 목표 높이 5 mm와 같다).</summary>
    public static HeightSimSource ReferencePlane() =>
        new(Enumerable.Repeat(PlaneHeightMm, PlaneWidth * PlaneHeight).ToArray(), PlaneWidth, PlaneHeight, PlanePitchMm);

    /// <summary>h' = h + dz + tan(기울기°) · (x mm − 중심 x mm), 이어서 전체 칸의 r%를 결정적으로 NaN 처리한다(frac(i · 0.618…) &lt; r).</summary>
    public static double[] Transform(HeightSimSource source, double dz, double tiltDeg, double extraInvalidPercent)
    {
        var heights = new double[source.Heights.Length];
        double slope = Math.Tan(tiltDeg * Math.PI / 180), centerMm = (source.Width - 1) * source.PitchMm / 2, ratio = extraInvalidPercent / 100;
        for (int i = 0; i < heights.Length; i++)
        {
            double h = source.Heights[i];
            if (double.IsFinite(h)) h += dz + slope * (i % source.Width * source.PitchMm - centerMm);
            else h = double.NaN;
            double product = i * GoldenRatio;
            if (product - Math.Floor(product) < ratio) h = double.NaN;
            heights[i] = h;
        }
        return heights;
    }

    /// <summary>무효 비율 &gt; 최대 무효 비율이면 측정 불가(NG 아님). 아니면 유효 칸 max|h−Nominal| ≤ Tol 이면 OK.</summary>
    public static HeightSimResult Judge(double[] heights, double nominal, double tol, double maxInvalidRatio)
    {
        int valid = 0;
        double maxDeviation = 0, sum = 0;
        foreach (var h in heights)
        {
            if (!double.IsFinite(h)) continue;
            valid++;
            sum += h;
            maxDeviation = Math.Max(maxDeviation, Math.Abs(h - nominal));
        }
        int invalid = heights.Length - valid;
        double invalidRatio = heights.Length == 0 ? 1 : (double)invalid / heights.Length;
        var verdict = invalidRatio > maxInvalidRatio || valid == 0 ? HeightVerdictKind.Unmeasurable
            : maxDeviation <= tol ? HeightVerdictKind.Ok : HeightVerdictKind.Ng;
        return new(heights, valid, invalid, invalidRatio, valid == 0 ? double.NaN : maxDeviation, valid == 0 ? double.NaN : sum / valid, verdict);
    }

    /// <summary>색 범위. 상면 = [Nominal−1.5, Nominal+1.5], 전체 = 유효 칸 [min, max](같거나 유효 칸이 없으면 ±0.5 / 상면 범위).</summary>
    public static (double Low, double High) ColorRange(double[] heights, double nominal, bool topRange)
    {
        if (topRange) return (nominal - TopRangeHalfSpan, nominal + TopRangeHalfSpan);
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var h in heights)
        {
            if (!double.IsFinite(h)) continue;
            min = Math.Min(min, h);
            max = Math.Max(max, h);
        }
        if (min > max) return (nominal - TopRangeHalfSpan, nominal + TopRangeHalfSpan);
        return min == max ? (min - 0.5, max + 0.5) : (min, max);
    }

    /// <summary>BGRA 바이트. 색 규칙은 NumericalFramePreviewConverter(height)와 같다(파랑→초록→빨강). NaN 칸은 회색 바둑무늬.</summary>
    public static byte[] RenderBgra(IReadOnlyList<double> heights, int width, double low, double high)
    {
        var pixels = new byte[heights.Count * 4];
        double span = Math.Max(high - low, double.Epsilon);
        for (int i = 0; i < heights.Count; i++)
        {
            byte b, g, r;
            if (double.IsFinite(heights[i]))
            {
                double n = Math.Clamp((heights[i] - low) / span, 0, 1);
                b = (byte)((1 - n) * 255);
                g = (byte)((1 - Math.Abs(n * 2 - 1)) * 255);
                r = (byte)(n * 255);
            }
            else
            {
                b = g = r = (i % width + i / width) % 2 == 0 ? (byte)0xB4 : (byte)0x78;
            }
            pixels[i * 4] = b;
            pixels[i * 4 + 1] = g;
            pixels[i * 4 + 2] = r;
            pixels[i * 4 + 3] = 255;
        }
        return pixels;
    }

    /// <summary>소수 2자리 이하로 정리(0과 −0은 "0"). 문화권과 무관하게 점 표기.</summary>
    public static string Short(double value)
    {
        if (!double.IsFinite(value)) return "—";
        var text = Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }
}
