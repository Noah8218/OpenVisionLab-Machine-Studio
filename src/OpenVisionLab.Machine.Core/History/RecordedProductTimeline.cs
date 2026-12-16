using System.Text.Json;

namespace OpenVisionLab.Machine.Core.History;

/// <summary>A product and its recorded coordinates at one preserved scene event.</summary>
public sealed record RecordedProductObservation(RunSceneEvent Scene, string ProductId, double? X, double? Y);

/// <summary>Indexes the evidence of one run without filling gaps between observed events.</summary>
public sealed class RecordedProductTimeline
{
    private const long ExactClockTickLimit = 1L << 52;
    private readonly long? _startedAt;
    private readonly ILookup<(string?, string?), RunSceneEvent> _captureScenes;
    private readonly ILookup<(string?, string?), RunCaptureRecord> _captures;
    private readonly ILookup<(string?, string?), RunTimingEvent> _acceptances;
    private readonly Dictionary<string, List<RecordedProductObservation>> _observations = new(StringComparer.Ordinal);
    private readonly Dictionary<RunStepRecord, RunSceneEvent> _scenesByStep = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<RunSceneEvent, RunStepRecord> _stepsByScene = new(ReferenceEqualityComparer.Instance);

    public RecordedProductTimeline(MachineRunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);

        _startedAt = RecordedClockTicks(run.StartedSimulationSeconds);
        var scenes = (run.SceneEvents ?? []).Where(scene => scene is not null).ToArray();
        _captureScenes = scenes.Where(scene => scene.Kind == "capture").ToLookup(scene => (scene.CameraId, scene.AcquisitionId));
        _captures = (run.Captures ?? []).Where(capture => capture is not null).ToLookup(capture => ((string?)capture.CameraId, (string?)capture.AcquisitionId));
        var events = run.TimingEvidence is { Truncated: false, Events: { } recorded } ? recorded : [];
        _acceptances = events.Where(item => item is { Kind: RunTimingEventKind.CaptureAccepted }).ToLookup(item => (item.CameraId, item.AcquisitionId));

        foreach (var scene in scenes.Where(HasSceneTime).OrderBy(scene => scene.SimulationSeconds).ThenBy(scene => scene.Tick).ThenBy(scene => scene.Ordinal))
        {
            var positions = ReadPositions(scene.Scene);
            if (scene.Kind == "capture")
            {
                if (!TryFindCaptureProduct(scene, out var product, out _)) continue;
                if (product is not null)
                {
                    AddObservation(scene, product, positions.GetValueOrDefault(product));
                    continue;
                }
            }

            foreach (var (productId, position) in positions)
                if (position is not null) AddObservation(scene, productId, position);
        }

