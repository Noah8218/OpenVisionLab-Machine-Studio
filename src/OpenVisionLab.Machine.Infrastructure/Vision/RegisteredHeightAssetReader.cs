using OpenVisionLab.Machine.Infrastructure.Vision.Generation;
using System.IO;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Infrastructure.Vision;

public sealed class RegisteredHeightAssetReader(string? projectPath)
{
    private ProjectAssetPathResolver? _resolver;

    public byte[] Read(string relativePath, int expectedBytes)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            throw new IOException("A saved project path is required for registered height input.");

        _resolver ??= new ProjectAssetPathResolver(Path.GetDirectoryName(Path.GetFullPath(projectPath))!);
        var asset = _resolver.ResolveExistingFile(relativePath);
        using var stream = File.Open(asset.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != expectedBytes)
            throw new IOException("Registered height file length differs.");
        var bytes = new byte[expectedBytes];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new IOException("Registered height file grew during read.");
        return bytes;
    }

    public GenerationRaster ReadGeneratedRaster(string folder, ImageSetItemDefinition item)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            throw new IOException("A saved project path is required for raw image-set input.");
        return ProjectGenerationRasterArchive.ReadOutput(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, folder, item);
    }
}
