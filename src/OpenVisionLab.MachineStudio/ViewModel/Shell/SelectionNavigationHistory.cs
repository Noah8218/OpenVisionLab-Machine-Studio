using System.ComponentModel;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class SelectionNavigationHistory : IDisposable
{
    private const int Capacity = 80;

    private sealed record Selection(int Workspace, int Execution, string? Station, string? Unit,
        string? Sequence, string? Step, string? Device, string? Group, string? Camera);

    private sealed record Entry(Selection Selection, string[] Devices, int ProcessView, int InspectionTab,
        int LeftTab, bool LeftOpen, bool InspectorOpen, bool FaultMode, string? Run, string? Comparison);

    private readonly MainViewModel _main;
    private readonly Dispatcher _dispatcher;
    private readonly INotifyPropertyChanged[] _sources;
    private readonly List<Entry> _entries = [];
    private DispatcherOperation? _pending;
    private MachineProjectDocument? _document;
    private int _index = -1;
    private bool _restoring;

    public SelectionNavigationHistory(MainViewModel main, Dispatcher dispatcher)
    {
        _main = main;
        _dispatcher = dispatcher;
        _sources = [main, main.Navigation, main.Layout, main.SequenceEditor, main.Camera, main.RunHistory];
        foreach (var source in _sources) source.PropertyChanged += OnSelectionChanged;
        RecordCurrent();
    }

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_restoring || _pending is not null) return;
        if (e.PropertyName is not (nameof(MainViewModel.CurrentProject) or nameof(MainViewModel.IsStartupChoiceVisible)
            or nameof(_main.Navigation.SelectedWorkspaceIndex) or nameof(_main.Navigation.SelectedExecutionTabIndex)
            or nameof(_main.Navigation.SelectedInspectionSettingsTabIndex) or nameof(_main.Navigation.SelectedLeftToolTabIndex)
            or nameof(_main.Navigation.IsLeftPanelOpen) or nameof(_main.Navigation.IsInspectorOpen) or nameof(_main.Navigation.IsExperimentFaultConditionMode)
            or nameof(_main.Layout.SelectedItem) or nameof(_main.Layout.SelectionCount) or nameof(_main.Layout.ActiveLayoutGroupId)
            or nameof(_main.Layout.ActiveUnitId) or nameof(_main.Layout.ActiveStationId)
            or nameof(_main.SequenceEditor.SelectedSequence) or nameof(_main.SequenceEditor.SelectedStep) or nameof(_main.SequenceEditor.ProcessViewIndex)
            or nameof(_main.Camera.SelectedCameraId) or nameof(_main.RunHistory.Selected) or nameof(_main.RunHistory.ComparedRun))) return;

        _pending = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = null;
            RecordCurrent();
        });
    }

    internal void RecordCurrent()
    {
        if (_restoring) return;
        var document = _main.IsStartupChoiceVisible ? null : _main.CurrentProject;
        if (!ReferenceEquals(document, _document))
        {
            _document = document;
            _entries.Clear();
            _index = -1;
        }
        if (document is null) return;

        var entry = Capture();
        if (_index >= 0 && _entries[_index].Selection == entry.Selection)
        {
            _entries[_index] = entry;
            return;
        }
        _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _entries.Add(entry);
        if (_entries.Count > Capacity) _entries.RemoveAt(0);
        _index = _entries.Count - 1;
    }

    internal bool TryNavigate(int direction)
    {
        if (direction is not (-1 or 1) || _restoring) return false;
        if (_main.IsSelectionHistoryBlocked)
        {
            _main.ShowToast(OpenVisionLanguageService.T("SelectionHistory.Busy"));
            return false;
        }
        RecordCurrent();
        int next = _index + direction;
        while (next >= 0 && next < _entries.Count && (!IsValid(_entries[next]) || _entries[next].Selection == _entries[_index].Selection))
            next += direction;
        if (next < 0 || next >= _entries.Count)
        {
            _main.ShowToast(OpenVisionLanguageService.T("SelectionHistory.Empty"));
            return false;
        }

        var target = _entries[next];
        _restoring = true;
        try
        {
            if (!_main.TryResolveSelectionHistoryTransition() || !ReferenceEquals(_document, _main.CurrentProject) || !IsValid(target)) return false;
            if (!Restore(target)) return false;
            _index = next;
        }
        finally { _restoring = false; }
        _main.ShowToast(OpenVisionLanguageService.T(direction < 0 ? "SelectionHistory.Back" : "SelectionHistory.Forward"));
        return true;
    }

    private Entry Capture()
    {
        var nav = _main.Navigation;
        var layout = _main.Layout;
        var editor = _main.SequenceEditor;
        bool hasStepContext = nav.IsSequenceWorkspace || nav.IsInspectionWorkspace && nav.SelectedInspectionSettingsTabIndex == 4;
        return new Entry(new Selection(nav.SelectedWorkspaceIndex, nav.IsSimulationWorkspace ? nav.SelectedExecutionTabIndex : 0,
            layout.ActiveStationId, layout.ActiveUnitId, hasStepContext ? editor.SelectedSequence?.Id : null,
            hasStepContext ? editor.SelectedStep?.Id : null, nav.IsEquipmentWorkspace ? layout.SelectedItem?.Id : null,
            nav.IsEquipmentWorkspace ? layout.ActiveLayoutGroupId : null, nav.IsInspectionWorkspace ? _main.Camera.SelectedCameraId : null),
            nav.IsEquipmentWorkspace ? layout.SelectedItems.Select(item => item.Id).ToArray() : [], editor.ProcessViewIndex,
            nav.SelectedInspectionSettingsTabIndex, nav.SelectedLeftToolTabIndex, nav.IsLeftPanelOpen, nav.IsInspectorOpen,
            nav.IsExperimentFaultConditionMode, nav.IsResultsWorkspace ? _main.RunHistory.Selected?.Record.Id : null,
            nav.IsResultsWorkspace ? _main.RunHistory.ComparedRun?.Record.Id : null);
    }

    private bool IsValid(Entry entry)
    {
        var current = entry.Selection;
        var layout = _main.Layout;
        var project = _main.CurrentProject;
        return (current.Station is null || project.Stations.Any(item => item.Id == current.Station))
            && (current.Unit is null || _main.ProjectUnits.Any(item => item.Id == current.Unit))
            && (current.Sequence is null || project.Sequences.Any(item => item.Id == current.Sequence
                && (current.Step is null || item.Steps.Any(step => step.Id == current.Step))))
            && (current.Group is null || layout.LayoutGroups?.Any(item => item.Id == current.Group) == true)
            && entry.Devices.All(id => layout.Items.Any(item => item.Id == id))
            && (current.Camera is null || _main.Camera.VirtualCameras.Any(item => item.Id == current.Camera))
            && (entry.Run is null || _main.RunHistory.Runs.Any(item => item.Record.Id == entry.Run))
            && (entry.Comparison is null || _main.RunHistory.Runs.Any(item => item.Record.Id == entry.Comparison));
    }

    private bool Restore(Entry entry)
    {
        var nav = _main.Navigation;
        var current = entry.Selection;
        var command = current.Workspace switch
        {
            0 => nav.OpenEquipmentWorkspaceCommand,
            1 => current.Execution == 1 ? nav.OpenProcessWorkspaceCommand : nav.OpenSimulationOverviewWorkspaceCommand,
            2 => nav.OpenInspectionWorkspaceCommand,
            3 => nav.OpenResultsWorkspaceCommand,
            4 => nav.OpenExperimentWorkspaceCommand,
            _ => null
        };
        if (command?.CanExecute(null) != true) return false;
        command.Execute(null);
        if (nav.SelectedWorkspaceIndex != current.Workspace || nav.IsSimulationWorkspace && nav.SelectedExecutionTabIndex != current.Execution) return false;

        var layout = _main.Layout;
        if (current.Unit is { } unit) layout.ShowUnit(unit);
        else if (current.Station is { } station) layout.ShowStation(station);
        else layout.ShowOverview();
        if (nav.IsInspectionWorkspace)
        {
            nav.SelectedInspectionSettingsTabIndex = entry.InspectionTab;
            _main.Camera.SelectCameraCommand.Execute(current.Camera);
        }
        if (nav.IsSequenceWorkspace || nav.IsInspectionWorkspace && entry.InspectionTab == 4)
        {
            var editor = _main.SequenceEditor;
            if (nav.IsSequenceWorkspace) editor.ProcessViewIndex = entry.ProcessView;
            editor.SelectedSequence = editor.Sequences.FirstOrDefault(sequence => sequence.Id == current.Sequence);
            editor.SelectedStep = editor.Steps.FirstOrDefault(step => step.Id == current.Step);
        }
        if (nav.IsEquipmentWorkspace) layout.SelectMany(entry.Devices, current.Device);
        if (nav.IsExperimentWorkspace) nav.IsExperimentFaultConditionMode = entry.FaultMode;
        if (nav.IsResultsWorkspace)
        {
            var history = _main.RunHistory;
            history.Selected = history.Runs.FirstOrDefault(item => item.Record.Id == entry.Run);
            history.ComparedRun = history.ComparisonRuns.FirstOrDefault(item => item.Record.Id == entry.Comparison);
        }
        nav.SelectedLeftToolTabIndex = entry.LeftTab;
        nav.IsLeftPanelOpen = entry.LeftOpen;
        nav.IsInspectorOpen = entry.InspectorOpen;
        return true;
    }

    public void Dispose()
    {
        _pending?.Abort();
        foreach (var source in _sources) source.PropertyChanged -= OnSelectionChanged;
    }
}
