using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Layout;

using OpenVisionLab.Machine.Simulation.Compilation;

namespace OpenVisionLab.Machine.Modules.Semiconductor.Devices;

/// <summary>
/// 특수 장비 실행 등록: 로드락, 웨이퍼 핸들러, OHT 인계, 프리얼라이너.
/// 종류마다 장치 ID 순으로 만든다. 순서 값은 엔진 내장이던 때(0-d)와 같아서 틱 · 초기화 · 스냅숏 순서가 그대로다.
/// </summary>
internal sealed class SemiconductorDevices : ITransferDeviceFactory
{
    internal const int LoadLockOrder = 10;
    internal const int WaferHandlerOrder = 20;
    internal const int OhtHandoffOrder = 50;
    internal const int PrealignerOrder = 60;

    public IEnumerable<IDeviceRuntime> Create(DeviceRuntimeFactoryContext context)
    {
        var configuration = context.Configuration;
        var signalHub = context.SignalHub;
        return configuration.LoadLocks
            .Select(loadLock => new LoadLockRuntimeState(loadLock, signalHub))
            .OrderBy(loadLock => loadLock.Configuration.Id, StringComparer.Ordinal)
            .Cast<IDeviceRuntime>()
            .Concat(configuration.WaferHandlers
                .Select(handler => new WaferHandlerRuntimeState(handler, signalHub, context.Workpiece(handler.WorkpieceComponentId)))
                .OrderBy(handler => handler.Configuration.Id, StringComparer.Ordinal))
            .Concat(configuration.OhtHandoffs
                .Select(handoff => new OhtHandoffRuntimeState(handoff, signalHub))
                .OrderBy(handoff => handoff.Configuration.Id, StringComparer.Ordinal))
            .Concat(configuration.Prealigners
                .Select(prealigner => new PrealignerRuntimeState(prealigner, signalHub))
                .OrderBy(prealigner => prealigner.Configuration.Id, StringComparer.Ordinal))
            .ToArray();
    }

    public IReadOnlyList<WaferHandlerRuntimeConfiguration> BuildWaferHandlers(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, VirtualAxisDefinition> axesById,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors) =>
        new MachineLayoutWaferHandlerRuntimeCompiler().Compile(devices, runtimeComponents, axesById, channelKinds, errors);

    public IReadOnlyList<LoadLockRuntimeConfiguration> BuildLoadLocks(
        FixedStepDelayConverter delayConverter,
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var componentsById = runtimeComponents.ToDictionary(
            component => component.Id,
            StringComparer.Ordinal);
        var loadLocks = new List<LoadLockRuntimeConfiguration>();

        foreach (DeviceDefinition device in devices
                     .Where(device => device.Kind == DeviceKind.LoadLock)
                     .OrderBy(device => device.Id, StringComparer.Ordinal))
        {
            LoadLockDefinition? definition = device.LoadLock;
            string targetId = string.IsNullOrWhiteSpace(device.Id) ? "devices.loadLock" : device.Id;
            if (definition is null)
            {
                AddLoadLockError(errors, targetId, "Load-lock settings are required.");
                continue;
            }

            if (!IsCylinder(definition.OuterDoorComponentId, componentsById)
                || !IsCylinder(definition.InnerDoorComponentId, componentsById)
                || string.Equals(
                    definition.OuterDoorComponentId,
                    definition.InnerDoorComponentId,
                    StringComparison.Ordinal))
            {
                AddLoadLockError(
                    errors,
                    targetId,
                    "Load-lock outer and inner door ids must identify two distinct pneumatic cylinders in the active layout.");
                continue;
            }

            if (channelKinds is null
                || !HasChannelKind(
                    definition.EvacuateCommandChannelId,
                    ChannelKind.DigitalOutput,
                    channelKinds)
                || !HasChannelKind(
                    definition.VentCommandChannelId,
                    ChannelKind.DigitalOutput,
                    channelKinds)
                || !HasChannelKind(
                    definition.VacuumReadySensorChannelId,
                    ChannelKind.DigitalInput,
                    channelKinds)
                || !HasChannelKind(
                    definition.AtmosphereReadySensorChannelId,
                    ChannelKind.DigitalInput,
                    channelKinds))
            {
                AddLoadLockError(
                    errors,
                    targetId,
                    "Load-lock evacuate/vent channels must be DigitalOutput and vacuum/atmosphere feedback channels must be DigitalInput.");
                continue;
            }

            bool pumpDownValid = delayConverter.TryConvertDelayToTicks(
                definition.PumpDownDurationMilliseconds,
                allowZero: false,
                out int pumpDownDurationTicks);
            bool ventValid = delayConverter.TryConvertDelayToTicks(
                definition.VentDurationMilliseconds,
                allowZero: false,
                out int ventDurationTicks);
            if (!pumpDownValid || !ventValid)
            {
                AddLoadLockError(
                    errors,
                    targetId,
                    $"Load-lock pump-down and vent durations must be positive exact multiples of {delayConverter.FixedStep.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture)} ms.");
                continue;
            }

            try
            {
                loadLocks.Add(new LoadLockRuntimeConfiguration(
                    device.Id,
                    device.Name,
                    definition.OuterDoorComponentId,
                    definition.InnerDoorComponentId,
                    definition.EvacuateCommandChannelId,
                    definition.VentCommandChannelId,
                    definition.VacuumReadySensorChannelId,
                    definition.AtmosphereReadySensorChannelId,
                    pumpDownDurationTicks,
                    ventDurationTicks));
            }
            catch (ArgumentException exception)
            {
                AddLoadLockError(errors, targetId, exception.Message);
            }
        }

        return loadLocks;
    }

