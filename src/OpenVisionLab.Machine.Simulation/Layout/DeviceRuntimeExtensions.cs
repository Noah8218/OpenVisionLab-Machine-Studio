using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>장비 배치 틱 안에서 장치 실행 객체가 불리는 시점.</summary>
public enum DeviceTickPhase
{
    /// <summary>실린더 진행 전.</summary>
    BeforeCylinders,
    /// <summary>실린더 진행 뒤, 컨베이어·제품 진행 전.</summary>
    AfterCylinders,
    /// <summary>센서·압력 준비 신호 갱신 뒤.</summary>
    AfterSensors,
}

/// <summary>
/// 장비 배치에 놓인 장치 하나의 실행 상태. 장비 배치는 같은 시점의 장치를 <see cref="Order"/> 오름차순,
/// 같은 순서 값이면 공장이 만든 순서로 부른다. 초기화도 같은 순서로 부른다.
/// 0-d 이전 장비 배치가 직접 부르던 순서를 순서 값으로 옮겼으므로 값을 바꾸면 실행 결과가 달라진다.
/// </summary>
public interface IDeviceRuntime
{
    DeviceTickPhase Phase { get; }
    int Order { get; }
    void Tick(IDeviceTickContext context);
    void Reset();
}

/// <summary>장치 틱에 넘기는 읽기 전용 상태. 이번 틱의 축·카메라 스냅숏과 실린더 상태를 읽는다.</summary>
public interface IDeviceTickContext
{
    IReadOnlyDictionary<string, AxisSnapshot> Axes { get; }
    IReadOnlyDictionary<string, VirtualCameraSnapshot> Cameras { get; }
    PneumaticCylinderState CylinderState(string componentId);
    /// <summary>실린더의 전진 명령 출력이 켜져 있는지. 명령 채널을 읽지 못하면 예외를 낸다.</summary>
    bool CylinderExtendRequested(string componentId);
}

/// <summary>장비 배치 설정으로 장치 실행 객체를 만드는 공장. 모듈이 자기 장치 종류의 공장을 등록한다.</summary>
public interface IDeviceRuntimeFactory
{
    IEnumerable<IDeviceRuntime> Create(DeviceRuntimeFactoryContext context);
}

public sealed class DeviceRuntimeFactoryContext
{
    private readonly Func<string, object> _component;

    internal DeviceRuntimeFactoryContext(MachineLayoutRuntimeConfiguration configuration, DeterministicSignalHub signalHub,
        Func<string, object> component)
    {
        Configuration = configuration;
        SignalHub = signalHub;
        _component = component;
    }

    public MachineLayoutRuntimeConfiguration Configuration { get; }
    public DeterministicSignalHub SignalHub { get; }

    /// <summary>배치 부품의 실행 상태. 엔진 안에서만 쓴다(형식이 internal).</summary>
    internal object Component(string componentId) => _component(componentId);

    /// <summary>제품 부품의 인계 상태. 웨이퍼 핸들러처럼 제품 소유를 넘기는 장치가 쓴다.</summary>
    public IWorkpieceTransfer Workpiece(string componentId) => (IWorkpieceTransfer)_component(componentId);
}

/// <summary>모듈이 등록한 장치 실행 공장. 장비 배치는 내장 공장 다음에 이 목록을 부른다.</summary>
public static class DeviceRuntimes
{
    private static IDeviceRuntimeFactory[] _factories = [];

    public static void Use(IEnumerable<IDeviceRuntimeFactory> factories) =>
        _factories = factories?.ToArray() ?? throw new ArgumentNullException(nameof(factories));

    public static bool HasEquipment => Equipment is not null;

    public static string? AddPickPlaceParts(MachineProjectDocument project, string unitId, bool cameraAtPickPoint) =>
        Equipment is { } factory ? factory.AddPickPlaceParts(project, unitId, cameraAtPickPoint) : "EquipmentUnavailable";

    public static bool RequiresTransferModule(MachineProjectDocument project) =>
        TransferDevices is null && project.Devices.Any(device =>
            device.Kind is DeviceKind.LoadLock or DeviceKind.Handler or DeviceKind.Oht or DeviceKind.Prealigner);

    public static bool RequiresTransferModule(SimulationRuntimeConfiguration configuration) =>
        configuration.RequiresTransferModule || configuration.Layout is { } layout && RequiresTransferModule(layout);

    internal static bool RequiresTransferModule(MachineLayoutRuntimeConfiguration layout) =>
        TransferDevices is null && (layout.LoadLocks.Count > 0 || layout.WaferHandlers.Count > 0
            || layout.OhtHandoffs.Count > 0 || layout.Prealigners.Count > 0);

    internal static IReadOnlyList<IDeviceRuntimeFactory> Factories => _factories;
    internal static IEquipmentRuntimeFactory? Equipment => _factories.OfType<IEquipmentRuntimeFactory>().SingleOrDefault();
    internal static ITransferDeviceFactory? TransferDevices => _factories.OfType<ITransferDeviceFactory>().SingleOrDefault();

    /// <summary>신호가 없거나 종류가 다르면 엔진 배치 검사와 같은 형식의 ArgumentException.</summary>
    internal static void RequireSignal(DeterministicSignalHub signalHub, string channelId, ChannelKind expectedKind, string message)
    {
        SignalReadResult read = signalHub.ReadDigitalSignal(channelId);
        if (!read.IsAccepted || read.Kind != expectedKind)
            throw new ArgumentException(message, "_signalHub");
    }
}

/// <summary>장치가 자기 신호 연결을 확인한다. 장비 배치는 센서 · 실린더 · 컨베이어를 확인한 뒤 장치 순서대로 부른다. 잘못된 연결은 ArgumentException.</summary>
public interface IDeviceSignalCheck
{
    void ValidateSignals(DeterministicSignalHub signalHub);
}

/// <summary>실린더 전진 명령을 장치가 대신 정한다(예: 로드락 문). 등록된 실린더만 묻는다.</summary>
public interface ICylinderGate
{
    IEnumerable<string> GatedCylinderIds { get; }
    bool AllowExtension(string cylinderId);
}

/// <summary>컨베이어 구동을 장치가 막는다(예: OHT 인계). 막는 동안 정방향만 허용 여부를 따르고 역방향은 쓰지 않는다.</summary>
public interface IConveyorGate
{
    string ConveyorComponentId { get; }
    bool AllowForwardMotion { get; }
}

/// <summary>장치 스냅숏을 장비 배치 스냅숏에 싣는다. 스냅숏 형식은 엔진의 공개 형식이다.</summary>
public interface IDeviceSnapshotSource<out TSnapshot>
{
    TSnapshot CaptureSnapshot();
}

/// <summary>제품 부품의 인계 상태(웨이퍼 핸들러가 쓴다).</summary>
public interface IWorkpieceTransfer
{
    bool IsPresent { get; }
    WaferHandlerOwnershipState? TransferOwnershipState { get; }
    void AttachTransferOwner(string ownerId);
    void ApplyTransferTransition(WaferHandlerOwnershipState ownershipState);
}
