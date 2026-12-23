using System.Globalization;
using System.IO;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>원본의 앞 스텝으로 준비하고 지정한 스텝 직후에 멈추는 격리 시험. 실제 스텝 전이 기록으로만 성공 여부를 정한다.</summary>
internal sealed class SequenceRangeTrial
{
    private readonly MachineProjectDocument _copy;
    private readonly SequenceDefinition _sequence;
    private readonly int _first;
    private readonly int _last;
    private bool? _forced;
    private int[] _path = [];
    private int[] _ngPath = [];
    private string? _projectPath;
    private int _imageIndex;
    private ImageSetItemDefinition? _image;
    private DeviceDefinition? _camera;

    private SequenceRangeTrial(MachineProjectDocument copy, SequenceDefinition sequence, int first, int last)
    {
        _copy = copy;
        _sequence = sequence;
        _first = first;
        _last = last;
    }

    private string Range => Format("Range", _first + 1, _last + 1);

    public string Review
    {
        get
        {
            string header = Range + " · " + ScreenNames.Step(_sequence, _sequence.Steps[_first].Id) + " → " + ScreenNames.Step(_sequence, _sequence.Steps[_last].Id);
            var lines = new List<string> { header, _first == 0 ? Text("Initial") : Format("Prepare", _first) };
            if (_forced is bool pass) lines.Add(Format("ForcedPath", pass ? "OK" : "NG"));
            if (_image is not null) lines.Add(Format("Image", _imageIndex + 1, _image.File));
            foreach (int i in _path.Union(_ngPath).Order())
            {
                var step = _sequence.Steps[i];
                if (i == _first) lines.Add(Text("Selected"));
                string detail = step.Action switch
                {
                    SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel =>
                        " · " + ScreenNames.Signal(_copy, step.TargetId) + " " + (step.Parameter.Trim().ToLowerInvariant() is "true" or "1" ? "ON" : "OFF"),
                    SequenceStepAction.MoveAxis => " · " + ScreenNames.AxisName(_copy, step.TargetId) + " " + step.Parameter,
                    SequenceStepAction.WaitAxisDone => " · " + ScreenNames.AxisName(_copy, step.TargetId),
                    _ => string.Empty
                };
                lines.Add(ScreenNames.Step(_sequence, step.Id) + detail);
            }
            lines.Add(Text("Isolated"));
            return string.Join(Environment.NewLine, lines);
        }
    }