        LinkCaptureSteps(scenes, run.Steps, events);
    }

    public IReadOnlyList<RecordedProductObservation> Observations(string productId) =>
        !string.IsNullOrWhiteSpace(productId) && _observations.TryGetValue(productId, out var observations) ? observations.AsReadOnly() : [];

    /// <summary>Returns the unique recorded exposure for this step occurrence in the run.</summary>
    public RunSceneEvent? SceneFor(RunStepRecord step) => step is null ? null : _scenesByStep.GetValueOrDefault(step);

    /// <summary>Returns the unique recorded completion for this exposure in the run.</summary>
    public RunStepRecord? StepFor(RunSceneEvent scene) => scene is null ? null : _stepsByScene.GetValueOrDefault(scene);

    private static bool HasSceneTime(RunSceneEvent scene) =>
        scene.Tick >= 0 && double.IsFinite(scene.SimulationSeconds) && scene.SimulationSeconds >= 0;

    private void AddObservation(RunSceneEvent scene, string productId, (double? X, double? Y)? position)
    {
        if (!_observations.TryGetValue(productId, out var observations))
            _observations.Add(productId, observations = []);
        observations.Add(new(scene, productId, position?.X, position?.Y));
    }

    private bool TryFindCaptureProduct(RunSceneEvent scene, out string? productId, out RunTimingEvent? acceptance)
    {
        productId = null;
        acceptance = null;
        if (string.IsNullOrWhiteSpace(scene.CameraId) || string.IsNullOrWhiteSpace(scene.AcquisitionId)) return false;

        var key = (scene.CameraId, scene.AcquisitionId);
        var captures = _captures[key].Take(2).ToArray();
        var accepted = _acceptances[key].Take(2).ToArray();
        if (_captureScenes[key].Skip(1).Any() || captures.Length > 1 || accepted.Length > 1) return false;

        var capture = captures.FirstOrDefault();
        acceptance = accepted.FirstOrDefault();
        if (acceptance is not null && (!IsRecordedBeforeExposure(acceptance, scene)
            || capture?.SequenceLocation is { } location && (location.SequenceId != acceptance.SequenceId || location.StepId != acceptance.StepId)))
            return false;

        var capturedProduct = capture?.ProductId;
        var acceptedProduct = acceptance?.ProductId;
        if (!string.IsNullOrWhiteSpace(capturedProduct) && !string.IsNullOrWhiteSpace(acceptedProduct) && capturedProduct != acceptedProduct)
            return false;
        productId = !string.IsNullOrWhiteSpace(acceptedProduct) ? acceptedProduct
            : !string.IsNullOrWhiteSpace(capturedProduct) ? capturedProduct : null;
        return true;
    }

    private void LinkCaptureSteps(IReadOnlyList<RunSceneEvent> scenes, IReadOnlyList<RunStepRecord>? steps, IReadOnlyList<RunTimingEvent> events)
    {
        if (_startedAt is not { } startedAt || steps is not { Count: > 0 } || events.Count == 0) return;
        var completions = events.Where(item => item is { Kind: RunTimingEventKind.StepCompleted })
            .ToLookup(item => (item.SequenceId, item.StepId, item.Tick, item.Time));
        var stepTimes = steps.Where(step => step is not null).ToLookup(step => (step.SequenceId, step.StepId, RecordedClockTicks(step.EndSeconds)));
        var possible = new Dictionary<RunStepRecord, RunSceneEvent?>(ReferenceEqualityComparer.Instance);
        foreach (var scene in scenes)
        {
            if (scene is not { Kind: "capture", Code: "CameraExposureCompleted" }
                || !TryFindCaptureProduct(scene, out var product, out var accepted)
                || accepted is null || string.IsNullOrWhiteSpace(accepted.ProductId) || product != accepted.ProductId
                || string.IsNullOrWhiteSpace(accepted.SequenceId) || string.IsNullOrWhiteSpace(accepted.StepId)) continue;

            var matches = completions[(accepted.SequenceId, accepted.StepId, accepted.Tick, accepted.Time)].Take(2).ToArray();
            if (matches is not [var completed] || completed.ProductId != product || completed.Order <= accepted.Order) continue;

            // Step.EndSeconds is absolute. The two timing events are relative to the same recorded run start.
            var stepMatches = stepTimes[(accepted.SequenceId, accepted.StepId, startedAt + accepted.Time)].Take(2).ToArray();
            if (stepMatches is not [var step]) continue;
            if (!possible.TryAdd(step, scene)) possible[step] = null;
        }

        foreach (var (step, scene) in possible)
        {
            if (scene is null) continue;
            _scenesByStep.Add(step, scene);
            _stepsByScene.Add(scene, step);
        }
    }

    private bool IsRecordedBeforeExposure(RunTimingEvent accepted, RunSceneEvent scene) =>
        accepted is { Tick: >= 0, Time: >= 0, Order: > 0 } && accepted.Tick <= scene.Tick
        && _startedAt is { } startedAt && RecordedClockTicks(scene.SimulationSeconds) is { } exposureTime
        && accepted.Time <= exposureTime - startedAt;

    // Decimal seconds in the archive come from TimeSpan.TotalSeconds. Recover the 100 ns units before joining.
    private static long? RecordedClockTicks(double seconds)
    {
        double ticks = Math.Round(seconds * TimeSpan.TicksPerSecond);
        return seconds >= 0 && ticks < ExactClockTickLimit ? (long)ticks : null;
    }

    private static Dictionary<string, (double? X, double? Y)?> ReadPositions(JsonElement pose)
    {
        var positions = new Dictionary<string, (double? X, double? Y)?>(StringComparer.Ordinal);
        try
        {
            if (pose.ValueKind != JsonValueKind.Object || !pose.TryGetProperty("Slots", out var slots) || slots.ValueKind != JsonValueKind.Array)
                return positions;
            foreach (var slot in slots.EnumerateArray())
            {
                if (slot.ValueKind != JsonValueKind.Object || !slot.TryGetProperty("InstanceId", out var identifier)
                    || identifier.ValueKind != JsonValueKind.String || identifier.GetString() is not { } id || string.IsNullOrWhiteSpace(id)) continue;
                if (!positions.TryAdd(id, (ReadCoordinate(slot, "X"), ReadCoordinate(slot, "Y")))) positions[id] = null;
            }
        }
        catch (ObjectDisposedException)
        {
            positions.Clear();
        }
        return positions;
    }

    private static double? ReadCoordinate(JsonElement slot, string name) =>
        slot.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
}
