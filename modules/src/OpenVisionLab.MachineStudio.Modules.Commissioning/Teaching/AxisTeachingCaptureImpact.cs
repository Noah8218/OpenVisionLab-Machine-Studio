using System.Diagnostics;
using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Teaching;

/// <summary>Reports the capture result for the current uncommitted selection.</summary>
public sealed class AxisTeachingCaptureImpact : ViewModelBase
{
    private CancellationTokenSource? _request;
    private string _text = string.Empty;
    private bool _outside;
    private TeachingCaptureOffsetChange? _offset;
    private bool _includeOffset;
    private string _offsetText = string.Empty;

    public bool Outside
    {
        get => _outside;
        private set => SetProperty(ref _outside, value);
    }

    public string Text
    {
        get => _text;
        private set { if (SetProperty(ref _text, value)) OnPropertyChanged(nameof(HasText)); }
    }

    public bool HasText => Text.Length > 0;
    public bool HasOffset => _offset is not null;
    public string OffsetText => _offsetText;
    public bool IncludeOffset
    {
        get => _includeOffset;
        set => SetProperty(ref _includeOffset, value && HasOffset);
    }

    internal TeachingCaptureOffsetChange? SelectedOffset => IncludeOffset ? _offset : null;

    internal void Clear()
    {
        _request?.Cancel();
        _request = null;
        Outside = false;
        Text = string.Empty;
        IncludeOffset = false;
        ShowOffset(null, string.Empty);
    }

