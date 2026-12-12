using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;

using OpenVisionLab.Machine.Simulation.Sequences;

namespace OpenVisionLab.Machine.Modules.Analysis.DryRun;

/// <summary>
/// Runs one authored connection step in an isolated instance of the production
/// fixed-step engine. The source project and the caller's engine are never changed.
/// </summary>
public sealed class DeterministicSequenceStepPreviewRunner : ISequenceStepPreview
{
    public const int DefaultMaximumTicks = RecipeDryRunLimits.StepPreviewMaximumTicks;
    private const string PreviewSequenceId = DeterministicSequenceStepPreviewCompiler.PreviewSequenceId;
    private const string PreviewStepId = DeterministicSequenceStepPreviewCompiler.PreviewStepId;
    private const string CompleteStepId = DeterministicSequenceStepPreviewCompiler.CompleteStepId;

    private static readonly HashSet<SequenceStepAction> SupportedActions =
    [
        SequenceStepAction.MoveAxis,
        SequenceStepAction.Wait,
        SequenceStepAction.Delay,
        SequenceStepAction.WaitAxisDone,
        SequenceStepAction.SetChannel,
        SequenceStepAction.SetSignal,
        SequenceStepAction.WaitSignal,
        SequenceStepAction.TriggerCamera,
        SequenceStepAction.WaitVisionResult
    ];

    public static bool Supports(SequenceStepAction action) => SupportedActions.Contains(action);

    bool ISequenceStepPreview.Supports(SequenceStepAction action) => Supports(action);

