using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Binds recipe assignments to the applied and approved inputs of one camera.</summary>
internal sealed class CameraProductSamples(
    IReadOnlyDictionary<int, ProductDefectSample> assignments,
    IReadOnlyDictionary<string, (int Index, bool Visible)> views, int normalIndex) : ICameraProductSamples
{
    internal static CameraProductSamples Prepare(string setId, IReadOnlyList<ImageSetItemDefinition> included,
        ImageSetRunInput runInput, IReadOnlyList<ProductDefectSample> samples, IReadOnlyList<ProductSampleCameraView> cameraViews)
    {
        var products = new Dictionary<int, ProductDefectSample>();
        foreach (var sample in samples)
        {
            if (sample is null || sample.FeedOrdinal <= 0 || string.IsNullOrWhiteSpace(sample.DefectKind)
                || string.IsNullOrWhiteSpace(sample.SampleKey) || !products.TryAdd(sample.FeedOrdinal, sample))
                throw new ArgumentException("ProductSampleAssignmentInvalid");
        }
        var views = new Dictionary<string, (int Index, bool Visible)>(StringComparer.Ordinal);
        foreach (var view in cameraViews)
        {
            if (view is null || string.IsNullOrWhiteSpace(view.SampleKey) || view.Input is null || !views.TryAdd(view.SampleKey, (-1, view.DefectVisible)))
                throw new ArgumentException("ProductSampleCameraViewInvalid");
        }

        int normal = -1;
        for (var index = 0; index < included.Count; index++)
        {
            if (!included[index].IsApproved()) continue;
            var input = runInput.Items[index];
            if (normal < 0 && input.Truth == "OK") normal = index;
            foreach (var view in cameraViews)
            {
                if (view.SetId == setId && view.Input == input && (view.DefectVisible || input.Truth == "OK"))
                    views[view.SampleKey] = (index, view.DefectVisible);
            }
        }
        return new(products, views, normal);
    }

    public (int Index, ProductSampleObservation? Observation) ForProduct(int ordinal)
    {
        if (!assignments.TryGetValue(ordinal, out var assignment))
            return (normalIndex, new(ordinal, null, null, ProductSampleVisibility.Normal));
        if (!views.TryGetValue(assignment.SampleKey, out var view) || view.Index < 0)
            return (-1, null);
        return (view.Index, new(ordinal, assignment.DefectKind, assignment.SampleKey,
            view.Visible ? ProductSampleVisibility.Visible : ProductSampleVisibility.Hidden));
    }
}
