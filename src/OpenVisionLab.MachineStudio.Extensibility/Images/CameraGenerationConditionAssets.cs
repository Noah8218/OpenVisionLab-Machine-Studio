using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Infrastructure.Vision.Generation;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>촬영 기록의 원본 화소를 읽고 화면용 그림으로 바꾼다. 셸과 이미지 세트 모듈이 같은 그림을 보게 한곳에 둔다.</summary>
public static class CameraGenerationConditionAssets
{
    public static NumericalCameraInput? RestoreNumericalInput(RunCaptureRecord capture)
    {
        if (capture is not { Pixels: { } bytes, FrameId: { } frameId, SourceRelativePath: { } relative, ContentSha256: { } hash, Width: { } width, Height: { } height, PixelFormat: { } format })
            return null;
        try
        {
            var frame = new VirtualCameraFrameEvidence(frameId, relative, hash, capture.ContentLength ?? bytes.LongLength, width, height, format)
            { RawRaster = capture.RawRaster, ProductSample = capture.ProductSample };
            return NumericalCameraInput.TryRestore(frame, bytes, capture.PreviewGray8, capture.HeightMapMeasurement);
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException) { return null; }
    }

    public static bool TryReadRaster(RunCaptureRecord capture, string expectedSha256, [NotNullWhen(true)] out GenerationRaster? raster)
    {
        raster = null;
        if (capture is not { Pixels: { } bytes, PixelFormat: { } declared, Width: int width and > 0 and <= 4096,
                Height: int height and > 0 and <= 4096 } ||
            capture.ContentLength is { } length && bytes.LongLength != length ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedSha256, StringComparison.OrdinalIgnoreCase))
            return false;

        string format = declared == "Mono8" ? "Gray8" : declared;
        int stride = GenerationRaster.BytesPerPixel(format);
        if (stride == 0) return false;
        int expectedLength = width * height * stride;
        if (capture.RawRaster is { } captured)
        {
            if (bytes.Length != expectedLength || !captured.MatchesSamples(expectedSha256) || !captured.MatchesValidityMask(width * height))
                return false;
            try
            {
                if (captured.Metadata.Deserialize<ArchivedGenerationRaster>() is not { } archivedGeometry) return false;
                raster = new(bytes.ToArray(), width, height, format, captured.ValidityMask?.ToArray() ?? [],
                    archivedGeometry.Line, archivedGeometry.Height, archivedGeometry.Motion);
                return true;
            }
            catch (JsonException) { return false; }
        }

        string extension = Path.GetExtension(capture.SourceRelativePath)?.ToLowerInvariant() ?? "";
        bool encoded = extension is ".png" or ".bmp" or ".jpeg" or ".jpg" or ".tiff" or ".tif" or ".pgm";
        if (format == GenerationRaster.Float32Height && encoded) return false;

        byte[]? raw;
        if (encoded)
        {
            raw = ReadBitmapPixels(capture with { PixelFormat = format }, format, width, height, stride);
        }
        else if (bytes.Length == expectedLength)
        {
            raw = bytes.ToArray();
        }
        else if (format is "Gray8" or GenerationRaster.Float32Height)
        {
            var authoritative = capture with { PixelFormat = format, ContentSha256 = expectedSha256.ToUpperInvariant(), PreviewGray8 = null };
            raw = RestoreNumericalInput(authoritative)?.CopyBytes() ??
                (format == "Gray8" ? ReadBitmapPixels(authoritative, format, width, height, stride) : null);
        }
        else
        {
            raw = ReadBitmapPixels(capture, format, width, height, stride);
        }

        if (raw is null || raw.Length != expectedLength) return false;
        if (format != GenerationRaster.Float32Height)
        {
            raster = new(raw, width, height, format);
            return true;
        }