    internal async Task RefreshAsync(MachineProjectDocument project,
        IReadOnlyList<(TeachingStepTarget Target, double Value)> moves, ICaptureFitCheck? fit)
    {
        Clear();
        if (moves.Count == 0) return;

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var selected = moves.Select(move => (Move: move,
                Sequence: project.Sequences.Single(sequence => sequence.Steps.Contains(move.Target.Step)))).ToArray();
            if (!selected.Any(item => item.Sequence.Steps.Any(step => step.Action == SequenceStepAction.TriggerCamera))) return;
            var goals = selected.ToDictionary(item => (item.Sequence.Id, item.Move.Target.Step.Id), item => item.Move.Value);

            Text = OpenVisionLanguageService.T("Teaching.CaptureChecking");
            await Task.Yield();
            request.Token.ThrowIfCancellationRequested();
            // Take the serialized snapshot on the document's owning thread. Only the copy enters the dry run.
            var store = new ProjectDocumentStore();
            var snapshot = store.Serialize(project);
            var result = await Task.Run(() => CheckAsync(store.Load(snapshot), goals, fit, request.Token), request.Token);
            if (ReferenceEquals(_request, request))
            {
                Outside = result.Outside;
                Text = result.Text;
                if (result.Offset is { } offset && moves is [var move])
                    ShowOffset(new TeachingCaptureOffsetChange(move.Target, move.Value, offset.CameraId, offset.Before, offset.After, snapshot),
                        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.CaptureOffsetResult"),
                            ScreenNames.Device(project, offset.CameraId), offset.Before, offset.After, offset.After - offset.Before));
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceWarning("Teaching capture check failed: " + error.Message);
            if (ReferenceEquals(_request, request)) Text = OpenVisionLanguageService.T("Teaching.CaptureUnavailable");
        }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }

    private void ShowOffset(TeachingCaptureOffsetChange? offset, string text)
    {
        _offset = offset;
        _offsetText = text;
        OnPropertyChanged(nameof(OffsetText));
        OnPropertyChanged(nameof(HasOffset));
    }

    private sealed record VerifiedOffset(string CameraId, double Before, double After);

    private static async Task<(string Text, bool Outside, VerifiedOffset? Offset)> CheckAsync(MachineProjectDocument project,
        IReadOnlyDictionary<(string SequenceId, string StepId), double> goals, ICaptureFitCheck? fit, CancellationToken cancellation)
    {
        var captures = new List<(SequenceDefinition Sequence, SequenceStepDefinition Step, RunCause Cause)>();
        double originalGoal = double.NaN;
        foreach (var sequence in project.Sequences.Where(sequence => goals.Keys.Any(key => key.SequenceId == sequence.Id)))
        foreach (var step in sequence.Steps)
        {
            if (goals.TryGetValue((sequence.Id, step.Id), out var value))
            {
                if (goals.Count == 1)
                    originalGoal = double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var original) ? original : double.NaN;
                step.Parameter = value.ToString("R", CultureInfo.InvariantCulture);
            }
            if (step.Action == SequenceStepAction.TriggerCamera &&
                RunCauseStepResolver.Resolve(project, sequence.Id, step.Id) is { Kind: RunCauseKind.AxisMove } cause &&
                goals.ContainsKey((cause.SequenceId, cause.StepId)))
                captures.Add((sequence, step, cause));
        }

        if (captures.Count == 0) return (OpenVisionLanguageService.T("Teaching.CaptureUnavailable"), false, null);
        IReadOnlyList<RunStepValueHint> hints = [];
        IReadOnlyList<RunCheckItem> warnings = [];
        if (fit is not null)
        {
            hints = await fit.HintsAsync(project, cancellation).ConfigureAwait(false);
            if (captures.Any(capture => !hints.Any(item => item.SequenceId == capture.Sequence.Id && item.CaptureStepId == capture.Step.Id)))
                warnings = await fit.CheckAsync(project, cancellation).ConfigureAwait(false);
        }

        bool outsideAny = false;
        var lines = captures.Select(capture =>
        {
            var (sequence, step, cause) = capture;
            var hint = hints.FirstOrDefault(item => item.SequenceId == sequence.Id && item.CaptureStepId == step.Id &&
                item.StepId == cause.StepId);
            bool outside = hint is { CurrentInRange: false } || warnings.Any(item => IsWarning(fit!, item, sequence.Id, step.Id));
            outsideAny |= outside;
            var status = OpenVisionLanguageService.T(outside ? "Teaching.CaptureOutside" :
                hint is not null ? "Teaching.CaptureInside" : "Teaching.CaptureUnavailable");
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.CaptureResult"),
                ScreenNames.Device(project, step.TargetId), ScreenNames.Step(sequence, step.Id), status);
        }).ToArray();
        VerifiedOffset? offset = null;
        if (outsideAny && fit is not null && goals.Count == 1 && captures is [var capture])
            offset = await VerifyOffsetAsync(project, capture.Sequence, capture.Step, capture.Cause, originalGoal, fit, cancellation).ConfigureAwait(false);

        return (string.Join(Environment.NewLine, lines), outsideAny, offset);
    }

    private static async Task<VerifiedOffset?> VerifyOffsetAsync(MachineProjectDocument project, SequenceDefinition sequence,
        SequenceStepDefinition capture, RunCause cause, double originalGoal, ICaptureFitCheck fit, CancellationToken cancellation)
    {
        if (cause.AxisId is not { } axisId || project.Axes.SingleOrDefault(axis => axis.Id == axisId) is not { Kind: AxisKind.Linear } axis ||
            axis.ResolveUnit() != "mm" || RunCauseStepResolver.ResolveAxisBasis(project, axisId) is not { Direction: (1, 0),
                SoftLimitMin: { } min, SoftLimitMax: { } max } || !double.IsFinite(min) || !double.IsFinite(max))
            return null;

        var parts = project.Layouts.SelectMany(layout => layout.Components).ToArray();
        if (parts.Where(part => part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage &&
                part.BehaviorBindingId == axisId).ToArray() is not [{ Kind: LayoutComponentKind.LinearStage, MountedOnComponentId: null } stage] ||
            parts.Where(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == capture.TargetId).ToArray()
                is not [var cameraPart] || cameraPart.MountedOnComponentId != stage.Id ||
            parts.Any(part => part.Kind == LayoutComponentKind.Workpiece && part.MountedOnComponentId == stage.Id) ||
            project.Stations.SelectMany(station => station.Units).Any(unit => unit.FixedJigEnabled == true && unit.FixedJigAxisId == axisId) ||
            project.Sequences.SelectMany(item => item.Steps).Count(step => step.Action == SequenceStepAction.TriggerCamera &&
                step.TargetId == capture.TargetId) != 1 ||
            project.Devices.SingleOrDefault(device => device.Id == capture.TargetId)?.Camera
                is not { ScanLength: null, Geometry: { } geometry } camera || geometry.AxisId != axisId)
            return null;

        var move = sequence.Steps.Single(step => step.Id == cause.StepId);
        string parameter = move.Parameter;
        if (!double.IsFinite(originalGoal) || originalGoal < min || originalGoal > max ||
            !double.TryParse(parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal) || !double.IsFinite(goal) || goal < min || goal > max)
            return null;

        // The X-aligned alarm correction uses center = stage origin + axis position + mount offset.
        // Keep that center with the selected goal and let the existing capture-fit check verify it.
        double offset = geometry.OffsetX + (originalGoal - goal);
        if (!double.IsFinite(geometry.OffsetX) || geometry.OffsetX is < -1000 or > 1000 ||
            !double.IsFinite(offset) || offset is < -1000 or > 1000 || offset == geometry.OffsetX)
            return null;

        async Task<bool> FitsAsync()
        {
            var hints = await fit.HintsAsync(project, cancellation).ConfigureAwait(false);
            return hints.Any(hint => hint.SequenceId == sequence.Id && hint.CaptureStepId == capture.Id &&
                hint.StepId == move.Id && hint.Field == "Parameter" && hint.Unit == "mm" && hint.CurrentInRange);
        }

        move.Parameter = originalGoal.ToString("R", CultureInfo.InvariantCulture);
        if (!await FitsAsync().ConfigureAwait(false)) return null;

        move.Parameter = parameter;
        camera.Geometry = geometry with { OffsetX = offset };
        if (!await FitsAsync().ConfigureAwait(false)) return null;
        var warnings = await fit.CheckAsync(project, cancellation).ConfigureAwait(false);
        return warnings.Any(item => IsWarning(fit, item, sequence.Id, capture.Id))
            ? null : new VerifiedOffset(capture.TargetId, geometry.OffsetX, offset);
    }

    private static bool IsWarning(ICaptureFitCheck fit, RunCheckItem item, string sequenceId, string captureId) =>
        fit.IsCaptureFitWarning(item) && item.Target is { Kind: RunCheckTargetKind.Step } target &&
        target.SequenceId == sequenceId && target.Id == captureId;
}
