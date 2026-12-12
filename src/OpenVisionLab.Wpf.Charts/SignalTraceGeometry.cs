using System.Globalization;
using System.Text;

namespace OpenVisionLab.Wpf.Charts;

/// <summary>Produces invariant WPF polyline points from finite samples in display order.</summary>
public static class SignalTraceGeometry
{
    public const double CoordinateWidth = 1000;
    private const double ChartHeight = 20;
    private const int MaxAnalogPoints = 1000;

    public static string DigitalPoints(IReadOnlyList<(double X, double Value)> points)
    {
        var builder = new StringBuilder();
        if (points.Count == 0) return string.Empty;
        var previousY = ChartHeight - points[0].Value * ChartHeight;
        Append(builder, points[0].X, previousY);
        for (var i = 1; i < points.Count; i++)
        {
            var y = ChartHeight - points[i].Value * ChartHeight;
            if (y != previousY)
            {
                Append(builder, points[i].X, previousY);
                Append(builder, points[i].X, y);
                previousY = y;
            }
            else if (i == points.Count - 1) Append(builder, points[i].X, y);
        }

        return builder.ToString();
    }

    public static string AnalogPoints(IReadOnlyList<(double X, double Value)> points, double min, double max)
    {
        var builder = new StringBuilder();
        var count = points.Count;
        var kept = Math.Min(count, MaxAnalogPoints);
        for (var j = 0; j < kept; j++)
        {
            // 일정 간격으로 줄이되 j = kept - 1이 마지막 점(count - 1)이 되게 한다.
            var index = count <= MaxAnalogPoints ? j : (int)Math.Round(j * (count - 1.0) / (kept - 1));
            var normalized = max == min ? 0.5 : (points[index].Value - min) / (max - min);
            Append(builder, points[index].X, ChartHeight - normalized * ChartHeight);
        }

        return builder.ToString();
    }

    private static void Append(StringBuilder builder, double x, double y)
    {
        if (builder.Length > 0) builder.Append(' ');
        builder.Append(x.ToString("0.##", CultureInfo.InvariantCulture)).Append(',').Append(y.ToString("0.##", CultureInfo.InvariantCulture));
    }
}
