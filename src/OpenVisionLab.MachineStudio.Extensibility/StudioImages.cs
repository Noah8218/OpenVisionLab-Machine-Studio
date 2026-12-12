using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Infrastructure.Vision;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>레시피 이미지 파일을 8비트 흑백 화소로 푼다. 셸의 내장 판정과 모듈이 같은 화소를 보게 한곳에 둔다.</summary>
public static class StudioImages
{
    // 변을 넘는 이미지는 화소를 복사하기 전에 null로 돌려준다.
    public static byte[]? DecodeGray8(byte[] bytes, string path, out int width, out int height) =>
        DecodeGray8(bytes, path, out width, out height, out _);

    public static byte[]? DecodeGray8(byte[] bytes, string path, out int width, out int height, out bool originallyGray8)
    {
        using var stream = new MemoryStream(bytes);
        if (string.Equals(Path.GetExtension(path), ".pgm", StringComparison.OrdinalIgnoreCase))
        {
            originallyGray8 = true;
            if (!ImageSetImporter.TryReadPgmHeader(stream, out width, out height))
            {
                throw new NotSupportedException("The file is not a P5 8-bit PGM.");
            }

            var raster = new byte[width * height];
            if (stream.Length - stream.Position < raster.Length)
            {
                throw new NotSupportedException("The PGM raster is truncated.");
            }

            stream.ReadExactly(raster);
            return raster;
        }

        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        width = frame.PixelWidth;
        height = frame.PixelHeight;
        originallyGray8 = frame.Format == PixelFormats.Gray8;
        if (width > ImageSetImporter.MaxSidePixels || height > ImageSetImporter.MaxSidePixels)
        {
            return null;
        }

        if (frame.Format == PixelFormats.Gray8)
        {
            var gray = new byte[width * height];
            frame.CopyPixels(gray, width, 0);
            return gray;
        }

        var bgra = new byte[width * height * 4];
        new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(bgra, width * 4, 0);
        var pixels = new byte[width * height];
        for (var index = 0; index < pixels.Length; index++)
        {
            // 컬러는 시안과 같은 휘도 가중치로 Gray8을 만든다(D-E8).
            pixels[index] = (byte)Math.Round(0.2126 * bgra[index * 4 + 2] + 0.7152 * bgra[index * 4 + 1] + 0.0722 * bgra[index * 4]);
        }

        return pixels;
    }

    /// <summary>레시피 폴더의 이미지 파일을 화면 그림으로 읽는다. WPF가 풀지 못하는 8비트 PGM(P2 · P5)도 읽고, 읽을 수 없으면 null이다.</summary>
    public static BitmapSource? LoadProjectImage(string? path) => LoadProjectImage(path, 0);

    /// <summary>양수인 높이는 WPF 디코더에서 축소한다. PGM은 원래 크기를 유지한다.</summary>
    public static BitmapSource? LoadProjectImage(string? path, int decodeHeight)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return Path.GetExtension(path).Equals(".pgm", StringComparison.OrdinalIgnoreCase)
                ? LoadPgm(path)
                : LoadBitmap(path, decodeHeight);
        }
        catch (InvalidOperationException) when (decodeHeight > 0)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException
            or FileFormatException
            or UnauthorizedAccessException
            or InvalidDataException
            or OverflowException
            or ArgumentException
            or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Read a bitmap without keeping the file open. Specify one dimension to preserve its aspect ratio.</summary>
    public static BitmapImage LoadBitmap(string path, int decodeHeight = 0, int decodeWidth = 0)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeHeight > 0) image.DecodePixelHeight = decodeHeight;
        if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource LoadPgm(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var index = 0;
        var magic = ReadToken(bytes, ref index);
        if (!string.Equals(magic, "P2", StringComparison.Ordinal)
            && !string.Equals(magic, "P5", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Only P2 and P5 PGM images are supported.");
        }

        var width = ReadInt(ReadToken(bytes, ref index), "width");
        var height = ReadInt(ReadToken(bytes, ref index), "height");
        var maximum = ReadInt(ReadToken(bytes, ref index), "maximum gray value");
        if (maximum > 255)
        {
            throw new InvalidDataException("16-bit PGM images are not supported.");
        }

        var pixelCount = checked(width * height);
        if (pixelCount > bytes.Length - index)
        {
            throw new InvalidDataException("The PGM payload is truncated.");
        }

        var pixels = new byte[pixelCount];
        if (magic == "P5")
        {
            ConsumeBinarySeparator(bytes, ref index);
            if (bytes.Length - index < pixelCount)
            {
                throw new InvalidDataException("The PGM payload is truncated.");
            }

            for (var pixelIndex = 0; pixelIndex < pixelCount; pixelIndex++)
            {
                pixels[pixelIndex] = Scale(bytes[index + pixelIndex], maximum);
            }
        }
        else
        {
            for (var pixelIndex = 0; pixelIndex < pixelCount; pixelIndex++)
            {
                pixels[pixelIndex] = Scale(
                    ReadInt(ReadToken(bytes, ref index), "pixel", minimum: 0),
                    maximum);
            }
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Gray8,
            null,
            pixels,
            width);
        bitmap.Freeze();
        return bitmap;
    }

    private static int ReadInt(string token, string field, int minimum = 1)
    {
        if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value < minimum)
        {
            throw new InvalidDataException($"Invalid PGM {field}.");
        }

        return value;
    }

    private static byte Scale(int value, int maximum)
    {
        if (value < 0 || value > maximum)
        {
            throw new InvalidDataException("A PGM pixel is outside the declared range.");
        }

        return (byte)((value * 255L + maximum / 2) / maximum);
    }

    private static string ReadToken(byte[] bytes, ref int index)
    {
        SkipWhitespaceAndComments(bytes, ref index);
        var start = index;
        while (index < bytes.Length && !IsWhitespace(bytes[index]) && bytes[index] != (byte)'#')
        {
            index++;
        }

        if (start == index)
        {
            throw new InvalidDataException("The PGM header is incomplete.");
        }

        return System.Text.Encoding.ASCII.GetString(bytes, start, index - start);
    }

    private static void SkipWhitespaceAndComments(byte[] bytes, ref int index)
    {
        while (index < bytes.Length)
        {
            if (IsWhitespace(bytes[index]))
            {
                index++;
                continue;
            }

            if (bytes[index] != (byte)'#')
            {
                return;
            }

            while (index < bytes.Length && bytes[index] is not (byte)'\r' and not (byte)'\n')
            {
                index++;
            }
        }
    }

    private static void ConsumeBinarySeparator(byte[] bytes, ref int index)
    {
        if (index >= bytes.Length || !IsWhitespace(bytes[index]))
        {
            throw new InvalidDataException("The PGM binary payload has no separator.");
        }

        var separator = bytes[index++];
        if (separator == (byte)'\r' && index < bytes.Length && bytes[index] == (byte)'\n')
        {
            index++;
        }
    }

    private static bool IsWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
