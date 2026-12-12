using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Vision.Generation;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.Machine.Simulation.Compilation;

internal enum ScanConveyorProblem { None, NotScanCamera, AxisMounted, NoConveyorUnderView, ConveyorSpeedInvalid }

internal sealed record ScanConveyorResolution(ScanConveyorProblem Problem, string? ConveyorComponentId, string? RunCommandChannelId, string? ScanAxisId = null, bool SamplesFixedJigFieldOfView = false);

internal sealed class MachineProjectRuntimeCameraCompiler
{
    internal const string AxisScanSpeedLimitMarker = "AxisScanSpeedLimit";
    private static readonly string[] LegacyDecisionKeys =
        ["placeholderDecision", "placeholderResult", "stubJudgment"];
    internal sealed class CameraAssetException(string assetFile, ArgumentException cause) : ArgumentException(cause.Message, cause)
    {
        internal string AssetFile { get; } = assetFile;
    }

    private readonly FixedStepDelayConverter _delayConverter;

    internal MachineProjectRuntimeCameraCompiler(FixedStepDelayConverter delayConverter)
    {
        ArgumentNullException.ThrowIfNull(delayConverter);
        _delayConverter = delayConverter;
    }

    internal IReadOnlyList<VirtualCameraConfiguration> Compile(
        IEnumerable<DeviceDefinition> devices,
        ICollection<MachineProjectRuntimeCompilationError> errors,
        IEnumerable<string>? axisIds = null,
        IReadOnlyList<ImageSetDefinition>? imageSets = null,
        IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments = null,
        MachineProjectDocument? project = null,
        bool mockGenerator = false,
        Func<string, int, byte[]>? readHeightReference = null, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null)
    {
        var cameras = new List<VirtualCameraConfiguration>();
        var draws = new Dictionary<string, IndustrialSampleDraw>(StringComparer.Ordinal);
        SpecimenCatalog? catalog = null;
        var replay = project?.IndustrialSampleReplay;
        HashSet<string>? availableKeys = null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var declaredAxes = axisIds?.ToHashSet(StringComparer.Ordinal);

        foreach (DeviceDefinition device in devices)
        {
            if (device.Camera is not null && device.Kind != DeviceKind.Camera)
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.CameraKindMismatch,
                    device.Id,
                    $"Device '{device.Id}' declares camera timing but its kind is {device.Kind}."));
                continue;
            }

            if (device.Kind != DeviceKind.Camera)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(device.Id))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.CameraIdRequired,
                    device.Id,
                    "Every virtual camera requires an id."));
                continue;
            }

            if (!ids.Add(device.Id))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.DuplicateCameraId,
                    device.Id,
                    $"Virtual camera id '{device.Id}' is duplicated."));
                continue;
            }

            if (!TryResolveCameraDefinition(device, errors, out VirtualCameraDefinition authored))
            {
                continue;
            }

            if (!Enum.IsDefined(authored.PlaceholderDecision))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.CameraDecisionInvalid,
                    device.Id,
                    $"Virtual camera '{device.Id}' has an undefined placeholder decision."));
                continue;
            }

            // exposureUs가 있으면 노출 지연(ms)을 고정 틱 수로 올림한다(배수 조건 없음). 없으면 기존 ms 값이 틱의 정확한 배수여야 한다.
            int exposureTicks = 0;
            if (authored.ExposureMicroseconds is { } exposureUs)
                exposureTicks = Math.Max(1, (int)Math.Ceiling(Math.Round(CameraGeometryDefinition.ExposureDelayFromMicroseconds(exposureUs) / _delayConverter.FixedStep.TotalMilliseconds, 9)));
            if ((authored.ExposureMicroseconds is null && !_delayConverter.TryConvertDelayToTicks(
                    authored.ExposureDelayMilliseconds,
                    allowZero: false,
                    out exposureTicks)) ||
                !_delayConverter.TryConvertDelayToTicks(
                    authored.TransferDelayMilliseconds,
                    allowZero: false,
                    out int transferTicks))
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.CameraDelayInvalid,
                    device.Id,
                    $"Virtual camera '{device.Id}' exposure and transfer delays must be positive exact multiples of {_delayConverter.FixedStep.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture)} ms."));
                continue;
            }

            try
            {
                bool hardwareScan = HardwareLineScanProfile.IsEnabled(device);
                var acquisition = AcquisitionRuntime.Provider;
                if (acquisition is not null && hardwareScan && project is not null && HardwareLineScanProfile.ConveyorId(device) is { } selectedBelt)
                {
                    var layout = project.Layouts.FirstOrDefault(candidate => candidate.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
                    var cameraPart = layout?.Components.FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == device.Id);
                    if (layout is null || cameraPart is null)
                        throw new ArgumentException("Sensor/belt scan requires a fixed camera in the active layout.");
                    var problem = HardwareLineScanProfile.Validate(project, layout.Components, cameraPart, device, selectedBelt,
                        authored.TriggerInputChannelId, authored.LightChannelId, authored.ScanLength,
                        authored.Geometry?.AxisId is null, allowReplacingGeneratedWrites: false);
                    if (problem != HardwareLineScanProblem.None)
                        throw new ArgumentException($"Sensor/belt scan setup: {problem}.");
                }
                if (authored.PixelInspection is { } pixel)
                {
                    if (pixel.Validate() is { } pixelError) throw new ArgumentException(pixelError);
                    if (authored.Inspection is { Provider: not CameraInspectionProvider.BuiltIn })
                        throw new ArgumentException("Pixel inspection requires the built-in inspection provider.");
                    if (authored.NumericalInput is not { InputKind: NumericalCameraInputKind.Image2D }
                        || authored.ImageSetId is not null || authored.SingleImageSource is not null || authored.Generator is not null || authored.ScanLength is not null)
                        throw new ArgumentException("Pixel inspection requires a local area Gray8 camera.");
                    if (pixel.Kind == CameraPixelInspectionKind.Pose && declaredAxes is not null
                        && (!declaredAxes.Contains(pixel.XAxisId) || !declaredAxes.Contains(pixel.ThetaAxisId)))
                        throw new ArgumentException("Pixel inspection axes must be declared in this project.");
                    if (pixel.Kind == CameraPixelInspectionKind.Pose && project is not null
                        && (project.Axes.FirstOrDefault(axis => axis.Id == pixel.XAxisId) is not { Kind: AxisKind.Linear, Unit: "mm" }
                            || project.Axes.FirstOrDefault(axis => axis.Id == pixel.ThetaAxisId) is not { Kind: AxisKind.Rotary, Unit: "deg" }))
                        throw new ArgumentException("Pixel inspection requires a linear mm axis and a rotary deg axis.");
                }
                bool registeredHeight = MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device);
                if (acquisition is not null && registeredHeight && authored.ImageSetId is null)
                    throw new ArgumentException("HeightReferenceRegistration: a project image set must be selected.");
                if (new[] { authored.NumericalInput is not null, authored.SingleImageSource is not null, authored.ImageSetId is not null, authored.Generator is not null }.Count(specified => specified) > 1)
                    throw new ArgumentException("수치 모의 입력 · 파일 입력 · 이미지 세트 · 생성 프로그램 중 하나만 지정할 수 있습니다.");
                if (authored.NumericalInput?.AxisId is { } axisId && (string.IsNullOrWhiteSpace(axisId) || declaredAxes is not null && !declaredAxes.Contains(axisId)))
                    throw new ArgumentException("촬영 기준 축이 프로젝트에 선언되어 있지 않습니다.");
                if (authored.Geometry is { } declaredGeometry)
                {
                    if (declaredGeometry.AxisId is { } mountedAxis && (string.IsNullOrWhiteSpace(mountedAxis) || declaredAxes is not null && !declaredAxes.Contains(mountedAxis)))
                        throw new ArgumentException("Camera mount axis is not declared in this project.");
                    var geometryError = ((authored.NumericalInput ?? new NumericalCameraSettings()) with
                    {
                        FieldOfView = declaredGeometry.FieldOfViewWidth,
                        FieldOfViewHeight = declaredGeometry.FieldOfViewHeight,
                        ResolutionWidth = declaredGeometry.ResolutionWidth,
                        ResolutionHeight = declaredGeometry.ResolutionHeight,
                        CameraOffsetX = declaredGeometry.OffsetX,
                        CameraCenterY = declaredGeometry.CenterY
                    }).Validate();
                    if (geometryError is not null) throw new ArgumentException(geometryError);
                }
                string? scanConveyorId = acquisition is null && (authored.ScanLength is not null || hardwareScan) ? "" : null;
                string? scanAxisId = null;
                double axisScanSpeed = 0;
                bool samplesFixedJigFieldOfView = false;
                if (acquisition is not null && authored.ScanLength is { } scanLength)
                    exposureTicks += acquisition.ResolveScanTicks(device, scanLength, devices, project, _delayConverter.FixedStep,
                        out scanConveyorId, out scanAxisId, out axisScanSpeed, out samplesFixedJigFieldOfView);
                int generationTicks = 0, responseTicks = 0;
                if (authored.NumericalInput is { } settings && (!_delayConverter.TryConvertDelayToTicks(settings.GenerationDelayMilliseconds, true, out generationTicks)
                    || !_delayConverter.TryConvertDelayToTicks(settings.ResponseDelayMilliseconds, true, out responseTicks)))
                    throw new ArgumentException("생성·응답 지연은 고정 시간 간격의 배수여야 합니다.");
                SampleSurface? fixedSurface = null;
                IndustrialSampleDraw? draw = null;
                string[]? replayKeys = null;
                if (IndustrialSampleLibrary.ActiveSelection(authored) is { } selected)
                {
                    try
                    {
                        catalog ??= IndustrialSampleLibrary.GetCatalog();
                        if (!IndustrialSampleLibrary.Matches(catalog, selected, authored.IndustrialSampleFingerprint))
                        {
                            errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch, device.Id,
                                "The selected sample or industry differs from the recipe. Reconnect the original sample folder."));
                            continue;
                        }
                        if (SpecimenCatalog.TryParseRandom(selected, out var sector))
                        {
                            if (replay is not null)
                            {
                                availableKeys ??= catalog.Keys.ToHashSet(StringComparer.Ordinal);
                                if (!replay.TryGetValue(device.Id, out var keys) || keys is not { Count: > 0 }
                                    || keys.Any(key => !SpecimenCatalog.TryParseKey(key, out var keySector, out _)
                                        || keySector != sector || !availableKeys.Contains(key)))
                                {
                                    errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch,
                                        device.Id, "The recorded samples do not match this camera and sample folder."));
                                    continue;
                                }
                                replayKeys = keys.ToArray();
                            }
                            if (!draws.TryGetValue(sector, out draw))
                            {
                                draw = new IndustrialSampleDraw(catalog, sector);
                                draws.Add(sector, draw);
                            }
                        }
                        else fixedSurface = SampleSurface.LoadIndustrial(selected, catalog);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                    {
                        errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.CameraSampleUnavailable, device.Id,
                            "The selected sample or industry is unavailable. Reconnect its sample folder."));
                        continue;
                    }
                }
                cameras.Add(new VirtualCameraConfiguration(
                    device.Id,
                    string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name,
                    exposureTicks,
                    transferTicks + generationTicks + responseTicks,
                    authored.PlaceholderDecision,
                    authored.NumericalInput is { } numerical && authored.Geometry is { } geometry
                        ? numerical with { FieldOfView = geometry.FieldOfViewWidth, FieldOfViewHeight = geometry.FieldOfViewHeight, ResolutionWidth = geometry.ResolutionWidth, ResolutionHeight = geometry.ResolutionHeight, AxisId = geometry.AxisId, CameraOffsetX = geometry.OffsetX, CameraCenterY = geometry.CenterY }
                        : authored.NumericalInput,
                    authored.ImageSetId is { } imageSetId ? acquisition?.ImageSets.BuildImageSet(imageSetId, project, device, authored, imageSets,
                        imageSetJudgments, registeredHeight, readHeightReference, readGeneratedRaster) : null,
                    authored.Generator is { } generator ? acquisition?.ImageSets.CreateGenerator(generator, authored.Geometry, mockGenerator) : null,
                    scanConveyorId,
                    authored.Inspection,
                    scanAxisId,
                    axisScanSpeed,
                    authored.ScanLength ?? 0,
                    authored.IsHardwareTrigger ? authored.TriggerInputChannelId : null,
                    authored.IsHardwareTrigger && authored.TriggerInputChannelId is { } triggerChannelId ? project?.Channels.FirstOrDefault(channel => channel.Id == triggerChannelId)?.Name : null,
                    authored.LightAlwaysOn ? null : authored.LightChannelId,
                    !hardwareScan && project?.Simulation?.AutoTrigger != false,
                    authored.ImageJudgment)
                {
                    SampleImage = ResolvePlaceholderImage(authored, device),
                    IndustrialSurface = fixedSurface,
                    IndustrialDraw = draw,
                    IndustrialReplayKeys = replayKeys,
                    ContinuousLightChannelId = authored.LightAlwaysOn ? authored.LightChannelId : null,
                    SamplesFixedJigFieldOfView = samplesFixedJigFieldOfView,
                    RequiresAdvancedInput = AcquisitionRuntime.HasAdvancedInput(device),
                    PixelInspection = authored.PixelInspection is { } inspectionRecipe ? inspectionRecipe with { } : null,
                    InspectPartialField = authored.CaptureSpotCount == 6,
                });
            }
            catch (ArgumentException exception)
            {
                errors.Add(Error(
                    MachineProjectRuntimeCompilationErrorCode.CameraDecisionInvalid,
                    device.Id,
                    $"Virtual camera '{device.Id}' is invalid: {exception.Message}")
                    with { AssetFile = (exception as CameraAssetException)?.AssetFile });
            }
        }

        if (replay is not null && errors.Count == 0 && (replay.Count == 0 ||
            replay.Keys.Any(id => !cameras.Any(camera => camera.Id == id && camera.IndustrialReplayKeys is not null))))
        {
            errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch, null,
                "The recorded samples require the original set of cameras."));
        }
        return cameras;
    }

    private static NumericalCameraSettings? ResolvePlaceholderImage(VirtualCameraDefinition camera, DeviceDefinition device)
    {
        if (camera.NumericalInput is not null
            || camera.SingleImageSource is not null || camera.ImageSetId is not null || camera.Generator is not null
            || camera.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D
            || camera.IndustrialSample is null && SampleSurface.Resolve(camera.SampleAppearance) is null) return null;

        var key = camera.SampleAppearance;
        var geometry = camera.Geometry;
        bool wide = device.Properties?.TryGetValue("resolution", out var size) == true && size == "1920x1080";
        return new NumericalCameraSettings
        {
            SampleAppearance = key,
            InputKind = key == "carrier-height" ? NumericalCameraInputKind.HeightMap3D : NumericalCameraInputKind.Image2D,
            ResolutionWidth = geometry?.ResolutionWidth ?? (wide ? 1920 : 640),
            ResolutionHeight = geometry?.ResolutionHeight ?? (wide ? 1080 : 480),
            FieldOfView = geometry?.FieldOfViewWidth ?? 54,
            FieldOfViewHeight = geometry?.FieldOfViewHeight ?? (wide ? 30.375 : 40.5)
        };
    }

    private static bool TryResolveCameraDefinition(
        DeviceDefinition device,
        ICollection<MachineProjectRuntimeCompilationError> errors,
        out VirtualCameraDefinition definition)
    {
        if (device.Camera is not null)
        {
            definition = device.Camera;
            return true;
        }

        definition = new VirtualCameraDefinition();
        IReadOnlyDictionary<string, string>? properties = device.Properties;
        if (properties is null)
        {
            return true;
        }

        if (!TryReadLegacyDelay(
                device.Id,
                properties,
                "exposureDelayMs",
                definition.ExposureDelayMilliseconds,
                errors,
                out int exposure) ||
            !TryReadLegacyDelay(
                device.Id,
                properties,
                "transferDelayMs",
                definition.TransferDelayMilliseconds,
                errors,
                out int transfer))
        {
            return false;
        }

        definition.ExposureDelayMilliseconds = exposure;
        definition.TransferDelayMilliseconds = transfer;
        string? decisionText = LegacyDecisionKeys
            .Select(key => properties.TryGetValue(key, out string? value) ? value : null)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        PlaceholderInspectionDecision decision = definition.PlaceholderDecision;
        if (decisionText is not null &&
            (!Enum.TryParse(decisionText, true, out decision) ||
             !Enum.IsDefined(decision)))
        {
            errors.Add(Error(
                MachineProjectRuntimeCompilationErrorCode.CameraLegacyValueInvalid,
                device.Id,
                $"Virtual camera '{device.Id}' has invalid placeholder decision '{decisionText}'."));
            return false;
        }

        if (decisionText is not null)
        {
            definition.PlaceholderDecision = decision;
        }

        return true;
    }

    private static bool TryReadLegacyDelay(
        string cameraId,
        IReadOnlyDictionary<string, string> properties,
        string key,
        int defaultValue,
        ICollection<MachineProjectRuntimeCompilationError> errors,
        out int milliseconds)
    {
        milliseconds = defaultValue;
        if (!properties.TryGetValue(key, out string? text))
        {
            return true;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out milliseconds))
        {
            return true;
        }

        errors.Add(Error(
            MachineProjectRuntimeCompilationErrorCode.CameraLegacyValueInvalid,
            cameraId,
            $"Virtual camera '{cameraId}' has invalid {key} value '{text}'."));
        return false;
    }

    // 스캔 시간(길이 / 시야 아래 컨베이어 속도)을 고정 틱 수로 올림해 돌려준다. 스캔 길이 값이 잘못되면 ArgumentException(카메라 컴파일 오류).
    // 축 장착 · 컨베이어 없음 · 속도 0 이하는 오류가 아니다: 틱을 더하지 않고 scanConveyorId = ""(촬영 스텝이 실행 때 거부한다).
    /// <summary>실행 전 조회: 스캔 카메라의 시야 아래 컨베이어를 찾는다. devices를 주지 않으면 project.Devices를 쓴다.</summary>
    internal static ScanConveyorResolution ResolveScanConveyor(MachineProjectDocument? project, string cameraDeviceId, IEnumerable<DeviceDefinition>? devices = null) => Resolve(project, cameraDeviceId, devices, out _);

    // 컴파일러와 ResolveScanConveyor가 공유하는 단일 판정(속도는 틱 계산용으로 따로 돌려준다).
    internal static ScanConveyorResolution Resolve(MachineProjectDocument? project, string cameraDeviceId, IEnumerable<DeviceDefinition>? devices, out double speed)
    {
        speed = 0;
        IEnumerable<DeviceDefinition> pool = devices ?? project?.Devices ?? [];
        DeviceDefinition? cameraDevice = pool.FirstOrDefault(candidate => candidate.Id == cameraDeviceId);
        VirtualCameraDefinition? camera = cameraDevice?.Camera;
        if (camera?.ScanLength is null) return new ScanConveyorResolution(ScanConveyorProblem.NotScanCamera, null, null);
        MachineLayoutDefinition? layout = project?.Layouts.FirstOrDefault(candidate => candidate.Id == project.Simulation.ActiveLayoutId) ?? project?.Layouts.FirstOrDefault();
        LayoutComponentDefinition? cameraPart = layout?.Components.FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == cameraDeviceId);
        if (HardwareLineScanProfile.IsEnabled(cameraDevice) && HardwareLineScanProfile.ConveyorId(cameraDevice) is { } selectedBelt)
        {
            var belt = project is not null && layout is not null && cameraPart is not null
                ? HardwareLineScanProfile.ResolveBelt(project, layout.Components, cameraPart, selectedBelt).Belt
                : null;
            if (belt is null) return new ScanConveyorResolution(ScanConveyorProblem.NoConveyorUnderView, null, null);
            var conveyor = pool.First(candidate => candidate.Id == belt.BehaviorBindingId).Conveyor!;
            speed = conveyor.SpeedUnitsPerSecond;
            return new ScanConveyorResolution(ScanConveyorProblem.None, belt.Id, conveyor.RunCommandChannelId);
        }
        // 스캔 이송 장치 순서(시안 R5Q2): 카메라를 단 축 → 컨베이어 → 지그를 실은 축. 장착 축이 프로젝트에 선언되지 않았으면 다음으로 넘어간다.
        var axes = project?.Axes ?? [];
        LayoutComponentDefinition? mountStage = cameraPart?.MountedOnComponentId is { } mountParent ? layout!.Components.FirstOrDefault(part => part.Id == mountParent && part.Kind == LayoutComponentKind.LinearStage) : null;
        string? cameraAxisId = camera.Geometry?.AxisId ?? mountStage?.BehaviorBindingId;
        if (cameraAxisId is not null && axes.FirstOrDefault(axis => axis.Id == cameraAxisId) is { } cameraAxis)
        {
            speed = cameraAxis.MaxVelocity;
            return new ScanConveyorResolution(ScanConveyorProblem.None, null, null, cameraAxis.Id);
        }
        // 시안 552행: 회전 0 컨베이어 사각형을 60 mm 넓힌 범위(FOV 아래 여유) 안의 첫 컨베이어가 스캔 컨베이어다.
        LayoutComponentDefinition? conveyorPart = cameraPart is null ? null : FindScanConveyor(layout!, cameraPart);
        if (conveyorPart is null)
        {
            // 지그 축: 같은 유닛의 Workpiece가 축 LinearStage에 얹혀 있으면 그 축이 스캔 축이다.
            // shortcut: 제품이 시야 줄에 있는지(시안 1105)는 보지 않는다, 시야 줄 판정이 필요해지면 카메라 시야와 제품 자리를 비교한다.
            string? jigAxisId = cameraPart is null ? null : layout!.Components
                .Where(part => part.Kind == LayoutComponentKind.Workpiece && part.UnitId == cameraPart.UnitId && part.MountedOnComponentId is not null)
                .Select(part => layout.Components.FirstOrDefault(stage => stage.Id == part.MountedOnComponentId && stage.Kind == LayoutComponentKind.LinearStage)?.BehaviorBindingId)
                .FirstOrDefault(id => id is not null && axes.Any(axis => axis.Id == id));
            if (jigAxisId is not null)
            {
                speed = axes.First(axis => axis.Id == jigAxisId).MaxVelocity;
                return new ScanConveyorResolution(ScanConveyorProblem.None, null, null, jigAxisId);
            }
            if (project is not null && layout is not null && cameraPart is not null
                && ResolveGeneratedScanJig(project, layout, cameraPart) is { } jig)
            {
                speed = axes.First(axis => axis.Id == jig.BehaviorBindingId).MaxVelocity;
                return new ScanConveyorResolution(ScanConveyorProblem.None, null, null, jig.BehaviorBindingId, SamplesFixedJigFieldOfView: true);
            }
            return new ScanConveyorResolution(ScanConveyorProblem.NoConveyorUnderView, null, null);
        }
        ConveyorDefinition? conveyorDefinition = pool.FirstOrDefault(candidate => candidate.Id == conveyorPart.BehaviorBindingId)?.Conveyor;
        speed = conveyorDefinition?.SpeedUnitsPerSecond ?? 0;
        if (!double.IsFinite(speed) || speed <= 0) return new ScanConveyorResolution(ScanConveyorProblem.ConveyorSpeedInvalid, conveyorPart.Id, conveyorDefinition?.RunCommandChannelId);
        return new ScanConveyorResolution(ScanConveyorProblem.None, conveyorPart.Id, conveyorDefinition!.RunCommandChannelId);
    }

    internal static LayoutComponentDefinition? ResolveGeneratedScanJig(
        MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition cameraPart)
    {
        var camera = project.Devices.FirstOrDefault(device => device.Id == cameraPart.BehaviorBindingId)?.Camera;
        if (!project.MaterialFlow.Enabled || camera?.ScanLength is not > 0 || cameraPart.MountedOnComponentId is not null
            || camera.Geometry?.AxisId is not null || camera.NumericalInput?.AxisId is not null
            || cameraPart.UnitId is not { Length: > 0 } unitId || FindScanConveyor(layout, cameraPart) is not null)
            return null;

        var shuttleFeeds = layout.Components.Where(part => part.Kind == LayoutComponentKind.FeedPosition && part.UnitId == unitId
            && part.MaterialSlots?.Kind == MaterialSlotKind.Shuttle && MachineProjectRuntimeLayoutCompiler.HasMaterialPositionCarrier(project, layout, part)).ToArray();
        if (shuttleFeeds is [var feed] && layout.Components.FirstOrDefault(part => part.Id == feed.MaterialConveyorId) is { Kind: LayoutComponentKind.LinearStage } shuttle
            && shuttle.MountedOnComponentId is null && Math.Abs(Math.IEEERemainder(shuttle.Transform.RotationDegrees, 360)) < 0.001
            && project.Axes.FirstOrDefault(axis => axis.Id == shuttle.BehaviorBindingId) is { Kind: AxisKind.Linear, SoftLimitMin: { } min, SoftLimitMax: { } max } shuttleAxis
            && double.IsFinite(shuttleAxis.MaxVelocity) && shuttleAxis.MaxVelocity > 0 && double.IsFinite(camera.ScanLength.Value)
            && Math.Abs(feed.Transform.X - shuttle.Transform.X) < 0.01 && Math.Abs(feed.Transform.Y - shuttle.Transform.Y) < 0.01)
        {
            var (cameraX, cameraY) = LayoutMountResolver.ResolveCameraPosition(layout.Components,
                id => project.Axes.FirstOrDefault(axis => axis.Id == id)?.HomePosition, cameraPart, camera, cameraPart.Transform.X);
            double start = cameraX - feed.Transform.X + shuttleAxis.HomePosition;
            double fovWidth = camera.Geometry?.FieldOfViewWidth ?? camera.NumericalInput?.FieldOfView ?? 0;
            double fovHeight = camera.Geometry?.FieldOfViewHeight ?? camera.NumericalInput?.FieldOfViewHeight ?? fovWidth;
            if (camera.NumericalInput is not null && start >= min && start <= max
                && (start + camera.ScanLength <= max || start - camera.ScanLength >= min)
                && fovWidth >= UnitCarrierAnchorRuntimeConfiguration.PieceLength
                && Math.Abs(cameraY - feed.Transform.Y) + UnitCarrierAnchorRuntimeConfiguration.PieceWidth / 2 <= fovHeight / 2)
                return shuttle;
        }

        var units = project.Stations.SelectMany(station => station.Units);
        var unit = units.FirstOrDefault(item => item.Id == unitId);
        if (unit is not { FixedJigEnabled: true, FixedJigAxisId: { Length: > 0 } axisId }
            || project.Axes.All(axis => axis.Id != axisId) || units.Any(item => item.ReceiveFromUnitId == unitId))
            return null;

        var steps = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId)?.Steps;
        if (steps is null || unit.SequenceGeneration?.Baseline.Any(baseline => baseline.Action == SequenceStepAction.TriggerCamera
            && baseline.TargetId == cameraPart.BehaviorBindingId && baseline.ScanSign != 0
            && steps.Any(step => step.Id == baseline.Id && step.Action == baseline.Action
                && step.TargetId == baseline.TargetId && step.ScanSign == baseline.ScanSign)) != true)
            return null;

        var parts = layout.Components.Where(part => part.UnitId == unitId).ToArray();
        if (parts.Any(part => part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage
            or LayoutComponentKind.Robot or LayoutComponentKind.Workpiece))
            return null;
        return parts.Where(part => part.Kind == LayoutComponentKind.LinearStage).Take(2).ToArray()
            is [{ BehaviorBindingId: var binding } stage] && binding == axisId ? stage : null;
    }

    private static LayoutComponentDefinition? FindScanConveyor(MachineLayoutDefinition layout, LayoutComponentDefinition cameraPart) =>
        HardwareLineScanProfile.FindNearbyBelt(layout.Components, cameraPart);

    private static MachineProjectRuntimeCompilationError Error(
        MachineProjectRuntimeCompilationErrorCode code,
        string? targetId,
        string message) =>
        new(code, targetId, message);
}
