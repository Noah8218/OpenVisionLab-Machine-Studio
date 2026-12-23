using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Simulation.Engine;

public interface IAcquisitionRuntimeProvider
{
    bool ShouldWait(MachineProjectDocument project, SimulationSnapshot snapshot, string cameraId);
}

public interface IExternalInspectionProvider { }

internal interface IImageSetCompiler
{
    VirtualCameraImageSet BuildImageSet(string setId, MachineProjectDocument? project, DeviceDefinition device,
        VirtualCameraDefinition camera, IReadOnlyList<ImageSetDefinition>? imageSets, IReadOnlyCollection<VirtualCameraImageSetJudgment>? judgments,
        bool registeredHeight, Func<string, int, byte[]>? readHeightReference, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster);
    VirtualCameraImageGenerator CreateGenerator(CameraImageGeneratorDefinition generator, CameraGeometryDefinition? geometry, bool mock);
}

internal readonly record struct AdvancedCaptureRequest(
    string RecipeId, string AcquisitionId, long Ordinal, string? WorkpieceId, VirtualCameraCaptureInput? Input,
    bool NgSample, int? ProductFeedOrdinal, CaptureConditionValues? Condition, double PlacementX, double PlacementY,
    double AxisOffset, bool HasRoi);

internal interface IAdvancedCameraRuntime
{
    bool MarkWorkpiece(string productId, string text, out string? reason);
    VirtualCameraTriggerResult? Prepare(in AdvancedCaptureRequest request, ref bool waitForExternalResult,
        ref VirtualCameraFrameEvidence? frameEvidence, ref VirtualCameraInspectionEvidence? inspectionEvidence,
        out NumericalCameraInput? numerical, out string? imageSetProductKey, out int imageSetOrder);
    VirtualCameraInspectionEvidence Inspect(CameraPixelInspectionDefinition recipe, VirtualCameraFrameEvidence frame,
        NumericalCameraInput numerical, string acquisitionId, string recipeId, string productId, double captureSimulationSeconds,
        out CameraPoseMeasurement? pose, out CameraTextReading? text);
    void CommitProduct(string key, int order);
    void ResetCycle();
}

internal interface IAcquisitionFactory : IAcquisitionRuntimeProvider
{
    IImageSetCompiler ImageSets { get; }
    IAdvancedCameraRuntime CreateCamera(DeterministicVirtualCamera camera, ICameraPixelReader? pixelReader);
    IHardwareLineScanRuntime CreateLineScan(Func<SequenceCaptureContext?> projectContext, Func<SimulationSnapshot> snapshot,
        Action<string, string, string, long, TimeSpan> emit, Func<string, string, bool> isSlipping);
    bool MatchesProfile(VirtualCameraConfiguration camera);
    int ResolveScanTicks(DeviceDefinition device, double scanLength, IEnumerable<DeviceDefinition> devices,
        MachineProjectDocument? project, TimeSpan fixedStep, out string? scanConveyorId, out string? scanAxisId,
        out double axisScanSpeed, out bool samplesFixedJigFieldOfView);
    IAcquisitionMotion CreateMotion(IReadOnlyList<ServoAxisComponent> axes, IReadOnlyList<DeterministicVirtualCamera> cameras,
        UnitMaterialFlowRuntime? materialFlow, string? unitId, long tick, TimeSpan time, Action<string, string, string, long, TimeSpan> emit);
}

internal interface IAcquisitionMotion
{
    SequenceCameraScanStartResult BeginCameraScan(string cameraId, int scanSign);
    SequencePoseCorrectionReadResult ReadPoseCorrection(string cameraId, string acquisitionId);
    SequenceContextOperationResult RequestPoseCorrection(SequencePoseCorrection correction);
    void RecordPoseCorrectionResult(string cameraId, string acquisitionId, bool passed, bool consumeFailureBranch);
}

