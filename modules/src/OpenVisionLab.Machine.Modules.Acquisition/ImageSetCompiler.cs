using System.Security.Cryptography;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Modules.Acquisition;

internal sealed class ImageSetCompiler : IImageSetCompiler
{
    public VirtualCameraImageGenerator CreateGenerator(CameraImageGeneratorDefinition generator, CameraGeometryDefinition? geometry, bool mock) =>
        new(generator.TimeoutSeconds, mock ? CreateMockGeneratorSettings(geometry) : null);

    // 가상 생성기: 시야 120 · 해상도 128 · Gray8 2D 합성을 기본으로 하고, 카메라 지오메트리가 있으면 그 시야 · 해상도 · 장착 값을 쓴다.
    private static NumericalCameraSettings CreateMockGeneratorSettings(CameraGeometryDefinition? geometry) =>
        geometry is null
            ? new NumericalCameraSettings { FieldOfView = 120, ResolutionWidth = 128, ResolutionHeight = 128 }
            : new NumericalCameraSettings { FieldOfView = geometry.FieldOfViewWidth, FieldOfViewHeight = geometry.FieldOfViewHeight, ResolutionWidth = geometry.ResolutionWidth, ResolutionHeight = geometry.ResolutionHeight, AxisId = geometry.AxisId, CameraOffsetX = geometry.OffsetX, CameraCenterY = geometry.CenterY };

    public VirtualCameraImageSet BuildImageSet(string setId, MachineProjectDocument? project, DeviceDefinition device, VirtualCameraDefinition camera, IReadOnlyList<ImageSetDefinition>? imageSets,
        IReadOnlyCollection<VirtualCameraImageSetJudgment>? imageSetJudgments, bool registeredHeight, Func<string, int, byte[]>? readHeightReference,
        Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster)
    {
        ImageSetDefinition set = imageSets?.FirstOrDefault(candidate => candidate is not null && string.Equals(candidate.Id, setId, StringComparison.Ordinal))
            ?? throw new ArgumentException($"이미지 세트 '{setId}'를 레시피에서 찾을 수 없습니다.");
        var included = set.GetRunItems(camera.ImageSetRunInput);
        if (included.Count == 0) throw new ArgumentException("이미지 세트에 실행에 쓸 이미지가 없거나 승인한 원시 정보가 바뀌었습니다.");

        bool rawSet = set.Generation is not null && included.Any(static item => item.GenerationOutput?.Raster is not null);
        if (rawSet && included.Any(static item => item.GenerationOutput?.Raster is null))
            throw new ArgumentException("GeneratedRasterMixedFormats: select a set with a common capture format.");
        if (!rawSet && registeredHeight && included.Count != 1)
            throw new ArgumentException("HeightReferenceRegistration: select exactly one active reference item for the camera.");
        List<VirtualCameraImageSetJudgment> judgments = imageSetJudgments?.Where(judgment => judgment is not null && string.Equals(judgment.CameraId, device.Id, StringComparison.Ordinal)).ToList() ?? [];
        var trial = judgments.FirstOrDefault(j => j.TrialItemIndex.HasValue);
        if (trial?.TrialItemIndex is int selected && (judgments.Count != 1 || selected < 0 || selected >= included.Count ||
            set.Origin != ImageSetOrigin.Imported || set.Generation is not null || registeredHeight || camera.ProductSampleViews is not null ||
            included[selected].File != trial.File || trial.Judgment.Outcome == VirtualCameraImageJudgmentOutcome.NotMeasurable))
            throw new ArgumentException("Invalid image range selection.");
        var items = new List<VirtualCameraImageSetItem>();
        for (var index = 0; index < included.Count; index++)
        {
            var item = included[index];
            var truth = set.Generation is null ? item.Truth : camera.ImageSetRunInput!.Items[index].Truth;
            var source = new VirtualCameraExternalSource($"{set.Folder}/{item.File}", item.Sha256, item.Length, item.Width, item.Height, item.PixelFormat);
            if (rawSet)
            {
                (NumericalCameraInput input, ApprovedHeightInspection? heightInspection) prepared;
                try { prepared = PrepareGeneratedRaster(set.Folder, camera, item, source, readGeneratedRaster); }
                catch (ArgumentException error) { throw new MachineProjectRuntimeCameraCompiler.CameraAssetException(item.File, error); }
                items.Add(new VirtualCameraImageSetItem(source, truth)
                {
                    RawRasterInput = prepared.input,
                    ApprovedHeightInspection = prepared.heightInspection,
                });
                continue;
            }
            if (registeredHeight)
            {
                RegisteredHeightReference reference;
                try { reference = RegisteredHeightReference.Prepare(project, device, camera, item, source, readHeightReference); }
                catch (ArgumentException error) { throw new MachineProjectRuntimeCameraCompiler.CameraAssetException(item.File, error); }
                items.Add(new VirtualCameraImageSetItem(source, truth) { RegisteredHeight = reference });
                continue;
            }
            VirtualCameraImageJudgment? judgment = null;
            if (judgments.Count > 0 && (trial is null || trial.TrialItemIndex == index))
            {
                judgment = judgments.FirstOrDefault(candidate => string.Equals(candidate.File, item.File, StringComparison.Ordinal)
                    && string.Equals(candidate.Sha256, item.Sha256, StringComparison.OrdinalIgnoreCase))?.Judgment
                    ?? throw new ArgumentException($"이미지 '{item.File}'의 내장 간이 판정 결과가 없거나 이미지와 맞지 않습니다.");
            }
            items.Add(new VirtualCameraImageSetItem(source, truth, judgment));
        }
        CameraProductSamples? productSamples = null;
        if (camera.ProductSampleViews is { } cameraViews)
        {
            if (set.Generation?.CameraId != device.Id || camera.ImageSetRunInput is null)
                throw new ArgumentException("ProductSampleApprovedSetRequired");
            productSamples = CameraProductSamples.Prepare(set.Id, included, camera.ImageSetRunInput,
                project?.ProductDefectSamples ?? [], cameraViews);
        }
        return new VirtualCameraImageSet(set.Id, items)
        {
            UseOnlyApprovedInputs = set.Generation is not null,
            TrialItemIndex = trial?.TrialItemIndex,
            ProductSamples = productSamples,
        };
    }

