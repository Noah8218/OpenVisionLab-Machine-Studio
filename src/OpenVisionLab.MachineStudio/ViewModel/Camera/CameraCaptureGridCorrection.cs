using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Projects the R54 grid warning and identifies the axis directly carrying the camera.</summary>
public sealed record CameraCaptureGridCorrection(string CameraComponentId, string AxisComponentId, string AxisName, int Count, bool AlongY)
{
    public string Notice => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.SpotLineNotice"), Count, AlongY ? "Y" : "X");
    public string ActionText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.SpotLineFix"), AxisName, AlongY ? "X" : "Y");
    public double CorrectedRotation => AlongY ? 0 : 90;

    internal static CameraCaptureGridCorrection? Find(MachineProjectDocument project, MachineLayoutDefinition? layout, LayoutComponentDefinition? selected)
    {
        if (layout is null || selected?.Kind is not (LayoutComponentKind.Camera or LayoutComponentKind.LinearStage)) return null;
        foreach (var part in layout.Components)
        {
            if (part.Kind != LayoutComponentKind.Camera || (selected.Kind == LayoutComponentKind.Camera && part != selected)) continue;
            if (project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera is not { CaptureSpotCount: 4 or 6 or 9 } camera) continue;
            var axisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
            if (string.IsNullOrEmpty(axisId)) continue;
            var chain = new List<LayoutComponentDefinition>();
            var stage = part.MountedOnComponentId is { } mountId
                ? layout.Components.FirstOrDefault(candidate => candidate.Id == mountId && candidate.BehaviorBindingId == axisId)
                : layout.Components.FirstOrDefault(candidate => candidate.Kind == LayoutComponentKind.LinearStage && candidate.BehaviorBindingId == axisId);
            while (stage is { Kind: LayoutComponentKind.LinearStage } && stage.UnitId == part.UnitId
                && !chain.Contains(stage) && project.Axes.Any(axis => axis.Id == stage.BehaviorBindingId))
            {
                chain.Add(stage);
                if (stage.MountedOnComponentId is not { } parentId)
                {
                    stage = null;
                    break;
                }
                stage = layout.Components.FirstOrDefault(candidate => candidate.Id == parentId);
                if (stage is null) { chain.Clear(); break; }
                if (stage.Kind == LayoutComponentKind.RotaryStage) { stage = null; break; }
            }

            if (selected.Kind == LayoutComponentKind.LinearStage && !chain.Contains(selected)) continue;
            if (stage is not null || chain.Count < 2 || (selected.Kind == LayoutComponentKind.LinearStage && chain[0] != selected)) return null;
            var direction = CardinalDirection(chain[0]);
            if (direction is null || chain.Any(axis => CardinalDirection(axis) != direction)) return null;
            return new(part.Id, chain[0].Id, chain[0].Name, camera.CaptureSpotCount, direction == "Y");
        }
        return null;
    }

    private static string? CardinalDirection(LayoutComponentDefinition stage) => Math.Abs(stage.Transform.RotationDegrees % 180) switch
    {
        0 => "X",
        90 => "Y",
        _ => null
    };
}
