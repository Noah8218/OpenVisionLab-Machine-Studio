using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Vision.Contracts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>
/// Advances one virtual acquisition by exact fixed-step tick counts.
/// </summary>
public sealed class DeterministicVirtualCamera
{
    private readonly VirtualCameraConfiguration _configuration;
    private readonly IndustrialSampleDraw? _industrialDraw;
    private VirtualCameraState _state = VirtualCameraState.Idle;
    private long _acquisitionOrdinal;
    // Sampling keeps its cycle-local ordinal while frame IDs span the runtime generation.
    private long _acquisitionIdOrdinal;
    private string? _currentAcquisitionId;
    private string? _currentRecipeId;
    private string? _currentWorkpieceComponentId;
    private string? _currentWorkpieceInstanceId;
    private int _exposureTicksRemaining;
    private int _transferTicksRemaining;
    private VirtualCameraAcquisitionResult? _result;
    private VirtualCameraFrameEvidence? _frameEvidence;
    private VirtualCameraInspectionEvidence? _inspectionEvidence;
    private VirtualCameraExternalResultEvidence? _externalResultEvidence;
    private bool _waitForExternalResult;
    private bool _ngSampleFail;
    private bool _awaitingGeneratedImage;
    private VirtualCameraResponseConditions? _responseConditions;
    private int? _responseDelayTicks;
    // 지연 조건이 노출 + 전송 시간을 대체하므로 Trigger가 정한 전송 틱을 Tick까지 들고 간다.
    private int _transferTicksPlanned;
    private NumericalCameraInput? _numericalInput;
    private VirtualCameraCaptureInput? _captureInput;
    private bool _measurementFault;
    private readonly Engine.IAdvancedCameraRuntime? _advanced;
    private readonly ICameraPixelReader? _pixelReader;
    private CameraPoseMeasurement? _poseMeasurement;
    private CameraTextReading? _textReading;

    public DeterministicVirtualCamera(VirtualCameraConfiguration configuration)
        : this(configuration, configuration?.IndustrialDraw)
    {
    }

