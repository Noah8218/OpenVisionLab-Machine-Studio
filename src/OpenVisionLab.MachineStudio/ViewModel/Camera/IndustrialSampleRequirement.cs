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

    /// <summary>Explicit check only. Read each possible draw once, even when several cameras share the industry.</summary>
    internal static (int Checked, IReadOnlyList<(string CameraId, string Key, MachineProjectRuntimeCompilationErrorCode Code)> Issues)
        CheckRandomSector(SpecimenCatalog catalog, IReadOnlyList<IndustrialSampleRequirement> selections, string sector,
            CancellationToken cancellation = default, IProgress<(int Checked, int Total)>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var issues = new List<(string, string, MachineProjectRuntimeCompilationErrorCode)>();
        var cameras = selections.Where(item => SpecimenCatalog.TryParseRandom(item.Key, out var id) && id == sector).ToArray();
        if (cameras.Length == 0) return (0, issues);

        var keys = catalog.Keys.Where(key => SpecimenCatalog.TryParseKey(key, out var id, out _) && id == sector).ToArray();
        var matched = new List<string>();
        foreach (var camera in cameras)
        {
            cancellation.ThrowIfCancellationRequested();
            if (keys.Length == 0)
                issues.Add((camera.CameraId, camera.Key, MachineProjectRuntimeCompilationErrorCode.CameraSampleUnavailable));
            else if (!IndustrialSampleLibrary.Matches(catalog, camera.Key, camera.Fingerprint))
                issues.Add((camera.CameraId, camera.Key, MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch));
            else matched.Add(camera.CameraId);
        }
        if (matched.Count == 0) return (0, issues);

        for (int i = 0; i < keys.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            try { catalog.Load(keys[i]); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                foreach (var camera in matched)
                    issues.Add((camera, keys[i], MachineProjectRuntimeCompilationErrorCode.CameraSampleUnavailable));
            }
            cancellation.ThrowIfCancellationRequested();
            progress?.Report((i + 1, keys.Length));
        }
        cancellation.ThrowIfCancellationRequested();
        return (keys.Length, issues);
    }
}
