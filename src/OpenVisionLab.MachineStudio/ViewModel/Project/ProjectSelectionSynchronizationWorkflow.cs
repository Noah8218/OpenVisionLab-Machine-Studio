using System.ComponentModel;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SequenceSceneLabelFocus(string? UnitId, IReadOnlySet<string> PartIds, string? AlarmPartId, bool ShowAll);

/// <summary>
/// Owns the selection contract between the project tree, scene, property
/// panel, authoring editors, and camera/sequence views. The shell supplies
/// runtime and public-property notifications; this type owns the event
/// subscriptions and selection state transitions.
/// </summary>
internal sealed class ProjectSelectionSynchronizationWorkflow : ViewModelBase, IDisposable
{
    private readonly ProjectTreeViewModel _projectTree;
    private readonly MachineLayoutViewModel _layout;
    private readonly PropertiesViewModel _properties;
    private readonly IRecipeConnections? _recipeConnections;
    private readonly SequenceEditorViewModel _sequenceEditor;
    private readonly CameraSelectionWorkflow _cameraSelection;
    private readonly Func<MachineProjectDocument> _getProject;
    private readonly Func<SimulationSnapshot> _getSnapshot;
    private readonly Action<SimulationSnapshot> _updateSelectedAxisProjection;
    private readonly Action<bool> _notifyTreeSelectionChanged;
    private readonly Action _notifyLayoutSelectionChanged;
    private readonly Action _onAxisDefinitionChanged;
    private readonly Func<bool>? _canEditAxisDefinition;
    private readonly Func<bool>? _isSimulationOverview;
    private readonly Action _onAnalogChannelDefinitionChanged;
    private readonly Action<string> _setStatus;
    private AxisDriveTuningEditorViewModel? _axisDriveTuningEditor;
    private AnalogIoAuthoringViewModel? _analogIoAuthoring;
    private bool _isApplyingProjectTreeGroupSelection;
    private bool _isApplyingLayoutSelection;
    private bool _isApplyingSequenceStepSelection;
    private bool _isClearingProjectTreeGroupSelection;
    private int _disposed;

    internal ProjectSelectionSynchronizationWorkflow(
        ProjectTreeViewModel projectTree,
        MachineLayoutViewModel layout,
        PropertiesViewModel properties,
        IRecipeConnections? recipeConnections,
        SequenceEditorViewModel sequenceEditor,
        CameraSelectionWorkflow cameraSelection,
        Func<MachineProjectDocument> getProject,
        Func<SimulationSnapshot> getSnapshot,
        Action<SimulationSnapshot> updateSelectedAxisProjection,
        Action<bool> notifyTreeSelectionChanged,
        Action notifyLayoutSelectionChanged,
        Action onAxisDefinitionChanged,
        Action onAnalogChannelDefinitionChanged,
        Action<string> setStatus,
        Func<bool>? canEditAxisDefinition = null,
        Func<bool>? isSimulationOverview = null)
    {
        _projectTree = projectTree ?? throw new ArgumentNullException(nameof(projectTree));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _properties = properties ?? throw new ArgumentNullException(nameof(properties));
        _recipeConnections = recipeConnections;
        _sequenceEditor = sequenceEditor ?? throw new ArgumentNullException(nameof(sequenceEditor));
        _cameraSelection = cameraSelection ?? throw new ArgumentNullException(nameof(cameraSelection));
        _getProject = getProject ?? throw new ArgumentNullException(nameof(getProject));
        _getSnapshot = getSnapshot ?? throw new ArgumentNullException(nameof(getSnapshot));
        _updateSelectedAxisProjection = updateSelectedAxisProjection
            ?? throw new ArgumentNullException(nameof(updateSelectedAxisProjection));
        _notifyTreeSelectionChanged = notifyTreeSelectionChanged
            ?? throw new ArgumentNullException(nameof(notifyTreeSelectionChanged));
        _notifyLayoutSelectionChanged = notifyLayoutSelectionChanged
            ?? throw new ArgumentNullException(nameof(notifyLayoutSelectionChanged));
        _onAxisDefinitionChanged = onAxisDefinitionChanged
            ?? throw new ArgumentNullException(nameof(onAxisDefinitionChanged));
        _onAnalogChannelDefinitionChanged = onAnalogChannelDefinitionChanged
            ?? throw new ArgumentNullException(nameof(onAnalogChannelDefinitionChanged));
        _setStatus = setStatus ?? throw new ArgumentNullException(nameof(setStatus));
        _canEditAxisDefinition = canEditAxisDefinition;
        _isSimulationOverview = isSimulationOverview;

        _projectTree.PropertyChanged += OnProjectTreePropertyChanged;
        _layout.PropertyChanged += OnLayoutPropertyChanged;
    }

