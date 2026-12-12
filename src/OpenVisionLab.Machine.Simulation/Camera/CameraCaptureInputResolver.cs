using System.Runtime.CompilerServices;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Camera;

public enum CameraCaptureInputError { None, CameraGeometryUnavailable, SceneEmpty, OwnedProductMissing, OwnedProductAmbiguous }

/// <summary>Reads the applied scene and resolves a transient manual capture without feeding or reserving products.</summary>
public static class CameraCaptureInputResolver
{
    private static readonly ConditionalWeakTable<MachineProjectDocument, string> StepTrialSampleCameras = new();
    private static readonly ConditionalWeakTable<MachineProjectDocument, HashSet<string>> SequenceUnitPoseCameras = new();

    internal static void MarkSequenceUnitPoseCameras(MachineProjectDocument runtimeCopy, IEnumerable<string> cameraIds) =>
        SequenceUnitPoseCameras.Add(runtimeCopy, cameraIds.ToHashSet(StringComparer.Ordinal));

    /// <summary>Marks only the private trial context. A saved recipe cannot request this override.</summary>
    internal static MachineProjectDocument CreateStepTrialSampleProject(MachineProjectDocument project, string cameraId)
    {
        var store = new ProjectDocumentStore();
        var copy = store.Load(store.Serialize(project));
        copy.Devices.Single(device => device.Id == cameraId).Properties?.Remove("sequenceCaptureSource");
        StepTrialSampleCameras.Add(copy, cameraId);
        return copy;
    }

    internal static bool RequestsOwnedScene(DeviceDefinition device) =>
        device.Properties?.GetValueOrDefault("sequenceCaptureSource") == "ownedScene";

    internal static (VirtualCameraCaptureInput? Input, CameraCaptureInputError Error) ResolveOwnedSequence(
        MachineProjectDocument project, SimulationSnapshot snapshot, string cameraId, string? unitId,
        string? componentId, string? instanceId, bool useUnitSlot)
    {
        if (string.IsNullOrWhiteSpace(componentId) || string.IsNullOrWhiteSpace(instanceId))
            return (null, CameraCaptureInputError.OwnedProductMissing);
        var layout = project.Layouts.SingleOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId);
        var camera = project.Devices.SingleOrDefault(device => device.Id == cameraId)?.Camera;
        var cameraPart = layout?.Components.SingleOrDefault(component => component.Kind == LayoutComponentKind.Camera &&
            component.BehaviorBindingId == cameraId);
        if (camera is null || cameraPart is null || layout is null)
            return (null, CameraCaptureInputError.CameraGeometryUnavailable);
        var cameraSnapshot = snapshot.LayoutComponents.SingleOrDefault(component => component.Id == cameraPart.Id);
        // Fixed cameras use the compiled layout transform when static components have no runtime snapshot.
        var (cameraX, cameraY) = LayoutMountResolver.ResolveCameraPosition(layout.Components,
            LayoutMountResolver.AxisPositions(project.Axes, snapshot.Axes), cameraPart, camera, cameraSnapshot?.X ?? cameraPart.Transform.X);

        if (useUnitSlot)
        {
            if (unitId is null || unitId != componentId)
                return (null, CameraCaptureInputError.OwnedProductMissing);
            var slots = snapshot.UnitMaterialSlots.Where(slot => slot.InstanceId == instanceId).ToArray();
            if (slots.Length > 1) return (null, CameraCaptureInputError.OwnedProductAmbiguous);
            if (slots.Length == 0 || slots[0].UnitId != unitId || slots[0] is not { X: { } x, Y: { } y })
                return (null, CameraCaptureInputError.OwnedProductMissing);
            // Snapshot X/Y already include the capture condition offsets.
            return CreateInput(x, y, UnitCarrierAnchorRuntimeConfiguration.PieceLength,
                UnitCarrierAnchorRuntimeConfiguration.PieceWidth);
        }

        var authored = layout.Components.SingleOrDefault(component =>
            component.Id == componentId && component.Kind == LayoutComponentKind.Workpiece);
        if (authored is null || (unitId is not null && authored.UnitId != unitId))
            return (null, CameraCaptureInputError.OwnedProductMissing);
        var products = snapshot.LayoutComponents.Where(component => component.Kind == LayoutComponentKind.Workpiece
            && component.IsWorkpiecePresent == true && component.WorkpieceInstanceId == instanceId).ToArray();
        if (products.Length > 1) return (null, CameraCaptureInputError.OwnedProductAmbiguous);
        if (products.Length != 1 || products[0].Id != componentId)
            return (null, CameraCaptureInputError.OwnedProductMissing);
        var piece = products[0];
        return CreateInput(piece.X, piece.Y, piece.Width, piece.Height);

