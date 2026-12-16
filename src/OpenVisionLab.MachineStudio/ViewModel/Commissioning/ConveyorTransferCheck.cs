using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class ConveyorTransferCheck(Action<string, bool> show, Action<string> notify)
{
    private CancellationTokenSource? _pending;

    internal void Cancel() => _pending?.Cancel();

    internal async Task RunAsync(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition selected,
        Func<bool> isCurrent)
    {
        if (_pending is not null || !isCurrent()) return;
        if (LayoutSelectionEditingWorkflow.FindTransferPair(project, layout, selected) is not { } pair)
        {
            show(OpenVisionLanguageService.T("Layout.Transfer.Align"), false);
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _pending = cancellation;
        try
        {
            var json = new ProjectDocumentStore().Serialize(project);
            string unit = pair.Source.UnitId!, source = pair.Source.Id, destination = pair.Destination.Id;
            notify(OpenVisionLanguageService.T("Layout.Transfer.Running"));
            ConveyorTransferResult result;
            try
            {
                result = await Task.Run(() => ConveyorTransferTrial.RunAsync(json, unit, source, destination, cancellation.Token));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                result = new(ConveyorTransferOutcome.Limit);
            }
            if (!isCurrent()) return;
            string route = $"{pair.Source.Name} → {pair.Destination.Name}";
            show(Describe(route, result), result.Outcome == ConveyorTransferOutcome.Transferred);
        }
        finally
        {
            _pending = null;
        }
    }

    private static string Describe(string route, ConveyorTransferResult result)
    {
        string details = result.Outcome switch
        {
            ConveyorTransferOutcome.Transferred => OpenVisionLanguageService.T("Layout.Transfer.SameProduct"),
            ConveyorTransferOutcome.NoFeed => OpenVisionLanguageService.T("Layout.Transfer.NoFeed"),
            ConveyorTransferOutcome.Ejected => OpenVisionLanguageService.T("Layout.Transfer.Ejected"),
            ConveyorTransferOutcome.SensorWait => string.Format(OpenVisionLanguageService.T("Layout.Transfer.Sensor"), result.SensorName),
            ConveyorTransferOutcome.Limit => OpenVisionLanguageService.T("Layout.Transfer.Limit"),
            ConveyorTransferOutcome.External => OpenVisionLanguageService.T("Layout.Transfer.External"),
            ConveyorTransferOutcome.Invalid => OpenVisionLanguageService.T("Layout.Transfer.Invalid"),
            _ => OpenVisionLanguageService.T("Layout.Transfer.Sequence")
        };
        if (result.Source is { } from && result.Destination is { } to)
            route += "\n\n" + Reading("Layout.Transfer.Source", from) + "\n" + Reading("Layout.Transfer.Destination", to);
        return route + "\n\n" + details;
    }

    private static string Reading(string key, BeltReading belt)
    {
        string direction = OpenVisionLanguageService.T(belt.LastDrive switch
        {
            ConveyorDirection.Forward => "Layout.Transfer.Forward",
            ConveyorDirection.Reverse => "Layout.Transfer.Reverse",
            _ => "Layout.Transfer.Off"
        });
        string seen = belt.ProductSeen is { } time
            ? string.Format(OpenVisionLanguageService.T("Layout.Transfer.Seen"), time.TotalSeconds)
            : OpenVisionLanguageService.T("Layout.Transfer.NotSeen");
        return string.Format(OpenVisionLanguageService.T(key), belt.Speed, direction, seen);
    }
}