    internal DeterministicVirtualCamera(VirtualCameraConfiguration configuration, IndustrialSampleDraw? draw)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _industrialDraw = draw;
        _pixelReader = CameraPixelReader.Current;
        if (configuration.PixelInspection is not null || configuration.ImageSet is not null || configuration.ImageGenerator is not null)
            _advanced = Engine.AcquisitionRuntime.Provider?.CreateCamera(this, _pixelReader);
        if (configuration.PixelInspection?.Validate() is { } pixelError) throw new ArgumentException(pixelError, nameof(configuration));
    }

    public string Id => _configuration.Id;
    public string Name => _configuration.Name;
    public VirtualCameraState State => _state;
    public bool HasNumericalInput => _configuration.NumericalInput is not null;
    public bool HasImageSet => _configuration.ImageSet is not null;
    public bool HasImageGenerator => _configuration.ImageGenerator is not null;
    public bool AwaitingGeneratedImage => _awaitingGeneratedImage;
    public int? ImageGeneratorTimeoutSeconds => _configuration.ImageGenerator?.TimeoutSeconds;
    public string? CurrentWorkpieceInstanceId => _currentWorkpieceInstanceId;
    public string? ReferenceAxisId => _configuration.NumericalInput?.AxisId;
    internal string? ScanConveyorId => _configuration.ScanConveyorId;
    internal VirtualCameraConfiguration Configuration => _configuration;
    internal long AcceptedCaptureCount => _acquisitionIdOrdinal;

    /// <summary>delayTicks는 엔진이 FixedStep으로 환산해 넘긴다. 기본값이거나 null이면 조건을 해제한다.</summary>
    internal void SetResponseConditions(VirtualCameraResponseConditions? conditions, int? delayTicks)
    {
        if (conditions is null || conditions.IsDefault) { ClearResponseConditions(); return; }
        _responseConditions = conditions;
        _responseDelayTicks = conditions.DelaySeconds is null ? null : delayTicks;
    }

    internal void ClearResponseConditions()
    {
        _responseConditions = null;
        _responseDelayTicks = null;
    }

    // 응답을 보내지 않는 조건은 Transferring에 머물러 시퀀스의 비전 결과 대기 제한 시간 경로로 가게 한다.
    private bool HoldsResponse => !_waitForExternalResult && _responseConditions?.Mode == VirtualCameraResponseMode.NoResponse;

    private PlaceholderInspectionDecision ResolveDecision() => _configuration.PixelInspection is not null
        ? _inspectionEvidence?.Decision ?? PlaceholderInspectionDecision.Fail : _responseConditions?.Mode switch
    {
        VirtualCameraResponseMode.AlwaysOk => PlaceholderInspectionDecision.Pass,
        VirtualCameraResponseMode.AlwaysNg => PlaceholderInspectionDecision.Fail,
        _ => _inspectionEvidence?.Decision ?? (_ngSampleFail ? PlaceholderInspectionDecision.Fail : _configuration.PlaceholderDecision)
    };
    internal string? TriggerInputChannelId => _configuration.TriggerInputChannelId;
    internal string? TriggerInputName => _configuration.TriggerInputName;
    internal bool AutoTriggerInput => _configuration.AutoTriggerInput;
    internal string? StrobeLightChannelId => _configuration.StrobeLightChannelId;
    /// <summary>BuiltIn and None cameras and Record-mode external cameras never wait for an external result, even while the run waits for external results.</summary>
    internal bool SkipsExternalInspection => _configuration.Inspection is { } inspection
        && (inspection.Provider is CameraInspectionProvider.BuiltIn or CameraInspectionProvider.None || inspection.Mode == CameraInspectionResultMode.Record);
    /// <summary>Provider of the per-camera inspection setting; null when the camera has none.</summary>
    internal CameraInspectionProvider? InspectionProvider => _configuration.Inspection?.Provider;
    /// <summary>Record-mode external camera: the external result is reference only and the built-in judgment branches.</summary>
    internal bool IsExternalRecord => _configuration.Inspection is { Mode: CameraInspectionResultMode.Record, Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D };
    /// <summary>Response timeout of an external camera that carries an inspection setting; null keeps the sequence step timeout.</summary>
    internal int? ExternalResultTimeoutSeconds => _configuration.Inspection is { Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D } inspection ? inspection.EffectiveTimeoutSeconds : null;

    internal string CreateNextAcquisitionId() => string.Concat(
        Id,
        "/frame/",
        (_acquisitionIdOrdinal + 1).ToString("D8", CultureInfo.InvariantCulture));

    /// <summary>
    /// Starts an acquisition from Idle or FrameReady. Busy and faulted cameras
    /// reject the request without changing their active acquisition.
    /// ngSample: the product is a planned NG sample (synthetic draws a defect, placeholder decision becomes Fail; image sets use a Truth NG item).
    /// ngSynthResolution: fixed-file camera only. On an NG sample (and for an image set without an NG item) the capture is replaced by a synthetic defect frame with the built-in judgment.
    /// </summary>
    public VirtualCameraTriggerResult Trigger(
        string? recipeId,
        VirtualCameraFrameEvidence? frameEvidence = null,
        VirtualCameraInspectionEvidence? inspectionEvidence = null,
        bool waitForExternalResult = false,
        string? workpieceComponentId = null,
        string? workpieceInstanceId = null,
        double axisOffset = 0,
        VirtualCameraCaptureInput? captureInput = null,
        bool ngSample = false,
        CaptureConditionValues? captureCondition = null,
        (int Width, int Height)? ngSynthResolution = null,
        double captureSimulationSeconds = 0,
        double thetaAxisPosition = 0,
        double placementX = 0,
        double placementY = 0,
        int? productFeedOrdinal = null)
    {
        if (Engine.AcquisitionRuntime.RequiresModule(_configuration))
            return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal);
        if (SkipsExternalInspection) waitForExternalResult = false;
        if (string.IsNullOrWhiteSpace(recipeId))
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.RecipeIdRequired,
                _acquisitionOrdinal);
        }

        if (_state is VirtualCameraState.Exposing
            or VirtualCameraState.Transferring
            or VirtualCameraState.AwaitingExternalResult)
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.CameraBusy,
                _acquisitionOrdinal);
        }

        if (_state == VirtualCameraState.Faulted)
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.CameraFaulted,
                _acquisitionOrdinal);
        }

        if (captureInput is not null && (!Enum.IsDefined(captureInput.Mode)
            || captureInput.Mode is VirtualCameraCaptureMode.Scene or VirtualCameraCaptureMode.Sample && _configuration.NumericalInput is null && _configuration.ImageGenerator?.MockSettings is null
            || !double.IsFinite(captureInput.RelativeX) || !double.IsFinite(captureInput.RelativeY)))
            return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal);

        var nextOrdinal = _acquisitionOrdinal + 1;
        var nextAcquisitionId = CreateNextAcquisitionId();
        var pixelRecipe = _configuration.PixelInspection;
        string? pixelProductId = captureInput?.WorkpieceInstanceId ?? workpieceInstanceId;
        if (pixelRecipe is not null && (_pixelReader is null || string.IsNullOrWhiteSpace(pixelProductId)
            || !double.IsFinite(captureSimulationSeconds) || captureSimulationSeconds < 0 || !double.IsFinite(thetaAxisPosition)
            || waitForExternalResult || frameEvidence is not null || inspectionEvidence is not null))
            return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal)
                with { NotMeasurableReason = _pixelReader is null ? "PixelReaderUnavailable" : "PixelInspectionInputInvalid" };
        var usesBuiltInImageJudgment = (_configuration.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) == CameraInspectionProvider.BuiltIn
            || _configuration.Inspection is { Provider: CameraInspectionProvider.External2D, Mode: CameraInspectionResultMode.Record };
        var roi = pixelRecipe is null && !waitForExternalResult && usesBuiltInImageJudgment
            ? _configuration.ImageJudgment?.Roi2D : null;
        NumericalCameraInput? numerical = null;
        var surface = _configuration.IndustrialSurface;
        var canDraw = _industrialDraw is not null && frameEvidence is null && inspectionEvidence is null &&
            (_configuration.SampleImage is not null ||
             _configuration.NumericalInput is { } input && input.RecipeName == recipeId && input.ConfirmedVersion == input.Version);
        // Acquisition IDs count accepted triggers across cycles. Never draw a replacement during replay.
        var order = _configuration.IndustrialReplayKeys;
        if (order is not null && (!canDraw || _acquisitionIdOrdinal >= order.Count))
            return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal)
                with { NotMeasurableReason = "IndustrialSampleUnavailable" };
        if (canDraw)
        {
            try
            {
                surface = _industrialDraw!.ForCapture(pixelProductId, productFeedOrdinal, nextOrdinal, order?[(int)_acquisitionIdOrdinal]);
            }
            catch (ArgumentException)
            {
                return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal)
                    with { NotMeasurableReason = "IndustrialSampleUnavailable" };
            }
        }
        string? imageSetProductKey = null;
        var imageSetOrder = 0;
        if (pixelRecipe is { Kind: CameraPixelInspectionKind.Text } || _configuration.ImageSet is not null || _configuration.ImageGenerator is not null)
        {
            if (_advanced is null)
                return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal);
            var request = new Engine.AdvancedCaptureRequest(recipeId, nextAcquisitionId, nextOrdinal, workpieceInstanceId, captureInput,
                ngSample, productFeedOrdinal, captureCondition, placementX, placementY, axisOffset, roi is not null);
            if (_advanced.Prepare(request, ref waitForExternalResult, ref frameEvidence, ref inspectionEvidence,
                out numerical, out imageSetProductKey, out imageSetOrder) is { } rejected)
                return rejected;
        }
        else if (_configuration.NumericalInput is { } settings)
        {
            if (settings.ConfirmedVersion != settings.Version) return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.RecipeVersionUnconfirmed, _acquisitionOrdinal);
            if (recipeId != settings.RecipeName) return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.RecipeMismatch, _acquisitionOrdinal);
            if (frameEvidence is not null || inspectionEvidence is not null) return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.InspectionEvidenceInvalid, _acquisitionOrdinal);
            if (pixelRecipe is { Kind: CameraPixelInspectionKind.Pose })
                settings = settings with { Yaw = settings.Yaw + thetaAxisPosition * pixelRecipe.ThetaDirection };
            bool builtIn = (_configuration.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) == CameraInspectionProvider.BuiltIn;
            if (!builtIn && settings.InvalidSamplePercent != 0) settings = settings with { InvalidSamplePercent = 0 };
            bool sampleOneField = _configuration.SamplesFixedJigFieldOfView && workpieceInstanceId is not null
                && captureInput is { Mode: VirtualCameraCaptureMode.Scene };
            // The explicit NG test in the run dialog overrides a recipe's normal specimen schedule.
            if (ngSample) settings = settings with { Defect = true, Specimens = null };
            numerical = NumericalCameraInput.GenerateForCamera(surface, CaptureConditionCameraSettings.Apply(settings, captureCondition, placementX, placementY), Id, nextAcquisitionId, nextOrdinal,
                axisOffset * (pixelRecipe?.XDirection ?? 1), waitForExternalResult, captureInput,
                !sampleOneField && _configuration.ScanLength > 0 && (_configuration.ScanAxisId is not null || _configuration.ScanConveyorId is { Length: > 0 })
                    ? _configuration.ScanLength : null,
                _configuration.ImageJudgment?.HeightNominalMillimeters, _configuration.ImageJudgment?.HeightToleranceMillimeters,
                builtIn ? _configuration.ImageJudgment?.MaxInvalidRatio : null, _configuration.ImageJudgment?.MaxDefectAreaSquareMillimeters,
                inspectPartialField: _configuration.InspectPartialField && captureInput is { Mode: VirtualCameraCaptureMode.Scene },
                productFeedOrdinal: productFeedOrdinal);
            frameEvidence = numerical.Frame;
            inspectionEvidence = waitForExternalResult ? null : numerical.Inspection;
        }
        else if (ngSample && ngSynthResolution is { } synthSize)
        {
            // 고정 파일 카메라의 NG 샘플 차례: 외부 검사를 기다리지 않고 합성 결함 영상과 내장 판정으로 대체한다.
            if (frameEvidence is not null || inspectionEvidence is not null) return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.InspectionEvidenceInvalid, _acquisitionOrdinal);
            numerical = GenerateNgSynthetic(recipeId, nextAcquisitionId, nextOrdinal, synthSize, captureCondition);
            frameEvidence = numerical.Frame;
            inspectionEvidence = numerical.Inspection;
            waitForExternalResult = false;
        }
        if (roi is not null && numerical is { Frame.PixelFormat: "Gray8", ImageNotMeasurableReason: not null })
        {
            // 제품이 시야에 비해 너무 작거나 커서 판정 불가: ROI 면적 판정을 하지 않고 Tick이 측정 불가(Faulted)로 끝낸다.
        }
        else if (roi is not null && numerical is { Frame.PixelFormat: "Gray8" } gray)
        {
            double limit = _configuration.ImageJudgment?.MaxDefectAreaSquareMillimeters ?? 2;
            var area = Gray8AreaJudge.Judge(gray.CopyBytes(), gray.Frame.Width, gray.Frame.Height,
                gray.MillimetersPerPixelX, gray.MillimetersPerPixelY, limit, roi);
            if (area.Outcome is not (Gray8AreaJudgmentOutcome.Pass or Gray8AreaJudgmentOutcome.Fail))
                return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.ImageNotJudgeable, _acquisitionOrdinal)
                    with { NotMeasurableReason = area.Outcome.ToString() };
            inspectionEvidence = CreateBuiltInInspection(nextAcquisitionId, recipeId, gray.Frame.FrameId,
                new VirtualCameraImageJudgment(
                    area.Outcome == Gray8AreaJudgmentOutcome.Pass ? VirtualCameraImageJudgmentOutcome.Pass : VirtualCameraImageJudgmentOutcome.Fail,
                    area.DefectAreaSquareMillimeters, limit, area.DefectPixels).WithProductOffset(area.ProductOffsetXMillimeters, area.ProductOffsetYMillimeters));
        }
        else if (roi is not null && _configuration.ImageSet is null && _configuration.ImageGenerator is null
            && (frameEvidence is null || frameEvidence.PixelFormat != "HeightMapFloat32LE"))
        {
            return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.ImageNotJudgeable, _acquisitionOrdinal)
                with { NotMeasurableReason = frameEvidence is { PixelFormat: not "Gray8" } ? "RoiFormatMismatch" : "RoiUnsupportedInput" };
        }

        CameraPoseMeasurement? poseMeasurement = null;
        CameraTextReading? textReading = null;
        if (pixelRecipe is not null && frameEvidence is not null && numerical is not null)
        {
            if (_advanced is null)
                return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, _acquisitionOrdinal);
            inspectionEvidence = _advanced.Inspect(pixelRecipe, frameEvidence, numerical, nextAcquisitionId, recipeId, pixelProductId!,
                captureSimulationSeconds, out poseMeasurement, out textReading);
        }

        if (frameEvidence is not null && !string.Equals(
                frameEvidence.FrameId,
                nextAcquisitionId,
                StringComparison.Ordinal))
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.FrameEvidenceInvalid,
                _acquisitionOrdinal);
        }
        if (inspectionEvidence is not null
            && (frameEvidence is null
                || inspectionEvidence.AcquisitionId != nextAcquisitionId
                || inspectionEvidence.CameraId != Id
                || inspectionEvidence.RecipeId != recipeId
                || inspectionEvidence.FrameId != frameEvidence.FrameId))
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.InspectionEvidenceInvalid,
                _acquisitionOrdinal);
        }
        if (waitForExternalResult && (frameEvidence is null && _configuration.ImageGenerator is null || inspectionEvidence is not null))
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.InspectionEvidenceInvalid,
                _acquisitionOrdinal);
        }

        if (!waitForExternalResult && _responseConditions is { RejectRequest: true })
        {
            return VirtualCameraTriggerResult.Rejected(
                VirtualCameraTriggerErrorCode.ResponseConditionRejected,
                _acquisitionOrdinal);
        }

        // 예제 영상은 기존 촬영 요청이 승인된 뒤에만 만든다. 판정과 응답 시간은 원래 카메라 설정을 따른다.
        if (frameEvidence is null && !HasImageGenerator && !HasImageSet && _configuration.SampleImage is { } sample)
        {
            bool defect = ngSample || _configuration.PlaceholderDecision == PlaceholderInspectionDecision.Fail;
            var image = CaptureConditionCameraSettings.Apply(sample with { Defect = defect }, captureCondition, placementX, placementY);
            if (image.Validate() is null)
            {
                var generated = NumericalCameraInput.GenerateForCamera(surface, image, Id, nextAcquisitionId, nextOrdinal);
                frameEvidence = generated.Frame;
                numerical = generated.BindRawRaster(frameEvidence);
            }
        }

        _acquisitionOrdinal = nextOrdinal;
        _acquisitionIdOrdinal++;
        _ngSampleFail = ngSample && _configuration.ImageSet is null;
        if (imageSetProductKey is not null) _advanced!.CommitProduct(imageSetProductKey, imageSetOrder);
        _currentAcquisitionId = nextAcquisitionId;
        _currentRecipeId = recipeId;
        _currentWorkpieceComponentId = captureInput?.WorkpieceComponentId ?? workpieceComponentId;
        _currentWorkpieceInstanceId = captureInput?.WorkpieceInstanceId ?? workpieceInstanceId;
        // 지연 합계는 최소 2틱(노출 1 + 전송 1)이며 노출 + 전송이 지정값과 같다.
        var delayTotal = !waitForExternalResult && _responseDelayTicks is { } delay ? Math.Max(2, delay) : 0;
        _exposureTicksRemaining = delayTotal > 0 ? delayTotal - 1 : _configuration.ExposureTicks;
        _transferTicksPlanned = delayTotal > 0 ? 1 : _configuration.TransferTicks;
        _transferTicksRemaining = 0;
        _result = null;
        _numericalInput = numerical;
        _captureInput = captureInput;
        _frameEvidence = frameEvidence;
        _inspectionEvidence = inspectionEvidence;
        _externalResultEvidence = null;
        _poseMeasurement = poseMeasurement;
        _textReading = textReading;
        _waitForExternalResult = waitForExternalResult;
        _awaitingGeneratedImage = _configuration.ImageGenerator is { MockSettings: null };
        _state = VirtualCameraState.Exposing;

        return VirtualCameraTriggerResult.Accepted(
            _currentAcquisitionId,
            _acquisitionOrdinal);
    }

    /// <summary>
    /// Advances the active acquisition by exactly one fixed simulation tick.
    /// Exposure and transfer never consume the same tick.
    /// </summary>
    public VirtualCameraTickResult Tick()
    {
        VirtualCameraTickTransition transition = VirtualCameraTickTransition.None;
        VirtualCameraAcquisitionResult? completedAcquisition = null;

        if (_state == VirtualCameraState.Exposing && _awaitingGeneratedImage)
        {
            // 생성 이미지가 올 때까지 노출 카운트를 줄이지 않는다.
        }
        else if (_state == VirtualCameraState.Exposing)
        {
            _exposureTicksRemaining--;

            if (_exposureTicksRemaining == 0)
            {
                _transferTicksRemaining = _transferTicksPlanned;
                _state = VirtualCameraState.Transferring;
                transition = VirtualCameraTickTransition.ExposureCompleted;
            }
        }
        else if (_state == VirtualCameraState.Transferring && !HoldsResponse)
        {
            _transferTicksRemaining--;

            if (_transferTicksRemaining == 0)
            {
                if (_waitForExternalResult)
                {
                    _state = VirtualCameraState.AwaitingExternalResult;
                    transition = VirtualCameraTickTransition.ExternalResultPending;
                }
                else if (_responseConditions?.Mode == VirtualCameraResponseMode.ProcessingError)
                {
                    Fault();
                }
                else if (_configuration.PixelInspection is null && (_numericalInput?.HeightMapMeasurement?.NotMeasurableReason is not null
                    || _numericalInput?.ImageNotMeasurableReason is not null && InspectionProvider != CameraInspectionProvider.None))
                {
                    // The frame has transferred. Retain it for the run record while the sequence takes its vision error path.
                    _measurementFault = true;
                    _state = VirtualCameraState.Faulted;
                    transition = VirtualCameraTickTransition.ImageNotMeasurable;
                }
                else
                {
                    _result = new VirtualCameraAcquisitionResult(
                        _currentAcquisitionId!,
                        Id,
                        _currentRecipeId!,
                        _acquisitionOrdinal,
                        _frameEvidence?.RawRaster is not null && InspectionProvider == CameraInspectionProvider.None
                            ? PlaceholderInspectionDecision.Pass : ResolveDecision(),
                        _frameEvidence,
                        _inspectionEvidence,
                        WorkpieceComponentId: _currentWorkpieceComponentId,
                        WorkpieceInstanceId: _currentWorkpieceInstanceId,
                        NumericalInput: _numericalInput,
                        CaptureInput: _captureInput)
                    {
                        ForcedDecision = _configuration.PixelInspection is null
                            && _responseConditions?.Mode is VirtualCameraResponseMode.AlwaysOk or VirtualCameraResponseMode.AlwaysNg,
                        PoseMeasurement = _poseMeasurement,
                        TextReading = _textReading
                    };
                    _state = VirtualCameraState.FrameReady;
                    transition = VirtualCameraTickTransition.FrameReady;
                    completedAcquisition = _result;
                }
            }
        }

        return new VirtualCameraTickResult(
            CaptureSnapshot(),
            transition,
            completedAcquisition);
    }

    // Validate 한도(해상도 1~4096)에 맞춘다. 레시피 이름은 판정 증거와 같아야 하므로 recipeId를 그대로 쓴다.
    internal NumericalCameraInput GenerateNgSynthetic(string recipeId, string acquisitionId, long ordinal, (int Width, int Height) size, CaptureConditionValues? captureCondition) =>
        NumericalCameraInput.Generate(
            CaptureConditionCameraSettings.Apply(new NumericalCameraSettings { Defect = true, RecipeName = recipeId, ResolutionWidth = Math.Clamp(size.Width, 1, 4096), ResolutionHeight = Math.Clamp(size.Height, 1, 4096) }, captureCondition),
            Id, acquisitionId, ordinal, maxDefectAreaSquareMillimeters: _configuration.ImageJudgment?.MaxDefectAreaSquareMillimeters);

    public bool MarkWorkpiece(string productId, string text, out string? reason)
    {
        if (_advanced is not null && Engine.AcquisitionRuntime.IsAvailable) return _advanced.MarkWorkpiece(productId, text, out reason);
        reason = "PixelReaderUnavailable";
        return false;
    }

    public bool TryReadPose(string acquisitionId, string productId, string coordinateFrame, string xAxisId,
        string thetaAxisId, double nowSeconds, out CameraPoseMeasurement? measurement, out string? reason)
    {
        measurement = null;
        reason = null;
        var recipe = _configuration.PixelInspection;
        var pose = _result?.PoseMeasurement;
        var frame = _result?.FrameEvidence;
        if (_state != VirtualCameraState.FrameReady || recipe?.Kind != CameraPixelInspectionKind.Pose || pose is null || frame is null)
            reason = "PoseNotReady";
        else if (string.IsNullOrWhiteSpace(productId) || pose.Identity.ProductId != productId || _currentWorkpieceInstanceId != productId)
            reason = "PoseProductMismatch";
        else if (pose.Identity.CameraId != Id || pose.Identity.AcquisitionId != acquisitionId || _currentAcquisitionId != acquisitionId
            || pose.Identity.FrameId != frame.FrameId || frame.FrameId != acquisitionId || pose.Identity.InputSha256 != frame.ContentSha256)
            reason = "PoseFrameMismatch";
        else if (pose.CoordinateFrame != coordinateFrame || pose.XAxisId != xAxisId || pose.ThetaAxisId != thetaAxisId
            || pose.XDirection != recipe.XDirection || pose.ThetaDirection != recipe.ThetaDirection)
            reason = "PoseCoordinateMismatch";
        else if (!double.IsFinite(nowSeconds) || !double.IsFinite(pose.Identity.CaptureSimulationSeconds)
            || nowSeconds < pose.Identity.CaptureSimulationSeconds || nowSeconds - pose.Identity.CaptureSimulationSeconds > recipe.MaxAgeSeconds)
            reason = "PoseExpired";
        else reason = pose.InvalidReason(recipe);
        if (reason is not null) return false;
        measurement = pose;
        return true;
    }

    internal VirtualCameraInspectionEvidence CreateBuiltInInspection(string acquisitionId, string recipeId, string frameId, VirtualCameraImageJudgment judgment)
    {
        var metrics = new Dictionary<string, double>(StringComparer.Ordinal) { ["defectAreaSquareMillimeters"] = judgment.DefectAreaSquareMillimeters, ["maxDefectAreaSquareMillimeters"] = judgment.MaxDefectAreaSquareMillimeters, ["defectPixels"] = judgment.DefectPixels };
        // 시안 judge2D 결과 줄과 같이 제품 중심 어긋남을 함께 남긴다. 판정 기준에는 쓰지 않는다.
        if (judgment.ProductOffsetXMillimeters is { } offsetX && judgment.ProductOffsetYMillimeters is { } offsetY)
        {
            metrics["productOffsetXMillimeters"] = offsetX;
            metrics["productOffsetYMillimeters"] = offsetY;
        }
        return new VirtualCameraInspectionEvidence("builtin-area/" + acquisitionId, acquisitionId, Id, recipeId, frameId, judgment.Outcome == VirtualCameraImageJudgmentOutcome.Pass ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail, "내장 간이 판정 · 어두운 결함 면적", metrics);
    }

    /// <summary>
    /// Accepts the generated image of the current acquisition; exposure starts on the next tick.
    /// judgment (Pass/Fail) is the built-in judgment the app computed beforehand; it is ignored while the acquisition waits for an external result.
    /// </summary>
    public VirtualCameraGeneratedImageAdmission ApplyGeneratedImage(VirtualCameraFrameEvidence frame, VirtualCameraImageJudgment? judgment = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!_awaitingGeneratedImage || _state != VirtualCameraState.Exposing) return VirtualCameraGeneratedImageAdmission.Rejected(VirtualCameraGeneratedImageAdmissionErrorCode.NotAwaitingGeneratedImage);
        if (!string.Equals(frame.FrameId, _currentAcquisitionId, StringComparison.Ordinal)) return VirtualCameraGeneratedImageAdmission.Rejected(VirtualCameraGeneratedImageAdmissionErrorCode.FrameMismatch);
        _frameEvidence = frame;
        if (!_waitForExternalResult && judgment is { Outcome: VirtualCameraImageJudgmentOutcome.Pass or VirtualCameraImageJudgmentOutcome.Fail })
        {
            _inspectionEvidence = CreateBuiltInInspection(_currentAcquisitionId!, _currentRecipeId!, frame.FrameId, judgment);
        }

        _awaitingGeneratedImage = false;
        return VirtualCameraGeneratedImageAdmission.Applied();
    }

    public VirtualCameraExternalResultAdmissionResult ApplyExternalResult(
        VirtualCameraExternalResultEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);

        if (_externalResultEvidence is { } existing)
        {
            return existing.TransactionId == evidence.TransactionId
                && existing.ResultMessageId == evidence.ResultMessageId
                && string.Equals(
                    existing.ResultDocumentSha256,
                    evidence.ResultDocumentSha256,
                    StringComparison.Ordinal)
                ? VirtualCameraExternalResultAdmissionResult.Idempotent()
                : VirtualCameraExternalResultAdmissionResult.Rejected(
                    VirtualCameraExternalResultAdmissionErrorCode.ConflictingDuplicate);
        }

        if (_state != VirtualCameraState.AwaitingExternalResult)
        {
            return VirtualCameraExternalResultAdmissionResult.Rejected(
                VirtualCameraExternalResultAdmissionErrorCode.NotAwaitingExternalResult);
        }
        if (!string.Equals(evidence.Correlation.CameraId, Id, StringComparison.Ordinal)
            || !string.Equals(
                evidence.Correlation.AcquisitionId,
                _currentAcquisitionId,
                StringComparison.Ordinal))
        {
            return VirtualCameraExternalResultAdmissionResult.Rejected(
                VirtualCameraExternalResultAdmissionErrorCode.AcquisitionMismatch);
        }
        if (_frameEvidence is null
            || !string.Equals(evidence.Correlation.FrameId, _frameEvidence.FrameId, StringComparison.Ordinal)
            || !string.Equals(
                evidence.Correlation.InputSha256,
                _numericalInput?.RegisteredExternalPayloadSha256 ?? _frameEvidence.ContentSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            return VirtualCameraExternalResultAdmissionResult.Rejected(
                VirtualCameraExternalResultAdmissionErrorCode.FrameMismatch);
        }

        _externalResultEvidence = evidence;
        _waitForExternalResult = false;
        if (evidence.Decision is not { } decision)
        {
            _state = VirtualCameraState.Faulted;
            _result = null;
            return VirtualCameraExternalResultAdmissionResult.Applied(terminalFailure: true);
        }

        _result = new VirtualCameraAcquisitionResult(
            _currentAcquisitionId!,
            Id,
            _currentRecipeId!,
            _acquisitionOrdinal,
            decision,
            _frameEvidence,
            ExternalResultEvidence: evidence,
            WorkpieceComponentId: _currentWorkpieceComponentId,
            WorkpieceInstanceId: _currentWorkpieceInstanceId,
            NumericalInput: _numericalInput,
            CaptureInput: _captureInput);
        _state = VirtualCameraState.FrameReady;
        return VirtualCameraExternalResultAdmissionResult.Applied(terminalFailure: false);
    }

    /// <summary>
    /// Enters the explicit fault state for deterministic future fault injection.
    /// Reset is the only recovery path.
    /// </summary>
    public VirtualCameraSnapshot Fault()
    {
        _measurementFault = false;
        _state = VirtualCameraState.Faulted;
        _numericalInput = null;
        _captureInput = null;
        _exposureTicksRemaining = 0;
        _transferTicksRemaining = 0;
        _result = null;
        _poseMeasurement = null;
        _textReading = null;
        _frameEvidence = null;
        _inspectionEvidence = null;
        _externalResultEvidence = null;
        _waitForExternalResult = false;
        _awaitingGeneratedImage = false;
        _currentWorkpieceComponentId = null;
        _currentWorkpieceInstanceId = null;
        return CaptureSnapshot();
    }

    public void Reset()
    {
        _acquisitionIdOrdinal = 0;
        ResetCycle();
    }

    internal void ResetCycle()
    {
        _acquisitionOrdinal = 0;
        _industrialDraw?.EndCycle();
        _advanced?.ResetCycle();
        ClearCaptureState();
    }

    internal void DiscardConditionCapture(string? acquisitionId)
    {
        if (acquisitionId is not null && _currentAcquisitionId == acquisitionId
            && _state is VirtualCameraState.FrameReady or VirtualCameraState.AwaitingExternalResult)
            ClearCaptureState();
    }

    private void ClearCaptureState()
    {
        _measurementFault = false;
        _state = VirtualCameraState.Idle;
        _currentAcquisitionId = null;
        _currentRecipeId = null;
        _currentWorkpieceComponentId = null;
        _currentWorkpieceInstanceId = null;
        _exposureTicksRemaining = 0;
        _transferTicksRemaining = 0;
        _result = null;
        _poseMeasurement = null;
        _textReading = null;
        _frameEvidence = null;
        _inspectionEvidence = null;
        _externalResultEvidence = null;
        _waitForExternalResult = false;
        _awaitingGeneratedImage = false;
        _numericalInput = null;
        _captureInput = null;
        _ngSampleFail = false;
        _transferTicksPlanned = 0;
    }

    public VirtualCameraSnapshot CaptureSnapshot() =>
        new(
            Id,
            Name,
            _state,
            _acquisitionOrdinal,
            _currentAcquisitionId,
            _currentRecipeId,
            _exposureTicksRemaining,
            _transferTicksRemaining,
            _result,
            _frameEvidence,
            _externalResultEvidence,
            _numericalInput,
            _captureInput)
        {
            AwaitingGeneratedImage = _awaitingGeneratedImage,
            WaitingForExternalResult = _waitForExternalResult,
            PixelInspection = _configuration.PixelInspection,
            MeasurementFault = _measurementFault,
            WorkpieceId = _currentWorkpieceInstanceId ?? _currentWorkpieceComponentId
        };
}
