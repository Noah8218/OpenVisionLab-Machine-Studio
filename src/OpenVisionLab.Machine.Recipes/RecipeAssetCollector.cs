using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision.Generation;

namespace OpenVisionLab.Machine.Recipes;

/// <summary>Collects current and historical camera inputs, including raw rasters and validity masks.</summary>
internal sealed class RecipeAssetCollector(ProjectDocumentStore store, RecipeAssetTransfer assets, string? sourcePath)
{
    internal async Task CollectAsync(MachineProjectDocument project, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await StageDocumentAsync(project, cancellationToken).ConfigureAwait(false);
            foreach (var revision in project.History ?? [])
            {
                if (revision is null) throw new RecipeCopyException(RecipeCopyError.InvalidAssetReference);
                var snapshot = store.Load(revision.Json);
                if (snapshot.History is { Count: > 0 }) throw new RecipeCopyException(RecipeCopyError.InvalidAssetReference);
                await StageDocumentAsync(snapshot, cancellationToken).ConfigureAwait(false);
                if (assets.HasStagedFiles && !assets.PreserveRelativePaths) revision.Json = store.SerializeForEvidence(snapshot);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException or ProjectDocumentLoadException)
        {
            throw new RecipeCopyException(RecipeCopyError.InvalidAssetReference, inner: exception);
        }
    }

    private async Task StageDocumentAsync(MachineProjectDocument project, CancellationToken cancellationToken)
    {
        foreach (var device in project.Devices)
        {
            if (device is null) throw new RecipeCopyException(RecipeCopyError.InvalidAssetReference);
            if (device.Camera?.SingleImageSource is not { } input) continue;
            input.SourceRelativePath = await assets.StageFileAsync(sourcePath, input.SourceRelativePath, null, null, cancellationToken).ConfigureAwait(false);
        }

        foreach (var set in project.ImageSets ?? [])
        {
            if (set?.Items is null || set.Items.Any(item => item is null))
                throw new RecipeCopyException(RecipeCopyError.InvalidAssetReference);
            var source = set.Generation?.Source;
            if (set.Items.Count == 0 && source?.File is null && source?.Raster is null) continue;
            try
            {
                if (source is { File: not null } || source?.Raster is not null)
                {
                    string input = GetSetFilePath(set.Folder, source!.File);
                    if (source.Raster is not null)
                        await StageMaskAsync(set.Folder, source.Raster, source.Width, source.Height, cancellationToken).ConfigureAwait(false);
                    await assets.StageFileAsync(sourcePath, input, null, source.Sha256, cancellationToken).ConfigureAwait(false);
                    if (source.Raster is not null)
                        ProjectGenerationRasterArchive.ReadOriginal(Path.GetDirectoryName(sourcePath!)!, set.Folder, source);
                }

                foreach (var item in set.Items)
                {
                    string output = GetSetFilePath(set.Folder, item.File);
                    await assets.StageFileAsync(sourcePath, output, item.Length, item.Sha256, cancellationToken).ConfigureAwait(false);
                    if (item.GenerationOutput?.Raster is { } raster)
                    {
                        await StageMaskAsync(set.Folder, raster, item.Width, item.Height, cancellationToken).ConfigureAwait(false);
                        ProjectGenerationRasterArchive.ReadOutput(Path.GetDirectoryName(sourcePath!)!, set.Folder, item);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or
                ArgumentException or JsonException or UnauthorizedAccessException)
            {
                throw new RecipeCopyException(RecipeCopyError.ImageSetAssets, set.Name, exception);
            }

            if (assets.HasStagedFiles && !assets.PreserveRelativePaths)
                set.Folder = $"{assets.RelativeRoot}/{set.Folder.Replace('\\', '/')}";
        }
    }

    private static string GetSetFilePath(string folder, string? file)
    {
        if (string.IsNullOrWhiteSpace(file) || Path.GetFileName(file) != file)
            throw new ArgumentException(nameof(file));
        return $"{folder}/{file}";
    }

    private async Task StageMaskAsync(string folder, JsonElement? raster, int width, int height, CancellationToken cancellationToken)
    {
        var metadata = ProjectGenerationRasterArchive.Metadata(raster);
        if (metadata.MaskFile is not null || metadata.MaskSha256 is not null)
        {
            string maskPath = GetSetFilePath(folder, metadata.MaskFile);
            if (string.IsNullOrWhiteSpace(metadata.MaskSha256))
                throw new InvalidDataException("Archived mask fingerprint is unavailable.");
            await assets.StageFileAsync(sourcePath, maskPath, (long)width * height, metadata.MaskSha256, cancellationToken).ConfigureAwait(false);
        }
    }
}
