using System.Security.Cryptography;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Modules.Acquisition;

internal sealed class AdvancedCameraRuntime(DeterministicVirtualCamera camera, ICameraPixelReader? reader) : IAdvancedCameraRuntime
{
    private readonly Dictionary<string, int> _imageSetProductOrder = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _productMarks = new(StringComparer.Ordinal);

    public void ResetCycle()
    {
        _productMarks.Clear();
        _imageSetProductOrder.Clear();
    }

    public void CommitProduct(string key, int order) => _imageSetProductOrder.TryAdd(key, order);

    public bool MarkWorkpiece(string productId, string text, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(productId) || camera.Configuration.PixelInspection?.Kind != CameraPixelInspectionKind.Text)
            reason = "MarkProductOrRecipeInvalid";
        else if (camera.State is not (VirtualCameraState.Idle or VirtualCameraState.FrameReady)) reason = "MarkCameraNotReady";
        else if (reader is null) reason = "PixelReaderUnavailable";
        else if (text is null || reader.RenderMark(text) is null) reason = "UnsupportedMarkText";
        else
        {
            _productMarks[productId] = text;
            return true;
        }
        return false;
    }

    public VirtualCameraTriggerResult? Prepare(in AdvancedCaptureRequest request, ref bool waitForExternalResult,
        ref VirtualCameraFrameEvidence? frameEvidence, ref VirtualCameraInspectionEvidence? inspectionEvidence,
        out NumericalCameraInput? numerical, out string? imageSetProductKey, out int imageSetOrder)
    {
        var (recipeId, nextAcquisitionId, nextOrdinal, workpieceInstanceId, captureInput, ngSample, productFeedOrdinal,
            captureCondition, placementX, placementY, axisOffset, hasRoi) = request;
        var pixelRecipe = camera.Configuration.PixelInspection;
        var pixelProductId = captureInput?.WorkpieceInstanceId ?? workpieceInstanceId;
        numerical = null;
        imageSetProductKey = null;
        imageSetOrder = 0;
        if (pixelRecipe is { Kind: CameraPixelInspectionKind.Text })
        {
            if (camera.Configuration.NumericalInput is not { } textSettings || textSettings.RecipeName != recipeId
                || textSettings.ConfirmedVersion != textSettings.Version)
                return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.RecipeMismatch, nextOrdinal - 1);
            var markSettings = CaptureConditionCameraSettings.Apply(textSettings, captureCondition);
            var raster = _productMarks.TryGetValue(pixelProductId!, out var mark) ? reader!.RenderMark(mark, markSettings.BlurRadius) : null;
            if (raster is null)
            {
                var blank = new byte[18 * 22];
                Array.Fill(blank, (byte)255);
                raster = new(18, 22, blank);
            }
            frameEvidence = new(nextAcquisitionId, $"virtual-mark/{camera.Id}/{nextOrdinal}.gray8",
                Convert.ToHexString(SHA256.HashData(raster.Pixels)), raster.Pixels.LongLength, raster.Width, raster.Height, "Gray8");
            numerical = NumericalCameraInput.TryRestore(frameEvidence, raster.Pixels);
        }
        else if (camera.Configuration.ImageSet is { } set)
        {
            if (frameEvidence is not null || inspectionEvidence is not null) return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.InspectionEvidenceInvalid, nextOrdinal - 1);
            // An acquisition without a product id counts as a new product.
            imageSetProductKey = captureInput?.WorkpieceInstanceId ?? workpieceInstanceId ?? "#acquisition-" + nextOrdinal;
            imageSetOrder = _imageSetProductOrder.TryGetValue(imageSetProductKey, out var seenOrder) ? seenOrder : _imageSetProductOrder.Count;
            var imageSetIndex = imageSetOrder % set.Items.Count;
            var synthesizeNg = false;
            ProductSampleObservation? observation = null;
            if (camera.Configuration.ReplayLocations is { } locations)
            {
                // 재생 순서는 같은 제품의 재촬영도 구분한다. 순환·NG 대체·합성으로 다른 장을 넣지 않는다.
                if (locations.Count != set.Items.Count || camera.AcceptedCaptureCount >= locations.Count)
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1);
                imageSetIndex = (int)camera.AcceptedCaptureCount;
            }
            else if (set.TrialItemIndex is int selected)
            {
                // Retain the original run-list index in frame evidence, even when the trial selects a single image.
                imageSetIndex = selected;
            }
            else if (set.ProductSamples is { } productSamples)
            {
                if (productFeedOrdinal is not int ordinal || ordinal <= 0)
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1)
                        with { NotMeasurableReason = "ProductSampleIdentityUnavailable" };
                (imageSetIndex, observation) = productSamples.ForProduct(ordinal);
                if (imageSetIndex < 0)
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1)
                        with { NotMeasurableReason = "ProductSampleApprovedViewMissing" };
            }
            else if (ngSample)
            {
                // 이번 실행 NG 샘플은 Truth가 NG인 항목 중에서 고른다. NG 항목이 없으면 합성 결함 영상으로 대체한다.
                var ngIndexes = new List<int>();
                for (var i = 0; i < set.Items.Count; i++)
                    if (string.Equals(set.Items[i].Truth, "NG", StringComparison.OrdinalIgnoreCase)) ngIndexes.Add(i);
                if (ngIndexes.Count > 0) imageSetIndex = ngIndexes[imageSetOrder % ngIndexes.Count];
                else if (set.UseOnlyApprovedInputs)
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1)
                        with { NotMeasurableReason = "ApprovedNgInputMissing" };
                else if (set.Items[imageSetIndex].RegisteredHeight is not null)
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1)
                        with { NotMeasurableReason = "HeightReferenceNgRoleMissing" };
                else synthesizeNg = true;
            }
            if (set.Items[imageSetIndex] is { RawRasterInput: { } prepared } rawItem)
            {
                if (waitForExternalResult || (rawItem.ApprovedHeightInspection is null && camera.InspectionProvider != CameraInspectionProvider.None))
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1);
                var source = prepared.Frame;
                frameEvidence = new VirtualCameraFrameEvidence(nextAcquisitionId, source.SourceRelativePath, source.ContentSha256,
                    source.ContentLength, source.Width, source.Height, source.PixelFormat)
                { RawRaster = source.RawRaster, ImageSetId = set.SetId, ImageSetItemIndex = imageSetIndex, Truth = rawItem.Truth, ProductSample = observation };
                numerical = rawItem.ApprovedHeightInspection is { } height
                    ? ApprovedHeightInspector.Bind(prepared, frameEvidence, camera.Id, recipeId, height.Measurement, height.WithinLimit)
                    : prepared.BindRawRaster(frameEvidence);
                inspectionEvidence = numerical.Inspection;
            }
            else if (set.Items[imageSetIndex] is { RegisteredHeight: { } heightReference } heightItem)
            {
                if (workpieceInstanceId is null && captureInput?.WorkpieceInstanceId is null
                    || waitForExternalResult != (camera.Configuration.Inspection?.Provider == CameraInspectionProvider.External3D))
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.CaptureInputInvalid, nextOrdinal - 1)
                        with { NotMeasurableReason = "HeightReferenceRequiresLocalProductCapture" };
                numerical = heightReference.Acquire(camera.Id, nextAcquisitionId, recipeId, set.SetId, imageSetIndex, heightItem.Truth, waitForExternalResult);
                frameEvidence = numerical.Frame;
                inspectionEvidence = numerical.Inspection;
            }
            else if (synthesizeNg)
            {
                numerical = camera.GenerateNgSynthetic(recipeId, nextAcquisitionId, nextOrdinal, (set.Items[0].Source.Width, set.Items[0].Source.Height), captureCondition);
                frameEvidence = numerical.Frame;
                inspectionEvidence = numerical.Inspection;
                waitForExternalResult = false;
            }
            else
            {
                var item = set.Items[imageSetIndex];
                frameEvidence = item.Source.CreateEvidence(nextAcquisitionId) with
                { ImageSetId = set.SetId, ImageSetItemIndex = imageSetIndex, Truth = item.Truth, ProductSample = observation };
                if (hasRoi && frameEvidence.PixelFormat != "HeightMapFloat32LE" && item.Judgment is null)
                    return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.ImageNotJudgeable, nextOrdinal - 1)
                        with { NotMeasurableReason = frameEvidence.PixelFormat == "Gray8" ? "RoiJudgmentUnavailable" : "RoiFormatMismatch" };
                // 외부 검사를 기다리지 않을 때만 실행 전에 만든 내장 간이 판정을 쓴다. 판정 불가는 NG가 아니라 트리거 거부(알람)다.
                if (!waitForExternalResult && item.Judgment is { } judgment)
                {
                    if (judgment.Outcome == VirtualCameraImageJudgmentOutcome.NotMeasurable)
                        return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.ImageNotJudgeable, nextOrdinal - 1)
                            with { NotMeasurableReason = !hasRoi ? null : judgment.NotMeasurableReason };
                    inspectionEvidence = camera.CreateBuiltInInspection(nextAcquisitionId, recipeId, frameEvidence.FrameId, judgment);
                }
            }
        }
        else if (camera.Configuration.ImageGenerator is { } generator)
        {
            // 생성 카메라의 프레임은 외부 생성 프로그램 응답으로만 정해진다. 가상 생성기(MockSettings)는 엔진이 내장 합성으로 즉시 만든다.
            if (frameEvidence is not null || inspectionEvidence is not null) return VirtualCameraTriggerResult.Rejected(VirtualCameraTriggerErrorCode.InspectionEvidenceInvalid, nextOrdinal - 1);
            if (generator.MockSettings is { } mock)
            {
                // 판정 증거의 레시피 ID가 트리거 recipeId와 같아야 하므로 RecipeName을 맞춘다.
                mock = mock with { RecipeName = recipeId };
                numerical = NumericalCameraInput.Generate(CaptureConditionCameraSettings.Apply(ngSample && !mock.Defect ? mock with { Defect = true } : mock, captureCondition, placementX, placementY), camera.Id, nextAcquisitionId, nextOrdinal, axisOffset, waitForExternalResult, captureInput, null, null, null, null, camera.Configuration.ImageJudgment?.MaxDefectAreaSquareMillimeters);
                frameEvidence = numerical.Frame with { GenerationId = $"mock-gen-0.1:{camera.Id}:{nextAcquisitionId}" };
                inspectionEvidence = waitForExternalResult ? null : numerical.Inspection;
            }
        }
        return null;
    }

    public VirtualCameraInspectionEvidence Inspect(CameraPixelInspectionDefinition pixelRecipe, VirtualCameraFrameEvidence frameEvidence,
        NumericalCameraInput numerical, string nextAcquisitionId, string recipeId, string pixelProductId, double captureSimulationSeconds,
        out CameraPoseMeasurement? poseMeasurement, out CameraTextReading? textReading)
    {
        poseMeasurement = null;
        textReading = null;
        VirtualCameraInspectionEvidence inspectionEvidence;
        var identity = new CameraMeasurementIdentity(camera.Id, nextAcquisitionId, frameEvidence.FrameId,
            pixelProductId!, frameEvidence.ContentSha256, captureSimulationSeconds);
        var pixels = numerical.CopyBytes();
        if (pixelRecipe.Kind == CameraPixelInspectionKind.Pose)
        {
            var reading = reader!.ReadPose(pixels, frameEvidence.Width, frameEvidence.Height,
                numerical.MillimetersPerPixelX, numerical.MillimetersPerPixelY);
            poseMeasurement = new(identity,
                reading.XMillimeters is { } measuredX && double.IsFinite(measuredX) ? measuredX * pixelRecipe.XDirection : null,
                reading.ThetaDegrees is { } measuredTheta && double.IsFinite(measuredTheta) ? measuredTheta * pixelRecipe.ThetaDirection : null,
                pixelRecipe.CoordinateFrame, pixelRecipe.XAxisId, pixelRecipe.ThetaAxisId, pixelRecipe.XDirection, pixelRecipe.ThetaDirection,
                NotMeasurableReason: reading.Reason);
            bool valid = poseMeasurement.InvalidReason(pixelRecipe) is null;
            if (!valid) poseMeasurement = poseMeasurement with { NotMeasurableReason = poseMeasurement.InvalidReason(pixelRecipe) };
            bool pass = valid && Math.Abs(poseMeasurement.XMillimeters!.Value) <= pixelRecipe.XToleranceMillimeters
                && Math.Abs(poseMeasurement.ThetaDegrees!.Value) <= pixelRecipe.ThetaToleranceDegrees;
            var metrics = new Dictionary<string, double>();
            if (poseMeasurement.XMillimeters is { } x && double.IsFinite(x)) metrics["X mm"] = x;
            if (poseMeasurement.ThetaDegrees is { } theta && double.IsFinite(theta)) metrics["θ deg"] = theta;
            metrics["X tolerance mm"] = pixelRecipe.XToleranceMillimeters;
            metrics["θ tolerance deg"] = pixelRecipe.ThetaToleranceDegrees;
            inspectionEvidence = new("pixel-pose/" + nextAcquisitionId, nextAcquisitionId, camera.Id, recipeId, frameEvidence.FrameId,
                pass ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail,
                valid ? "LocalPixelPose" : "LocalPixelPoseNotMeasurable", metrics);
        }
        else
        {
            var reading = reader!.ReadText(pixels, frameEvidence.Width, frameEvidence.Height);
            var outcome = reading.Text is null ? CameraTextReadingOutcome.Unreadable
                : string.Equals(reading.Text, pixelRecipe.ExpectedText, StringComparison.Ordinal) ? CameraTextReadingOutcome.Match : CameraTextReadingOutcome.Mismatch;
            textReading = new(identity, pixelRecipe.ExpectedText, reading.Text, outcome, reader.SupportedAlphabet,
                _productMarks.ContainsKey(pixelProductId!) ? reading.Reason : "ProductNotMarked");
            inspectionEvidence = new("pixel-text/" + nextAcquisitionId, nextAcquisitionId, camera.Id, recipeId, frameEvidence.FrameId,
                outcome == CameraTextReadingOutcome.Match ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail,
                "LocalPixelText");
        }
        return inspectionEvidence;
    }
}
