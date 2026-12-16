using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Engine;

/// <summary>
/// 역할: 시퀀스 촬영이 장면 기준(Scene) 입력을 쓸 카메라 id와 그 해석에 쓰는 프로젝트 사본을 묶는다.
/// 흐름: 컴파일러가 장착(MountedOnComponentId) 수치 입력 카메라가 있을 때만 만들고, 엔진이 촬영 때 CameraCaptureInputResolver에 넘긴다.
/// 상태: 불변. Project는 컴파일 시점의 깊은 복사본이며 실행 중 프로젝트 편집을 따라가지 않는다.
/// </summary>
public sealed class SequenceCaptureContext
{
    public SequenceCaptureContext(MachineProjectDocument project, IEnumerable<string> cameraIds)
    {
        Project = project ?? throw new ArgumentNullException(nameof(project));
        CameraIds = new HashSet<string>(cameraIds ?? throw new ArgumentNullException(nameof(cameraIds)), StringComparer.Ordinal);
    }

    public MachineProjectDocument Project { get; }
    public IReadOnlySet<string> CameraIds { get; }
}

public sealed class SimulationRuntimeConfiguration
{
    public SimulationRuntimeConfiguration(
        IEnumerable<AxisConfiguration> axes,
        IEnumerable<ChannelDefinition> channels,
        IEnumerable<CompiledSequence> sequences)
        : this(axes, channels, sequences, Array.Empty<VirtualCameraConfiguration>(), null, null, null)
    {
    }

    public SimulationRuntimeConfiguration(
        IEnumerable<AxisConfiguration> axes,
        IEnumerable<ChannelDefinition> channels,
        IEnumerable<CompiledSequence> sequences,
        IEnumerable<VirtualCameraConfiguration> cameras)
        : this(axes, channels, sequences, cameras, null, null, null)
    {
    }

    public SimulationRuntimeConfiguration(
        IEnumerable<AxisConfiguration> axes,
        IEnumerable<ChannelDefinition> channels,
        IEnumerable<CompiledSequence> sequences,
        IEnumerable<VirtualCameraConfiguration> cameras,
        AutomaticRunConfiguration? automaticRun)
        : this(axes, channels, sequences, cameras, automaticRun, null, null)
    {
    }

    public SimulationRuntimeConfiguration(
        IEnumerable<AxisConfiguration> axes,
        IEnumerable<ChannelDefinition> channels,
        IEnumerable<CompiledSequence> sequences,
        IEnumerable<VirtualCameraConfiguration> cameras,
        AutomaticRunConfiguration? automaticRun,
        MachineLayoutRuntimeConfiguration? layout)
        : this(axes, channels, sequences, cameras, automaticRun, layout, null)
    {
    }

    public SimulationRuntimeConfiguration(
        IEnumerable<AxisConfiguration> axes,
        IEnumerable<ChannelDefinition> channels,
        IEnumerable<CompiledSequence> sequences,
        IEnumerable<VirtualCameraConfiguration> cameras,
        AutomaticRunConfiguration? automaticRun,
        MachineLayoutRuntimeConfiguration? layout,
        PickPlaceWorkpieceRuntimeConfiguration? pickPlaceWorkpiece,
        double? timeScale = null,
        UnitMaterialFlowConfiguration? unitMaterialFlow = null,
        SequenceCaptureContext? sequenceCapture = null)
    {
        ArgumentNullException.ThrowIfNull(axes);
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(sequences);
        ArgumentNullException.ThrowIfNull(cameras);
        if (timeScale.HasValue && (!double.IsFinite(timeScale.Value) || timeScale.Value <= 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeScale),
                timeScale,
                "Time scale must be finite and positive when specified.");
        }

