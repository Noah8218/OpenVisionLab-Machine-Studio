namespace OpenVisionLab.Machine.Simulation.Camera;

public sealed record PixelPoseReading(double? XMillimeters, double? ThetaDegrees, string? Reason = null);
public sealed record PixelTextReading(string? Text, string? Reason = null);
public sealed record PixelMarkRaster(int Width, int Height, byte[] Pixels);

/// <summary>Private implementations read pixels only; no injection metadata or expected string crosses this boundary.</summary>
public interface ICameraPixelReader
{
    string SupportedAlphabet { get; }
    PixelPoseReading ReadPose(ReadOnlySpan<byte> gray8, int width, int height, double pitchX, double pitchY);
    PixelTextReading ReadText(ReadOnlySpan<byte> gray8, int width, int height);
    PixelMarkRaster? RenderMark(string text, int blurRadius = 0);
}

/// <summary>Installed at module composition, like the existing capture-fit extension. Empty public edition fails closed.</summary>
public static class CameraPixelReader
{
    private static ICameraPixelReader? _current;
    public static ICameraPixelReader? Current => Volatile.Read(ref _current);
    public static void Use(ICameraPixelReader? reader) => Volatile.Write(ref _current, reader);
}
