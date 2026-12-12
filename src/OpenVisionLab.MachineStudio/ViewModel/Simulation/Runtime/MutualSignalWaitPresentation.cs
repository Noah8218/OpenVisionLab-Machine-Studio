using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SignalWaitStepLink(string ProjectId, long Generation, string SequenceId, string StepId);

public sealed record SignalWaitPath(string Text, string SignalId, SignalWaitStepLink Wait, SignalWaitStepLink Writer,
    SignalWaitStepLink? Timeout);

public sealed record MutualSignalWaitPresentation(string Title, SignalWaitPath First, SignalWaitPath Second)
{
    internal static IReadOnlyList<MutualSignalWaitPresentation> Create(MachineProjectDocument? project, SimulationSnapshot? snapshot)
    {
        if (project is null || snapshot?.ProjectId != project.Id || snapshot.MutualSignalWaits.Count == 0) return [];
        return snapshot.MutualSignalWaits.Select(pair => new MutualSignalWaitPresentation(
            TitleText(pair.First.TimeoutStepId, pair.Second.TimeoutStepId, pair.First.TimeRemaining is not null || pair.Second.TimeRemaining is not null),
            Path(project, snapshot, pair.First, pair.Second.UnitId), Path(project, snapshot, pair.Second, pair.First.UnitId))).ToArray();
    }

    private static SignalWaitPath Path(MachineProjectDocument project, SimulationSnapshot snapshot, SignalWaitDependency edge, string writerUnit)
    {
        SignalWaitStepLink Link(string sequence, string step) => new(project.Id, snapshot.RuntimeGeneration, sequence, step);
        return new(PathText(project, edge.UnitId, edge.SequenceId, edge.WaitStepId, edge.SignalId, edge.Observed, edge.Expected,
            writerUnit, edge.WriterSequenceId, edge.WriterStepId), edge.SignalId,
            Link(edge.SequenceId, edge.WaitStepId), Link(edge.WriterSequenceId, edge.WriterStepId),
            edge.TimeoutStepId is { } timeout ? Link(edge.SequenceId, timeout) : null);
    }

    internal static string TitleText(string? firstTimeout, string? secondTimeout, bool timed) =>
        T(firstTimeout is not null || secondTimeout is not null ? "SignalWait.TimeoutRoute" : timed ? "SignalWait.Limited" : "SignalWait.Mutual");

    internal static string PathText(MachineProjectDocument? project, string waitingUnit, string sequenceId, string stepId,
        string signalId, bool observed, bool expected, string writerUnit, string writerSequence, string writerStep)
    {
        var units = project?.Stations.SelectMany(station => station.Units).ToList() ?? [];
        string UnitName(string id)
        {
            int index = units.FindIndex(unit => unit.Id == id);
            return index >= 0 ? ScreenNames.UnitLabel(units[index], index) : T("ScreenName.UnknownSequence");
        }
        return string.Format(CultureInfo.CurrentCulture, T("SignalWait.Path"), UnitName(waitingUnit),
            ScreenNames.Step(project, sequenceId, stepId), SignalName(project, signalId),
            T(observed ? "Shell.SignalOn" : "Shell.SignalOff"), T(expected ? "Shell.SignalOn" : "Shell.SignalOff"),
            UnitName(writerUnit), ScreenNames.Step(project, writerSequence, writerStep));
    }

    internal static string SignalName(MachineProjectDocument? project, string signalId) =>
        project is not null && ScreenNames.ChannelName(project, signalId) is { Length: > 0 } name ? name : T("RunHistory.Missing");

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
