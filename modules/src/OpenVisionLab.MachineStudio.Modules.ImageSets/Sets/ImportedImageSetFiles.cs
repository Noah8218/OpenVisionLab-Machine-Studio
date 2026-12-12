using System.IO;
using System.Windows.Media;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;

namespace OpenVisionLab.MachineStudio.Modules.ImageSets;

internal static class ImportedImageSetFiles
{
    public static ImageSetDefinition ToDefinition(ImportedImageSet set) => new()
    {
        Id = set.Id,
        Name = set.Name,
        Folder = set.Folder,
        Origin = ImageSetOrigin.Imported,
        Generator = set.Generator is { } author ? new ImageSetGeneratorDefinition { Name = author.Name, Version = author.Version } : null,
        Items = set.Items.Select(item => new ImageSetItemDefinition
        {
            File = item.File,
            Sha256 = item.Sha256,
            Length = item.Length,
            Width = item.Width,
            Height = item.Height,
            PixelFormat = item.PixelFormat,
            Truth = item.Truth?.ToString(),
            Defects = item.Defects.Count == 0 ? null : item.Defects.Select(defect => new ImageDefectDefinition
            {
                Kind = defect.Kind,
                Box = [defect.X, defect.Y, defect.Width, defect.Height]
            }).ToList()
        }).ToList()
    };

    public static ImageSource? Preview(string root, string folder, string file)
    {
        try
        {
            var asset = new ProjectAssetPathResolver(root).ResolveExistingFile($"{folder}/{file}", out var length);
            return length is > 0 and <= ImageSetImporter.MaxFileBytes ? StudioImages.LoadProjectImage(asset.FullPath, 180) : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    // A new import can finish just as editing is locked or the camera changes.
    // Remove only files copied into that import's unique directory.
    public static void Discard(string root, ImportedImageSet set)
    {
        try
        {
            var resolver = new ProjectAssetPathResolver(root);
            foreach (var item in set.Items)
            {
                var asset = resolver.ResolveExistingFile($"{set.Folder}/{item.File}");
                File.Delete(asset.FullPath);
            }
            Directory.Delete(Path.Combine(root, set.Folder));
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not remove an unused image set: {0}", error.Message);
        }
    }
}