    public async Task<SequenceStepPreviewResult> RunAsync(
        MachineProjectDocument project,
        string sequenceId,
        string stepId,
        string componentId,
        int maximumTicks = DefaultMaximumTicks,
        CancellationToken cancellationToken = default,
        string? projectPath = null,
        IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments = null,
        Action<SimulationSnapshot>? onStarted = null,
        Action<SimulationSnapshot>? onStepSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (maximumTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumTicks));
        }

        var sourceSequence = project.Sequences.FirstOrDefault(sequence =>
            string.Equals(sequence.Id, sequenceId, StringComparison.Ordinal));
        var sourceStep = sourceSequence?.Steps.FirstOrDefault(step =>
            string.Equals(step.Id, stepId, StringComparison.Ordinal));
        if (sourceStep is null)
        {
            return Rejected(SequenceStepAction.None, string.Empty, maximumTicks,
                $"Sequence step '{sequenceId}/{stepId}' was not found.");
        }

        if (!Supports(sourceStep.Action))
        {
            return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                sourceStep.Action switch
                {
                    SequenceStepAction.BranchInspection => "An inspection branch needs this product's inspection result. Use a unit or full run.",
                    SequenceStepAction.EjectWorkpiece or SequenceStepAction.EjectUnitWorkpiece =>
                        "Ejection requires this product at the exit. Use Step Once in an active run.",
                    _ => $"Action '{sourceStep.Action}' is not supported by the isolated step trial."
                });
        }

        var fixedStepMilliseconds = project.Simulation?.FixedStepMilliseconds ?? 0;
        if (fixedStepMilliseconds <= 0)
        {
            return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                "Project fixed step must be positive.");
        }

        var fixedStep = TimeSpan.FromMilliseconds(fixedStepMilliseconds);
        var isVision = sourceStep.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult;
        var authoredCamera = isVision && project.Devices.Where(device => device?.Id == sourceStep.TargetId).Take(2).ToArray()
            is [{ Kind: DeviceKind.Camera } cameraDevice] ? cameraDevice : null;
        bool substituteLocalInspection = authoredCamera?.Camera?.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D;
        if (substituteLocalInspection && MachineProjectRuntimeCompiler.IsRegisteredHeightReference(authoredCamera!))
            return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                "A registered height reference requires a product-owned capture. Use a unit or full run.");

        var trialProject = project;
        if (substituteLocalInspection)
        {
            trialProject = CameraCaptureInputResolver.CreateStepTrialSampleProject(project, sourceStep.TargetId);
            trialProject.Devices.First(device => device.Kind == DeviceKind.Camera && device.Id == sourceStep.TargetId).Camera!.Inspection =
                new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn };
        }
        var projectCompilation = new MachineProjectRuntimeCompiler(fixedStep)
            .Compile(trialProject, projectPath, imageSetJudgments: imageSetJudgments);
        if (!projectCompilation.IsSuccess)
        {
            return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                string.Join("; ", projectCompilation.Errors.Select(error => error.Message)));
        }

        var sourceRuntime = projectCompilation.Configuration!;
        double? precedingTarget = null;
        string? captureRecipe = null;
        SequenceCaptureContext? sampleCapture = null;
        if (sourceStep.Action == SequenceStepAction.WaitAxisDone)
        {
            var compiledSequence = sourceRuntime.Sequences.Single(sequence => sequence.Id == sequenceId);
            precedingTarget = DeterministicSequenceStepPreviewCompiler.FindAxisWaitTarget(compiledSequence, sourceStep.Id, sourceStep.TargetId);
            if (precedingTarget is null)
                return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                    "Axis wait preview requires one unambiguous preceding move of the same axis.");
        }
        if (isVision)
        {
            var camera = sourceRuntime.Cameras.Single(item => item.Id == sourceStep.TargetId);
            var refusal = VisionRefusal(camera, sourceStep.Action);
            if (refusal is not null) return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks, refusal);

            if (sourceStep.Action == SequenceStepAction.WaitVisionResult)
            {
                var compiledSequence = sourceRuntime.Sequences.Single(sequence => sequence.Id == sequenceId);
                captureRecipe = DeterministicSequenceStepPreviewCompiler.FindInspectionCaptureRecipe(
                    compiledSequence, sourceStep.Id, sourceStep.TargetId);
                if (captureRecipe is null)
                    return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                        "Inspection trial requires an unambiguous preceding capture of the same camera.");
            }
            if (camera.NumericalInput is not null || camera.ImageGenerator?.MockSettings is not null)
                sampleCapture = new SequenceCaptureContext(substituteLocalInspection ? trialProject
                    : CameraCaptureInputResolver.CreateStepTrialSampleProject(project, camera.Id), [camera.Id]);
        }
        var previewCompilation = DeterministicSequenceStepPreviewCompiler.CompilePreview(
            sourceStep, sourceRuntime, componentId, precedingTarget, captureRecipe);
        if (!previewCompilation.IsSuccess)
        {
            return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                string.Join("; ", previewCompilation.Errors.Select(error => error.Message)));
        }

        var previewRuntime = new SimulationRuntimeConfiguration(
            sourceRuntime.Axes,
            sourceRuntime.Channels,
            [previewCompilation.Sequence!],
            sourceRuntime.Cameras,
            automaticRun: null,
            sourceRuntime.Layout,
            sourceRuntime.PickPlaceWorkpiece,
            sourceRuntime.TimeScale,
            sequenceCapture: sampleCapture);

        using var engine = new FixedStepSimulationEngine(new SimulationSettings { FixedStep = fixedStep });
        await engine.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var configure = await engine.EnqueueCommandAsync(
                new ConfigureRuntimeCommand(previewRuntime), cancellationToken).ConfigureAwait(false);
            if (!configure.IsAccepted)
            {
                return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                    $"Runtime configuration was rejected: {configure.Detail}");
            }

            var start = await engine.EnqueueCommandAsync(
                new StartSequenceCommand(PreviewSequenceId), cancellationToken).ConfigureAwait(false);
            if (!start.IsAccepted)
            {
                return Rejected(sourceStep.Action, sourceStep.TargetId, maximumTicks,
                    $"Sequence start was rejected: {start.Detail}");
            }
            onStarted?.Invoke(engine.CurrentSnapshot);

            long? completedAtTick = null;
            for (var tick = 1; tick <= maximumTicks; tick++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = await engine.EnqueueCommandAsync(
                    new StepCommand(), cancellationToken).ConfigureAwait(false);
                if (!step.IsAccepted)
                {
                    return new SequenceStepPreviewResult(
                        SequenceStepPreviewOutcome.Rejected,
                        sourceStep.Action,
                        sourceStep.TargetId,
                        tick - 1,
                        maximumTicks,
                        engine.CurrentSnapshot,
                        $"Fixed-step command was rejected: {step.Detail}");
                }

                var snapshot = engine.CurrentSnapshot;
                onStepSnapshot?.Invoke(snapshot);
                var camera = isVision ? snapshot.Cameras.Single(item => item.Id == sourceStep.TargetId) : null;
                var sequence = snapshot.Sequences.FirstOrDefault(candidate =>
                    string.Equals(candidate.SequenceId, PreviewSequenceId, StringComparison.Ordinal));
                if (sequence?.Status == SequenceExecutionStatus.Faulted || camera?.State == VirtualCameraState.Faulted)
                {
                    return new SequenceStepPreviewResult(
                        SequenceStepPreviewOutcome.Faulted,
                        sourceStep.Action,
                        sourceStep.TargetId,
                        tick,
                        maximumTicks,
                        snapshot,
                        sequence?.LastError?.Message ?? "The preview step faulted.")
                    { PreviousAxisTargetMm = precedingTarget, SimulationTime = tick * fixedStep };
                }

                if (sequence?.Status != SequenceExecutionStatus.Completed)
                {
                    continue;
                }

                completedAtTick ??= tick;
                var settledFault = GetSettlingFault(sourceStep, componentId, snapshot);
                if (settledFault is not null)
                {
                    return new SequenceStepPreviewResult(
                        SequenceStepPreviewOutcome.Faulted,
                        sourceStep.Action,
                        sourceStep.TargetId,
                        tick,
                        maximumTicks,
                        snapshot,
                        settledFault);
                }

                if (!HasSettled(sourceStep, componentId, snapshot, tick, completedAtTick.Value))
                {
                    continue;
                }

                if (camera is not null && camera.State != VirtualCameraState.FrameReady)
                    continue;
                if (camera is not null && (camera.Result?.FrameEvidence is null
                    || sourceStep.Action == SequenceStepAction.WaitVisionResult && camera.Result.InspectionEvidence is null))
                    return new SequenceStepPreviewResult(SequenceStepPreviewOutcome.Faulted, sourceStep.Action, sourceStep.TargetId,
                        tick, maximumTicks, snapshot, "The configured input produced no measured image or inspection result.")
                    { SimulationTime = tick * fixedStep };

                return new SequenceStepPreviewResult(
                    SequenceStepPreviewOutcome.Completed,
                    sourceStep.Action,
                    sourceStep.TargetId,
                    tick,
                    maximumTicks,
                    snapshot,
                    "The isolated fixed-step preview completed.")
                {
                    PreviousAxisTargetMm = precedingTarget, SimulationTime = tick * fixedStep, Acquisition = camera?.Result,
                    UsedLocalInspection = substituteLocalInspection && camera?.Result?.InspectionEvidence is not null
                };
            }

            return new SequenceStepPreviewResult(
                SequenceStepPreviewOutcome.LimitReached,
                sourceStep.Action,
                sourceStep.TargetId,
                maximumTicks,
                maximumTicks,
                engine.CurrentSnapshot,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Preview stopped at the hard limit of {0} ticks ({1:0.###} s).",
                    maximumTicks,
                    maximumTicks * fixedStep.TotalSeconds))
            { PreviousAxisTargetMm = precedingTarget, SimulationTime = maximumTicks * fixedStep };
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static string? VisionRefusal(VirtualCameraConfiguration camera, SequenceStepAction action)
    {
        var provider = camera.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn;
        if (provider == CameraInspectionProvider.None && action == SequenceStepAction.WaitVisionResult)
            return "This camera is configured for capture without judgment.";
        if (camera.ScanAxisId is not null || camera.ScanConveyorId is not null
            || camera.TriggerInputChannelId is not null || camera.StrobeLightChannelId is not null)
            return "This camera requires its authored scan or hardware trigger. Use a unit or full run.";
        if (camera.ImageGenerator is { MockSettings: null })
            return "The configured external image generator is not armed for isolated step trials.";
        var numerical = camera.NumericalInput ?? camera.ImageGenerator?.MockSettings;
        if (numerical is { InputKind: NumericalCameraInputKind.Image2D or NumericalCameraInputKind.HeightMap3D })
            return null;
        if (camera.ImageSet is { } set && set.Items[0] is { Source.PixelFormat: "Gray8", Judgment: { } judgment }
            && judgment.Outcome != VirtualCameraImageJudgmentOutcome.NotMeasurable)
            return null;
        return "Isolated trial needs a local numerical 2D image or height map, or an available, measurable Gray8 image.";
    }

    private static bool HasSettled(
        SequenceStepDefinition source,
        string componentId,
        SimulationSnapshot snapshot,
        long tick,
        long completedAtTick)
    {
        if (source.Action == SequenceStepAction.MoveAxis)
        {
            var axis = snapshot.Axes.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, source.TargetId, StringComparison.Ordinal));
            return axis is not null && axis.State != AxisState.Moving;
        }

        if (source.Action is not (SequenceStepAction.SetSignal or SequenceStepAction.SetChannel))
        {
            return true;
        }

        // Outputs are consumed by equipment on the following fixed tick.
        if (tick <= completedAtTick)
        {
            return false;
        }

        var component = snapshot.LayoutComponents.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, componentId, StringComparison.Ordinal));
        return component?.CylinderState is not (
            PneumaticCylinderState.Extending or PneumaticCylinderState.Retracting);
    }

    private static string? GetSettlingFault(
        SequenceStepDefinition source,
        string componentId,
        SimulationSnapshot snapshot)
    {
        if (source.Action == SequenceStepAction.MoveAxis)
        {
            var axis = snapshot.Axes.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, source.TargetId, StringComparison.Ordinal));
            if (axis is null)
            {
                return $"Axis '{source.TargetId}' was absent from the preview snapshot.";
            }

            if (axis.State is AxisState.Error or AxisState.Limited)
            {
                return $"Axis '{source.TargetId}' settled in state '{axis.State}'.";
            }
        }

        var component = snapshot.LayoutComponents.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, componentId, StringComparison.Ordinal));
        return component?.CylinderState == PneumaticCylinderState.Fault
            ? $"Cylinder '{componentId}' entered the fault state."
            : null;
    }

    private static SequenceStepPreviewResult Rejected(
        SequenceStepAction action,
        string targetId,
        int maximumTicks,
        string detail) =>
        new(
            SequenceStepPreviewOutcome.Rejected,
            action,
            targetId,
            0,
            maximumTicks,
            null,
            detail);
}