    private static (NumericalCameraInput Input, ApprovedHeightInspection? HeightInspection) PrepareGeneratedRaster(
        string folder, VirtualCameraDefinition camera, ImageSetItemDefinition item,
        VirtualCameraExternalSource source, Func<string, ImageSetItemDefinition, GenerationRaster>? read)
    {
        double? heightLimit = camera.ApprovedHeightDeviationLimitMillimeters;
        if (heightLimit is null && (camera.Inspection?.Provider != CameraInspectionProvider.None || camera.PixelInspection is not null))
            throw new ArgumentException("GeneratedRasterCaptureOnly: raw generated input requires capture-only inspection mode.");
        if (heightLimit is double limit && (!double.IsFinite(limit) || limit <= 0
            || !item.IsApproved() || item.PixelFormat != GenerationRaster.Float32Height
            || camera.ScanLength is not null || camera.PixelInspection is not null
            || camera.Inspection is not { Provider: CameraInspectionProvider.BuiltIn, Mode: CameraInspectionResultMode.Block }))
            throw new ArgumentException("ApprovedHeightInspectionInvalid");
        if (camera.Geometry is not { } geometry || item.Width != geometry.ResolutionWidth || item.Height != geometry.ResolutionHeight
            || item.PixelFormat is not ("Gray8" or GenerationRaster.Float32Height))
            throw new ArgumentException("GeneratedRasterShape: supported raw format and the camera resolution must match.");
        if (read is null) throw new ArgumentException("GeneratedRasterReader: a project-owned asset reader is required.");

        GenerationRaster raster;
        try { raster = read(folder, item); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw new ArgumentException("GeneratedRasterMissing: samples or mask are missing.", ex); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { throw new ArgumentException("GeneratedRasterIntegrity: samples, mask or metadata failed archive checks.", ex); }
        if (raster.Width != item.Width || raster.Height != item.Height || raster.PixelFormat != item.PixelFormat)
            throw new ArgumentException("GeneratedRasterShape: archive details do not match the approved image.");

        var bytes = raster.Pixels.ToArray();
        var evidence = new CameraRasterEvidence(source.ContentSha256, item.RasterMetadataFingerprint()!, item.GenerationOutput!.Raster!.Value,
            raster.ValidMask.IsEmpty ? null : raster.ValidMask.ToArray());
        var frame = new VirtualCameraFrameEvidence("generated-raster-source", source.SourceRelativePath,
            Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length, source.Width, source.Height, source.PixelFormat) { RawRaster = evidence };
        var input = NumericalCameraInput.TryRestore(frame, bytes)
            ?? throw new ArgumentException("GeneratedRasterIntegrity: the approved raw samples or mask could not be restored.");
        return (input, heightLimit is double deviationLimit
            ? ApprovedHeightInspector.Prepare(input, raster.HeightGeometry, deviationLimit) : null);
    }
}