    private static bool IsCylinder(
        string componentId,
        IReadOnlyDictionary<string, LayoutComponentRuntimeConfiguration> componentsById) =>
        !string.IsNullOrWhiteSpace(componentId)
        && componentsById.TryGetValue(componentId, out var component)
        && component is PneumaticCylinderRuntimeConfiguration;

    public IReadOnlyList<PrealignerRuntimeConfiguration> BuildPrealigners(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, VirtualAxisDefinition> axesById,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var componentsById = runtimeComponents.ToDictionary(component => component.Id, StringComparer.Ordinal);
        var prealigners = new List<PrealignerRuntimeConfiguration>();

        foreach (DeviceDefinition device in devices
                     .Where(device => device.Kind == DeviceKind.Prealigner)
                     .OrderBy(device => device.Id, StringComparer.Ordinal))
        {
            string targetId = string.IsNullOrWhiteSpace(device.Id) ? "devices.prealigner" : device.Id;
            PrealignerDefinition? definition = device.Prealigner;
            if (definition is null)
            {
                AddPrealignerError(errors, targetId, "Pre-aligner settings are required.");
                continue;
            }

            if (!componentsById.TryGetValue(definition.RotaryStageComponentId, out var stageComponent)
                || stageComponent is not RotaryStageRuntimeConfiguration rotaryStage
                || !axesById.TryGetValue(rotaryStage.AxisId, out VirtualAxisDefinition? rotaryAxis)
                || rotaryAxis.Kind != AxisKind.Rotary)
            {
                AddPrealignerError(errors, targetId, "Pre-aligner stage must identify an active rotary stage bound to a Rotary axis.");
                continue;
            }

            if (!componentsById.TryGetValue(definition.ClampCylinderComponentId, out var clamp)
                || clamp is not PneumaticCylinderRuntimeConfiguration)
            {
                AddPrealignerError(errors, targetId, "Pre-aligner clamp must identify an active pneumatic cylinder.");
                continue;
            }

            if (!double.IsFinite(definition.AlignmentTargetDegrees)
                || definition.AlignmentTargetDegrees < rotaryAxis.SoftLimitMin
                || definition.AlignmentTargetDegrees > rotaryAxis.SoftLimitMax
                || !double.IsFinite(definition.AlignmentToleranceDegrees)
                || definition.AlignmentToleranceDegrees <= 0)
            {
                AddPrealignerError(errors, targetId, "Pre-aligner target must be finite and within rotary-axis limits, with a positive finite tolerance.");
                continue;
            }

            string[] inputIds =
            {
                definition.WaferPresentSensorChannelId,
                definition.AlignmentReadyFeedbackChannelId,
                definition.AlignmentCompleteFeedbackChannelId
            };
            if (channelKinds is null
                || inputIds.Any(channelId => !HasChannelKind(channelId, ChannelKind.DigitalInput, channelKinds))
                || !HasChannelKind(definition.AlignmentAcceptedCommandChannelId, ChannelKind.DigitalOutput, channelKinds)
                || inputIds.Append(definition.AlignmentAcceptedCommandChannelId).Distinct(StringComparer.Ordinal).Count() != 4)
            {
                AddPrealignerError(errors, targetId, "Pre-aligner requires three distinct DigitalInput channels and one distinct DigitalOutput accept command.");
                continue;
            }

            try
            {
                prealigners.Add(new PrealignerRuntimeConfiguration(
                    device.Id,
                    device.Name,
                    rotaryStage.Id,
                    rotaryStage.AxisId,
                    definition.ClampCylinderComponentId,
                    definition.WaferPresentSensorChannelId,
                    definition.AlignmentAcceptedCommandChannelId,
                    definition.AlignmentReadyFeedbackChannelId,
                    definition.AlignmentCompleteFeedbackChannelId,
                    definition.AlignmentTargetDegrees,
                    definition.AlignmentToleranceDegrees));
            }
            catch (ArgumentException exception)
            {
                AddPrealignerError(errors, targetId, exception.Message);
            }
        }

        return prealigners;
    }

