using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Modules.Acquisition;

internal sealed class GeneratedImageSetPolicy : IGeneratedImageSetPolicy
{
    public bool IsApproved(ImageSetItemDefinition item) =>
        item.GenerationOutput is { BlockedReason: null } && item.Review is { Approved: true } review
        && string.Equals(item.Sha256, review.OutputSha256, StringComparison.OrdinalIgnoreCase)
        && string.Equals(RasterMetadataFingerprint(item), review.RasterMetadataSha256, StringComparison.OrdinalIgnoreCase);

    public string? RasterMetadataFingerprint(ImageSetItemDefinition item) =>
        item.GenerationOutput?.Raster is { } metadata
            ? CameraRasterEvidence.Fingerprint(metadata) : null;

    public bool IsExcludedFromReview(ImageSetItemDefinition item) =>
        item.GenerationOutput?.BlockedReason is not null || item.Review is { Approved: false } review
        && string.Equals(item.Sha256, review.OutputSha256, StringComparison.OrdinalIgnoreCase);

    public ImageSetRunInput? CreateRunInput(ImageSetDefinition set)
    {
        if (set.Generation is null) return null;
        var items = set.Items.Where(IsApproved)
            .Select(static item => new ImageSetRunInputItem(item.File, item.Sha256, item.Review!.Truth)
            { RasterMetadataSha256 = item.Review.RasterMetadataSha256 }).ToArray();
        return items.Length == 0 ? null : new ImageSetRunInput(set.Id, items);
    }

    public bool Matches(ImageSetRunInput? first, ImageSetRunInput? second) =>
        first?.Items is { } firstItems && second?.Items is { } secondItems
        && string.Equals(first.SetId, second.SetId, StringComparison.Ordinal) && firstItems.SequenceEqual(secondItems);

    public IReadOnlyList<ImageSetItemDefinition> GetRunItems(ImageSetDefinition set, ImageSetRunInput? input)
    {
        if (input?.Items is not { Count: > 0 } || !string.Equals(set.Id, input.SetId, StringComparison.Ordinal)) return [];

        var byFile = new Dictionary<string, ImageSetItemDefinition>(StringComparer.Ordinal);
        foreach (var item in set.Items ?? [])
        {
            if (item is null || !byFile.TryAdd(item.File, item)) return [];
        }

        var result = new List<ImageSetItemDefinition>(input.Items.Count);
        foreach (var reference in input.Items)
        {
            if (reference is null || !byFile.Remove(reference.File, out var item)
                || !string.Equals(reference.Sha256, item.Sha256, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(reference.RasterMetadataSha256, RasterMetadataFingerprint(item), StringComparison.OrdinalIgnoreCase)) return [];
            result.Add(item);
        }
        return result;
    }
}
