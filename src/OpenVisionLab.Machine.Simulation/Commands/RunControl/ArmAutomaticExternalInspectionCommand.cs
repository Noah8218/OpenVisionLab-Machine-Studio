using System.Collections.ObjectModel;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Simulation.Commands;

/// <summary>
/// Binds immutable, preflighted frame sources to one automatic Sequence.
/// The command is the explicit boundary between asynchronous source I/O and
/// the deterministic fixed-step runtime.
/// </summary>
public sealed class ArmAutomaticExternalInspectionCommand : SimulationCommand
{
    public ArmAutomaticExternalInspectionCommand(
        SimulationRuntimeIdentity expectedRuntime,
        string sequenceId,
        IReadOnlyDictionary<string, VirtualCameraExternalSource> sources,
        IReadOnlyCollection<string>? numericalCameraIds = null)
        : this(expectedRuntime, sequenceId, sources, numericalCameraIds, null)
    {
    }

    public ArmAutomaticExternalInspectionCommand(
        SimulationRuntimeIdentity expectedRuntime,
        string sequenceId,
        IReadOnlyDictionary<string, VirtualCameraExternalSource> sources,
        IReadOnlyCollection<string>? numericalCameraIds,
        TimeSpan? singleStaticSourceTimeout)
    {
        if (string.IsNullOrWhiteSpace(expectedRuntime.ProjectId))
        {
            throw new ArgumentException(
                "Automatic external inspection requires a project-bound runtime.",
                nameof(expectedRuntime));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(sequenceId);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 && (numericalCameraIds is null || numericalCameraIds.Count == 0))
        {
            throw new ArgumentException(
                "At least one automatic external camera source is required.",
                nameof(sources));
        }

        var copied = new SortedDictionary<string, VirtualCameraExternalSource>(StringComparer.Ordinal);
        foreach (var (cameraId, source) in sources)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
            ArgumentNullException.ThrowIfNull(source);
            copied.Add(cameraId, source);
        }

        var generatedIds = (numericalCameraIds ?? Array.Empty<string>()).ToArray();
        if (generatedIds.Any(string.IsNullOrWhiteSpace) || generatedIds.Distinct(StringComparer.Ordinal).Count() != generatedIds.Length
            || generatedIds.Any(copied.ContainsKey))
            throw new ArgumentException("Numerical camera ids must be unique and separate from static sources.", nameof(numericalCameraIds));

        if (singleStaticSourceTimeout is { } limit && (limit <= TimeSpan.Zero || copied.Count != 1 || generatedIds.Length != 0))
            throw new ArgumentException("A scoped timeout requires one static source.", nameof(singleStaticSourceTimeout));

        SingleStaticSourceTimeout = singleStaticSourceTimeout;
        NumericalCameraIds = Array.AsReadOnly(generatedIds);
        ExpectedRuntime = expectedRuntime;
        SequenceId = sequenceId;
        Sources = new ReadOnlyDictionary<string, VirtualCameraExternalSource>(copied);
    }

    public IReadOnlyList<OwnedHeightInspectionArm> OwnedHeightBindings { get; init; } = [];
    public IReadOnlyList<AutomaticImageInspectionRoute> ImageRoutes { get; init; } = [];

    public IReadOnlyCollection<string> NumericalCameraIds { get; }

    public string SequenceId { get; }
    public TimeSpan? SingleStaticSourceTimeout { get; }

    public IReadOnlyDictionary<string, VirtualCameraExternalSource> Sources { get; }
}
