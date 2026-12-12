namespace OpenVisionLab.Machine.Vision.Generation;

public enum GenerationLineDirection { Down, Up, Right, Left }
public enum GenerationHeightUnit { Raw, Millimetres }

public sealed record GenerationLineGeometry(GenerationLineDirection Direction, double? PitchMm);
public sealed record GenerationHeightGeometry(double? XPitchMm, double? YPitchMm, GenerationHeightUnit Unit, double? ReferenceZ,
    double? MillimetresPerRawUnit = null)
{
    public double? ZScale => Unit == GenerationHeightUnit.Millimetres ? 1 : MillimetresPerRawUnit;

    public bool IsCalibrated => ZScale is >= 1e-9 and <= 1e6 &&
        XPitchMm is > 0 and < double.PositiveInfinity && YPitchMm is > 0 and < double.PositiveInfinity &&
        ReferenceZ is double z && double.IsFinite(z);
}

public sealed record GenerationRaster(
    ReadOnlyMemory<byte> Pixels, int Width, int Height, string PixelFormat,
    ReadOnlyMemory<byte> ValidMask = default, GenerationLineGeometry? Line = null, GenerationHeightGeometry? HeightGeometry = null,
    GenerationLineGeometry? Motion = null)
{
    public const string Float32Height = "HeightMapFloat32LE";

    public static int BytesPerPixel(string pixelFormat) => pixelFormat switch
    {
        "Gray8" or "Mono8" => 1,
        "Bgr24" or "Rgb24" or "RGB8" => 3,
        "Bgra32" or "Rgba32" or Float32Height => 4,
        _ => 0
    };
}
