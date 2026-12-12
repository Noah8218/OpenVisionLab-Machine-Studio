using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Infrastructure.Vision;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>촬영 기록 한 건을 화면 그림으로 푼다. 풀 수 없으면 null이다.</summary>
public static class CaptureImages
{
    /// <summary>
    /// 결과 [촬영 이미지] 탭 전용. 높이맵(HeightMapFloat32LE) 촬영은 범례(HeightLegend)와 같은 색 지도(파랑 낮음 → 초록 → 빨강 높음, 못 잰 칸은 회색 바둑무늬)로 그린다.
    /// 색 범위는 그 촬영의 유한값 최소 ~ 최대(mm)이며 범례 글의 범위와 같다. 다른 화면은 Create를 그대로 쓴다(회색 미리보기).
    /// </summary>
    public static BitmapSource? CreateForResult(RunCaptureRecord capture)
    {
        if (capture.RawRaster is not null)
            return capture.ContentSha256 is { } fingerprint && CameraGenerationConditionAssets.TryReadRaster(capture, fingerprint, out var raster)
                ? CameraGenerationConditionAssets.Preview(raster) : Create(capture);

        if (capture.PixelFormat != "HeightMapFloat32LE" || capture.Pixels is not { } bytes
            || capture.Width is not { } width || capture.Height is not { } height || width <= 0 || height <= 0
            || (long)width * height * 4 != bytes.LongLength) return Create(capture);
        var samples = new double[width * height];
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (var i = 0; i < samples.Length; i++)
        {
            var value = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4));
            samples[i] = float.IsFinite(value) ? value : double.NaN;
            if (!float.IsFinite(value)) continue;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        // 잰 값이 없으면 전부 회색 바둑무늬, 값이 하나뿐(최소 = 최대)이면 가운데 색(초록)이 되게 ±0.5로 넓힌다.
        if (double.IsInfinity(min)) (min, max) = (0, 1);
        else if (min == max) (min, max) = (min - 0.5, max + 0.5);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, HeightSimulatorModel.RenderBgra(samples, width, min, max), width * 4);
        image.Freeze();
        return image;
    }

    public static BitmapSource? Create(RunCaptureRecord capture)
    {
        if (capture.Pixels is null) return null;
        try
        {
            BitmapSource image;
            if (capture.PreviewGray8 is { } preview && capture.Width is { } width && capture.Height is { } height && preview.Length == checked(width * height))
                image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, preview, width);
            else if (string.Equals(Path.GetExtension(capture.SourceRelativePath), ".pgm", StringComparison.OrdinalIgnoreCase))
                image = DecodeStoredPgm(capture, capture.Pixels);
            else
            {
                using var stream = new MemoryStream(capture.Pixels, writable: false);
                image = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            }
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or FileFormatException or NotSupportedException or InvalidOperationException or OverflowException) { return null; }
    }

    private static BitmapSource DecodeStoredPgm(RunCaptureRecord capture, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        if (!ImageSetImporter.TryReadPgmHeader(stream, out var width, out var height)
            || capture.PixelFormat is not (null or "Mono8" or "Gray8")
            || (capture.Width is { } recordedWidth && width != recordedWidth)
            || (capture.Height is { } recordedHeight && height != recordedHeight)
            || (capture.ContentLength is { } recordedLength && bytes.LongLength != recordedLength))
            throw new FileFormatException("The stored PGM metadata does not match the recorded image.");

        int count = checked(width * height);
        // The header parser consumes one delimiter. Consume the LF only when the delimiter was CR.
        if (stream.Position > 0 && stream.Position < stream.Length
            && bytes[stream.Position - 1] == '\r' && bytes[stream.Position] == '\n')
            stream.Position++;
        if (stream.Length - stream.Position != count)
            throw new FileFormatException("The stored PGM raster does not match its dimensions.");

        var raster = new byte[count];
        stream.ReadExactly(raster);
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, raster, width);
    }
}