    internal AxisDriveTuningEditorViewModel? AxisDriveTuningEditor => _axisDriveTuningEditor;

    internal AnalogIoAuthoringViewModel? AnalogIoAuthoring => _analogIoAuthoring;

    internal void ClearEditors()
    {
        SetAxisDriveTuningEditor(null);
        SetAnalogIoAuthoring(null);
    }

    internal void ClearSelection()
    {
        if (_projectTree.SelectedNode is { } selectedNode)
        {
            selectedNode.IsSelected = false;
        }

        _projectTree.SelectedNode = null;
        _layout.SelectedItem = null;
    }

    internal LayoutItem? FindStepAxisSettingsTarget()
    {
        var project = _getProject();
        var sequence = _sequenceEditor.SelectedSequence;
        var step = _sequenceEditor.SelectedStep;
        var draft = _sequenceEditor.SelectedStepDraft;
        if (_disposed != 0 || sequence is null || !project.Sequences.Contains(sequence) || step is null
            || sequence.Steps.Count(candidate => candidate.Id == step.Id) != 1 || draft is null || draft.Id != step.Id
            || draft.Action != SequenceStepAction.MoveAxis || string.IsNullOrWhiteSpace(draft.TargetId)
            || project.Axes.Count(axis => axis.Id == draft.TargetId) != 1) return null;
        var layout = _layout.Definition;
        if (layout is null || !project.Layouts.Contains(layout)
            || (!string.IsNullOrWhiteSpace(project.Simulation.ActiveLayoutId) ? layout.Id != project.Simulation.ActiveLayoutId : project.Layouts.Count != 1)) return null;
        var matches = layout.Components.Where(component => component.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
            && component.BehaviorBindingId == draft.TargetId).Take(2).ToArray();
        if (matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].Id) || layout.Components.Count(component => component.Id == matches[0].Id) != 1) return null;
        return _layout.Items.SingleOrDefault(item => ReferenceEquals(item.Component, matches[0]));
    }

    private (LayoutItem Item, string? Sequence, string? Step)? _equipmentChoice;

    internal void RememberEquipmentChoice()
    {
        _equipmentChoice = !_isApplyingSequenceStepSelection && _layout.SelectedItem is { } item
            ? (item, _sequenceEditor.SelectedSequence?.Id, _sequenceEditor.SelectedStep?.Id) : null;
    }

    internal void EnterSequenceWorkspace()
    {
        var choice = _equipmentChoice;
        _equipmentChoice = null;
        if (choice is not { } last || !ReferenceEquals(last.Item, _layout.SelectedItem) ||
            last.Sequence != _sequenceEditor.SelectedSequence?.Id || last.Step != _sequenceEditor.SelectedStep?.Id)
        {
            SelectSequenceStepTarget();
            return;
        }

        if (_layout.SelectionCount != 1 || _sequenceEditor.HasPendingStepDraft || _sequenceEditor.IsStepTestBusy) return;
        var references = _layout.EquipmentSelectionStepReferences;
        if (references.Any(r => r.SequenceId == last.Sequence && r.StepId == last.Step)) return;
        var matches = references.Where(r => _sequenceEditor.Sequences.Any(s => s.Id == r.SequenceId &&
            (last.Item.UnitId is null || s.UnitId == last.Item.UnitId))).ToArray();
        if (matches.Select(r => r.SequenceId).Distinct().Take(2).Count() != 1) return;
        _sequenceEditor.SelectStep(matches[0].SequenceId, matches[0].StepId);
    }

    internal void SelectSequenceStepTarget()
    {
        if (_disposed != 0 || _sequenceEditor.SelectedStep is not { } step || FindSequenceStepSceneItemId(step) is not { } itemId) return;
        _isApplyingSequenceStepSelection = true;
        try
        {
            _layout.Select(itemId);
        }
        finally
        {
            _isApplyingSequenceStepSelection = false;
        }
    }

    /// <summary>스텝 대상이 3D에 그려진 부품 하나로 정해지면 그 장면 항목 ID. 신호 스텝은 그 채널을 가진 장치의 부품이다.
    /// 시안 v24 3D 스텝 번호와 고른 스텝의 대상 강조가 같이 쓴다.</summary>
    internal string? FindSequenceStepSceneItemId(SequenceStepEditorItem step)
    {
        if (string.IsNullOrEmpty(step.TargetId)) return null;
        string? signalDeviceId = null;
        if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal)
        {
            var owners = _getProject().Devices.Where(device => device.ChannelIds.Contains(step.TargetId, StringComparer.Ordinal)).Take(2).ToArray();
            if (owners.Length != 1 || string.IsNullOrEmpty(owners[0].Id)) return null;
            signalDeviceId = owners[0].Id;
        }
        var matches = _layout.Items.Where(item => step.Action switch
        {
            SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone =>
                item.Component?.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
                    ? string.Equals(item.BehaviorBindingId, step.TargetId, StringComparison.Ordinal)
                    : item.Component is null && item.Kind == LayoutItemKind.Axis && string.Equals(item.Id, step.TargetId, StringComparison.Ordinal),
            SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult =>
                item.Component?.Kind == LayoutComponentKind.Camera
                    ? string.Equals(item.BehaviorBindingId, step.TargetId, StringComparison.Ordinal)
                    : item.Component is null && item.Kind == LayoutItemKind.Camera && string.Equals(item.Id, step.TargetId, StringComparison.Ordinal),
            SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal =>
                item.Component is not null && string.Equals(item.BehaviorBindingId, signalDeviceId, StringComparison.Ordinal),
            SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.FeedUnitWorkpiece =>
                item.Component is not null && item.Id == step.TargetId,
            _ => false
        }).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    internal SequenceSceneLabelFocus GetSequenceSceneLabels()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string? alarmPartId = null;
        var steps = _sequenceEditor.Steps;
        var unit = _sequenceEditor.SelectedSequence?.UnitId;
        foreach (var step in steps)
        {
            if (step != _sequenceEditor.SelectedStep && step.Id != _sequenceEditor.PlayheadStepId &&
                !step.IsExecuting && !step.IsAlarm) continue;

            var target = step.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece
                ? step.TargetId : FindSequenceStepSceneItemId(step);
            if (!string.IsNullOrEmpty(target)) ids.Add(target);
            if (!string.IsNullOrEmpty(step.WorkpieceComponentId)) ids.Add(step.WorkpieceComponentId);
            if (!string.IsNullOrEmpty(step.MaterialPositionId)) ids.Add(step.MaterialPositionId);
            if (step.IsAlarm) alarmPartId = target ?? step.WorkpieceComponentId;
            if (step.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.FeedWorkpiece)
            {
                foreach (var feed in _layout.Items.Where(item => item.Kind == LayoutItemKind.FeedPosition &&
                    (item.Id == step.TargetId || item.UnitId == (string.IsNullOrEmpty(step.TargetId) ? unit : step.TargetId))))
                {
                    ids.Add(feed.Id);
                    if (feed.Component?.MaterialConveyorId is { } conveyor) ids.Add(conveyor);
                }
            }

            // 연결된 스텝만 본다. 목록에서 나란히 놓인 다른 분기의 센서는 포함하지 않는다.
            if (!string.IsNullOrEmpty(step.NextStepId) &&
                steps.FirstOrDefault(candidate => candidate.Id == step.NextStepId) is
                    { Action: SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal } next &&
                FindSequenceStepSceneItemId(next) is { } sensor &&
                _layout.Items.Any(item => item.Id == sensor && item.Kind == LayoutItemKind.DigitalSensor))
                ids.Add(sensor);
        }
        return new(unit, ids, alarmPartId, _sequenceEditor.ShowAllSceneNames);
    }

    internal void ClearAnalogEditor() => SetAnalogIoAuthoring(null);

    private void OnProjectTreePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ProjectTreeViewModel.SelectedNode)
            || _isClearingProjectTreeGroupSelection)
        {
            return;
        }

        var node = _projectTree.SelectedNode;
        if (node?.Kind == TreeNodeKind.Device
            && _getProject().Devices.Any(device =>
                device.Kind == DeviceKind.Camera
                && string.Equals(device.Id, node.Id, StringComparison.Ordinal)))
        {
            _cameraSelection.SelectVirtualCamera(node.Id);
        }

        if (TryGetSelectedUnitIds(node, out var unitIds))
        {
            var unitIdSet = unitIds.ToHashSet(StringComparer.Ordinal);
            var componentIds = node is { Kind: TreeNodeKind.Unit, Model: MachineUnitDefinition unit }
                ? Array.Empty<string>()
                : _layout.Items
                    .Where(item => item.Component?.UnitId is { } unitId && unitIdSet.Contains(unitId))
                    .Select(item => item.Id)
                    .ToArray();
            if (node is { Kind: TreeNodeKind.Unit, Model: MachineUnitDefinition selectedUnit })
            {
                _layout.ShowUnit(selectedUnit.Id);
            }
            else
            {
                _layout.ShowOverview();
            }
            _isApplyingProjectTreeGroupSelection = true;
            try
            {
                _layout.SelectMany(componentIds);
            }
            finally
            {
                _isApplyingProjectTreeGroupSelection = false;
            }
        }
        else if (node?.Kind == TreeNodeKind.LayoutComponent)
        {
            var keepOverview = _isApplyingLayoutSelection && _layout.ActiveUnitId is null
                && (_layout.HasMultipleSelection || (_layout.IsSelectingSceneItem && _isSimulationOverview?.Invoke() == true));
            if (!keepOverview)
            {
                if (node.Model is LayoutComponentDefinition { UnitId: { } unitId })
                    _layout.ShowUnitForSelection(unitId);
                else
                    _layout.ShowOverview();
            }
            if (!_isApplyingLayoutSelection)
            {
                _layout.Select(node.Id);
            }
        }
        else if (_layout.SelectedItem is not null)
        {
            _layout.SelectedItem = null;
        }

        if (node?.Model is SequenceDefinition sequence)
        {
            _sequenceEditor.SelectSequence(sequence.Id);
        }
        else if (node?.Model is SequenceStepDefinition step)
        {
            _sequenceEditor.SelectStep(step.Id);
        }

        // A layout-originated selection updates the property pane once, after the tree follows it.
        if (!_isApplyingLayoutSelection) _properties.ShowNode(node);
        SetAxisDriveTuningEditor(node?.Model is VirtualAxisDefinition axis
            ? new AxisDriveTuningEditorViewModel(axis, _onAxisDefinitionChanged, _canEditAxisDefinition)
            : null);
        SetAnalogIoAuthoring(node?.Model is ChannelDefinition channel
            && channel.Kind is (ChannelKind.AnalogInput or ChannelKind.AnalogOutput)
            ? new AnalogIoAuthoringViewModel(channel, _onAnalogChannelDefinitionChanged, ScreenNames.ChannelName(_getProject(), channel.Id))
            : null);
        _setStatus(node is null ? OpenVisionLanguageService.T("Shell.Status.Ready") : string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Status.Selected"), node.DisplayName));

        if (!_isApplyingLayoutSelection) _notifyTreeSelectionChanged(node?.Kind == TreeNodeKind.Axis);
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        // SelectedItems is published once after both the primary item and the selection order are settled.
        if (args.PropertyName != nameof(MachineLayoutViewModel.SelectedItems))
        {
            return;
        }

        if (!_isApplyingProjectTreeGroupSelection && !_isApplyingSequenceStepSelection && IsProjectTreeGroupSelection(_projectTree.SelectedNode))
        {
            var selectedNode = _projectTree.SelectedNode!;
            _isClearingProjectTreeGroupSelection = true;
            try
            {
                selectedNode.IsSelected = false;
                _projectTree.SelectedNode = null;
            }
            finally
            {
                _isClearingProjectTreeGroupSelection = false;
            }
            _notifyTreeSelectionChanged(false);
        }

        if (!_isApplyingProjectTreeGroupSelection && !_isApplyingSequenceStepSelection)
        {
            var layoutComponentNode = _layout.SelectedItem is { } selectedItem
                ? FindLayoutComponentNode(selectedItem.Id)
                : null;
            if (layoutComponentNode is not null || _projectTree.SelectedNode?.Kind == TreeNodeKind.LayoutComponent)
            {
                _isApplyingLayoutSelection = true;
                try
                {
                    _projectTree.SelectedNode = layoutComponentNode;
                }
                finally
                {
                    _isApplyingLayoutSelection = false;
                }
            }
        }

        _properties.Show(_layout.SelectedItem?.Component);
        if (_layout.SelectedItem is not null)
        {
            SetAxisDriveTuningEditor(null);
        }

        _setStatus(_layout.SelectedItem is null
            ? OpenVisionLanguageService.T("Shell.Status.Ready")
            : _layout.SelectionCount > 1
                ? string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Status.SelectedMany"), _layout.SelectionCount, _layout.SelectedItem.Name)
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Status.Selected"), _layout.SelectedItem.Name));
        _recipeConnections?.SynchronizeSelection(_layout.SelectedItem?.Id);
        var snapshot = _getSnapshot();
        if (_layout.SelectedItem?.Component?.Kind is
            LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)
        {
            _updateSelectedAxisProjection(snapshot);
        }

        _notifyLayoutSelectionChanged();
    }

    private bool TryGetSelectedUnitIds(TreeNodeViewModel? node, out IEnumerable<string> unitIds)
    {
        unitIds = node switch
        {
            { Kind: TreeNodeKind.Stations } => _getProject().Stations.SelectMany(station => station.Units).Select(unit => unit.Id),
            { Kind: TreeNodeKind.Station, Model: MachineStationDefinition station } => station.Units.Select(unit => unit.Id),
            { Kind: TreeNodeKind.Unit, Model: MachineUnitDefinition unit } => [unit.Id],
            _ => Array.Empty<string>()
        };
        return node?.Kind is TreeNodeKind.Stations or TreeNodeKind.Station or TreeNodeKind.Unit;
    }

    private TreeNodeViewModel? FindLayoutComponentNode(string componentId) =>
        _projectTree.Roots
            .SelectMany(EnumerateNodes)
            .FirstOrDefault(node => node.Kind == TreeNodeKind.LayoutComponent
                && string.Equals(node.Id, componentId, StringComparison.Ordinal));

    private static IEnumerable<TreeNodeViewModel> EnumerateNodes(TreeNodeViewModel node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var descendant in EnumerateNodes(child))
            {
                yield return descendant;
            }
        }
    }

    private static bool IsProjectTreeGroupSelection(TreeNodeViewModel? node) =>
        node?.Kind is TreeNodeKind.Stations or TreeNodeKind.Station or TreeNodeKind.Unit;

    private void SetAxisDriveTuningEditor(AxisDriveTuningEditorViewModel? value)
    {
        if (ReferenceEquals(_axisDriveTuningEditor, value))
        {
            return;
        }

        _axisDriveTuningEditor?.Dispose();
        _axisDriveTuningEditor = value;
        OnPropertyChanged(nameof(AxisDriveTuningEditor));
    }

    private void SetAnalogIoAuthoring(AnalogIoAuthoringViewModel? value)
    {
        if (ReferenceEquals(_analogIoAuthoring, value))
        {
            return;
        }

        _analogIoAuthoring?.Dispose();
        _analogIoAuthoring = value;
        OnPropertyChanged(nameof(AnalogIoAuthoring));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        ClearEditors();
        _projectTree.PropertyChanged -= OnProjectTreePropertyChanged;
        _layout.PropertyChanged -= OnLayoutPropertyChanged;
    }
}
