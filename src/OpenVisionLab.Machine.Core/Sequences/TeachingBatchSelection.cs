using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Sequences;

/// <summary>The displayed values for one explicitly selected existing teaching position.</summary>
public sealed record TeachingPositionChange(string Name, double Before, double After)
{
    public string NewName { get; init; } = Name;
}

/// <summary>The positions and step targets chosen for one edit of the selected axis.</summary>
public sealed record TeachingBatchSelection(VirtualAxisDefinition Axis, IReadOnlyList<TeachingPositionChange> Positions,
    IReadOnlyList<TeachingStepTarget> Steps, IReadOnlyDictionary<string, double> OriginalPositions,
    IReadOnlyList<TeachingStepTarget> ReviewedSteps)
{
    public TeachingCaptureOffsetChange? CaptureOffset { get; init; }
}

/// <summary>A camera offset verified for one selected move on the captured project definition.</summary>
public sealed record TeachingCaptureOffsetChange(TeachingStepTarget Target, double Goal, string CameraDeviceId,
    double Before, double After, string ReviewedProject)
{
    public Action? Prepare(MachineProjectDocument project, VirtualAxisDefinition axis, TeachingStepTarget? selected, double goal)
    {
        if (!ReferenceEquals(Target, selected) || Goal != goal || !Target.IsCurrent(project, axis) ||
            !double.IsFinite(After) || After is < -1000 or > 1000 ||
            new ProjectDocumentStore().Serialize(project) != ReviewedProject ||
            project.Devices.SingleOrDefault(device => device.Id == CameraDeviceId)?.Camera is not { Geometry: { } geometry } camera ||
            geometry.AxisId != axis.Id || geometry.OffsetX != Before)
            return null;

        return () => camera.Geometry = geometry with { OffsetX = After };
    }
}
