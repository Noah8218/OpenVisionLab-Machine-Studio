using System.Buffers.Binary;
using OpenVisionLab.Machine.Core.History;
using static OpenVisionLab.Machine.Modules.Analysis.History.RunPairReportFile;

using OpenVisionLab.Machine.Persistence.History;

namespace OpenVisionLab.Machine.Modules.Analysis.History;

/// <summary>Checks source representations, without decoding thumbnails or allocating a displayed raster.</summary>
internal static class RunPairOriginalValidation
{
    private const int MaxSidePixels = 4096;
    internal const int MaxOriginalBytes = 64 * 1024 * 1024;

    internal static bool ValidDimensions(int width, int height) =>
        width is >= 1 and <= MaxSidePixels && height is >= 1 and <= MaxSidePixels;

    internal static string Identify(RunCaptureRecord capture, ReadOnlySpan<byte> payload, string role)
    {
        var source = capture.SourceRelativePath?.Replace('\\', '/');
        var extension = Path.GetExtension(source)?.ToLowerInvariant();
        string? hint = extension switch
        {
            ".pgm" => "pgm-p5",
            ".png" => "png",
            ".jpg" or ".jpeg" => "jpeg",
            ".bmp" => "bmp",
            ".tif" or ".tiff" => "tiff",
            ".c3d" => "c3d-float32le",
            _ => null
        };
        if (capture.PixelFormat == "HeightMapFloat32LE")
        {
            if (hint is not null && hint != "c3d-float32le") throw Error("unsupportedEncoding", role);
            long rawLength = checked(4L * capture.Width!.Value * capture.Height!.Value);
            return hint != null || payload.Length == rawLength + 8 ? "c3d-float32le" : "float32le";
        }

        if (hint is null && source?.StartsWith("simulation-input/", StringComparison.Ordinal) == true &&
            capture.PixelFormat is "Gray8" or "Mono8") return "gray8";

        string? encoded = Signature(payload);
        if (encoded is null || hint is not null && hint != encoded)
            throw Error("unsupportedEncoding", role);
        return encoded;
    }

    internal static void Validate(RunPairOriginal original, string role)
    {
        ReadOnlySpan<byte> data = original.Bytes.Span;
        long pixelCount = checked((long)original.Width * original.Height);
        switch (original.Encoding)
        {
            case "gray8":
                if (original.PixelFormat is not ("Gray8" or "Mono8")) throw Error("unsupportedEncoding", role);
                if (data.Length != pixelCount) throw Error("invalidPackage", role);
                return;
            case "float32le":
            case "c3d-float32le":
                if (original.PixelFormat != "HeightMapFloat32LE") throw Error("unsupportedEncoding", role);
                int offset = original.Encoding == "float32le" ? 0 : 8;
                if (data.Length != checked(4L * pixelCount + offset) || offset != 0 &&
                    (BinaryPrimitives.ReadInt32LittleEndian(data) != original.Width ||
                     BinaryPrimitives.ReadInt32LittleEndian(data[4..]) != original.Height))
                    throw Error("invalidPackage", role);
                for (int i = offset; i < data.Length; i += 4)
                {
                    if (float.IsInfinity(BinaryPrimitives.ReadSingleLittleEndian(data[i..])))
                        throw Error("invalidPackage", role);
                }
                return;
        }

        if (original.Encoding is not ("pgm-p5" or "png" or "jpeg" or "bmp" or "tiff") ||
            Signature(data) != original.Encoding) throw Error("unsupportedEncoding", role);
        ImageHeader? header = original.Encoding switch
        {
            "pgm-p5" => ReadPgm(data),
            "png" => ReadPng(data),
            "jpeg" => ReadJpeg(data),
            "bmp" => ReadBmp(data),
            "tiff" => ReadTiff(data),
            _ => null
        };
        if (header is not { } info || info.Width != original.Width || info.Height != original.Height)
            throw Error("invalidPackage", role);
        if (!MatchesPixelFormat(original.PixelFormat, info.BitsPerPixel)) throw Error("unsupportedEncoding", role);
    }

    private static bool MatchesPixelFormat(string format, int bits) => format switch
    {
        "BlackWhite" or "Indexed1" => bits == 1,
        "Gray2" or "Indexed2" => bits == 2,
        "Gray4" or "Indexed4" => bits == 4,
        "Mono8" or "Gray8" or "BayerRG8" or "Indexed8" => bits == 8,
        "Gray16" or "Bgr555" or "Bgr565" => bits == 16,
        "GrayAlpha16" => bits is 16 or 32,
        "RGB8" or "Rgb24" or "Bgr24" => bits == 24,
        "Rgba32" or "Bgra32" or "Pbgra32" or "Bgr32" or "Gray32Float" or "Cmyk32" => bits == 32,
        "Rgb48" => bits == 48,
        "Rgba64" or "Prgba64" => bits == 64,
        _ => false
    };

