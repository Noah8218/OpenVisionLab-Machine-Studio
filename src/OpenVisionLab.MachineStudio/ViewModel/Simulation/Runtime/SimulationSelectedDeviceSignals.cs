namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class SimulationSelectedDeviceSignals
{
    internal static IReadOnlyList<DigitalIoSignalItemViewModel> Read(MainViewModel main)
    {
        var component = main.Layout.SelectedItem?.Component;
        if (component?.BehaviorBindingId is not { } deviceId) return [];

        var device = main.CurrentProject.Devices.FirstOrDefault(candidate => candidate.Id == deviceId);
        if (device is null) return [];

        var primary = IoChannelAddressing.SignalId(component, device);
        return main.DigitalIo.Signals
            .Where(signal => signal.Id == primary || device.ChannelIds.Contains(signal.Id)
                || signal.Id == device.Cylinder?.ExtendCommandChannelId
                || signal.Id == device.Cylinder?.ExtendedSensorChannelId
                || signal.Id == device.Cylinder?.RetractedSensorChannelId)
            .OrderByDescending(signal => signal.Id == primary)
            .Take(6)
            .ToArray();
    }
}