        var validity = new byte[width * height];
        int count = 0;
        for (int i = 0; i < validity.Length; i++)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 4, 4));
            if (float.IsInfinity(value)) return false;
            if (!float.IsFinite(value)) continue;
            validity[i] = 1;
            count++;
        }

        if (capture.HeightMapMeasurement is { } measured &&
            (measured.ValidSampleCount != count || measured.InvalidSampleCount != validity.Length - count)) return false;
        var geometry = new GenerationHeightGeometry(capture.MillimetersPerPixelX ?? capture.HeightMapMeasurement?.MillimetersPerPixelX,
            capture.MillimetersPerPixelY ?? capture.HeightMapMeasurement?.MillimetersPerPixelY,
            string.Equals(capture.Unit, "mm", StringComparison.OrdinalIgnoreCase) ? GenerationHeightUnit.Millimetres : GenerationHeightUnit.Raw,
            ReferenceZ: null);
        raster = new(raw, width, height, format, validity, HeightGeometry: geometry);
        return true;
    }

    private static byte[]? ReadBitmapPixels(RunCaptureRecord capture, string format, int width, int height, int bytesPerPixel)
    {
        if (CaptureImages.Create(capture with { PreviewGray8 = null }) is not { } image ||
            image.PixelWidth != width || image.PixelHeight != height) return null;
        var imageFormat = image.Format;
        bool compatible = format switch
        {
            "Gray8" => imageFormat == PixelFormats.Gray8,
            "Rgb24" or "RGB8" or "Bgr24" => imageFormat == PixelFormats.Rgb24 || imageFormat == PixelFormats.Bgr24,
            "Rgba32" or "Bgra32" => imageFormat == PixelFormats.Bgra32,
            _ => false
        };
        if (!compatible) return null;
        byte[] pixels = new byte[width * height * bytesPerPixel];
        image.CopyPixels(pixels, width * bytesPerPixel, 0);
        bool wantsRedFirst = format is "Rgb24" or "RGB8" or "Rgba32";
        if (bytesPerPixel > 1 && (imageFormat == PixelFormats.Rgb24) != wantsRedFirst)
            for (int i = 0; i < pixels.Length; i += bytesPerPixel) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        return pixels;
    }

    public static BitmapSource Preview(GenerationRaster raster, (double Low, double High)? sharedHeightRange = null)
    {
        byte[] pixels;
        PixelFormat format;
        if (raster.PixelFormat == GenerationRaster.Float32Height)
        {
            var samples = HeightSamples(raster);
            var (low, high) = sharedHeightRange ?? HeightSimulatorModel.ColorRange(samples, 0, topRange: false);
            pixels = HeightSimulatorModel.RenderBgra(samples, raster.Width, low, high);
            format = PixelFormats.Bgra32;
        }
        else
        {
            pixels = raster.Pixels.ToArray();
            format = raster.PixelFormat switch
            {
                "Gray8" or "Mono8" => PixelFormats.Gray8,
                "Bgr24" => PixelFormats.Bgr24,
                "Rgb24" or "RGB8" => PixelFormats.Rgb24,
                "Bgra32" or "Rgba32" => PixelFormats.Bgra32,
                _ => throw new ArgumentException("Unsupported raster pixel format.", nameof(raster))
            };
            if (raster.PixelFormat == "Rgba32")
                for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }

        var bitmap = BitmapSource.Create(raster.Width, raster.Height, 96, 96, format, null, pixels, raster.Width * format.BitsPerPixel / 8);
        if (raster.PixelFormat != GenerationRaster.Float32Height && raster.ValidMask.Span.Contains((byte)0))
            bitmap = MarkInvalid(bitmap, raster.ValidMask.Span);
        bitmap.Freeze();
        return bitmap;
    }

    public static (double Low, double High) CompareHeightRange(GenerationRaster original, GenerationRaster generated)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (double height in HeightSamples(original).Concat(HeightSamples(generated)))
        {
            if (!double.IsFinite(height)) continue;
            min = Math.Min(min, height);
            max = Math.Max(max, height);
        }
        if (min > max) return (0, 1);
        return min == max ? (min - .5, max + .5) : (min, max);
    }

    private static double[] HeightSamples(GenerationRaster raster)
    {
        var samples = new double[raster.Width * raster.Height];
        var raw = raster.Pixels.Span;
        var mask = raster.ValidMask.Span;
        var geometry = raster.HeightGeometry is { IsCalibrated: true } calibrated ? calibrated : null;
        double scale = geometry?.ZScale ?? 1, reference = geometry?.ReferenceZ ?? 0;
        for (int i = 0; i < samples.Length; i++)
            samples[i] = !mask.IsEmpty && mask[i] == 0 ? double.NaN :
                (BinaryPrimitives.ReadSingleLittleEndian(raw.Slice(i * 4, 4)) - reference) * scale;
        return samples;
    }

    private static BitmapSource MarkInvalid(BitmapSource image, ReadOnlySpan<byte> validity)
    {
        int width = image.PixelWidth, height = image.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, stride, 0);
        for (int i = 0; i < validity.Length; i++)
        {
            if (validity[i] != 0) continue;
            int offset = i * 4;
            byte shade = ((i % width / 3 + i / width / 3) & 1) == 0 ? (byte)0xb4 : (byte)0x78;
            pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = shade;
            pixels[offset + 3] = 255;
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    }
}
