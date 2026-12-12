using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Compilation;

namespace OpenVisionLab.Machine.Simulation.Layout;

internal sealed record PressureReadiness(
    string DeviceId, string InputChannelId, string ReadyChannelId, double MinimumBar, double MaximumBar, double ThresholdBar)
{
    internal void Publish(DeterministicSignalHub hub)
    {
        var read = hub.ReadAnalogSignal(InputChannelId);
        var ready = read is { IsAccepted: true, Value: double bar }
            && double.IsFinite(bar) && bar >= MinimumBar && bar <= MaximumBar && bar >= ThresholdBar;
        var write = hub.SetDigitalInput(ReadyChannelId, ready, SignalWriteOwner.SimulationComponent);
        if (!write.IsAccepted)
            throw new InvalidOperationException($"Pressure readiness '{DeviceId}' cannot write '{ReadyChannelId}': {write.ErrorCode}.");
    }

    internal static IReadOnlyList<PressureReadiness> Compile(MachineProjectDocument project, MachineLayoutDefinition layout,
        IReadOnlyDictionary<string, ChannelKind>? kinds, ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var result = new List<PressureReadiness>();
        foreach (var device in project.Devices)
        {
            if (!device.Properties.Keys.Any(key => key is "pressure.input" or "pressure.ready" or
                    "pressure.minBar" or "pressure.maxBar" or "pressure.thresholdBar")) continue;

            var input = device.Properties.GetValueOrDefault("pressure.input");
            var ready = device.Properties.GetValueOrDefault("pressure.ready");
            bool TryBar(string key, out double bar) =>
                double.TryParse(device.Properties.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out bar)
                && double.IsFinite(bar);

            if (device.Kind != DeviceKind.IoBlock
                || !layout.Components.Any(part => part.Kind == LayoutComponentKind.DigitalIo && part.BehaviorBindingId == device.Id)
                || input is null || ready is null || kinds is null
                || !kinds.TryGetValue(input, out var inputKind) || inputKind != ChannelKind.AnalogInput
                || !kinds.TryGetValue(ready, out var readyKind) || readyKind != ChannelKind.DigitalInput
                || !device.ChannelIds.Contains(input, StringComparer.Ordinal) || !device.ChannelIds.Contains(ready, StringComparer.Ordinal)
                || project.Devices.Any(peer => peer.Id != device.Id &&
                    (peer.ChannelIds.Contains(input, StringComparer.Ordinal) || peer.ChannelIds.Contains(ready, StringComparer.Ordinal)
                        || OwnsDigitalFeedback(peer, ready)))
                || project.Axes.Any(axis => axis.DriveSignals is { } drive &&
                    (drive.InPositionChannelId == ready || drive.AlarmChannelId == ready || drive.HomedChannelId == ready))
                || !TryBar("pressure.minBar", out double min) || !TryBar("pressure.maxBar", out double max)
                || !TryBar("pressure.thresholdBar", out double threshold) || min < 0 || min >= max || threshold < min || threshold > max)
            {
                errors.Add(new MachineProjectRuntimeCompilationError(MachineProjectRuntimeCompilationErrorCode.LayoutRuntimeInvalid,
                    device.Id, $"Pressure readiness '{device.Id}' requires an active I/O block, unique analog input '{input}', " +
                    $"unique derived digital input '{ready}', and valid pressure.minBar/maxBar/thresholdBar."));
                continue;
            }
            result.Add(new PressureReadiness(device.Id, input, ready, min, max, threshold));
        }

        return result;
    }

    private static bool OwnsDigitalFeedback(DeviceDefinition device, string channel) =>
        device.Sensor?.OutputChannelId == channel
        || device.Cylinder?.ExtendedSensorChannelId == channel || device.Cylinder?.RetractedSensorChannelId == channel
        || device.LoadLock?.VacuumReadySensorChannelId == channel || device.LoadLock?.AtmosphereReadySensorChannelId == channel
        || device.WaferHandler?.HoldingFeedbackChannelId == channel || device.WaferHandler?.PlacedFeedbackChannelId == channel
        || device.InspectionSortRouter?.PassRoutedFeedbackChannelId == channel || device.InspectionSortRouter?.NgRoutedFeedbackChannelId == channel
        || device.InspectionHandoff?.InspectionReadyFeedbackChannelId == channel || device.InspectionHandoff?.InspectionCompleteFeedbackChannelId == channel
        || device.OhtHandoff?.HandoffReadyFeedbackChannelId == channel || device.OhtHandoff?.CarrierTransferredFeedbackChannelId == channel
        || device.Prealigner?.AlignmentReadyFeedbackChannelId == channel || device.Prealigner?.AlignmentCompleteFeedbackChannelId == channel
        || device.IndexTable?.InPositionChannelId == channel || device.IndexTable?.HomeChannelId == channel
        || device.Robot?.InPositionChannelId == channel || device.Robot?.GrippedChannelId == channel;
}

