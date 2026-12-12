using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Modules.Acquisition;

public sealed class AcquisitionModule : IMachineModule
{
    public string Id => "openvisionlab.acquisition";
    public string DisplayNameKey => "Module.Acquisition.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IAcquisitionRuntimeProvider>(new AcquisitionFactory());
        registry.Add<IGeneratedImageSetPolicy>(new GeneratedImageSetPolicy());
        registry.Add<ICameraPixelReader>(new VirtualEquipmentPixelReader());
        registry.Add<ISequenceStepHandler>(new MarkWorkpieceStepHandler());
        registry.Add<ISequenceStepHandler>(new CorrectPoseStepHandler());
        registry.Add<ISequenceStepHandler>(new AnalogRangeStepHandler(SequenceStepAction.WaitAnalogRange));
        registry.Add<ISequenceStepHandler>(new AnalogRangeStepHandler(SequenceStepAction.BranchAnalogRange));
    }
}

internal sealed class AcquisitionFactory : IAcquisitionFactory
{
    public IImageSetCompiler ImageSets { get; } = new ImageSetCompiler();

    public IAdvancedCameraRuntime CreateCamera(DeterministicVirtualCamera camera, ICameraPixelReader? pixelReader) =>
        new AdvancedCameraRuntime(camera, pixelReader);

    public IHardwareLineScanRuntime CreateLineScan(Func<SequenceCaptureContext?> projectContext, Func<SimulationSnapshot> snapshot,
        Action<string, string, string, long, TimeSpan> emit, Func<string, string, bool> isSlipping) =>
        new HardwareLineScanRuntime(projectContext, snapshot, emit, isSlipping);

    public bool MatchesProfile(VirtualCameraConfiguration camera) => HardwareLineScanRuntime.MatchesProfile(camera);

    public bool ShouldWait(MachineProjectDocument project, SimulationSnapshot snapshot, string cameraId) =>
        LineScanCaptureWait.ShouldWait(project, snapshot, cameraId);

    public IAcquisitionMotion CreateMotion(IReadOnlyList<ServoAxisComponent> axes, IReadOnlyList<DeterministicVirtualCamera> cameras,
        UnitMaterialFlowRuntime? materialFlow, string? unitId, long tick, TimeSpan time, Action<string, string, string, long, TimeSpan> emit) =>
        new AcquisitionMotion(axes, cameras, materialFlow, unitId, tick, time, emit);

    public int ResolveScanTicks(DeviceDefinition device, double scanLength, IEnumerable<DeviceDefinition> devices, MachineProjectDocument? project,
        TimeSpan fixedStep, out string? scanConveyorId, out string? scanAxisId, out double axisScanSpeed, out bool samplesFixedJigFieldOfView)
    {
        scanAxisId = null;
        axisScanSpeed = 0;
        if (!double.IsFinite(scanLength) || scanLength <= 0 || scanLength > 10000) throw new ArgumentException("스캔 길이는 0 초과 10000 mm 이하의 유한한 값이어야 합니다.");
        ScanConveyorResolution resolution = MachineProjectRuntimeCameraCompiler.Resolve(project, device.Id, devices, out double speed);
        samplesFixedJigFieldOfView = resolution.SamplesFixedJigFieldOfView;
        if (resolution.Problem == ScanConveyorProblem.None && resolution.ScanAxisId is { } axisId)
        {
            // 축 이송 스캔: 스캔 시간은 노출 틱이 아니라 실행기가 축을 움직이는 시간이다. 속도는 카메라 ScanSpeed, 없으면 축 속도(결정 1).
            if (device.Camera?.ScanSpeed is { } axisSpeedOverride) speed = axisSpeedOverride;
            if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentException("Scan speed must be a finite value above 0 mm/s.");
            if (project?.Axes.FirstOrDefault(axis => axis.Id == axisId) is { } scanAxis && speed > scanAxis.MaxVelocity)
                throw new ArgumentException($"{MachineProjectRuntimeCameraCompiler.AxisScanSpeedLimitMarker}: scan speed {speed.ToString(CultureInfo.InvariantCulture)} exceeds axis '{axisId}' maximum {scanAxis.MaxVelocity.ToString(CultureInfo.InvariantCulture)} mm/s.");
            (scanConveyorId, scanAxisId, axisScanSpeed) = (null, axisId, speed);
            return 0;
        }
        if (resolution.Problem != ScanConveyorProblem.None)
        {
            // shortcut: ScanConveyorId "" = 스캔 컨베이어 없음(카메라 계약에 스캔 상태 필드를 두면 바꾼다)
            scanConveyorId = "";
            return 0;
        }
        scanConveyorId = resolution.RunCommandChannelId;
        if (!(HardwareLineScanProfile.IsEnabled(device) && HardwareLineScanProfile.ConveyorId(device) is not null) &&
            device.Camera?.ScanSpeed is { } scanSpeed)
        {
            if (!double.IsFinite(scanSpeed) || scanSpeed <= 0) throw new ArgumentException("Scan speed must be a finite value above 0 mm/s.");
            speed = scanSpeed;
        }
        // shortcut: 스캔 중 프레임이 줄 단위로 쌓이지 않고 스캔 끝에 한 장으로 나온다, 줄 단위 영상이 필요해지면 카메라 계약에 스캔 상태를 더한다.
        return (int)Math.Ceiling(Math.Round(scanLength / speed / fixedStep.TotalSeconds, 9));
    }
}
