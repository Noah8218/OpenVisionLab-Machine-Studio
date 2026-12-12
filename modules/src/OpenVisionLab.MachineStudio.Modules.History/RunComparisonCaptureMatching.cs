using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class RunComparisonCaptureMatching
{
    internal static (IReadOnlyList<RunComparisonCapturePair> Pairs, int AmbiguousCameras) Match(
        IReadOnlyList<RunCaptureDisplay> baseline, IReadOnlyList<RunCaptureDisplay> selected)
    {
        var leftOrder = AcquisitionOrder(baseline);
        var rightOrder = AcquisitionOrder(selected);
        var leftByCamera = baseline.ToLookup(capture => capture.Record.CameraId, StringComparer.Ordinal);
        var rightByCamera = selected.ToLookup(capture => capture.Record.CameraId, StringComparer.Ordinal);
        var pairs = new List<RunComparisonCapturePair>();
        var ambiguousCameras = 0;
        foreach (var camera in rightByCamera.Select(group => group.Key).Union(leftByCamera.Select(group => group.Key), StringComparer.Ordinal))
        {
            var left = leftByCamera[camera].ToArray();
            var right = rightByCamera[camera].ToArray();
            if (string.IsNullOrEmpty(camera))
            {
                ambiguousCameras++;
                continue;
            }

            var leftLocations = left.ToLookup(capture => LocationKey(capture.Record.SequenceLocation));
            var rightLocations = right.ToLookup(capture => LocationKey(capture.Record.SequenceLocation));
            if (left.Length <= 1 && right.Length <= 1 && (leftLocations.Contains(null) || rightLocations.Contains(null)))
            {
                pairs.Add(new(camera, left.SingleOrDefault(), right.SingleOrDefault()));
                continue;
            }

            bool ambiguous = leftLocations.Contains(null) || rightLocations.Contains(null);
            foreach (var key in rightLocations.Select(group => group.Key).Union(leftLocations.Select(group => group.Key)))
            {
                if (key is null) continue;
                var leftMatches = leftLocations[key].ToArray();
                var rightMatches = rightLocations[key].ToArray();
                if (leftMatches.Length > 1 || rightMatches.Length > 1 || leftMatches.Length == 0 && leftLocations.Contains(null)
                    || rightMatches.Length == 0 && rightLocations.Contains(null))
                {
                    ambiguous = true;
                    continue;
                }

                pairs.Add(new(camera, leftMatches.SingleOrDefault(), rightMatches.SingleOrDefault()));
            }
            if (ambiguous) ambiguousCameras++;
        }

        return (pairs.OrderBy(pair => pair.Selected is null)
            .ThenBy(pair => pair.Selected is { } current ? rightOrder[current] : leftOrder[pair.Baseline!]).ToArray(), ambiguousCameras);
    }

    private static Dictionary<RunCaptureDisplay, int> AcquisitionOrder(IReadOnlyList<RunCaptureDisplay> captures)
    {
        var typed = new Queue<RunCaptureDisplay>(captures.Where(capture => LocationKey(capture.Record.SequenceLocation) is not null)
            .OrderBy(capture => capture.Record.SequenceLocation!.AcceptedOrder));
        var order = new Dictionary<RunCaptureDisplay, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < captures.Count; i++)
        {
            var capture = captures[i];
            order.TryAdd(LocationKey(capture.Record.SequenceLocation) is null ? capture : typed.Dequeue(), i);
        }
        return order;
    }

    private static (string? Unit, string Sequence, string Step, long Cycle, int Occurrence)? LocationKey(RunCaptureSequenceLocation? location)
        => location is { SequenceId.Length: > 0, StepId.Length: > 0, Cycle: > 0, Occurrence: > 0, AcceptedOrder: > 0 }
            ? (location.UnitId, location.SequenceId, location.StepId, location.Cycle, location.Occurrence) : null;
}
