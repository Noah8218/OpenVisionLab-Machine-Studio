using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class CylinderStopPresentation
{
    internal static bool IsCylinderWait(MachineProjectDocument? project, string? sequenceId, string? stepId)
    {
        if (project is null || string.IsNullOrWhiteSpace(sequenceId) || string.IsNullOrWhiteSpace(stepId))
            return false;
        var step = project.Sequences.FirstOrDefault(sequence => sequence.Id == sequenceId)?.Steps
            .FirstOrDefault(step => step.Id == stepId);
        return step is { Action: SequenceStepAction.WaitSignal, TargetId: { Length: > 0 } channelId }
            && project.Channels.Any(channel => channel.Id == channelId && channel.Kind == ChannelKind.DigitalInput)
            && project.Devices.Count(device => device.Cylinder is { } cylinder
                && (cylinder.ExtendedSensorChannelId == channelId || cylinder.RetractedSensorChannelId == channelId)) == 1;
    }

    internal static string Describe(RunCylinderStopRecord? stop, MachineProjectDocument? project)
    {
        if (stop is null) return T("Unobserved");
        var step = ScreenNames.Step(project, stop.SequenceId, stop.StepId);
        var device = ScreenNames.TryTarget(project, stop.CylinderId) ?? T("UnknownDevice");
        return Format("Location", step, device, stop.SimulationSeconds)
            + "\n" + T("AtStop") + " · " + DescribeSignals(stop.AtStop)
            + "\n" + (stop.AfterReset is { } reset
                ? T(reset.IsRetracted ? "Recovered" : "RecoveryUnconfirmed") + " · " + DescribeSignals(reset)
                : T(stop.AtStop.IsRetracted ? "ResetNotNeeded" : "ResetNeeded"));
    }

    private static string DescribeSignals(CylinderStopSignals signals) =>
        Format("Signals", State(signals.ExtendOutput), State(signals.ExtendedInput), State(signals.RetractedInput));

    private static string State(bool value) => OpenVisionLanguageService.T(value ? "Shell.SignalOn" : "Shell.SignalOff");
    private static string T(string key) => OpenVisionLanguageService.T($"Alarm.CylinderStop.{key}");
    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
