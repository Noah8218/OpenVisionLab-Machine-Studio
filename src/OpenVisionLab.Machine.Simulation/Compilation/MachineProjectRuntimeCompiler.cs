using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Simulation.Compilation;

public enum MachineProjectRuntimeCompilationErrorCode
{
    ProjectRequired,
    ProjectContractInvalid,
    FixedStepMismatch,
    AxisIdRequired,
    DuplicateAxisId,
    AxisConfigurationInvalid,
    SignalConfigurationInvalid,
    CameraKindMismatch,
    CameraIdRequired,
    DuplicateCameraId,
    CameraDecisionInvalid,
    CameraLegacyValueInvalid,
    CameraDelayInvalid,
    DuplicateSequenceId,
    SequenceCompilationFailed,
    SubsequenceCompositionInvalid,
    LayoutValidationFailed,
    ActiveLayoutIdInvalid,
    ActiveLayoutRequired,
    ActiveLayoutNotFound,
    LayoutTargetOutsideActiveLayout,
    SensorDelayInvalid,
    CylinderTimingInvalid,
    LoadLockConfigurationInvalid,
    WaferHandlerConfigurationInvalid,
    InspectionSortRouterConfigurationInvalid,
    InspectionHandoffConfigurationInvalid,
    OhtHandoffConfigurationInvalid,
    PrealignerConfigurationInvalid,
    LayoutRuntimeInvalid,
    AutomaticSequenceIdRequired,
    AutomaticSequenceNotFound,
    AutomaticStartInputInvalid,
    AutomaticStartInputNotFound,
    AutomaticStartInputKindInvalid,
    AutomaticRepeatDelayInvalid,
    PickPlaceWorkpieceInvalid,
    RuntimeConfigurationInvalid,
    UnexpectedFailure,
    TimeScaleInvalid,
    DeviceIdRequired,
    DuplicateDeviceId,
    IndexTableConfigurationInvalid,
    RobotConfigurationInvalid,
    CameraSampleUnavailable,
    CameraSampleMismatch
}

public sealed record MachineProjectRuntimeCompilationError(
    MachineProjectRuntimeCompilationErrorCode Code,
    string? TargetId,
    string Message)
{
    public string? AssetFile { get; init; }

    public bool IsSampleLibraryError => Code is MachineProjectRuntimeCompilationErrorCode.CameraSampleUnavailable
        or MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch;
}

/// <summary>
/// Typed, deterministically ordered result of compiling one authored machine
/// project into the UI-neutral simulation runtime contract.
/// </summary>
public sealed class MachineProjectRuntimeCompilationResult
{
    internal MachineProjectRuntimeCompilationResult(
        SimulationRuntimeConfiguration? configuration,
        IEnumerable<MachineProjectRuntimeCompilationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        Configuration = configuration;
        Errors = new ReadOnlyCollection<MachineProjectRuntimeCompilationError>(
            errors
                .Distinct()
                .OrderBy(error => error.Code)
                .ThenBy(error => error.TargetId ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(error => error.Message, StringComparer.Ordinal)
                .ToArray());
    }

    public bool IsSuccess => Configuration is not null && Errors.Count == 0;
    public SimulationRuntimeConfiguration? Configuration { get; }
    public ReadOnlyCollection<MachineProjectRuntimeCompilationError> Errors { get; }
}

/// <summary>
/// Converts persisted project definitions into one validated runtime
/// configuration without referencing WPF, a ViewModel, or the running engine.
/// </summary>
public sealed class MachineProjectRuntimeCompiler
{
    private readonly TimeSpan _fixedStep;
    private readonly FixedStepDelayConverter _delayConverter;
    private readonly MachineProjectRuntimeAxisCompiler _axisCompiler;
    private readonly MachineProjectRuntimeCameraCompiler _cameraCompiler;
    private readonly MachineProjectRuntimeLayoutCompiler _layoutCompiler;
    private readonly MachineProjectRuntimeSequenceCompiler _sequenceCompiler = new();
    private readonly MachineProjectRuntimeAutomaticRunCompiler _automaticRunCompiler;

    public MachineProjectRuntimeCompiler(TimeSpan fixedStep)
    {
        if (fixedStep <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fixedStep),
                fixedStep,
                "The runtime fixed step must be positive.");
        }

