using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Simulation.Compilation;

namespace OpenVisionLab.Machine.Recipes;

/// <summary>Collects exactly the height bytes accepted by runtime validation, one active asset per camera.</summary>
internal static class RegisteredHeightCopy
{
    internal static async Task CollectAsync(MachineProjectDocument project, string source,
        IReadOnlyList<string?> setIds, RecipeAssetTransfer transfer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assets = new List<(ImageSetDefinition Set, ImageSetItemDefinition Item, string SourcePath, string CopyName)>();
        foreach (var setId in setIds)
        {
            var set = project.ImageSets?.SingleOrDefault(imageSet => imageSet.Id == setId);
            var included = set?.Items.Where(item => item.Excluded != true).ToArray();
            if (set is null || included is not [var item] ||
                project.Devices.Count(device => device.Camera?.ImageSetId == setId) != 1)
                throw new IOException("Each registered height camera needs its own set and one active asset.");
            if (string.IsNullOrWhiteSpace(item.File) || Path.GetFileName(item.File) != item.File ||
                item.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("Registered height asset name must be a file name.");

            string copyName = setIds.Count == 1 ? "height.c3d" : $"height-{assets.Count + 1}.c3d";
            assets.Add((set, item, $"{set.Folder}/{item.File}", copyName));
        }

        var sourceReader = new RegisteredHeightAssetReader(source);
        var expectedPaths = assets.Select(asset => asset.SourcePath).ToHashSet(StringComparer.Ordinal);
        var validated = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var result = new MachineProjectRuntimeCompiler(TimeSpan.FromMilliseconds(project.Simulation.FixedStepMilliseconds))
            .Compile(project, source, buildIdentity: null, imageSetJudgments: null, mockGenerator: false,
                readHeightReference: (relative, length) =>
                {
                    if (!expectedPaths.Contains(relative))
                        throw new ArgumentException("Gallery height copy received an unexpected asset reference.");
                    if (!validated.TryGetValue(relative, out var bytes))
                        validated.Add(relative, bytes = sourceReader.Read(relative, length));
                    if (bytes.Length != length)
                        throw new ArgumentException("Registered height asset has conflicting lengths.");
                    return bytes;
                });
        if (!result.IsSuccess || validated.Count != expectedPaths.Count)
            throw new IOException(result.Errors.FirstOrDefault()?.Message ?? "Gallery height input could not be validated.");

        foreach (var asset in assets)
        {
            await transfer.StageHeightAsync(asset.CopyName, validated[asset.SourcePath], cancellationToken)
                .ConfigureAwait(false);
            asset.Set.Folder = transfer.RelativeRoot;
            asset.Item.File = asset.CopyName;
        }
    }
}