internal interface IHardwareLineScanRuntime
{
    bool UsesCandidate(DeterministicVirtualCamera camera);
    bool PhysicalSensorOn(DeterministicVirtualCamera camera);
    (HardwareScanPlan? Plan, string? Error) Prepare(DeterministicVirtualCamera camera, string? unitId, DeterministicSignalHub hub);
    bool Start(DeterministicVirtualCamera camera, HardwareScanPlan plan, string acquisition, DeterministicSignalHub hub, long tick, TimeSpan time);
    bool BeforeCameraTick(DeterministicVirtualCamera camera, DeterministicSignalHub hub, long tick, TimeSpan time);
    void AfterCameraTick(DeterministicVirtualCamera camera, VirtualCameraTickResult result, DeterministicSignalHub hub, long tick, TimeSpan time);
    bool Cancel(DeterministicSignalHub hub, long tick, TimeSpan time, string reason);
}

internal sealed record HardwareScanPlan(string UnitId, string InstanceId, string SensorId, string ConveyorId, string LightId,
    double StartX, double EndX, double Y, double LineX, double RequiredEndX, double EncoderStart, VirtualCameraCaptureInput Input);

public static class AcquisitionRuntime
{
    private static IAcquisitionFactory? _provider;

    internal static IAcquisitionFactory? Provider => Volatile.Read(ref _provider);
    public static bool IsAvailable => Provider is not null;

    public static bool ExternalInspectionAvailable { get; private set; }

    public static bool RequiresExternalInspection(MachineProjectDocument project) =>
        project.Devices.Any(device => IsExternal(device.Camera?.Inspection));

    private static bool IsExternal(CameraInspectionDefinition? inspection) =>
        inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D;

    private static bool MissingInspection(CameraInspectionDefinition? inspection) =>
        !ExternalInspectionAvailable && IsExternal(inspection);

    internal static bool HasAdvancedInput(DeviceDefinition device) => device.Camera is { } camera &&
        (camera.ImageSetId is not null || camera.Generator is not null || camera.ProductSampleViews is not null
            || camera.ApprovedHeightDeviationLimitMillimeters is not null || Compilation.MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device));

    public static bool RequiresModule(MachineProjectDocument project) =>
        !ExternalInspectionAvailable && RequiresExternalInspection(project) || !IsAvailable &&
        (project.Devices.Any(device => device.Camera?.ScanLength is not null || HardwareLineScanProfile.IsEnabled(device)
            || device.Camera?.PixelInspection is not null || HasAdvancedInput(device))
        || project.Sequences.Any(sequence => sequence.Steps.Any(step => step.Action is SequenceStepAction.CorrectPose
            or SequenceStepAction.MarkWorkpiece or SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange)));

    public static bool RequiresModule(SimulationRuntimeConfiguration configuration) =>
        configuration.Cameras.Any(RequiresModule) || !IsAvailable && configuration.Sequences.Any(sequence =>
            sequence.Steps.Any(step => step.Kind is CompiledSequenceStepKind.CorrectPose
                or CompiledSequenceStepKind.MarkWorkpiece or CompiledSequenceStepKind.AnalogRange));

    internal static bool RequiresModule(VirtualCameraConfiguration camera) =>
        MissingInspection(camera.Inspection) || !IsAvailable &&
        (camera.ScanLength != 0 || camera.ScanAxisId is not null || camera.ScanConveyorId is not null
            || camera.PixelInspection is not null || camera.RequiresAdvancedInput || camera.ImageSet is not null || camera.ImageGenerator is not null);

    public static void Use(IAcquisitionRuntimeProvider? provider, IExternalInspectionProvider? external = null)
    {
        ExternalInspectionAvailable = external is not null;
        Volatile.Write(ref _provider, provider as IAcquisitionFactory);
    }

    public static bool ShouldWait(MachineProjectDocument project, SimulationSnapshot snapshot, string cameraId) =>
        Provider?.ShouldWait(project, snapshot, cameraId) == true;
}
