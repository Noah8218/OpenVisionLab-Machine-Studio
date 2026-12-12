using System.IO;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Camera selections captured before checking a replacement sample folder off the UI thread.</summary>
internal sealed record IndustrialSampleRequirement(string CameraId, string Key, string? Fingerprint)
{
    internal static IndustrialSampleRequirement[] Capture(MachineProjectDocument project, string? exceptCameraId = null)
    {
        var selections = new List<IndustrialSampleRequirement>();
        foreach (var device in project.Devices)
        {
            if (device.Id != exceptCameraId && IndustrialSampleLibrary.ActiveSelection(device.Camera) is { } key)
                selections.Add(new(device.Id, key, device.Camera!.IndustrialSampleFingerprint));
        }
        return selections.ToArray();
    }

    internal static MachineProjectRuntimeCompilationError? CheckFolder(
        SpecimenCatalog catalog, IReadOnlyList<IndustrialSampleRequirement> selections, CancellationToken cancellation = default)
    {
        foreach (var selection in selections)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                if (!IndustrialSampleLibrary.Matches(catalog, selection.Key, selection.Fingerprint))
                    return new(MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch, selection.CameraId,
                        "The selected sample or industry differs from the recipe.");
                // Fixed selections require a readable pair. Random choices validate their rasters at capture.
                if (!SpecimenCatalog.TryParseRandom(selection.Key, out _)) catalog.Load(selection.Key);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return new(MachineProjectRuntimeCompilationErrorCode.CameraSampleUnavailable, selection.CameraId,
                    "The selected sample or industry is unavailable in this folder.");
            }
        }
        return null;
    }
}
