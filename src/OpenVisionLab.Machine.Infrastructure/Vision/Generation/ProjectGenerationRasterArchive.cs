using OpenVisionLab.Machine.Core.Projects;
using System.Text.Json;
using System.Buffers.Binary;
using System.Security.Cryptography;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Infrastructure.Vision.Generation;

public sealed record ArchivedGenerationRaster(
    string RawSha256, string? MaskFile, string? MaskSha256,
    GenerationLineGeometry? Line, GenerationHeightGeometry? Height, GenerationLineGeometry? Motion);

/// <summary>Preserves project-owned samples and their coordinate and validity data independently of image previews.</summary>
public static class ProjectGenerationRasterArchive
{
    public static bool RequiresRawStorage(GenerationRaster raster) =>
        raster.PixelFormat == GenerationRaster.Float32Height || raster.Line is not null || !raster.ValidMask.IsEmpty;

    public static async Task<ArchivedGenerationRaster> WriteAsync(string root, string folder, string sampleFile,
        GenerationRaster raster, bool wrapHeight, CancellationToken cancellationToken)
    {
        var paths = new ProjectAssetPathResolver(root);
        int count = Count(raster.Width, raster.Height, raster.PixelFormat);
        if (raster.Pixels.Length != count * GenerationRaster.BytesPerPixel(raster.PixelFormat))
            throw new InvalidDataException("Generated raster length does not match its shape.");
        ValidateMask(raster.ValidMask.Span, count);
        if (wrapHeight && raster.PixelFormat != GenerationRaster.Float32Height)
            throw new ArgumentException("A C3D container requires Float32 samples.", nameof(wrapHeight));

        string rawSha = Convert.ToHexString(SHA256.HashData(raster.Pixels.Span));
        string? maskName = null;
        string? maskSha = null;
        if (!raster.ValidMask.IsEmpty)
        {
            maskName = sampleFile + ".valid";
            maskSha = Convert.ToHexString(SHA256.HashData(raster.ValidMask.Span));
            await WriteFile(paths.ResolveFileForWrite($"{folder}/{maskName}").FullPath, raster.ValidMask, cancellationToken);
        }

        string path = paths.ResolveFileForWrite($"{folder}/{sampleFile}").FullPath;
        using var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        if (wrapHeight)
        {
            byte[] header = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(header, raster.Width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), raster.Height);
            await writer.WriteAsync(header, cancellationToken);
        }
        await writer.WriteAsync(raster.Pixels, cancellationToken);
        return new(rawSha, maskName, maskSha, raster.Line, raster.HeightGeometry, raster.Motion);
    }

    public static GenerationRaster Read(string root, string folder, string sampleFile, int width, int height,
        string pixelFormat, ArchivedGenerationRaster archive, string fileSha256, bool wrappedHeight)
    {
        int count = Count(width, height, pixelFormat);
        if (wrappedHeight && pixelFormat != GenerationRaster.Float32Height)
            throw new InvalidDataException("The archived C3D file must contain Float32 samples.");
        var paths = new ProjectAssetPathResolver(root);
        var file = paths.ResolveExistingFile($"{folder}/{sampleFile}");
        int headerLength = wrappedHeight ? 8 : 0;
        var payload = ReadFile(file.FullPath, count * GenerationRaster.BytesPerPixel(pixelFormat) + headerLength, fileSha256);
        if (wrappedHeight && (BinaryPrimitives.ReadInt32LittleEndian(payload) != width ||
            BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4)) != height))
            throw new InvalidDataException("Archived C3D dimensions differ from the project metadata.");
        byte[] pixels = headerLength == 0 ? payload : payload[headerLength..];
        if (!Matches(pixels, archive.RawSha256))
            throw new InvalidDataException("Archived raw samples differ from their recorded fingerprint.");

        byte[] validity = [];
        if (archive.MaskFile is { } mask)
        {
            validity = ReadFile(paths.ResolveExistingFile($"{folder}/{mask}").FullPath, count, archive.MaskSha256);
            ValidateMask(validity, count);
        }
        else if (archive.MaskSha256 is not null)
        {
            throw new InvalidDataException("The recorded validity mask is missing.");
        }

        return new(pixels, width, height, pixelFormat, validity, archive.Line, archive.Height, archive.Motion);
    }

    private static int Count(int width, int height, string format)
    {
        if (width is < 1 or > ImageSetImporter.MaxSidePixels || height is < 1 or > ImageSetImporter.MaxSidePixels ||
            GenerationRaster.BytesPerPixel(format) <= 0)
            throw new InvalidDataException("Archived raster shape or format is unsupported.");
        return width * height;
    }

    private static async Task WriteFile(string path, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        await stream.WriteAsync(bytes, token);
    }

    private static byte[] ReadFile(string path, int length, string? sha)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != length) throw new InvalidDataException("The archived file size differs from its recorded shape.");
        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        if (!Matches(bytes, sha)) throw new InvalidDataException("The archived file differs from its recorded fingerprint.");
        return bytes;
    }

    private static bool Matches(ReadOnlySpan<byte> bytes, string? sha) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), sha, StringComparison.OrdinalIgnoreCase);

    private static void ValidateMask(ReadOnlySpan<byte> mask, int count)
    {
        if (!mask.IsEmpty && (mask.Length != count || mask.ContainsAnyExcept((byte)0, (byte)1)))
            throw new InvalidDataException("The archived mask is not a 0/1 array of the source dimensions.");
    }

    public static GenerationRaster ReadOriginal(string root, string folder, ImageSetGenerationSource source)
        => Read(root, folder, source.File!, source.Width, source.Height, source.PixelFormat,
            Metadata(source.Raster), source.Sha256, wrappedHeight: false);

    public static GenerationRaster ReadOutput(string root, string folder, ImageSetItemDefinition item)
        => Read(root, folder, item.File, item.Width, item.Height, item.PixelFormat,
            Metadata(item.GenerationOutput?.Raster), item.Sha256, wrappedHeight: item.PixelFormat == GenerationRaster.Float32Height);

    public static ArchivedGenerationRaster Metadata(JsonElement? element) =>
        element?.Deserialize<ArchivedGenerationRaster>() ?? throw new InvalidDataException("Archived raster metadata is unavailable.");
}
