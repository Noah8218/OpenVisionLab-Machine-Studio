using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Compilation;

internal sealed class MachineLayoutDeviceRuntimeCompiler
{
    private readonly FixedStepDelayConverter _delayConverter;

    internal MachineLayoutDeviceRuntimeCompiler(FixedStepDelayConverter delayConverter)
    {
        ArgumentNullException.ThrowIfNull(delayConverter);
        _delayConverter = delayConverter;
    }

    internal MachineLayoutRuntimeConfiguration? Compile(
        string layoutId,
        string layoutName,
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, VirtualAxisDefinition> axesById,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var transfer = DeviceRuntimes.TransferDevices;
        IReadOnlyList<LoadLockRuntimeConfiguration> loadLocks = transfer?.BuildLoadLocks(
            _delayConverter,
            devices,
            runtimeComponents,
            channelKinds,
            errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.LoadLockConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<WaferHandlerRuntimeConfiguration> waferHandlers = transfer?.BuildWaferHandlers(
            devices,
            runtimeComponents,
            axesById,
            channelKinds,
            errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.WaferHandlerConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<InspectionSortRouterRuntimeConfiguration> inspectionSortRouters =
            DeviceRuntimes.Equipment?.BuildSortRouters(
                devices,
                runtimeComponents,
                channelKinds,
                errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.InspectionSortRouterConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<InspectionHandoffRuntimeConfiguration> inspectionHandoffs =
            DeviceRuntimes.Equipment?.BuildHandoffs(
                devices,
                channelKinds,
                errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.InspectionHandoffConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<OhtHandoffRuntimeConfiguration> ohtHandoffs = transfer?.BuildOhtHandoffs(
            devices,
            runtimeComponents,
            channelKinds,
            errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.OhtHandoffConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<PrealignerRuntimeConfiguration> prealigners = transfer?.BuildPrealigners(
            devices,
            runtimeComponents,
            axesById,
            channelKinds,
            errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.PrealignerConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<IndexTableRuntimeConfiguration> indexTables = DeviceRuntimes.Equipment?.BuildIndexTables(
            devices,
            runtimeComponents,
            channelKinds,
            errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.IndexTableConfigurationInvalid))
        {
            return null;
        }

        IReadOnlyList<RobotRuntimeConfiguration> robots = DeviceRuntimes.Equipment?.BuildRobots(devices, channelKinds, errors) ?? [];
        if (errors.Any(error =>
                error.Code == MachineProjectRuntimeCompilationErrorCode.RobotConfigurationInvalid))
        {
            return null;
        }

        try
        {
            return new MachineLayoutRuntimeConfiguration(
                layoutId,
                layoutName,
                runtimeComponents,
                loadLocks,
                waferHandlers,
                inspectionSortRouters,
                inspectionHandoffs,
                ohtHandoffs,
                prealigners,
                indexTables: indexTables,
                robots: robots);
        }
        catch (ArgumentException exception)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.LayoutRuntimeInvalid,
                layoutId,
                $"Active layout runtime configuration is invalid: {exception.Message}"));
            return null;
        }
    }

    private static MachineProjectRuntimeCompilationError Error(
        MachineProjectRuntimeCompilationErrorCode code,
        string? targetId,
        string message) =>
        new(code, targetId, message);
}
