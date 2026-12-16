using OpenVisionLab.Machine.Core.Axes;

namespace OpenVisionLab.Machine.Core.Sequences;

/// <summary>The displayed values for one explicitly selected existing teaching position.</summary>
public sealed record TeachingPositionChange(string Name, double Before, double After);

/// <summary>The positions and step targets chosen for one edit of the selected axis.</summary>
public sealed record TeachingBatchSelection(VirtualAxisDefinition Axis, IReadOnlyList<TeachingPositionChange> Positions,
    IReadOnlyList<TeachingStepTarget> Steps);
