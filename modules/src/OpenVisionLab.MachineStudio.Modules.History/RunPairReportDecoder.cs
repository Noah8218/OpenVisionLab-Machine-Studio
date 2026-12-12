using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record RunPairReportPreview(RunPairReport Report, BitmapSource ComparedImage, BitmapSource SelectedImage);

internal static class RunPairReportDecoder
{
    public static RunPairReportPreview Decode(RunPairReport report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var compared = DecodeSide(report.Compared.Original, "compared");
        token.ThrowIfCancellationRequested();
        var selected = DecodeSide(report.Selected.Original, "selected");
        token.ThrowIfCancellationRequested();
        return new(report, compared, selected);
    }

    private static BitmapSource DecodeSide(RunPairOriginal original, string role)
    {
        try
        {
            if (original.Width is < 1 or > 4096 || original.Height is < 1 or > 4096
                || original.Bytes.Length is < 1 or > 64 * 1024 * 1024)
                throw new InvalidDataException();

            BitmapSource image = original.Encoding switch
            {
                "gray8" when original.PixelFormat is "Gray8" or "Mono8" =>
                    Gray(original.Width, original.Height, OwnedArray(original.Bytes)),
                "pgm-p5" => Pgm(original),
                "float32le" or "c3d-float32le" => Height(original),
                "png" or "jpeg" or "bmp" or "tiff" => Encoded(original),
                _ => throw new NotSupportedException(),
            };
            if (image.PixelWidth != original.Width || image.PixelHeight != original.Height)
                throw new InvalidDataException();
            if (!image.IsFrozen) image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException or ArgumentException
                                           or InvalidOperationException or NotSupportedException or COMException)
        {
            var error = new InvalidDataException("Report image cannot be displayed.", exception);
            error.Data["reason"] = "decodeFailed";
            error.Data["role"] = role;
            throw error;
        }
    }

    private static BitmapSource Gray(int width, int height, byte[] pixels)
    {
        if (pixels.Length != checked(width * height)) throw new InvalidDataException();
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
    }

    private static BitmapSource Pgm(RunPairOriginal original)
    {
        if (original.PixelFormat is not ("Gray8" or "Mono8")) throw new InvalidDataException();
        byte[] bytes = OwnedArray(original.Bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        if (!ImageSetImporter.TryReadPgmHeader(stream, out var width, out var height)
            || width != original.Width || height != original.Height)
            throw new InvalidDataException();

        int offset = checked((int)stream.Position);
        int length = checked(width * height);
        // Retain an LF-valued first pixel when the header's delimiter is a lone CR.
        if (bytes.Length - offset == length && bytes[offset - 1] == '\r' && bytes[offset] == '\n')
            return Gray(width, height, bytes.AsSpan(offset).ToArray());

        return RunCaptureDisplay.Create(new RunCaptureRecord
        {
            Pixels = bytes, PreviewGray8 = null, Width = width, Height = height,
            PixelFormat = original.PixelFormat, SourceRelativePath = "image.pgm",
        }).Image as BitmapSource ?? throw new InvalidDataException();
    }

    private static BitmapSource Encoded(RunPairOriginal original)
    {
        using var stream = new MemoryStream(OwnedArray(original.Bytes), writable: false);
        var header = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        bool codecMatches = original.Encoding switch
        {
            "png" => header is PngBitmapDecoder,
            "jpeg" => header is JpegBitmapDecoder,
            "bmp" => header is BmpBitmapDecoder,
            "tiff" => header is TiffBitmapDecoder,
            _ => false,
        };
        if (!codecMatches || header.Frames.Count == 0) throw new InvalidDataException();
        var frame = header.Frames[0];
        if (frame.PixelWidth != original.Width || frame.PixelHeight != original.Height) throw new InvalidDataException();
        bool compatible = original.PixelFormat switch
        {
            "Mono8" or "Gray8" or "BayerRG8" => frame.Format.BitsPerPixel == 8,
            "RGB8" or "Rgb24" or "Bgr24" => frame.Format.BitsPerPixel == 24,
            "Rgba32" or "Bgra32" => frame.Format.BitsPerPixel == 32,
            "GrayAlpha16" => frame.Format.BitsPerPixel is 16 or 32,
            _ => string.Equals(original.PixelFormat, frame.Format.ToString(), StringComparison.OrdinalIgnoreCase)
        };
        if (!compatible) throw new InvalidDataException();
        // Load the validated first frame into independent memory so the package need not remain open.
        using var payload = new MemoryStream(OwnedArray(original.Bytes), writable: false);
        var decoded = BitmapDecoder.Create(payload, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        decoded.Freeze();
        return decoded;
    }

    private static BitmapSource Height(RunPairOriginal original)
    {
        int expectedLength = checked(original.Width * original.Height * 4 + (original.Encoding == "c3d-float32le" ? 8 : 0));
        if (original.PixelFormat != "HeightMapFloat32LE" || original.Bytes.Length != expectedLength)
            throw new InvalidDataException();
        var evidence = new VirtualCameraFrameEvidence("runpair", "height", original.Sha256, original.Bytes.Length,
            original.Width, original.Height, original.PixelFormat);
        var input = NumericalCameraInput.TryRestore(evidence, OwnedArray(original.Bytes))
            ?? throw new InvalidDataException();
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (double value in input.Samples)
        {
            if (double.IsNaN(value)) continue;
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }
        var gray = new byte[checked(original.Width * original.Height)];
        for (int i = 0; i < gray.Length; i++)
        {
            double value = input.Samples[i];
            gray[i] = double.IsNaN(value) ? (byte)0 :
                !(high > low) ? (byte)128 : (byte)Math.Round((value - low) / (high - low) * 255);
        }
        return Gray(original.Width, original.Height, gray);
    }

    private static byte[] OwnedArray(ReadOnlyMemory<byte> bytes) =>
        MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> segment) && segment.Array is { } array
            && segment.Offset == 0 && segment.Count == array.Length
            ? array : bytes.ToArray();
}
