using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record CameraTargetReplacement(
    IReadOnlyList<(string SequenceId, string StepId, SequenceStepAction Action)> Steps,
    IReadOnlyList<string> CandidateIds,
    CameraTargetReplacement.ImageSetVerification? ImageSet)
{
    internal static bool TryPlan(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition part,
        [NotNullWhen(true)] out CameraTargetReplacement? plan, out string reason)
    {
        plan = null;
        reason = "CameraSource";
        var parts = project.Layouts.SelectMany(item => item.Components).ToArray();
        var units = project.Stations.SelectMany(station => station.Units).ToArray();
        if (part.UnitId is not { Length: > 0 } unitId || units.Count(unit => unit.Id == unitId) != 1
            || CameraAt(project, parts, part) is not { } source)
            return false;

        var steps = project.Sequences.SelectMany(sequence => sequence.Steps.Select((step, index) => (sequence, step, index))).ToArray();
        var affected = steps.Where(item => item.step.TargetId?.Trim() == source.Id).ToArray();
        reason = "CameraNoSteps";
        if (!affected.Any(item => item.step.Action == SequenceStepAction.TriggerCamera)) return false;

        reason = "CameraDependent";
        if (project.SavedCaptureReplay is not null || project.IndustrialSampleReplay is not null
            || HasOtherConnections(project, parts, units, part, source.Id)
            || affected.Any(item => item.sequence.UnitId != unitId || string.IsNullOrWhiteSpace(item.sequence.Id)
                || project.Sequences.Count(sequence => sequence.Id == item.sequence.Id) != 1
                || string.IsNullOrWhiteSpace(item.step.Id)
                || item.sequence.Steps.Count(step => step.Id == item.step.Id) != 1
                || item.step.ExtensionData is { Count: > 0 } || item.step.GeneratedVisionAggregation != GeneratedVisionAggregation.None
                || item.step.Action is not (SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult)
                || item.step.ScanSign != 0)
            || affected.Any(item => item.step.Action == SequenceStepAction.WaitVisionResult
                && !affected.Any(trigger => trigger.sequence == item.sequence && trigger.index < item.index
                    && trigger.step.Action == SequenceStepAction.TriggerCamera))
            || affected.Any(item => item.step.Action == SequenceStepAction.TriggerCamera
                && FollowingStep(item.sequence, item.step, item.index) is { Action: SequenceStepAction.WaitVisionResult } wait
                && wait.TargetId?.Trim() != source.Id))
            return false;

        reason = "CameraUnsupportedInput";
        var triggers = affected.Where(item => item.step.Action == SequenceStepAction.TriggerCamera).Select(item => item.step).ToArray();
        if (!SupportsCapture(source, triggers)) return false;

        var sourceCamera = source.Camera!;
        ImageSetVerification? imageSet = null;
        if (sourceCamera.ImageSetId is { } setId)
        {
            reason = "CameraImageSetInvalid";
            if (!AcquisitionRuntime.IsAvailable
                || (project.ImageSets ?? []).Where(item => item?.Id == setId).Take(2).ToArray() is not [var set]
                || !TryPlanImageSet(set, sourceCamera, out imageSet)) return false;
        }

        reason = "CameraNoCandidate";
        var candidates = layout.Components.Where(candidate => candidate != part && candidate.UnitId == unitId)
            .Select(candidate => (Part: candidate, Device: CameraAt(project, parts, candidate)))
            .Where(candidate => candidate.Device is { } device && SupportsCapture(device, triggers)
                && Compatible(project, layout, part, sourceCamera, candidate.Part, device.Camera!)
                && !steps.Any(item => item.step.TargetId?.Trim() == device.Id)
                && !HasOtherConnections(project, parts, units, candidate.Part, device.Id))
            .Select(candidate => candidate.Device!.Id).ToArray();
        if (candidates.Length == 0) return false;

        plan = new(affected.Select(item => (item.sequence.Id, item.step.Id, item.step.Action)).ToArray(), candidates, imageSet);
        return true;
    }

    internal void Apply(MachineProjectDocument project, string candidateId)
    {
        foreach (var (sequenceId, stepId, _) in Steps)
            project.Sequences.Single(sequence => sequence.Id == sequenceId).Steps.Single(step => step.Id == stepId).TargetId = candidateId;
    }

    private static DeviceDefinition? CameraAt(MachineProjectDocument project, LayoutComponentDefinition[] parts, LayoutComponentDefinition part) =>
        part is { Kind: LayoutComponentKind.Camera, BehaviorBindingId: { Length: > 0 } id }
        && id == id.Trim()
        && parts.Count(other => other.BehaviorBindingId == id) == 1
        && project.Devices.Where(device => device.Id == id).Take(2).ToArray() is [{ Kind: DeviceKind.Camera, Camera: not null } camera]
            ? camera : null;

    private static bool HasOtherConnections(MachineProjectDocument project, LayoutComponentDefinition[] parts, MachineUnitDefinition[] units,
        LayoutComponentDefinition part, string cameraId) =>
        project.MaterialFlow.NgCameraId == cameraId
        || project.SortDeadlines?.Any(rule => rule.CameraId == cameraId) == true
        || project.Devices.Any(device => device.InspectionHandoff?.CameraId == cameraId || device.InspectionSortRouter?.CameraId == cameraId)
        || parts.Any(other => other.MaterialSlots?.SampleCameraIds?.Contains(cameraId) == true)
        || units.Any(unit => unit.SequenceGeneration?.Baseline.Any(step => step.TargetId?.Trim() == cameraId || step.ExpectedTargetId?.Trim() == cameraId) == true
            || unit.CycleDraft?.Roles.Values.Any(id => id == cameraId || id == part.Id) == true)
        || project.Sequences.Any(sequence => sequence.Steps.Any(step => step.ExpectedTargetId?.Trim() == cameraId));

    private static SequenceStepDefinition? FollowingStep(SequenceDefinition sequence, SequenceStepDefinition step, int index) =>
        string.IsNullOrWhiteSpace(step.NextStepId) ? sequence.Steps.ElementAtOrDefault(index + 1)
            : sequence.Steps.FirstOrDefault(next => next.Id == step.NextStepId.Trim());

    private static bool SupportsCapture(DeviceDefinition device, IReadOnlyList<SequenceStepDefinition> triggers)
    {
        // Hardware I/O, single-file sources and external inspection have separate contracts.
        if (device.ChannelIds.Count != 0 || device.ExtensionData is { Count: > 0 } || HardwareLineScanProfile.IsEnabled(device)
            || device.Camera is not { Trigger: null or "SW", TriggerInputChannelId: null, LightChannelId: null,
                SingleImageSource: null, Generator: null,
                ProductSampleViews: null or { Count: 0 }, PixelInspection: null, CaptureSpotCount: 1 } camera
            || camera.Inspection is not (null or { Provider: CameraInspectionProvider.BuiltIn })
            || camera.ScanLength is not (null or (> 0 and < double.PositiveInfinity))
            || camera.ScanSpeed is not (null or (> 0 and < double.PositiveInfinity))
            || triggers.Any(step => string.IsNullOrWhiteSpace(step.Parameter)))
            return false;

        if (camera.ImageSetId is { } setId)
            return setId.Length > 0 && setId.Trim() == setId && !MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device)
                && camera is { NumericalInput: null, ProductSampleViews: null, ApprovedHeightDeviationLimitMillimeters: null,
                    ScanLength: null, ScanSpeed: null, Geometry: null or { AxisId: null } };

        return camera.ImageSetRunInput is null && (camera.NumericalInput is not { } input
            || input.Validate() is null && input.ConfirmedVersion == input.Version
                && triggers.All(step => string.Equals(step.Parameter.Trim(), input.RecipeName, StringComparison.Ordinal)));
    }

    private static bool Compatible(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition part,
        VirtualCameraDefinition source, LayoutComponentDefinition candidatePart, VirtualCameraDefinition candidate)
    {
        if (source.ImageSetId != candidate.ImageSetId
            || source.NumericalInput?.InputKind != candidate.NumericalInput?.InputKind
            || source.NumericalInput?.RecipeName != candidate.NumericalInput?.RecipeName
            || source.NumericalInput?.Version != candidate.NumericalInput?.Version
            || source.NumericalInput?.SampleAppearance != candidate.NumericalInput?.SampleAppearance
            || source.SampleAppearance != candidate.SampleAppearance
            || source.IndustrialSample != candidate.IndustrialSample
            || source.IndustrialSampleFingerprint != candidate.IndustrialSampleFingerprint
            || source.ScanLength != candidate.ScanLength || source.ScanSpeed != candidate.ScanSpeed
            || source.PlaceholderDecision != candidate.PlaceholderDecision
            || source.ApprovedHeightDeviationLimitMillimeters != candidate.ApprovedHeightDeviationLimitMillimeters
            || JsonSerializer.Serialize(source.Inspection) != JsonSerializer.Serialize(candidate.Inspection)
            || JsonSerializer.Serialize(source.ImageJudgment) != JsonSerializer.Serialize(candidate.ImageJudgment)
            || (source.Geometry?.View ?? CameraViewDirection.Top) != (candidate.Geometry?.View ?? CameraViewDirection.Top)
            || part.MountedOnComponentId != candidatePart.MountedOnComponentId
            || source.Geometry?.AxisId != candidate.Geometry?.AxisId || source.NumericalInput?.AxisId != candidate.NumericalInput?.AxisId)
            return false;

        if (source.ImageSetId is not null)
            return (source.ImageSetRunInput is null ? candidate.ImageSetRunInput is null
                    : source.ImageSetRunInput.Matches(candidate.ImageSetRunInput))
                && source.Geometry?.FieldOfViewWidth == candidate.Geometry?.FieldOfViewWidth
                && source.Geometry?.FieldOfViewHeight == candidate.Geometry?.FieldOfViewHeight
                && source.EffectiveExposureUs == candidate.EffectiveExposureUs
                && source.TransferDelayMilliseconds == candidate.TransferDelayMilliseconds;

        if (source.ScanLength is null) return true;
        // For line scans, keep the sequence's transport. Axis-driven and generated scans have extra motion links.
        return part.MountedOnComponentId is null && source.Geometry?.AxisId is null && source.NumericalInput?.AxisId is null
            && source.NumericalInput is not null && HardwareLineScanProfile.FindNearbyBelt(layout.Components, part) is { } belt
            && HardwareLineScanProfile.FindNearbyBelt(layout.Components, candidatePart) == belt
            && HardwareLineScanProfile.Belts(project, layout.Components, part.UnitId).Contains(belt);
    }

    private static bool TryPlanImageSet(ImageSetDefinition set, VirtualCameraDefinition camera,
        [NotNullWhen(true)] out ImageSetVerification? verification)
    {
        verification = null;
        if (set.Items is not { Count: > 0 } || set.Items.Any(item => item is null) || string.IsNullOrWhiteSpace(set.Folder)
            || (set.Generation is null ? set.Origin != ImageSetOrigin.Imported || camera.ImageSetRunInput is not null
                : set.Origin != ImageSetOrigin.Generated || !camera.ImageSetRunInput.Matches(set.CreateRunInput()))
            || camera.ImageJudgment?.Roi2D is { } roi && !roi.IsValid()
            || camera.ImageJudgment?.MaxDefectAreaSquareMillimeters is not (null or (> 0 and < double.PositiveInfinity))
            || camera.Geometry is { } geometry && (geometry.FieldOfViewWidth is not (> 0 and < double.PositiveInfinity)
                || geometry.FieldOfViewHeight is not (> 0 and < double.PositiveInfinity))) return false;

        var items = set.GetRunItems(camera.ImageSetRunInput);
        if (items.Count == 0 || items.Select(item => item.File).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count
            || items.Any(item => item.Excluded == true || item.GenerationOutput?.Raster is not null || item.PixelFormat != "Gray8"
                || string.IsNullOrWhiteSpace(item.File) || Path.GetFileName(item.File) != item.File
                || item.Sha256 is not { Length: 64 } || !item.Sha256.All(Uri.IsHexDigit)
                || item.Length is <= 0 or > ImageSetImporter.MaxFileBytes
                || item.Width is <= 0 or > ImageSetImporter.MaxSidePixels || item.Height is <= 0 or > ImageSetImporter.MaxSidePixels
                || camera.ImageJudgment?.Roi2D is { } area && (item.Width, item.Height) != (area.FrameWidth, area.FrameHeight)))
            return false;

        verification = new(set.Folder, items.Select(item => (item.File, item.Sha256, item.Length, item.Width, item.Height)).ToArray());
        return true;
    }

    internal sealed record ImageSetVerification(string Folder,
        IReadOnlyList<(string File, string Sha256, long Length, int Width, int Height)> Items)
    {
        internal Task<bool> VerifyAsync(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath)) return Task.FromResult(false);
            return Task.Run(async () =>
            {
                string? root;
                try { root = Path.GetDirectoryName(Path.GetFullPath(projectPath)); }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return false; }
                if (root is null) return false;

                foreach (var item in Items)
                {
                    var image = await ImageSetImporter.ReadProjectImageAsync(root, Folder, item.File);
                    if (image is null || image.Length != item.Length || image.PixelFormat != "Gray8"
                        || (image.Width, image.Height) != (item.Width, item.Height)
                        || !string.Equals(image.Sha256, item.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
                }
                return true;
            });
        }
    }
}
