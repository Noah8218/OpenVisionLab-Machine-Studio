using System.IO;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

internal sealed record SemiconductorRecipeGalleryItemDescriptor(
    string SourcePath,
    string FileName,
    string DisplayName,
    string ProjectSchema,
    string? SequenceName,
    IReadOnlyList<string> EquipmentFocus,
    string FallbackEquipment,
    int AxisCount,
    int SensorCount,
    int CylinderCount,
    int ConveyorCount,
    int WorkpieceCount,
    int DeviceCount,
    int ChannelCount,
    int ComponentCount,
    int StepCount);

internal sealed class SemiconductorRecipeGalleryCatalog
{
    private readonly ProjectDocumentFileCatalog _projectCatalog = new();

    internal IEnumerable<SemiconductorRecipeGalleryItemDescriptor> Enumerate(string galleryPath)
    {
        if (!Directory.Exists(galleryPath)) yield break;
        foreach (var entry in _projectCatalog.Enumerate(galleryPath))
        {
            var project = entry.Document;
            var sequence = project.Sequences.FirstOrDefault();
            var sensorCount = project.Devices.Count(device => device.Sensor is not null);
            var cylinderCount = project.Devices.Count(device => device.Cylinder is not null);
            var conveyorCount = project.Devices.Count(device => device.Conveyor is not null);
            var workpieceCount = project.Devices.Count(device => device.Workpiece is not null);
            var equipmentFocus = project.Axes.Skip(1).Select(axis => axis.Name)
                .Concat(project.Devices
                    .Where(device => device.Id is not
                        ("device.transport" or
                         "device.sensor-entry" or
                         "device.sensor-process" or
                         "device.process-cylinder" or
                         "device.wafer"))
                    .Select(device => device.Name))
                .Distinct(StringComparer.CurrentCulture)
                .ToArray();

            yield return new SemiconductorRecipeGalleryItemDescriptor(
                entry.FullPath,
                entry.FileName,
                project.Name,
                project.Schema,
                sequence?.Name,
                equipmentFocus,
                project.Axes.Select(axis => axis.Name).FirstOrDefault() ?? string.Empty,
                project.Axes.Count,
                sensorCount,
                cylinderCount,
                conveyorCount,
                workpieceCount,
                project.Devices.Count,
                project.Channels.Count,
                project.Layouts.Sum(layout => layout.Components.Count),
                sequence?.Steps.Count ?? 0);
        }
    }
}
