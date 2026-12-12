using OpenVisionLab.Specimens;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Shared by the cameras in one simulation for one sector. The engine serializes triggers.</summary>
internal sealed class IndustrialSampleDraw(SpecimenCatalog catalog, string sector)
{
    private readonly SpecimenShuffle _shuffle = catalog.CreateShuffle(sector);
    private Dictionary<string, string>? _replayedProducts;
    private SampleSurface? _latest;

    internal IndustrialSampleDraw NewRun() => new(catalog, sector);

    internal SampleSurface ForCapture(string? productId, int? feedOrdinal, long ordinal, string? recordedKey = null)
    {
        string identity = !string.IsNullOrWhiteSpace(productId) ? $"product:{productId}"
            : feedOrdinal is { } feed ? $"feed:{feed}" : $"shot:{ordinal}";
        string key = recordedKey ?? _shuffle.ForProduct(identity);
        if (recordedKey is not null)
        {
            _replayedProducts ??= new(StringComparer.Ordinal);
            if (!_replayedProducts.TryAdd(identity, key) && _replayedProducts[identity] != key)
                throw new ArgumentException("Cameras in the same industry must use the same sample for a product.", nameof(recordedKey));
        }
        if (_latest?.IndustrialSampleKey != key)
            _latest = SampleSurface.LoadIndustrial(key, catalog);
        return _latest;
    }

    internal void EndCycle()
    {
        _replayedProducts?.Clear();
        _shuffle.EndCycle();
    }
}
