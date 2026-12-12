using System.Collections.Concurrent;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Registered intensity and relative height for a 40 × 24 mm virtual inspection fixture.</summary>
internal sealed class SampleSurface
{
    // Reserve the existing dark defect band for the simulated surface flaw.
    internal double DefectGray { get; } = 65;
    private const int Width = 400;
    private const int Height = 240;
    private const int PlaneSize = Width * Height;
    private static readonly ConcurrentDictionary<string, SampleSurface> Loaded = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Resources = typeof(SampleSurface).Assembly
        .GetManifestResourceNames().ToHashSet(StringComparer.Ordinal);
    private readonly byte[] _planes = new byte[PlaneSize * 2];
    private readonly bool _conveyor;
    internal string? IndustrialSampleKey { get; }

    private SampleSurface(string resource)
    {
        _conveyor = resource == "Samples.carrier.surface";
        using var stream = typeof(SampleSurface).Assembly.GetManifestResourceStream(resource)!;
        if (stream.Length != _planes.Length) throw new InvalidDataException(resource);
        stream.ReadExactly(_planes);
    }

    private SampleSurface(IndustrialSampleData sample)
    {
        IndustrialSampleKey = sample.Key;
        // Fit the photographed area and its registered relief to the same virtual fixture.
        // A backplate supports the margins and missing sensor points. This is not a calibrated scan.
        double scale = Math.Min((double)Width / sample.Width, (double)Height / sample.Height);
        int w = Math.Max(1, (int)Math.Round(sample.Width * scale));
        int h = Math.Max(1, (int)Math.Round(sample.Height * scale));
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int row = 0; row < sample.Height; row++)
        for (int column = 0; column < sample.Width; column++)
        {
            float value = sample.Heights[(sample.Y + row) * SpecimenCatalog.RasterWidth + sample.X + column];
            if (!float.IsFinite(value)) continue;
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }
        if (high <= low) throw new InvalidDataException("The specimen has no usable surface relief.");

        long intensitySum = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int sx = sample.X + (int)((x + .5) * sample.Width / w);
            int sy = sample.Y + (int)((y + .5) * sample.Height / h);
            int source = sy * SpecimenCatalog.RasterWidth + sx;
            int target = (y + (Height - h) / 2) * Width + x + (Width - w) / 2;
            _planes[target] = sample.Gray[source];
            intensitySum += _planes[target];
            float value = sample.Heights[source];
            if (float.IsFinite(value))
                _planes[target + PlaneSize] = (byte)Math.Round(255 * (value - low) / (high - low));
        }

        // Keep the simulated scratch dark relative to the unexposed fixture, including its backplate.
        // Bright fixtures and embedded samples retain the original gray level.
        DefectGray = Math.Min(DefectGray, 0.44 * FixtureBrightness((double)intensitySum / PlaneSize));
    }

    internal static SampleSurface LoadIndustrial(string key, SpecimenCatalog? catalog = null)
    {
        try
        {
            return new SampleSurface((catalog ?? IndustrialSampleLibrary.GetCatalog()).Load(key));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ArgumentException("The industrial sample is unavailable. Check the library or choose another sample.", ex);
        }
    }

    public static SampleSurface? Resolve(string? key)
    {
        if (key is not null && IndustrialSampleLibrary.IsLibraryKey(key)) return LoadIndustrial(key);
        if (string.IsNullOrEmpty(key) || key.Length > 32) return null;
        string name = key == "carrier-height" ? "carrier" : key;
        string resource = $"Samples.{name}.surface";
        return Resources.Contains(resource) ? Loaded.GetOrAdd(resource, static path => new SampleSurface(path)) : null;
    }

    public double Brightness(double u, double v, bool defect)
    {
        if (defect) return DefectGray;
        if (_conveyor)
        {
            double rim = Math.Min(20 - Math.Abs(u), 12 - Math.Abs(v));
            if (rim < .35) return 205 - 185 * rim;
            if (rim < 1.6) return 150 + 30 * Math.Cos(7 * rim);
            double x = Math.Abs(u) - 18.2, y = Math.Abs(v) - 10.2;
            double r = x * x + y * y;
            if (r < 1.2) return r < .5 ? 22 : 218;
        }
        return FixtureBrightness(Read(u, v, 0));
    }

    private static double FixtureBrightness(double gray) => 126 + gray * (118.0 / 255);

    // Apply the same exposure compensation to the image and the signal used to test the judgment range.
    public static double Expose(double intensity, double light) =>
        intensity * (light <= 1 ? light : 1 + .18 * (light - 1));

    public double HeightMillimeters(double u, double v) => 3 + Read(u, v, PlaneSize) * (2.0 / 255);

    public double Background(double x, double y)
    {
        if (!_conveyor) return 25;
        // The conveyor is in the camera frame, independent of the fixture's yaw and placement.
        double edge = Math.Abs(y);
        if (edge > 22) return 20;
        // Keep guides below the bright-product threshold used to locate the workpiece in a full-frame ROI.
        if (edge > 18) return 39 + 42 * Math.Exp(-8 * Math.Pow(edge - 19, 2)) + 3 * Math.Sin(y * 37);
        if (edge > 17.5) return 15;
        return 32 + 4 * Math.Sin(y * 22) + 2 * Math.Cos(x * 16) - (Math.Abs(Math.IEEERemainder(x - 26, 38)) < .3 ? 8 : 0);
    }

    private double Read(double u, double v, int plane)
    {
        double x = Math.Clamp((u + 20) * 10 - .5, 0, Width - 1);
        double y = Math.Clamp((v + 12) * 10 - .5, 0, Height - 1);
        int x0 = Math.Min((int)x, Width - 2), y0 = Math.Min((int)y, Height - 2);
        double fx = x - x0, fy = y - y0;
        int i = plane + y0 * Width + x0;
        double top = _planes[i] + fx * (_planes[i + 1] - _planes[i]);
        double bottom = _planes[i + Width] + fx * (_planes[i + Width + 1] - _planes[i + Width]);
        return top + fy * (bottom - top);
    }
}
