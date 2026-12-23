using System.Collections.ObjectModel;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns the materialized step editors and their definition-change subscriptions
/// for one sequence-editor session.
/// </summary>
internal sealed class SequenceStepEditorCollection : IDisposable
{
    private static readonly SequenceStepAction[] SupportedNonTerminalActions =
    {
        SequenceStepAction.SetSignal,
        SequenceStepAction.WaitSignal,
        SequenceStepAction.MoveAxis,
        SequenceStepAction.WaitAxisDone,
        SequenceStepAction.TriggerCamera,
        SequenceStepAction.FeedWorkpiece,
        SequenceStepAction.EjectWorkpiece,
        SequenceStepAction.WaitVisionResult,
        SequenceStepAction.CallSubsequence,
        SequenceStepAction.Delay,
        SequenceStepAction.FeedUnitWorkpiece,
        SequenceStepAction.ReceiveUnitWorkpiece,
        SequenceStepAction.TransferUnitWorkpiece,
        SequenceStepAction.EjectUnitWorkpiece,
        SequenceStepAction.BranchInspection,
        SequenceStepAction.IfSignal,
        SequenceStepAction.WaitAnalogRange,
        SequenceStepAction.BranchAnalogRange,
        SequenceStepAction.Loop,
        SequenceStepAction.MarkWorkpiece,
        SequenceStepAction.CorrectPose
    };

    private readonly SequenceStepTemplateCatalog _templateCatalog;
    private readonly SequenceAuthoringTargetCatalog _targetCatalog;
    private bool _disposed;

    internal SequenceStepEditorCollection(
        SequenceStepTemplateCatalog templateCatalog,
        SequenceAuthoringTargetCatalog targetCatalog)
    {
        _templateCatalog = templateCatalog ?? throw new ArgumentNullException(nameof(templateCatalog));
        _targetCatalog = targetCatalog ?? throw new ArgumentNullException(nameof(targetCatalog));
    }

    internal ObservableCollection<SequenceStepEditorItem> Items { get; } = new();

    internal event EventHandler? DefinitionChanged;

    internal void Clear()
    {
        if (_disposed)
        {
            return;
        }

        foreach (SequenceStepEditorItem step in Items)
        {
            step.DefinitionChanged -= OnStepDefinitionChanged;
        }

        Items.Clear();
    }

    internal void Populate(
        SequenceDefinition sequence,
        IReadOnlyList<SequenceAuthoringTarget> authoringTargets,
        IReadOnlyList<SequenceAuthoringTarget> workpieceTargets,
        IReadOnlyList<SequenceExpectedStateTarget> expectedStateTargets,
        IReadOnlyList<VirtualAxisDefinition> axes,
        IReadOnlyList<DeviceDefinition> devices, string? exampleSource = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(authoringTargets);
        ArgumentNullException.ThrowIfNull(workpieceTargets);
        ArgumentNullException.ThrowIfNull(expectedStateTargets);

        IReadOnlyList<SequenceAuthoringTarget> sequenceTargets =
            _targetCatalog.GetTargetsForSequence(authoringTargets, sequence);
        for (var index = 0; index < sequence.Steps.Count; index++)
        {
            var item = new SequenceStepEditorItem(
                sequence.Steps[index],
                sequence.Id,
                index + 1,
                SupportedNonTerminalActions,
                _templateCatalog,
                sequenceTargets,
                workpieceTargets,
                expectedStateTargets,
                authoringTargets.Where(target => target.Kind == SequenceAuthoringTargetKind.Unit && target.Id != sequence.UnitId).ToArray())
            {
                ExampleSource = exampleSource,
                AxisDefinitions = axes,
                SequenceSteps = sequence.Steps,
                MaterialTargets = authoringTargets.Where(target => target.Kind is SequenceAuthoringTargetKind.FeedPosition or SequenceAuthoringTargetKind.ExitPosition).ToArray(),
                StepOrder = id => sequence.Steps.FindIndex(step => step.Id == id) + 1,
                StepLabel = id => Find(id) is { } target ? $"{target.Order:00} {target.DisplayName}" : null,
                CameraLookup = id => devices.FirstOrDefault(device => device.Id == id)?.Camera
            };
            item.DefinitionChanged += OnStepDefinitionChanged;
            Items.Add(item);
        }
    }

    internal SequenceStepEditorItem? Find(string? stepId) =>
        Items.FirstOrDefault(step => string.Equals(step.Id, stepId, StringComparison.Ordinal));

    internal void RefreshLocalization()
    {
        foreach (SequenceStepEditorItem step in Items)
        {
            step.RefreshLocalization();
        }
    }

    /// <summary>첫 스텝에서 NextStepId(비면 다음 순서)·FailureStepId·ErrorStepId를 따라 닿지 않는 스텝에 경고를 켠다.</summary>
    internal void SetReachability(SequenceDefinition sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var steps = sequence.Steps;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<int>();
        if (steps.Count != 0) pending.Push(0);
        while (pending.Count != 0)
        {
            int index = pending.Pop();
            var step = steps[index];
            if (step is null || !visited.Add(step.Id)) continue;
            bool terminal = step.Action is SequenceStepAction.Complete or SequenceStepAction.None;
            if (!terminal)
            {
                string? next = string.IsNullOrWhiteSpace(step.NextStepId)
                    ? (index + 1 < steps.Count ? steps[index + 1]?.Id : null)
                    : step.NextStepId;
                foreach (string? id in new[] { next, step.FailureStepId, step.ErrorStepId })
                {
                    int target = string.IsNullOrWhiteSpace(id) ? -1 : steps.FindIndex(candidate => candidate?.Id == id);
                    if (target >= 0) pending.Push(target);
                }
            }
        }
        foreach (SequenceStepEditorItem item in Items)
        {
            item.SetUnreachable(!visited.Contains(item.Id));
        }
    }

    internal void SetValidation(IEnumerable<SequenceCompilationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var errorsByStepId = errors
            .Where(error => error.StepId is not null)
            .GroupBy(error => error.StepId!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IEnumerable<SequenceCompilationError>)group.ToArray(),
                StringComparer.Ordinal);
        foreach (SequenceStepEditorItem step in Items)
        {
            step.SetValidation(errorsByStepId.TryGetValue(step.Id, out IEnumerable<SequenceCompilationError>? stepErrors)
                ? stepErrors
                : Array.Empty<SequenceCompilationError>());
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (SequenceStepEditorItem step in Items)
        {
            step.DefinitionChanged -= OnStepDefinitionChanged;
        }
        Items.Clear();
        DefinitionChanged = null;
    }

    private void OnStepDefinitionChanged(object? sender, EventArgs args) =>
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
}