    internal static SequenceRangeTrial? Prepare(MachineProjectDocument source, SequenceDefinition sequence,
        IReadOnlyCollection<string> selectedIds, out string? problem, bool allowStandalone = false,
        bool? forcePass = null, string? projectPath = null, string? imageFile = null)
    {
        problem = Text("Select");
        var selected = sequence.Steps.Select((step, i) => (step, i)).Where(item => selectedIds.Contains(item.step.Id)).ToArray();
        if ((!allowStandalone && string.IsNullOrWhiteSpace(sequence.UnitId)) || selected.Length < 2 || selected.Length != selectedIds.Count) return null;
        int first = selected[0].i, last = selected[^1].i;
        if (last - first + 1 != selected.Length) return null;
        problem = Text("Path");
        if (sequence.Steps.LastOrDefault() is not { Action: SequenceStepAction.Complete or SequenceStepAction.None }
            || last >= sequence.Steps.Count - 1 || sequence.Steps.Select(step => step.Id).Distinct().Count() != sequence.Steps.Count) return null;
        var store = new ProjectDocumentStore();
        var copy = store.Load(store.Serialize(source));
        if (sequence.UnitId is not null && copy.Stations.SelectMany(station => station.Units).Count(unit => unit.Id == sequence.UnitId) != 1
            || copy.Sequences.Where(item => item.Id == sequence.Id).ToArray() is not [var trial] ||
            !trial.Steps.Select(s => s.Id).SequenceEqual(sequence.Steps.Select(s => s.Id))) return null;
        var result = new SequenceRangeTrial(copy, trial, first, last) { _forced = forcePass };
        var prefix = trial.Steps.Take(last + 1).ToArray();
        var branches = prefix.Where(s => s.Action == SequenceStepAction.BranchInspection).ToArray();
        var branch = branches.FirstOrDefault();
        bool imageTrial = imageFile is not null;
        if (imageTrial && forcePass.HasValue || branches.Length > 1 || branch is null && forcePass.HasValue ||
            branch is not null && (forcePass is null && !imageTrial || branch.TargetId != trial.UnitId || string.IsNullOrEmpty(trial.UnitId)
                || branch == prefix[last] || !string.IsNullOrWhiteSpace(branch.Parameter) || branch.TimeoutMs != 0 ||
                branch.FailureStepId is null || result.Next(branch) == branch.FailureStepId))
        { problem = Text("Branch"); return null; }

        var waits = prefix.Where(s => s.Action == SequenceStepAction.WaitVisionResult).ToArray();
        if (waits.Length > 0)
        {
            if (waits is not [var wait] || prefix.Where(s => s.Action == SequenceStepAction.TriggerCamera).ToArray() is not [var capture]
                || capture.TargetId != wait.TargetId || trial.Steps.IndexOf(capture) >= trial.Steps.IndexOf(wait) ||
                wait.FailureStepId is null || branch is null && (!imageTrial || wait.FailureStepId != result.Next(wait)) ||
                branch is not null && (result.Next(wait) != branch.Id ||
                    wait.FailureStepId != branch.Id && wait.FailureStepId != branch.FailureStepId)) return null;
            if (forcePass.HasValue) wait.FailureStepId = branch!.Id;
        }
        if (imageTrial)
        {
            problem = Text("ImageNeeded");
            var items = TrialImages(copy, trial, last);
            if (string.IsNullOrWhiteSpace(projectPath) || !Path.IsPathFullyQualified(projectPath) ||
                items.Select((item, index) => (item, index)).Where(pair => pair.item.File == imageFile).ToArray() is not [var match]) return null;
            result._projectPath = projectPath;
            result._image = match.item;
            result._imageIndex = match.index;
            result._camera = copy.Devices.Single(d => d.Id == prefix.Single(s => s.Action == SequenceStepAction.TriggerCamera).TargetId);
        }

        problem = Text(branch is null ? "Path" : "Branch");
        for (int i = 0; i <= last; i++)
        {
            var step = prefix[i];
            int next = trial.Steps.FindIndex(s => s.Id == result.Next(step));
            if (!string.IsNullOrEmpty(step.ErrorStepId) || next <= i || branch is null && next != i + 1 ||
                !string.IsNullOrEmpty(step.FailureStepId) && (step.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.WaitVisionResult) ||
                    trial.Steps.FindIndex(s => s.Id == step.FailureStepId) <= i)
                || step.Action is not (SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece
                    or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.WaitSignal
                    or SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone or SequenceStepAction.Delay or SequenceStepAction.Wait
                    or SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection)) return null;
            if (!imageTrial && step.Action == SequenceStepAction.TriggerCamera
                && (source.Devices.FirstOrDefault(device => device.Id == step.TargetId) is not { Camera: { NumericalInput: not null } camera } device
                    || camera.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D
                    || camera.IsHardwareTrigger || camera.SingleImageSource is not null || camera.ImageSetId is not null
                    || camera.Generator is not null || MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device)))
            {
                problem = Text("External");
                return null;
            }
        }

        result._path = result.Route(forcePass ?? true);
        if (imageTrial) result._ngPath = result.Route(false);
        if (result._path.Length == 0 && result._ngPath.Length == 0) return null;
        if (branch is not null && forcePass is bool pass)
        {
            if (!result._path.Contains(trial.Steps.IndexOf(branch))) return null;
            // The trial copy takes one explicit edge. No verdict is written to a camera or product.
            branch.NextStepId = pass ? result.Next(branch) : branch.FailureStepId;
            branch.FailureStepId = null;
            branch.Action = SequenceStepAction.Delay;
            branch.TargetId = string.Empty;
            branch.Parameter = "0";
        }
        problem = null;
        return result;
    }

    private string Next(SequenceStepDefinition step) => string.IsNullOrEmpty(step.NextStepId)
        ? _sequence.Steps[_sequence.Steps.IndexOf(step) + 1].Id : step.NextStepId;

    private int[] Route(bool pass)
    {
        var path = new List<int>();
        for (int i = 0; i <= _last;)
        {
            path.Add(i);
            if (i == _last) return path.Contains(_first) ? path.ToArray() : [];
            var step = _sequence.Steps[i];
            var next = !pass && step.FailureStepId is not null ? step.FailureStepId : Next(step);
            int target = _sequence.Steps.FindIndex(s => s.Id == next);
            if (target <= i) return [];
            i = target;
        }
        return [];
    }

    internal static IReadOnlyList<ImageSetItemDefinition> TrialImages(MachineProjectDocument project, SequenceDefinition sequence, int lastIndex)
    {
        if (lastIndex < 0 || lastIndex >= sequence.Steps.Count) return [];
        var prefix = sequence.Steps.Take(lastIndex + 1).ToArray();
        if (prefix.Where(s => s.Action == SequenceStepAction.TriggerCamera).ToArray() is not [var trigger] ||
            prefix.TakeWhile(s => s != trigger).Any(s => s.Action == SequenceStepAction.BranchInspection) ||
            project.Devices.Where(d => d.Id == trigger.TargetId).ToArray() is not [var device] ||
            device.Kind != DeviceKind.Camera || device.Camera is not { ImageSetId.Length: > 0 } camera ||
            camera.IsHardwareTrigger || camera.NumericalInput is not null || camera.SingleImageSource is not null ||
            camera.Generator is not null || camera.ImageSetRunInput is not null || camera.ProductSampleViews is not null ||
            camera.PixelInspection is not null || camera.ApprovedHeightDeviationLimitMillimeters is not null ||
            camera.Inspection is { Provider: not CameraInspectionProvider.BuiltIn } ||
            MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device) ||
            project.ImageSets?.Where(s => s.Id == camera.ImageSetId).ToArray() is not [var set] ||
            set.Origin != ImageSetOrigin.Imported || set.Generation is not null || set.Generator is not null) return [];
        var items = set.GetRunItems(camera.ImageSetRunInput);
        if (items.Any(item => string.IsNullOrWhiteSpace(item.File) || item.File != Path.GetFileName(item.File) ||
            item.GenerationOutput is not null || item.GenId is not null || item.PixelFormat == "HeightMapFloat32LE") ||
            items.DistinctBy(item => item.File, StringComparer.OrdinalIgnoreCase).Count() != items.Count) return [];
        return items;
    }

    internal async Task<string> RunAsync(IRecipeDryRun runner, CancellationToken token) =>
        (await ExecuteAsync(runner, token).ConfigureAwait(false)).Text;

    internal async Task<(bool Completed, string Text)> ExecuteAsync(IRecipeDryRun runner, CancellationToken token)
    {
        var tick = _copy.Simulation.FixedStepMilliseconds;
        var limit = RecipeDryRunLimits.MaximumTicksFor(RecipeDryRunLimits.FullRecipeTimeBudget, tick);
        var last = _sequence.Steps[_last];
        var path = _path;
        var expectedNext = Next(last);
        VirtualCameraImageSetJudgment? selected = null;
        RecipeDryRunResult result;
        if (_camera is not null && _image is not null)
        {
            token.ThrowIfCancellationRequested();
            var set = _copy.ImageSets!.Single(s => s.Id == _camera.Camera!.ImageSetId);
            var input = new MachineProjectDocument
            {
                Devices = [_camera],
                ImageSets = [new() { Id = set.Id, Folder = set.Folder, Items = [_image] }]
            };
            if (ImageSetJudgmentPreparer.Prepare(input, _projectPath, recheckFiles: true).ToArray() is not [var judgment] ||
                judgment.Judgment.Outcome is not (VirtualCameraImageJudgmentOutcome.Pass or VirtualCameraImageJudgmentOutcome.Fail))
                return (false, Text("ImageInvalid"));
            selected = judgment with { TrialItemIndex = _imageIndex };
            bool failedInspection = selected.Judgment.Outcome == VirtualCameraImageJudgmentOutcome.Fail;
            if (failedInspection) path = _ngPath;
            if (path.Length == 0)
                return (false, Format("ImageRouteMismatch", failedInspection ? "NG" : "OK", ScreenNames.Step(_sequence, last.Id)));
            var expected = path.Select(index => _sequence.Steps[index].Id).Append(expectedNext).ToArray();
            result = await runner.RunThroughStepAsync(_copy, _sequence.Id, last.Id, limit, token,
                new RecipeRangeImage(_projectPath!, selected, expected)).ConfigureAwait(false);
        }
        else result = await runner.RunThroughStepAsync(_copy, _sequence.Id, last.Id, limit, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var traces = result.Timeline;
        if (result.Outcome != RecipeDryRunOutcome.RangeCompleted || result.FirstCheckpointMismatch is not null || result.FirstIssue is not null)
        {
            string? failed = result.FirstIssue?.StepId ?? result.FirstCheckpointMismatch?.StepId;
            int index = _sequence.Steps.FindIndex(step => step.Id == failed);
            if (index < 0) return (false, Text("Invalid"));
            string reason = result.Outcome == RecipeDryRunOutcome.LimitReached ? Text("Limit")
                : result.FirstCheckpointMismatch is not null ? Text("Mismatch")
                : result.FirstIssue?.Code == nameof(OpenVisionLab.Machine.Sequence.Runtime.SequenceExecutionErrorCode.StepTimedOut) ? Text("Timeout") : Text("Fault");
            return (false, Format(index < _first ? "PreparationFailed" : "RangeFailed", ScreenNames.Step(_sequence, failed!), reason));
        }
        if (result.SequenceId != _sequence.Id || !traces.Select(trace => trace.StepId).SequenceEqual(path.Select(i => _sequence.Steps[i].Id))
            || result.FinalSnapshot?.Sequences.FirstOrDefault(s => s.SequenceId == _sequence.Id)?.CurrentStepId != expectedNext)
            return (false, Text("RouteMismatch"));
        var final = traces[^1];
        var duration = (final.EndedTick - traces[Array.IndexOf(path, _first)].StartedTick) * tick / 1000d;
        var lines = new List<string> { Format("Done", Range, duration, final.EndedTick * tick / 1000d), ScreenNames.Step(_sequence, final.StepId) };
        if (_forced is bool forced) lines.Add(Format("ForcedPath", forced ? "OK" : "NG"));
        if (selected is not null)
        {
            var capture = traces.SelectMany(t => t.BoundarySnapshot.Cameras).LastOrDefault(c => c.Id == selected.CameraId && c.Result is not null);
            bool passed = selected.Judgment.Outcome == VirtualCameraImageJudgmentOutcome.Pass;
            if (capture?.Result is not { AcquisitionOrdinal: 1, ForcedDecision: false, FrameEvidence: { } frame } actual ||
                actual.ExternalResultEvidence is not null || actual.Decision != (passed ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail) ||
                frame.ImageSetItemIndex != _imageIndex || frame.ImageSetId != _camera!.Camera!.ImageSetId ||
                !string.Equals(frame.ContentSha256, selected.Sha256, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(frame.SourceRelativePath) != selected.File) return (false, Text("ImageInvalid"));
            lines.Add(Format("ImageResult", _imageIndex + 1, selected.File, passed ? "OK" : "NG"));
        }
        if (_forced.HasValue || selected is not null)
            lines.Add(string.Join(" → ", traces.Skip(Array.IndexOf(path, _first)).Select(t => ScreenNames.Step(_sequence, t.StepId))));
        AddState(lines, final.BoundarySnapshot);
        return (true, string.Join(Environment.NewLine, lines));
    }

    private void AddState(List<string> lines, SimulationSnapshot snapshot)
    {
        var step = _sequence.Steps[_last];
        if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.WaitSignal
            && snapshot.Signals.FirstOrDefault(signal => signal.Id == step.TargetId) is { } signal)
            lines.Add(ScreenNames.Signal(_copy, signal.Id) + " " + (signal.Value ? "ON" : "OFF"));
        if (step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone
            && snapshot.Axes.FirstOrDefault(axis => axis.Id == step.TargetId) is { } axis)
            lines.Add(Format("Position", ScreenNames.AxisName(_copy, axis.Id), axis.Position));
        if (snapshot.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == _sequence.UnitId) is { InstanceId.Length: > 0, X: { } x } slot)
            lines.Add(Format("Product", x + slot.PlacementX));
    }

    private static string Text(string key) => OpenVisionLanguageService.T("Sequence.Range." + key);
    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, Text(key), values);
}