        (VirtualCameraCaptureInput?, CameraCaptureInputError) CreateInput(double x, double y, double length, double width) =>
            (new(VirtualCameraCaptureMode.Scene, x - cameraX, y - cameraY, componentId, instanceId,
                length, width, cameraX, cameraY), CameraCaptureInputError.None);
    }

    public static (VirtualCameraCaptureInput? Input, CameraCaptureInputError Error) Resolve(
        MachineProjectDocument project, SimulationSnapshot snapshot, string cameraId, VirtualCameraCaptureMode mode)
    {
        if (mode == VirtualCameraCaptureMode.Configured) return (null, CameraCaptureInputError.None);
        if (mode == VirtualCameraCaptureMode.Sample
            || mode == VirtualCameraCaptureMode.Scene && StepTrialSampleCameras.TryGetValue(project, out var sampleCameraId) && sampleCameraId == cameraId)
            return (new(VirtualCameraCaptureMode.Sample, 0, 0), CameraCaptureInputError.None);
        var camera = project.Devices.FirstOrDefault(device => device.Id == cameraId && device.Kind == DeviceKind.Camera)?.Camera;
        bool sequenceUnitPose = SequenceUnitPoseCameras.TryGetValue(project, out var unitPoseCameras) && unitPoseCameras.Contains(cameraId);
        var layouts = sequenceUnitPose ? project.Layouts.Where(layout => layout.Id == project.Simulation.ActiveLayoutId) : project.Layouts;
        var components = layouts.SelectMany(layout => layout.Components).OrderBy(component => component.ZIndex)
            .ThenBy(component => component.Id, StringComparer.Ordinal).ToArray();
        var cameraPart = components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Camera && component.BehaviorBindingId == cameraId);
        if (camera is null || cameraPart is null) return (null, CameraCaptureInputError.CameraGeometryUnavailable);
        double partX = snapshot.LayoutComponents.FirstOrDefault(component => component.Id == cameraPart.Id)?.X ?? cameraPart.Transform.X;
        var (cameraX, cameraY) = LayoutMountResolver.ResolveCameraPosition(components, LayoutMountResolver.AxisPositions(project.Axes, snapshot.Axes), cameraPart, camera, partX);
        if (sequenceUnitPose)
        {
            var unitProducts = snapshot.UnitMaterialSlots.Where(slot => slot.UnitId == cameraPart.UnitId
                && slot.InstanceId is not null).Take(2).ToArray();
            if (unitProducts is [var workpiece])
            {
                var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == workpiece.UnitId);
                var frame = components.FirstOrDefault(part => part.UnitId == workpiece.UnitId && part.Kind == LayoutComponentKind.MachineFrame);
                var productX = workpiece.X ?? unit?.FixedProductX ?? frame?.Transform.X ?? unit?.BaseOrigin?.X ?? 0;
                var productY = workpiece.Y ?? unit?.FixedProductY ?? frame?.Transform.Y ?? unit?.BaseOrigin?.Y ?? 0;
                return (new(mode, productX - cameraX, productY - cameraY, workpiece.UnitId, workpiece.InstanceId,
                    workpiece.Footprint?.Width ?? UnitCarrierAnchorRuntimeConfiguration.PieceLength,
                    workpiece.Footprint?.Height ?? UnitCarrierAnchorRuntimeConfiguration.PieceWidth, cameraX, cameraY), CameraCaptureInputError.None);
            }
        }
        double width = camera.Geometry?.FieldOfViewWidth ?? camera.NumericalInput?.FieldOfView ?? 120;
        double height = camera.Geometry?.FieldOfViewHeight ?? camera.NumericalInput?.FieldOfViewHeight ?? width;

        bool InFov(double x, double y) => Math.Abs(x - cameraX) <= width / 2 && Math.Abs(y - cameraY) <= height / 2;
        foreach (var product in snapshot.LayoutComponents.Where(component => component.Kind == LayoutComponentKind.Workpiece
            && component.IsWorkpiecePresent == true && component.WorkpieceInstanceId is not null))
        {
            if (InFov(product.X, product.Y))
                return (new(mode, product.X - cameraX, product.Y - cameraY, product.Id, product.WorkpieceInstanceId, product.Width, product.Height, cameraX, cameraY), CameraCaptureInputError.None);
        }

        var authoredGeometry = UnitWorkpieceScenePoseResolver.CreateGeometry(components, snapshot.LayoutComponents);
        var frames = UnitWorkpieceScenePoseResolver.CreateReferenceFrames(project.Stations.SelectMany(station => station.Units), authoredGeometry);
        var sceneGeometry = UnitWorkpieceScenePoseResolver.CreateGeometry(frames.Concat(components), snapshot.LayoutComponents);
        foreach (var (slot, product) in UnitWorkpieceScenePoseResolver.Resolve(sceneGeometry, snapshot.UnitMaterialSlots))
        {
            if (InFov(product.Transform.X, product.Transform.Y))
                return (new(mode, product.Transform.X - cameraX, product.Transform.Y - cameraY, product.Id, slot.InstanceId,
                    UnitCarrierAnchorRuntimeConfiguration.PieceLength, UnitCarrierAnchorRuntimeConfiguration.PieceWidth, cameraX, cameraY), CameraCaptureInputError.None);
        }
        return (null, CameraCaptureInputError.SceneEmpty);
    }
}