    private static string? Signature(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] { 0x89, 80, 78, 71, 13, 10, 26, 10 })) return "png";
        if (data.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return "jpeg";
        if (data.StartsWith("BM"u8)) return "bmp";
        if (data.StartsWith("P5"u8)) return "pgm-p5";
        if (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8)) return "tiff";
        return null;
    }

    private static ImageHeader? ReadPgm(ReadOnlySpan<byte> data)
    {
        int position = 2;
        if (position == data.Length || !Space(data[position]) ||
            !ReadPgmInteger(data, ref position, out int width) ||
            !ReadPgmInteger(data, ref position, out int height) ||
            !ReadPgmInteger(data, ref position, out int maximum) ||
            maximum != 255 || !ValidDimensions(width, height) ||
            position == data.Length || !Space(data[position])) return null;

        int expected = checked(width * height);
        // Consume CRLF only when both bytes belong to the header. The first
        // pixel of a valid CR-terminated source may itself be a line feed.
        int delimiter = data.Length - position - expected;
        if (delimiter != 1 && (delimiter != 2 || data[position] != 13 || data[position + 1] != 10))
            return null;
        return new(width, height, 8);
    }

    private static bool ReadPgmInteger(ReadOnlySpan<byte> data, ref int position, out int value)
    {
        value = 0;
        while (position < data.Length)
        {
            if (Space(data[position])) { position++; continue; }
            if (data[position] != '#') break;
            while (position < data.Length && data[position] is not (10 or 13)) position++;
        }

        int start = position;
        while (position < data.Length && data[position] is >= (byte)'0' and <= (byte)'9')
        {
            if (position - start == 9) return false;
            value = value * 10 + data[position++] - '0';
        }

        return position > start && position < data.Length && (Space(data[position]) || data[position] == '#');
    }

    private static bool Space(byte value) => value is 9 or 10 or 11 or 12 or 13 or 32;

    private static ImageHeader? ReadPng(ReadOnlySpan<byte> data)
    {
        if (data.Length < 33 || U32Be(data[8..]) != 13 || !data.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        long width = U32Be(data[16..]);
        long height = U32Be(data[20..]);
        int depth = data[24];
        int channels = data[25] switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || depth is not (1 or 2 or 4 or 8 or 16) ||
            data[25] == 3 && depth == 16 || data[25] is 2 or 4 or 6 && depth < 8 ||
            data[26] != 0 || data[27] != 0 || data[28] > 1) return null;
        int offset = 33;
        bool hasData = false;
        while (offset <= data.Length - 12)
        {
            uint size = U32Be(data[offset..]);
            if (size > data.Length - offset - 12) return null;
            var type = data.Slice(offset + 4, 4);
            offset += (int)size + 12;
            if (type.SequenceEqual("IDAT"u8)) hasData |= size != 0;
            if (type.SequenceEqual("IEND"u8))
                return hasData && size == 0 && offset == data.Length ? new(width, height, depth * channels) : null;
        }

        return null;
    }

    private static ImageHeader? ReadJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data.EndsWith(new byte[] { 0xff, 0xd9 })) return null;
        ImageHeader? header = null;
        int offset = 2;
        while (offset < data.Length && data[offset++] == 0xff)
        {
            while (offset < data.Length && data[offset] == 0xff) offset++;
            if (offset >= data.Length) return null;
            byte marker = data[offset++];
            if (marker is 0x01 or >= 0xd0 and <= 0xd7) continue;
            if (marker is 0 or 0xd8 or 0xd9 || data.Length - offset < 2) return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            if (length < 2 || length > data.Length - offset) return null;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (length < 8 || data[offset + 2] != 8) return null;
                int components = data[offset + 7];
                if (components is not (1 or 3 or 4) || length != 8 + components * 3) return null;
                header = new(BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 3)..]), components * 8);
            }

            if (marker == 0xda) return length >= 6 && data.Length - offset - length > 2 ? header : null;
            offset += length;
        }

        return null;
    }

    private static ImageHeader? ReadBmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 54 || U32Le(data[2..]) != data.Length) return null;
        uint raster = U32Le(data[10..]);
        uint header = U32Le(data[14..]);
        if (header < 40 || raster < 14L + header || raster >= data.Length) return null;
        int width = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
        long height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[22..]));
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]);
        if (width is < 1 or > MaxSidePixels || height is < 1 or > MaxSidePixels || BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) != 1 ||
            bits is not (1 or 4 or 8 or 16 or 24 or 32)) return null;
        uint compression = U32Le(data[30..]);
        if (compression is 0 or 3 &&
            ((width * (long)bits + 31) / 32 * 4) * height > data.Length - raster)
            return null;
        return new(width, height, bits);
    }

    private static ImageHeader? ReadTiff(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14) return null;
        bool littleEndian = data[0] == 'I';
        uint offset = TiffUInt32(data[4..], littleEndian);
        if (offset < 8 || offset > data.Length - 2) return null;
        int count = TiffUInt16(data[(int)offset..], littleEndian);
        int start = (int)offset + 2;
        if (count > (data.Length - start - 4) / 12) return null;
        uint width = 0, height = 0;
        int bits = 0;
        ReadOnlySpan<byte> strips = default, stripCounts = default, tiles = default, tileCounts = default;
        for (int i = 0; i < count; i++)
        {
            var item = data.Slice(start + i * 12, 12);
            int tag = TiffUInt16(item, littleEndian);
            switch (tag)
            {
                case 273 when !strips.IsEmpty:
                case 279 when !stripCounts.IsEmpty:
                case 324 when !tiles.IsEmpty:
                case 325 when !tileCounts.IsEmpty: return null;
                case 273: strips = item; break;
                case 279: stripCounts = item; break;
                case 324: tiles = item; break;
                case 325: tileCounts = item; break;
            }
            if (tag is not (256 or 257 or 258)) continue;
            int type = TiffUInt16(item[2..], littleEndian);
            uint values = TiffUInt32(item[4..], littleEndian);
            if (tag == 258)
            {
                if (type != 3 || values is < 1 or > 8 || bits != 0) return null;
                ReadOnlySpan<byte> samples = item[8..];
                if (values > 2)
                {
                    uint valueOffset = TiffUInt32(samples, littleEndian);
                    if (valueOffset > data.Length - values * 2) return null;
                    samples = data[(int)valueOffset..];
                }

                for (int j = 0; j < values; j++)
                {
                    int sample = TiffUInt16(samples[(j * 2)..], littleEndian);
                    if (sample is < 1 or > 32) return null;
                    bits += sample;
                }
            }
            else
            {
                if (values != 1 || type is not (3 or 4)) return null;
                uint value = type == 3 ? TiffUInt16(item[8..], littleEndian) : TiffUInt32(item[8..], littleEndian);
                if (tag == 256)
                {
                    if (width != 0) return null;
                    width = value;
                }
                else
                {
                    if (height != 0) return null;
                    height = value;
                }
            }
        }

        bool validRaster = !strips.IsEmpty && tiles.IsEmpty && tileCounts.IsEmpty
            ? ValidTiffRaster(data, strips, stripCounts, littleEndian)
            : strips.IsEmpty && stripCounts.IsEmpty && ValidTiffRaster(data, tiles, tileCounts, littleEndian);
        return validRaster && width != 0 && height != 0 ? new(width, height, bits == 0 ? 1 : bits) : null;
    }

    private static bool ValidTiffRaster(ReadOnlySpan<byte> data, ReadOnlySpan<byte> addresses,
        ReadOnlySpan<byte> byteCounts, bool littleEndian)
    {
        var starts = TiffValues(data, addresses, littleEndian, out int startSize);
        var counts = TiffValues(data, byteCounts, littleEndian, out int countSize);
        if (starts.IsEmpty || counts.IsEmpty || starts.Length / startSize != counts.Length / countSize)
            return false;
        for (int index = 0; index < starts.Length / startSize; index++)
        {
            var start = TiffScalar(starts[(index * startSize)..], startSize, littleEndian);
            var count = TiffScalar(counts[(index * countSize)..], countSize, littleEndian);
            if (start < 8 || count == 0 || (long)start + count > data.Length) return false;
        }
        return true;
    }

    private static ReadOnlySpan<byte> TiffValues(ReadOnlySpan<byte> data, ReadOnlySpan<byte> entry,
        bool littleEndian, out int size)
    {
        size = 0;
        if (entry.IsEmpty) return default;
        size = TiffUInt16(entry[2..], littleEndian) switch { 3 => 2, 4 => 4, _ => 0 };
        long length = (long)TiffUInt32(entry[4..], littleEndian) * size;
        if (length == 0 || length > data.Length) return default;
        if (length <= 4) return entry.Slice(8, (int)length);
        uint position = TiffUInt32(entry[8..], littleEndian);
        return position < 8 || position + length > data.Length ? default : data.Slice((int)position, (int)length);
    }

    private static uint TiffScalar(ReadOnlySpan<byte> value, int size, bool littleEndian) =>
        size == 2 ? TiffUInt16(value, littleEndian) : TiffUInt32(value, littleEndian);

    private static uint U32Be(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
    private static uint U32Le(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
    private static ushort TiffUInt16(ReadOnlySpan<byte> value, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(value) : BinaryPrimitives.ReadUInt16BigEndian(value);
    private static uint TiffUInt32(ReadOnlySpan<byte> value, bool littleEndian) => littleEndian ? U32Le(value) : U32Be(value);
    private readonly record struct ImageHeader(long Width, long Height, int BitsPerPixel);
}