    private static void AddPrealignerError(
        ICollection<MachineProjectRuntimeCompilationError> errors,
        string targetId,
        string message) =>
        errors.Add(Error(
            MachineProjectRuntimeCompilationErrorCode.PrealignerConfigurationInvalid,
            targetId,
            message));

    public IReadOnlyList<OhtHandoffRuntimeConfiguration> BuildOhtHandoffs(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var conveyorsById = runtimeComponents
            .OfType<ConveyorRuntimeConfiguration>()
            .ToDictionary(conveyor => conveyor.Id, StringComparer.Ordinal);
        var handoffs = new List<OhtHandoffRuntimeConfiguration>();

        foreach (DeviceDefinition device in devices
                     .Where(device => device.Kind == DeviceKind.Oht)
                     .OrderBy(device => device.Id, StringComparer.Ordinal))
        {
            string targetId = string.IsNullOrWhiteSpace(device.Id) ? "devices.ohtHandoff" : device.Id;
            OhtHandoffDefinition? definition = device.OhtHandoff;
            if (definition is null)
            {
                AddOhtHandoffError(errors, targetId, "OHT handoff settings are required.");
                continue;
            }

            if (!conveyorsById.TryGetValue(definition.TransportConveyorComponentId, out var conveyor))
            {
                AddOhtHandoffError(errors, targetId, "OHT handoff transport must identify a conveyor in the active layout.");
                continue;
            }

            string[] inputIds =
            {
                definition.RouteAvailableSensorChannelId,
                definition.VehicleDockedSensorChannelId,
                definition.LoadPortReadySensorChannelId,
                definition.CarrierReceivedSensorChannelId,
                definition.HandoffReadyFeedbackChannelId,
                definition.CarrierTransferredFeedbackChannelId
            };
            if (channelKinds is null
                || inputIds.Any(channelId => !HasChannelKind(channelId, ChannelKind.DigitalInput, channelKinds))
                || inputIds.Distinct(StringComparer.Ordinal).Count() != inputIds.Length)
            {
                AddOhtHandoffError(errors, targetId, "OHT handoff conditions and feedback must be six distinct DigitalInput channels.");
                continue;
            }

            try
            {
                handoffs.Add(new OhtHandoffRuntimeConfiguration(
                    device.Id,
                    device.Name,
                    conveyor.Id,
                    conveyor.RunCommandChannelId,
                    conveyor.ReverseCommandChannelId,
                    definition.RouteAvailableSensorChannelId,
                    definition.VehicleDockedSensorChannelId,
                    definition.LoadPortReadySensorChannelId,
                    definition.CarrierReceivedSensorChannelId,
                    definition.HandoffReadyFeedbackChannelId,
                    definition.CarrierTransferredFeedbackChannelId));
            }
            catch (ArgumentException exception)
            {
                AddOhtHandoffError(errors, targetId, exception.Message);
            }
        }

        return handoffs;
    }

    private static void AddOhtHandoffError(
        ICollection<MachineProjectRuntimeCompilationError> errors,
        string targetId,
        string message) =>
        errors.Add(Error(
            MachineProjectRuntimeCompilationErrorCode.OhtHandoffConfigurationInvalid,
            targetId,
            message));

    private static bool HasChannelKind(
        string channelId,
        ChannelKind expectedKind,
        IReadOnlyDictionary<string, ChannelKind> channelKinds) =>
        !string.IsNullOrWhiteSpace(channelId)
        && channelKinds.TryGetValue(channelId, out ChannelKind kind)
        && kind == expectedKind;

    private static void AddLoadLockError(
        ICollection<MachineProjectRuntimeCompilationError> errors,
        string targetId,
        string message) =>
        errors.Add(Error(
            MachineProjectRuntimeCompilationErrorCode.LoadLockConfigurationInvalid,
            targetId,
            message));



    private static MachineProjectRuntimeCompilationError Error(
        MachineProjectRuntimeCompilationErrorCode code,
        string? targetId,
        string message) =>
        new(code, targetId, message);
}