        Axes = Array.AsReadOnly(axes.Select(CloneAxis).ToArray());
        Channels = Array.AsReadOnly(channels.Select(CloneChannel).ToArray());
        Sequences = Array.AsReadOnly(sequences.ToArray());
        Cameras = Array.AsReadOnly(cameras.Select(CloneCamera).ToArray());
        AutomaticRun = automaticRun is null ? null : CloneAutomaticRun(automaticRun);
        Layout = layout is null ? null : CloneLayout(layout);
        PickPlaceWorkpiece = pickPlaceWorkpiece is null
            ? null
            : new PickPlaceWorkpieceRuntimeConfiguration(
                pickPlaceWorkpiece.Id,
                pickPlaceWorkpiece.Name,
                pickPlaceWorkpiece.XAxisId,
                pickPlaceWorkpiece.YAxisId,
                pickPlaceWorkpiece.GripperSignalId,
                pickPlaceWorkpiece.PickX,
                pickPlaceWorkpiece.PickY);
        TimeScale = timeScale;
        SequenceCapture = sequenceCapture is null ? null : new SequenceCaptureContext(sequenceCapture.Project, sequenceCapture.CameraIds);
        UnitMaterialFlow =unitMaterialFlow is null ? null : unitMaterialFlow with
        {
            UnitIds = Array.AsReadOnly(unitMaterialFlow.UnitIds.ToArray()),
            Positions = unitMaterialFlow.Positions?.Select(position => position with { Slots = position.Slots?.Copy() }).ToArray(),
            InspectionCameraIds = new System.Collections.ObjectModel.ReadOnlyDictionary<string, IReadOnlyList<string>>(
                unitMaterialFlow.InspectionCameraIds.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)Array.AsReadOnly(pair.Value.ToArray()), StringComparer.Ordinal)),
            ConveyorUnitIds = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(unitMaterialFlow.ConveyorUnitIds, StringComparer.Ordinal))
        };
    }

    public IReadOnlyList<AxisConfiguration> Axes { get; }
    public IReadOnlyList<ChannelDefinition> Channels { get; }
    public IReadOnlyList<CompiledSequence> Sequences { get; }
    public IReadOnlyList<VirtualCameraConfiguration> Cameras { get; }
    public AutomaticRunConfiguration? AutomaticRun { get; }
    public MachineLayoutRuntimeConfiguration? Layout { get; }
    public PickPlaceWorkpieceRuntimeConfiguration? PickPlaceWorkpiece { get; }
    public double? TimeScale { get; }
    public UnitMaterialFlowConfiguration? UnitMaterialFlow { get; }
    internal MaterialHandlingRequirement? MaterialHandlingRequirement { get; init; }
    internal bool RequiresTransferModule { get; init; }
    public SequenceCaptureContext? SequenceCapture { get; }
    public OpenVisionLab.Machine.Core.History.RunRecordingContext? RunRecording { get; init; }
    internal MachineProjectDocument? ExecutionConditionProject { get; init; }
    internal IReadOnlyList<SequenceSignalConnection> SequenceSignalConnections { get; init; } = [];
    internal (string ProjectSchema, IReadOnlyList<OwnedHeightInspectionRoute> Routes)? OwnedHeightInspection { get; init; }

    private static AxisConfiguration CloneAxis(AxisConfiguration source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new AxisConfiguration
        {
            Id = source.Id,
            Name = source.Name,
            MinimumPosition = source.MinimumPosition,
            MaximumPosition = source.MaximumPosition,
            HomePosition = source.HomePosition,
            MaximumVelocity = source.MaximumVelocity,
            Acceleration = source.Acceleration,
            Deceleration = source.Deceleration,
            FollowingErrorLimit = source.FollowingErrorLimit,
            TeachingProfiles = source.TeachingProfiles,
            DriveSignals = source.DriveSignals
        };
    }

    private static ChannelDefinition CloneChannel(ChannelDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ChannelDefinition
        {
            Id = source.Id,
            Name = source.Name,
            Kind = source.Kind,
            InitialValue = source.InitialValue,
            EngineeringUnit = source.EngineeringUnit,
            InterlockIds = source.InterlockIds?.ToList() ?? new List<string>()
        };
    }

    private static VirtualCameraConfiguration CloneCamera(VirtualCameraConfiguration source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var usesBuiltInImageJudgment = (source.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) == CameraInspectionProvider.BuiltIn
            || source.Inspection is { Provider: CameraInspectionProvider.External2D, Mode: CameraInspectionResultMode.Record };
        var roiJudgment = source.ImageJudgment is { Roi2D: not null }
            && usesBuiltInImageJudgment
            ? source.ImageJudgment : null;
        var heightJudgment = source.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D
            && source.ImageJudgment is ({ HeightNominalMillimeters: not null }
                or { HeightToleranceMillimeters: not null } or { MaxInvalidRatio: not null })
            ? source.ImageJudgment : null;
        // 불량 기준 mm²는 ROI가 없어도 2D 내장 판정(NumericalCameraInput)이 쓰므로 ROI 유무와 상관없이 넘긴다.
        // 외부 2D 기록 모드도 내장 판정으로 분기한다. 외부 결과 대기와 3D의 판정 기준은 그대로 둔다.
        var areaLimit = usesBuiltInImageJudgment
            ? source.ImageJudgment?.MaxDefectAreaSquareMillimeters : null;
        var imageJudgment = roiJudgment is not null || heightJudgment is not null || areaLimit is not null
            ? new CameraImageJudgmentDefinition
            {
                Roi2D = roiJudgment?.Roi2D,
                MaxDefectAreaSquareMillimeters = areaLimit,
                HeightNominalMillimeters = heightJudgment?.HeightNominalMillimeters,
                HeightToleranceMillimeters = heightJudgment?.HeightToleranceMillimeters,
                MaxInvalidRatio = heightJudgment?.MaxInvalidRatio
            }
            : null;
        return new VirtualCameraConfiguration(
            source.Id,
            source.Name,
            source.ExposureTicks,
            source.TransferTicks,
            source.PlaceholderDecision,
            source.NumericalInput,
            source.ImageSet,
            source.ImageGenerator,
            source.ScanConveyorId,
            inspection: source.Inspection is { } inspection ? new CameraInspectionDefinition
            {
                Provider = inspection.Provider,
                Mode = inspection.Mode,
                TimeoutSeconds = inspection.TimeoutSeconds,
                ConfirmedVersion = inspection.ConfirmedVersion,
                MockTarget = inspection.MockTarget is { } target ? new CameraMockTargetDefinition
                {
                    Version = target.Version,
                    Target = target.Target,
                    Method = target.Method,
                    Execution = target.Execution,
                    Name = target.Name
                } : null
            } : null,
            scanAxisId: source.ScanAxisId,
            scanSpeed: source.ScanSpeed,
            scanLength: source.ScanLength,
            triggerInputChannelId: source.TriggerInputChannelId,
            triggerInputName: source.TriggerInputName,
            strobeLightChannelId: source.StrobeLightChannelId,
            autoTriggerInput: source.AutoTriggerInput,
            imageJudgment: imageJudgment)
        {
            SampleImage = source.SampleImage,
            IndustrialSurface = source.IndustrialSurface,
            IndustrialDraw = source.IndustrialDraw,
            IndustrialReplayKeys = source.IndustrialReplayKeys,
            ContinuousLightChannelId = source.ContinuousLightChannelId,
            SamplesFixedJigFieldOfView = source.SamplesFixedJigFieldOfView,
            RequiresAdvancedInput = source.RequiresAdvancedInput,
            InspectPartialField = source.InspectPartialField,
            PixelInspection = source.PixelInspection is { } pixels ? pixels with { } : null,
        };
    }

    private static AutomaticRunConfiguration CloneAutomaticRun(AutomaticRunConfiguration source) =>
        new(
            source.SequenceId,
            source.StartInputId,
            source.StartInputValue,
            source.Repeat,
            source.RepeatDelayMilliseconds);

    private static MachineLayoutRuntimeConfiguration CloneLayout(
        MachineLayoutRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.Components.Select(CloneLayoutComponent),
            source.LoadLocks.Select(CloneLoadLock),
            source.WaferHandlers.Select(CloneWaferHandler),
            source.InspectionSortRouters.Select(CloneInspectionSortRouter),
            source.InspectionHandoffs.Select(CloneInspectionHandoff),
            source.OhtHandoffs.Select(CloneOhtHandoff),
            source.Prealigners.Select(ClonePrealigner),
            unitCarrierAnchors: source.UnitCarrierAnchors,
            indexTables: source.IndexTables,
            robots: source.Robots)
        {
            MaterialPushers = source.MaterialPushers.ToArray(), PressureInputs = source.PressureInputs.ToArray(),
            FixedUnitProductPositions = source.FixedUnitProductPositions.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
        };

    private static PrealignerRuntimeConfiguration ClonePrealigner(
        PrealignerRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.RotaryStageComponentId,
            source.RotaryAxisId,
            source.ClampCylinderComponentId,
            source.WaferPresentSensorChannelId,
            source.AlignmentAcceptedCommandChannelId,
            source.AlignmentReadyFeedbackChannelId,
            source.AlignmentCompleteFeedbackChannelId,
            source.AlignmentTargetDegrees,
            source.AlignmentToleranceDegrees);

    private static InspectionHandoffRuntimeConfiguration CloneInspectionHandoff(
        InspectionHandoffRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.CameraId,
            source.InspectionPositionSensorChannelId,
            source.ResultAcceptedCommandChannelId,
            source.InspectionReadyFeedbackChannelId,
            source.InspectionCompleteFeedbackChannelId);

    private static OhtHandoffRuntimeConfiguration CloneOhtHandoff(
        OhtHandoffRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.TransportConveyorComponentId,
            source.ForwardCommandChannelId,
            source.ReverseCommandChannelId,
            source.RouteAvailableSensorChannelId,
            source.VehicleDockedSensorChannelId,
            source.LoadPortReadySensorChannelId,
            source.CarrierReceivedSensorChannelId,
            source.HandoffReadyFeedbackChannelId,
            source.CarrierTransferredFeedbackChannelId);

    private static InspectionSortRouterRuntimeConfiguration CloneInspectionSortRouter(
        InspectionSortRouterRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.CameraId,
            source.PassConveyorComponentId,
            source.NgConveyorComponentId,
            source.PassRunCommandChannelId,
            source.NgRunCommandChannelId,
            source.PassRoutedFeedbackChannelId,
            source.NgRoutedFeedbackChannelId);

    private static WaferHandlerRuntimeConfiguration CloneWaferHandler(
        WaferHandlerRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.HorizontalAxisId,
            source.VerticalAxisId,
            source.WorkpieceComponentId,
            source.SourcePresentSensorChannelId,
            source.GateOpenSensorChannelId,
            source.PickCommandChannelId,
            source.PlaceCommandChannelId,
            source.HoldingFeedbackChannelId,
            source.PlacedFeedbackChannelId,
            source.PickHorizontalPosition,
            source.PickVerticalPosition,
            source.PlaceHorizontalPosition,
            source.PlaceVerticalPosition);

    private static LoadLockRuntimeConfiguration CloneLoadLock(
        LoadLockRuntimeConfiguration source) =>
        new(
            source.Id,
            source.Name,
            source.OuterDoorComponentId,
            source.InnerDoorComponentId,
            source.EvacuateCommandChannelId,
            source.VentCommandChannelId,
            source.VacuumReadySensorChannelId,
            source.AtmosphereReadySensorChannelId,
            source.PumpDownDurationTicks,
            source.VentDurationTicks);

    private static LayoutComponentRuntimeConfiguration CloneLayoutComponent(
        LayoutComponentRuntimeConfiguration source)
    {
        var transform = new LayoutRuntimeTransform(
            source.BaseTransform.X,
            source.BaseTransform.Y,
            source.BaseTransform.RotationDegrees);
        var size = new LayoutRuntimeSize(source.Size.Width, source.Size.Height);
        return source switch
        {
            MachineFrameRuntimeConfiguration frame => new MachineFrameRuntimeConfiguration(
                frame.Id,
                frame.Name,
                transform,
                size),
            LinearStageRuntimeConfiguration stage => new LinearStageRuntimeConfiguration(
                stage.Id,
                stage.Name,
                stage.AxisId,
                stage.HomePosition,
                transform,
                size) { MountedOnStageId = stage.MountedOnStageId },
            RotaryStageRuntimeConfiguration stage => new RotaryStageRuntimeConfiguration(
                stage.Id,
                stage.Name,
                stage.AxisId,
                stage.HomePosition,
                transform,
                size),
            DigitalSensorRuntimeConfiguration sensor => new DigitalSensorRuntimeConfiguration(
                sensor.Id,
                sensor.Name,
                sensor.OutputChannelId,
                sensor.TargetComponentId,
                sensor.OnDelayTicks,
                sensor.OffDelayTicks,
                transform,
                size,
                detectAllProducts: sensor.DetectAllProducts,
                detectionCenterY: sensor.DetectionCenterY),
            PneumaticCylinderRuntimeConfiguration cylinder => new PneumaticCylinderRuntimeConfiguration(
                cylinder.Id,
                cylinder.Name,
                cylinder.ExtendCommandChannelId,
                cylinder.ExtendedSensorChannelId,
                cylinder.RetractedSensorChannelId,
                cylinder.ExtendDurationTicks,
                cylinder.RetractDurationTicks,
                cylinder.ExtendedSensorDelayTicks,
                cylinder.RetractedSensorDelayTicks,
                cylinder.Stroke,
                transform,
                size),
            ConveyorRuntimeConfiguration conveyor => new ConveyorRuntimeConfiguration(
                conveyor.Id,
                conveyor.Name,
                conveyor.RunCommandChannelId,
                conveyor.ReverseCommandChannelId,
                conveyor.SpeedUnitsPerSecond,
                conveyor.FixedStepSeconds,
                transform,
                size),
            WorkpieceRuntimeConfiguration workpiece => new WorkpieceRuntimeConfiguration(
                workpiece.Id,
                workpiece.Name,
                workpiece.Type,
                workpiece.ConveyorComponentId,
                workpiece.InspectionState,
                transform,
                size,
                workpiece.InitiallyPresent),
            _ => throw new ArgumentOutOfRangeException(
                nameof(source),
                source.Kind,
                "Unsupported layout runtime component.")
        };
    }
}