        _fixedStep = fixedStep;
        _delayConverter = new FixedStepDelayConverter(fixedStep);
        _axisCompiler = new MachineProjectRuntimeAxisCompiler();
        _cameraCompiler = new MachineProjectRuntimeCameraCompiler(_delayConverter);
        _layoutCompiler = new MachineProjectRuntimeLayoutCompiler(_delayConverter);
        _automaticRunCompiler = new MachineProjectRuntimeAutomaticRunCompiler(_delayConverter);
    }

    public MachineProjectRuntimeCompilationResult Compile(MachineProjectDocument? project, string? projectPath = null, string? buildIdentity = null, IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments = null, bool mockGenerator = false) =>
        Compile(project, projectPath, buildIdentity, imageSetJudgments, mockGenerator, readHeightReference: null);

    public MachineProjectRuntimeCompilationResult Compile(MachineProjectDocument? project, string? projectPath, string? buildIdentity,
        IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments, bool mockGenerator, Func<string, int, byte[]>? readHeightReference,
        MachineProjectDocument? recordedProject = null, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null)
    {
        if (project is null)
        {
            return Failure(Error(
                MachineProjectRuntimeCompilationErrorCode.ProjectRequired,
                null,
                "A machine project is required."));
        }

        try
        {
            return CompileCore(project, projectPath, buildIdentity, imageSetJudgments, mockGenerator, readHeightReference, recordedProject ?? project, readGeneratedRaster);
        }
        catch (Exception exception)
        {
            return Failure(Error(
                MachineProjectRuntimeCompilationErrorCode.UnexpectedFailure,
                string.IsNullOrWhiteSpace(project.Id) ? null : project.Id,
                $"Project runtime compilation failed: {exception.Message}"));
        }
    }

    public static bool IsRegisteredHeightReference(DeviceDefinition device) => device.Properties?.Keys.Any(key => key.StartsWith("heightReference.", StringComparison.Ordinal)) == true;

    // recordedProject는 실행 기록의 "당시 설정"으로 남길 문서다. 저장 이미지 재실행은 카메라 입력만 바꾼 사본을 컴파일하고 레시피 원본을 기록한다.
    private MachineProjectRuntimeCompilationResult CompileCore(MachineProjectDocument project, string? projectPath, string? buildIdentity, IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments, bool mockGenerator, Func<string, int, byte[]>? readHeightReference,
        MachineProjectDocument recordedProject, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster)
    {
        var errors = new List<MachineProjectRuntimeCompilationError>();
        if (!TryGetProjectCollections(
                project,
                errors,
                out SimulationDefinition? simulation,
                out IReadOnlyList<VirtualAxisDefinition>? axisDefinitions,
                out IReadOnlyList<DeviceDefinition>? deviceDefinitions,
                out IReadOnlyList<ChannelDefinition>? channelDefinitions,
                out IReadOnlyList<SequenceDefinition>? sequenceDefinitions,
                out IReadOnlyList<MachineLayoutDefinition>? layoutDefinitions))
        {
            return Failure(errors);
        }

        TimeSpan projectFixedStep = TimeSpan.FromMilliseconds(simulation!.FixedStepMilliseconds);
        if (projectFixedStep != _fixedStep)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.FixedStepMismatch,
                "simulation.fixedStepMilliseconds",
                $"Project fixed step {simulation.FixedStepMilliseconds} ms does not match runtime fixed step {_fixedStep.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture)} ms."));
            return Failure(errors);
        }
        if (!double.IsFinite(simulation.DefaultTimeScale)
            || simulation.DefaultTimeScale < 0.1
            || simulation.DefaultTimeScale > 10.0)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.TimeScaleInvalid,
                "simulation.defaultTimeScale",
                "Project default time scale must be finite and between 0.1 and 10.0 inclusive."));
            return Failure(errors);
        }

        IReadOnlyList<AxisConfiguration> axes = _axisCompiler.Compile(axisDefinitions!, errors);
        IReadOnlyList<VirtualCameraConfiguration> cameras = _cameraCompiler.Compile(deviceDefinitions!, errors, axes.Select(axis => axis.Id), project.ImageSets,
            imageSetJudgments, project: project, mockGenerator: mockGenerator, readHeightReference: readHeightReference, readGeneratedRaster: readGeneratedRaster);
        IReadOnlyDictionary<string, ChannelKind>? channelKinds = BuildSignalContract(
            channelDefinitions!,
            errors);

        ValidateDeviceIdentity(deviceDefinitions!, errors);
        if (errors.Any(error => error.Code is
                MachineProjectRuntimeCompilationErrorCode.DeviceIdRequired or
                MachineProjectRuntimeCompilationErrorCode.DuplicateDeviceId))
        {
            return Failure(errors);
        }

        MachineLayoutRuntimeConfiguration? layout = _layoutCompiler.Compile(
            project,
            layoutDefinitions!,
            channelKinds,
            errors);

        if (errors.Count == 0 && (project.Devices.Any(device => device.Camera?.CaptureSpotCount == 6)
            || project.Layouts.SelectMany(item => item.Components).Any(part => part.MaterialSlots is not null)))
            foreach (var unit in project.Stations.SelectMany(station => station.Units))
                foreach (var note in UnitSequenceGenerator.Generate(project, unit.Id).Notes ?? [])
                    if (note.Key == "Vision.SixSpotInvalid" || note.Key == "MaterialSlots.InvalidProfile" && unit.SequenceGeneration?.Enabled == true)
                        errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, note.Arguments.FirstOrDefault() ?? unit.Id,
                            note.Key == "Vision.SixSpotInvalid" ? "Six capture positions require distinct reachable coordinates on perpendicular X and Y axes."
                                : string.Join(" · ", note.Arguments)));

        IReadOnlyList<CompiledSequence> sequences = Array.Empty<CompiledSequence>();
        if (!HasErrorsInDependencies(errors))
        {
            sequences = _sequenceCompiler.Compile(
                sequenceDefinitions!,
                channelKinds!,
                axes,
                cameras,
                layout?.Components
                    .OfType<WorkpieceRuntimeConfiguration>()
                    .Select(component => component.Id)
                    ?? Enumerable.Empty<string>(),
                errors,
                project.Stations.Where(station => station is not null).SelectMany(station => station.Units ?? []).Where(unit => unit is not null).ToArray(),
                layout?.Components.OfType<ConveyorRuntimeConfiguration>().Select(component => component.Id),
                project.MaterialFlow.Enabled ? project.MaterialFlow.TotalFeedCount : null,
                project.Layouts.FirstOrDefault(candidate => candidate.Id == layout?.Id)?.Components
                    .Where(component => component.Kind == LayoutComponentKind.ExitPosition && component.UnitId is not null)
                    .GroupBy(component => component.Id, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First().UnitId!, StringComparer.Ordinal),
                project.MaterialFlow.Enabled ? null : project.MaterialFlow.TotalFeedCount,
                project.Devices.Where(device => device?.Conveyor is not null).Select(device => device.Conveyor!.RunCommandChannelId),
                project.Layouts.FirstOrDefault(candidate => candidate.Id == layout?.Id)?.Components
                    .Where(component => component.Kind == LayoutComponentKind.FeedPosition && component.UnitId is not null
                        && (component.MaterialSlots is not null
                            || layout!.Components.OfType<ConveyorRuntimeConfiguration>().Any(conveyor => conveyor.Id == component.MaterialConveyorId)))
                    .GroupBy(component => component.Id, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First().UnitId!, StringComparer.Ordinal));
        }

        AutomaticRunConfiguration? automaticRun = _automaticRunCompiler.Compile(
            simulation.AutomaticRun,
            sequences,
            channelKinds,
            errors);
        PickPlaceWorkpieceRuntimeConfiguration? pickPlaceWorkpiece = DeviceRuntimes.Equipment?.CompilePickPlace(
            simulation.PickPlaceWorkpiece,
            axes,
            channelKinds,
            errors);

        if (project.MaterialFlow.TotalFeedCount is { } targetCount)
        {
            if (targetCount is < 1 or > 100 || project.MaterialFlow.Enabled
                && !project.Sequences.Any(sequence => sequence.UnitId is not null && sequence.Steps.Any(step => step.Action == SequenceStepAction.FeedUnitWorkpiece)))
                errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, "materialFlow.totalFeedCount", "Total supply requires enabled unit material flow, a feed step and a count from 1 to 100."));
            if (automaticRun is not null) automaticRun = automaticRun with { Repeat = false, RepeatDelayMilliseconds = 0 };
        }
        if (project.MaterialFlow.NgSampleRule is { } ngSampleRule && (!Enum.IsDefined(ngSampleRule) || ngSampleRule != NgSampleRule.None && (!project.MaterialFlow.Enabled
            || !project.Sequences.Any(sequence => sequence.UnitId is not null && sequence.Steps.Any(step => step.Action == SequenceStepAction.FeedUnitWorkpiece)))))
            errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, "materialFlow.ngSampleRule", "NG sample rule requires enabled unit material flow and a feed step."));
        var materialPositions = project.Layouts.FirstOrDefault(candidate => candidate.Id == layout?.Id)?.Components
            .Where(component => component.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition).ToArray() ?? [];
        var fixedJigRobotUnits = layout?.UnitCarrierAnchors.Where(anchor => anchor.IsStationaryJig).Select(anchor => anchor.UnitId).ToHashSet(StringComparer.Ordinal);
        if (!DeviceRuntimes.HasEquipment && fixedJigRobotUnits is not null)
        {
            // A saved stationary jig may have an exit without a conveyor. The module normally supplies its carrier anchor.
            var parts = project.Layouts.FirstOrDefault(candidate => candidate.Id == layout?.Id)?.Components ?? [];
            foreach (var unit in project.Stations.SelectMany(station => station.Units).Where(unit => unit.FixedJigEnabled == true))
                if (parts.Any(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.Robot))
                    fixedJigRobotUnits.Add(unit.Id);
        }
        if (project.MaterialFlow.Enabled)
            foreach (var exit in materialPositions.Where(position => position.Kind == LayoutComponentKind.ExitPosition && string.IsNullOrWhiteSpace(position.MaterialRoute)))
                errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, exit.Id, "Exit position has no route policy."));
        if (project.MaterialFlow.Enabled && materialPositions.Any(position => string.IsNullOrEmpty(position.UnitId)
            || string.IsNullOrEmpty(position.MaterialConveyorId)
                && position.MaterialSlots is null
                && !(position.Kind == LayoutComponentKind.ExitPosition && fixedJigRobotUnits?.Contains(position.UnitId) == true))
            || project.MaterialFlow.Enabled && materialPositions.GroupBy(position => (position.UnitId, position.Kind, position.MaterialRoute)).Any(group => group.Count() > 1
                && (group.Key.Kind == LayoutComponentKind.FeedPosition
                    ? group.Any(position => position.MaterialSlots is null && layout?.Components.OfType<ConveyorRuntimeConfiguration>().Any(conveyor => conveyor.Id == position.MaterialConveyorId) != true)
                    : project.Sequences.Any(sequence => sequence.UnitId == group.Key.UnitId && sequence.Steps.Any(step => step.Action == SequenceStepAction.EjectUnitWorkpiece && step.TargetId == sequence.UnitId)))))
            errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, "materialPositions", "Apply the unit, conveyor and exit route settings before starting material flow."));

        var materialHandlingRequirement = MaterialFlowRuntimeProviders.GetRequirement(project, layout?.Id);
        bool independentFeed = MaterialFlowRuntimeProviders.Factory?.ValidateIndependentFeed(project, layout?.Id, cameras, sequences, errors) == true;
        if (errors.Count > 0)
        {
            return Failure(errors);
        }

        try
        {
            var material = CreateUnitMaterialFlowConfiguration(project, layout, independentFeed);
            foreach (var sender in sequences.SelectMany(sequence => sequence.Steps).OfType<UnitOperationStep>()
                .Where(step => step.WaitForHandoffAcknowledgement))
            {
                if (MaterialFlowRuntimeProviders.IsAvailable && !UnitMaterialFlowConfiguration.CanDeclareHandoffAcknowledgement(material, sequences, sender))
                    errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, sender.Id,
                        "Handoff acknowledgement requires a matching receive step for this destination and material position."));
            }
            foreach (var sequence in project.Sequences)
            {
                foreach (var step in sequence.Steps.Where(step =>
                    step.Action == SequenceStepAction.EjectUnitWorkpiece && step.Parameter == "uninspected"))
                {
                    if (material is not { Enabled: true } ||
                        material.InspectionCameraIds.Values.Any(ids => ids.Count != 0) ||
                        material.Positions?.Any(exit => exit.IsExit && exit.Id == step.TargetId &&
                            exit.UnitId == sequence.UnitId && exit.Route == "COMMON") != true)
                        errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid, step.Id,
                            "Uninspected ejection requires enabled material flow, a named COMMON exit and no required camera results."));
                }
            }
            if (errors.Count > 0) return Failure(errors);

            var configuration = new SimulationRuntimeConfiguration(
                axes,
                channelDefinitions!,
                sequences,
                cameras,
                automaticRun,
                layout,
                pickPlaceWorkpiece,
                simulation.DefaultTimeScale,
                material,
                CreateSequenceCaptureContext(project, layout?.Id, cameras))
            {
                RunRecording = new(project.Id, project.Name, new ProjectDocumentStore().Serialize(recordedProject), buildIdentity, projectPath)
                {
                    SortDeadlines = project.SortDeadlines?.Where(rule => rule.HasTarget(project)).ToArray()
                },
                ExecutionConditionProject = recordedProject,
                MaterialHandlingRequirement = materialHandlingRequirement,
                RequiresTransferModule = DeviceRuntimes.RequiresTransferModule(project),
                OwnedHeightInspection = AcquisitionRuntime.IsAvailable && OwnedHeightInspectionRoute.Resolve(project) is { Count: > 0 } routes ? (project.Schema, routes) : null,
                SequenceSignalConnections = SequenceSignalConnectionCompiler.Compile(project, layout?.Id, sequences, channelKinds!)
            };
            return new MachineProjectRuntimeCompilationResult(configuration, Array.Empty<MachineProjectRuntimeCompilationError>());
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Failure(Error(
                MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid,
                string.IsNullOrWhiteSpace(project.Id) ? null : project.Id,
                $"Runtime configuration is invalid: {exception.Message}"));
        }
    }

    // 명시한 고정 2D는 소유 제품을 사용한다. 이전 장착·컨베이어 스캔 카메라는 별도 기존 경로를 유지한다.
    private static SequenceCaptureContext? CreateSequenceCaptureContext(MachineProjectDocument project, string? activeLayoutId, IReadOnlyList<VirtualCameraConfiguration> cameras)
    {
        var numericalIds = cameras.Where(camera => camera.NumericalInput is not null && camera.ImageSet is null && camera.ImageGenerator is null).Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);
        var activeComponents = project.Layouts.FirstOrDefault(layout => layout.Id == activeLayoutId)?.Components;
        var markedForScan = AcquisitionRuntime.IsAvailable ? project.Devices.Where(HardwareLineScanProfile.IsEnabled).ToArray() : [];
        foreach (var device in markedForScan)
        {
            var matches = activeComponents?.Where(component => component.Kind == LayoutComponentKind.Camera &&
                component.BehaviorBindingId == device.Id).ToArray() ?? [];
            var config = cameras.FirstOrDefault(camera => camera.Id == device.Id);
            if (CameraCaptureInputResolver.RequestsOwnedScene(device) || config is null ||
                AcquisitionRuntime.Provider?.MatchesProfile(config) != true || matches.Length != 1 ||
                !string.IsNullOrEmpty(matches[0].MountedOnComponentId))
                throw new ArgumentException($"Camera '{device.Id}' physicalHardware requires its exclusive fixed belt-scan profile.");
        }
        var ownedIds = project.Devices.Where(CameraCaptureInputResolver.RequestsOwnedScene).Select(device =>
        {
            var definition = device.Camera;
            var bound = activeComponents?.Where(component => component.Kind == LayoutComponentKind.Camera &&
                component.BehaviorBindingId == device.Id).ToArray() ?? [];
            if (device.Kind != DeviceKind.Camera || !numericalIds.Contains(device.Id) ||
                definition is not { NumericalInput.InputKind: NumericalCameraInputKind.Image2D, Geometry: not null,
                    ScanLength: null, SingleImageSource: null, ImageSetId: null, Generator: null } ||
                definition.Geometry.AxisId is not null || definition.NumericalInput.AxisId is not null ||
                bound.Length != 1 || !string.IsNullOrEmpty(bound[0].MountedOnComponentId))
                throw new ArgumentException($"Camera '{device.Id}' ownedScene requires one active-layout fixed numerical area 2D camera.");
            return device.Id;
        }).ToArray();
        var mountedIds = activeComponents?
            .Where(component => component.Kind == LayoutComponentKind.Camera && component.BehaviorBindingId is { } id && numericalIds.Contains(id)
                && (!string.IsNullOrEmpty(component.MountedOnComponentId) || MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, id) is { Problem: ScanConveyorProblem.None, ScanAxisId: null, ConveyorComponentId: not null }))
            .Select(component => component.BehaviorBindingId!).ToArray() ?? [];
        var jigIds = project.MaterialFlow.Enabled && activeComponents is not null
            ? (from unit in project.Stations.SelectMany(station => station.Units)
               where !project.Stations.SelectMany(station => station.Units).Any(other => other.ReceiveFromUnitId == unit.Id)
               from part in activeComponents
               where part.Kind == LayoutComponentKind.Camera && part.UnitId == unit.Id
                   && part.BehaviorBindingId is not null && numericalIds.Contains(part.BehaviorBindingId)
               let camera = project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera
               where camera is { CaptureSpotCount: 2 or 4 or 6 or 9 }
                   && UnitSequenceGenerator.MovingJigStage(activeComponents, unit, part, camera) is not null
               select part.BehaviorBindingId!).ToArray() : [];
        var activeLayout = project.Layouts.FirstOrDefault(layout => layout.Id == activeLayoutId);
        var scanJigIds = activeLayout?.Components.Where(part => part.Kind == LayoutComponentKind.Camera
            && part.BehaviorBindingId is { } id && numericalIds.Contains(id)
            && MachineProjectRuntimeCameraCompiler.ResolveGeneratedScanJig(project, activeLayout, part) is not null)
            .Select(part => part.BehaviorBindingId!).ToArray() ?? [];
        if (markedForScan.Any(device => !mountedIds.Contains(device.Id)))
            throw new ArgumentException("physicalHardware requires a resolved conveyor scan in the active layout.");
        var fixedJigBoundaryIds = activeComponents is not null
            ? (from unit in project.Stations.SelectMany(station => station.Units)
               where unit.FixedJigEnabled == true && unit.SequenceGeneration?.Baseline is { Count: > 0 }
               let authored = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id)
               where authored is not null
               from note in UnitSequenceGenerator.Generate(project, unit.Id).Notes ?? []
               where note is { Key: "R5Z61.OutOfView", Arguments.Count: > 1 }
               let cameraId = activeComponents.FirstOrDefault(part => part.Id == note.Arguments[1])?.BehaviorBindingId
               where cameraId is not null && numericalIds.Contains(cameraId)
               where unit.SequenceGeneration!.Baseline.Any(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == cameraId
                   && authored.Steps.Any(actual => actual.Id == step.Id && actual.Action == step.Action && actual.TargetId == step.TargetId))
               select cameraId!).ToArray() : [];
        var fixedJigRobotIds = project.Stations.SelectMany(station => station.Units)
            .Select(unit => UnitSequenceGenerator.FindGeneratedFixedJigRobot(project, unit.Id)?.Camera.BehaviorBindingId)
            .OfType<string>().Where(numericalIds.Contains).ToArray();
        var materialPoseIds = project.MaterialFlow.Enabled && activeComponents is not null
            ? activeComponents.Where(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId is { } id
                && numericalIds.Contains(id) && project.Stations.SelectMany(station => station.Units)
                    .Any(unit => unit.Id == part.UnitId && (mountedIds.Contains(id)
                        || UnitSequenceGenerator.FindGeneratedFixedJigRobot(project, unit.Id) is not null
                        || activeComponents.Any(position => position.MaterialSlots is not null
                            && (position.UnitId == unit.Id || position.MaterialSlots.ReceivingUnitId == unit.Id)))))
                .Select(part => part.BehaviorBindingId!).ToArray() : [];
        if (mountedIds.Length == 0 && ownedIds.Length == 0 && jigIds.Length == 0 && scanJigIds.Length == 0
            && fixedJigBoundaryIds.Length == 0 && fixedJigRobotIds.Length == 0 && materialPoseIds.Length == 0) return null;
        var store = new ProjectDocumentStore();
        var captureProject = store.Load(store.Serialize(project));
        captureProject.Simulation.ActiveLayoutId = activeLayoutId;
        var unitPoseIds = fixedJigBoundaryIds.Concat(fixedJigRobotIds).Concat(scanJigIds).Concat(materialPoseIds).ToArray();
        if (unitPoseIds.Length > 0) CameraCaptureInputResolver.MarkSequenceUnitPoseCameras(captureProject, unitPoseIds);
        return new SequenceCaptureContext(captureProject, mountedIds.Concat(ownedIds).Concat(jigIds).Concat(unitPoseIds));
    }

    private static UnitMaterialFlowConfiguration? CreateUnitMaterialFlowConfiguration(MachineProjectDocument project, MachineLayoutRuntimeConfiguration? layout, bool independentFeed)
    {
        string? activeLayoutId = layout?.Id;
        var activeComponents = project.Layouts.FirstOrDefault(candidate => candidate.Id == activeLayoutId)?.Components;
        var ownedSequences = project.Sequences.Where(sequence => sequence.UnitId is not null).ToArray();
        if (ownedSequences.Length == 0 && !project.MaterialFlow.Enabled) return null;
        // 검사 안 함(None) 카메라는 판정을 남기지 않으므로 필수 검사 목록에서 뺀다. 넣으면 배출이 영원히 막힌다. TargetId는 디바이스 Id.
        var noJudgmentCameraIds = project.Devices.Where(device => device.Camera?.Inspection?.Provider == CameraInspectionProvider.None).Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        var cameraIds = ownedSequences.ToDictionary(sequence => sequence.UnitId!, sequence => (IReadOnlyList<string>)sequence.Steps
            .Where(step => step.Action == SequenceStepAction.CorrectPose || step.Action == SequenceStepAction.WaitVisionResult && !noJudgmentCameraIds.Contains(step.TargetId))
            .Select(step => step.TargetId).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var conveyors = project.Layouts.FirstOrDefault(layout => layout.Id == activeLayoutId)?.Components
            .Where(component => component.Kind == LayoutComponentKind.Conveyor && component.UnitId is not null)
            .ToDictionary(component => component.Id, component => component.UnitId!, StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var stationaryJigs = layout?.UnitCarrierAnchors.Where(anchor => anchor.IsStationaryJig)
            .ToDictionary(anchor => anchor.UnitId, anchor => anchor.ConveyorComponentId, StringComparer.Ordinal);
        var positions = project.Layouts.FirstOrDefault(candidate => candidate.Id == activeLayoutId)?.Components
            .Where(component => component.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition && component.UnitId is not null)
            .Select(component => (Component: component, Carrier: component.MaterialConveyorId ??
                (component.Kind == LayoutComponentKind.ExitPosition ? stationaryJigs?.GetValueOrDefault(component.UnitId!) : null)))
            .Where(item => item.Carrier is not null || item.Component.MaterialSlots is not null)
            .Select(item => new UnitMaterialPositionConfiguration(item.Component.UnitId!, item.Component.Kind == LayoutComponentKind.ExitPosition,
                item.Carrier ?? item.Component.Id, item.Component.MaterialRoute, item.Component.Name, item.Component.Id, item.Component.Transform.X,
                item.Component.Transform.Y, item.Component.Size.Width, item.Component.Size.Height)
            {
                Slots = item.Component.MaterialSlots,
                RotationDegrees = item.Component.Transform.RotationDegrees
            }).ToArray();
        return new UnitMaterialFlowConfiguration(project.MaterialFlow.Enabled, project.MaterialFlow.WorkpieceName,
            project.MaterialFlow.OkRoute, project.MaterialFlow.NgRoute, project.Stations.SelectMany(station => station.Units).Select(unit => unit.Id).ToArray(), cameraIds, conveyors,
            project.MaterialFlow.TotalFeedCount, positions,
            NgSampleRule: project.MaterialFlow.NgSampleRule ?? NgSampleRule.None,
            Pushers: activeComponents?.Select(component => CreateUnitMaterialPusherConfiguration(project, component, activeComponents, layout))
                .OfType<UnitMaterialPusherConfiguration>().ToArray(),
            NgCameraId: project.MaterialFlow.NgCameraId,
            IndependentFeed: independentFeed,
            SampleByWholeRunOrdinal: independentFeed && project.Devices.Any(device =>
                device.Properties?.GetValueOrDefault(MaterialFlowRuntimeProviders.SampleOrderKey) == MaterialFlowRuntimeProviders.WholeRunOrdinal))
        {
            Footprints = layout?.UnitCarrierAnchors.ToDictionary(anchor => anchor.UnitId, anchor => anchor.Footprint, StringComparer.Ordinal),
            SingleSupplyUnitIds = stationaryJigs?.Keys.ToFrozenSet(StringComparer.Ordinal),
            TableSupplyUnitIds = layout?.IndexTables.SelectMany(table => table.FeedUnitIds ?? []).ToFrozenSet(StringComparer.Ordinal)
        };
    }

    internal static UnitMaterialPusherConfiguration? CreateUnitMaterialPusherConfiguration(MachineProjectDocument project,
        LayoutComponentDefinition component, IReadOnlyList<LayoutComponentDefinition> components, MachineLayoutRuntimeConfiguration? layout = null)
    {
        if (component is not { Kind: LayoutComponentKind.PneumaticCylinder, UnitId: { } unitId, MountedOnComponentId: null }
            || project.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId) is not { Cylinder: { } cylinder } device
            || string.IsNullOrEmpty(cylinder.ExtendCommandChannelId)) return null;

        var configuration = new UnitMaterialPusherConfiguration(unitId, cylinder.ExtendCommandChannelId, component.Transform.X,
            component.Transform.Y, device.Id, layout?.MaterialPushers.FirstOrDefault(pusher => pusher.ComponentId == component.Id)?.ExitId)
            { RetractedChannelId = cylinder.RetractedSensorChannelId };
        if (component.Preset == "pusher" || device.Properties?.ContainsKey("materialPushExitId") == true) return configuration;

        // 일반 실린더는 NG 푸셔로 지정한 스텝, 프리셋 없는 옛 레시피는 전진 → 끝 감지 → NG 배출 연결로 역할을 확인한다.
        // 이런 실린더는 연결한 NG 출구에서만 푸셔를 기록하며 다른 배출 스텝의 목적지를 바꾸지 않는다.
        var exits = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sequence in project.Sequences.Where(sequence => sequence is not null && sequence.UnitId == unitId))
        {
            if (sequence.Steps is not { } steps) continue;
            SequenceStepDefinition? Next(SequenceStepDefinition step) => string.IsNullOrEmpty(step.NextStepId)
                ? steps.ElementAtOrDefault(steps.IndexOf(step) + 1) : steps.FirstOrDefault(next => next?.Id == step.NextStepId);
            foreach (var extend in steps.Where(step => step is not null && step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
                         && step.TargetId == cylinder.ExtendCommandChannelId && string.Equals(step.Parameter, "true", StringComparison.OrdinalIgnoreCase)))
            {
                if (Next(extend) is not { Action: SequenceStepAction.WaitSignal } wait
                    || wait.TargetId != cylinder.ExtendedSensorChannelId || !string.Equals(wait.Parameter, "true", StringComparison.OrdinalIgnoreCase)) continue;
                var eject = Next(wait);
                if (eject is { Action: SequenceStepAction.SetSignal or SequenceStepAction.SetChannel }
                    && eject.TargetId == cylinder.ExtendCommandChannelId && string.Equals(eject.Parameter, "false", StringComparison.OrdinalIgnoreCase))
                {
                    if (Next(eject) is not { Action: SequenceStepAction.WaitSignal } retracted
                        || retracted.TargetId != cylinder.RetractedSensorChannelId || !string.Equals(retracted.Parameter, "true", StringComparison.OrdinalIgnoreCase)) continue;
                    eject = Next(retracted);
                }
                if (eject is not { Action: SequenceStepAction.EjectUnitWorkpiece }) continue;
                bool namedNgExit = components.Any(exit => exit is not null && exit.Id == eject.TargetId
                    && exit is { Kind: LayoutComponentKind.ExitPosition, MaterialRoute: "NG" } && exit.UnitId == unitId);
                string manualId = $"ng-pusher.{component.Id}.extend";
                bool selectedForNg = extend.Id == $"auto.ng.{component.Id}.extend"
                    || extend.Id.StartsWith("auto.ng-", StringComparison.Ordinal) && extend.Id.EndsWith($".{component.Id}.extend", StringComparison.Ordinal)
                    || extend.Id == manualId || extend.Id.StartsWith(manualId + "-", StringComparison.Ordinal)
                    && int.TryParse(extend.Id[(manualId.Length + 1)..], out int suffix) && suffix >= 2;
                if (namedNgExit && (selectedForNg || string.IsNullOrEmpty(component.Preset))) exits.Add(eject.TargetId);
                else if (selectedForNg && eject.TargetId == unitId && eject.Parameter == "NG")
                    foreach (var exit in components.Where(exit => exit is { Kind: LayoutComponentKind.ExitPosition, MaterialRoute: "NG" } && exit.UnitId == unitId))
                        exits.Add(exit.Id);
            }
        }
        return exits.Count > 0 ? configuration with { DeclaredExitIds = exits.ToArray() } : null;
    }

    private static bool TryGetProjectCollections(
        MachineProjectDocument project,
        ICollection<MachineProjectRuntimeCompilationError> errors,
        out SimulationDefinition? simulation,
        out IReadOnlyList<VirtualAxisDefinition>? axes,
        out IReadOnlyList<DeviceDefinition>? devices,
        out IReadOnlyList<ChannelDefinition>? channels,
        out IReadOnlyList<SequenceDefinition>? sequences,
        out IReadOnlyList<MachineLayoutDefinition>? layouts)
    {
        simulation = project.Simulation;
        axes = project.Axes;
        devices = project.Devices;
        channels = project.Channels;
        sequences = project.Sequences;
        layouts = project.Layouts;

        if (simulation is null)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.ProjectContractInvalid,
                "simulation",
                "Project simulation settings are required."));
        }

        AddCollectionError(errors, axes, "axes");
        AddCollectionError(errors, devices, "devices");
        AddCollectionError(errors, channels, "channels");
        AddCollectionError(errors, sequences, "sequences");
        AddCollectionError(errors, layouts, "layouts");

        return errors.Count == 0;
    }

    private static void AddCollectionError<T>(
        ICollection<MachineProjectRuntimeCompilationError> errors,
        IReadOnlyList<T>? items,
        string targetId)
        where T : class
    {
        if (items is null || items.Any(item => item is null))
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.ProjectContractInvalid,
                targetId,
                $"Project {targetId} must be a non-null collection without null entries."));
        }
    }



    private static IReadOnlyDictionary<string, ChannelKind>? BuildSignalContract(
        IReadOnlyList<ChannelDefinition> definitions,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        SignalHubCreationResult result = DeterministicSignalHub.Create(definitions);
        if (!result.IsAccepted)
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.SignalConfigurationInvalid,
                result.ChannelId,
                $"Signal configuration failed: {result.ErrorCode}."));
            return null;
        }

        return definitions.ToDictionary(
            definition => definition.Id,
            definition => definition.Kind,
            StringComparer.Ordinal);
    }

    private static void ValidateDeviceIdentity(
        IEnumerable<DeviceDefinition> definitions,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (DeviceDefinition definition in definitions)
        {
            if (string.IsNullOrWhiteSpace(definition.Id))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.DeviceIdRequired,
                    definition.Id,
                    "Every device requires a stable id."));
                continue;
            }

            if (!ids.Add(definition.Id))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.DuplicateDeviceId,
                    definition.Id,
                    $"Device id '{definition.Id}' is duplicated."));
            }
        }
    }






    private static bool HasErrorsInDependencies(
        IEnumerable<MachineProjectRuntimeCompilationError> errors) =>
        errors.Any(error => error.Code is
            MachineProjectRuntimeCompilationErrorCode.AxisIdRequired or
            MachineProjectRuntimeCompilationErrorCode.DuplicateAxisId or
            MachineProjectRuntimeCompilationErrorCode.AxisConfigurationInvalid or
            MachineProjectRuntimeCompilationErrorCode.SignalConfigurationInvalid or
            MachineProjectRuntimeCompilationErrorCode.CameraKindMismatch or
            MachineProjectRuntimeCompilationErrorCode.CameraIdRequired or
            MachineProjectRuntimeCompilationErrorCode.DuplicateCameraId or
            MachineProjectRuntimeCompilationErrorCode.CameraDecisionInvalid or
            MachineProjectRuntimeCompilationErrorCode.CameraSampleUnavailable or
            MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch or
            MachineProjectRuntimeCompilationErrorCode.CameraLegacyValueInvalid or
            MachineProjectRuntimeCompilationErrorCode.CameraDelayInvalid or
            MachineProjectRuntimeCompilationErrorCode.DeviceIdRequired or
            MachineProjectRuntimeCompilationErrorCode.DuplicateDeviceId);

    private static MachineProjectRuntimeCompilationResult Failure(
        params MachineProjectRuntimeCompilationError[] errors) =>
        new(null, errors);

    private static MachineProjectRuntimeCompilationResult Failure(
        IEnumerable<MachineProjectRuntimeCompilationError> errors) =>
        new(null, errors);

    private static MachineProjectRuntimeCompilationError Error(
        MachineProjectRuntimeCompilationErrorCode code,
        string? targetId,
        string message) =>
        new(code, targetId, message);
}
