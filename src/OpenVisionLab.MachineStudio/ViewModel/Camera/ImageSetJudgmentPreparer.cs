using OpenVisionLab.Machine.Simulation.Compilation;
using System.Collections.Concurrent;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Vision.Contracts;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 이미지 세트 카메라의 실행 항목마다 이미지를 읽고 디코딩해 내장 간이 판정 한 건을 만든다.
/// 흐름: 카메라·세트 찾기 → 경로 확인 → 파일 읽기와 해시 대조 → Gray8 변환 → Gray8AreaJudge 판정 → 시뮬레이션 계약 형식으로 변환.
/// 상태: 프로세스 안 판정 캐시만 가진다(파일 경로·길이·수정 시각·해시·시야·기준이 같으면 재사용). 실패는 예외 대신 판정 불가 판정으로 돌려준다.
/// 연관 클래스:
/// - ProjectAssetPathResolver: 프로젝트 안 파일 경로 검증.
/// - Gray8AreaJudge: 면적 판정 규칙.
/// - MachineProjectRuntimeCompiler: 이 결과를 컴파일 입력으로 받는다.
/// </summary>
internal static class ImageSetJudgmentPreparer
{
    // 카메라에 판정 기준(imageJudgment)이 없을 때의 기본값(시안 기본 2 mm²).
    internal const double DefaultMaxDefectAreaSquareMillimeters = OpenVisionLab.MachineStudio.Extensibility.StudioImageJudgment.DefaultMaxDefectAreaSquareMillimeters;

    private const int MaxCacheEntries = 2000;

    private readonly record struct CacheKey(string FullPath, long Length, DateTime LastWriteUtc, DateTime CreationUtc, string Sha256, double FieldOfViewWidth, double FieldOfViewHeight, double MaxDefectArea, CameraImageRoi? Roi);

    private static readonly ConcurrentDictionary<CacheKey, VirtualCameraImageJudgment> Cache = new();


    internal static MachineProjectRuntimeCompilationResult CompileProject(MachineProjectRuntimeCompiler compiler,
        MachineProjectDocument? project, string? projectPath, string? buildIdentity, bool mockGenerator = false,
        MachineProjectDocument? recordedProject = null, IReadOnlyCollection<VirtualCameraImageSetJudgment>? preparedJudgments = null)
    {
        var reader = new RegisteredHeightAssetReader(projectPath);
        return compiler.Compile(project, projectPath, buildIdentity, preparedJudgments ?? Prepare(project, projectPath), mockGenerator,
            reader.Read, recordedProject, reader.ReadGeneratedRaster);
    }

    /// <summary>Empty when there is no saved project path or no image-set camera; otherwise one judgment per included item. Never throws.</summary>
    internal static IReadOnlyCollection<VirtualCameraImageSetJudgment> Prepare(MachineProjectDocument? project, string? projectPath,
        string? localTrialCameraId = null, bool recheckFiles = false)
    {
        var none = Array.Empty<VirtualCameraImageSetJudgment>();
        if (!OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable || project is null || string.IsNullOrWhiteSpace(projectPath))
        {
            return none;
        }

        var cameras = project.Devices.Where(static device => device.Kind == DeviceKind.Camera && !string.IsNullOrEmpty(device.Camera?.ImageSetId)).ToList();
        if (cameras.Count == 0)
        {
            return none;
        }

        ProjectAssetPathResolver resolver;
        try
        {
            resolver = new ProjectAssetPathResolver(Path.GetDirectoryName(Path.GetFullPath(projectPath))!);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or SecurityException or IOException)
        {
            return none;
        }

        var judgments = new List<VirtualCameraImageSetJudgment>();
        foreach (var device in cameras)
        {
            if (MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device)) continue;
            var set = project.ImageSets?.FirstOrDefault(candidate => candidate is not null && string.Equals(candidate.Id, device.Camera!.ImageSetId, StringComparison.Ordinal));
            if (set is null)
            {
                continue;
            }

            var camera = device.Camera!;
            var configuredMaxDefectArea = camera.ImageJudgment?.MaxDefectAreaSquareMillimeters ?? DefaultMaxDefectAreaSquareMillimeters;
            var maxDefectArea = double.IsFinite(configuredMaxDefectArea) && configuredMaxDefectArea > 0 ? configuredMaxDefectArea : DefaultMaxDefectAreaSquareMillimeters;

            foreach (var item in set.GetRunItems(camera.ImageSetRunInput))
            {
                if (set.Generation is not null && item.GenerationOutput?.Raster is not null) continue;
                var provider = camera.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn;
                bool useBuiltIn = provider == CameraInspectionProvider.BuiltIn
                    || camera.Inspection is { Provider: CameraInspectionProvider.External2D, Mode: CameraInspectionResultMode.Record }
                    || device.Id == localTrialCameraId
                    && provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D;
                var roi = useBuiltIn && item.PixelFormat != "HeightMapFloat32LE" ? camera.ImageJudgment?.Roi2D : null;
                var judgment = roi is not null && (item.Width, item.Height) != (roi.FrameWidth, roi.FrameHeight)
                    ? NotMeasurable("RoiDimensionsMismatch", maxDefectArea)
                    : JudgeFile(resolver, $"{set.Folder}/{item.File}", item.Sha256, item.Length, camera.Geometry, maxDefectArea, roi, item.PixelFormat, recheckFiles);
                judgments.Add(new VirtualCameraImageSetJudgment(device.Id, item.File, item.Sha256,
                    judgment));
            }
        }

        return judgments;
    }

    /// <summary>Judges one image under the project root (e.g. a generated capture). Never throws; failures become NotMeasurable.</summary>
    internal static VirtualCameraImageJudgment JudgeProjectImage(string projectRoot, string relativePath, string sha256, long length,
        CameraGeometryDefinition? geometry, double maxDefectArea, CameraImageRoi? roi = null, string? pixelFormat = null)
    {
        try
        {
            return JudgeFile(new ProjectAssetPathResolver(projectRoot), relativePath, sha256, length, geometry, maxDefectArea, roi, pixelFormat);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or SecurityException or IOException)
        {
            return NotMeasurable("PathInvalid", maxDefectArea);
        }
    }

    private static VirtualCameraImageJudgment JudgeFile(ProjectAssetPathResolver resolver, string relativePath, string? sha256, long length,
        CameraGeometryDefinition? geometry, double maxDefectArea, CameraImageRoi? roi, string? pixelFormat, bool recheckFile = false)
    {
        if (roi is not null && pixelFormat is not null && pixelFormat != "Gray8")
            return NotMeasurable("RoiFormatMismatch", maxDefectArea);
        string path;
        try
        {
            path = resolver.ResolveExistingFile(relativePath).FullPath;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return NotMeasurable("Missing", maxDefectArea);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return NotMeasurable("Unreadable", maxDefectArea);
        }
        catch (ArgumentException)
        {
            return NotMeasurable("PathInvalid", maxDefectArea);
        }

        try
        {
            return Measure(path, sha256, length, geometry, maxDefectArea, roi, recheckFile);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return NotMeasurable("Missing", maxDefectArea);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return NotMeasurable("Unreadable", maxDefectArea);
        }
        catch (Exception exception) when (exception is FileFormatException or NotSupportedException or InvalidOperationException or OverflowException or ArgumentException)
        {
            return NotMeasurable("DecodeFailed", maxDefectArea);
        }
    }

    private static VirtualCameraImageJudgment Measure(string path, string? sha256, long declaredLength,
        CameraGeometryDefinition? geometry, double maxDefectArea, CameraImageRoi? roi, bool recheckFile)
    {
        var info = new FileInfo(path);
        var length = info.Length;
        if (declaredLength > ImageSetImporter.MaxFileBytes || length > ImageSetImporter.MaxFileBytes)
        {
            return NotMeasurable("FileTooLarge", maxDefectArea);
        }

        var expectedHash = (sha256 ?? string.Empty).ToUpperInvariant();
        var key = new CacheKey(path, length, info.LastWriteTimeUtc, info.CreationTimeUtc, expectedHash, geometry?.FieldOfViewWidth ?? double.NaN, geometry?.FieldOfViewHeight ?? double.NaN, maxDefectArea, roi);
        bool hasCached = Cache.TryGetValue(key, out var cached);
        if (hasCached && !recheckFile)
        {
            return cached!;
        }

        var bytes = File.ReadAllBytes(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return NotMeasurable("ContentChanged", maxDefectArea);
        }
        if (hasCached) return cached!;

        var pixels = Extensibility.StudioImages.DecodeGray8(bytes, path, out var width, out var height, out var originallyGray8);
        if (roi is not null && !originallyGray8) return NotMeasurable("RoiFormatMismatch", maxDefectArea);
        VirtualCameraImageJudgment judgment;
        if (pixels is null)
        {
            judgment = NotMeasurable(roi is null ? "SideTooLarge" : "RoiDimensionsMismatch", maxDefectArea);
        }
        else
        {
            // 세트 이미지는 카메라 시야 전체를 찍은 것으로 본다(대신 정한 것 F5).
            var fieldOfViewWidth = geometry?.FieldOfViewWidth ?? new NumericalCameraSettings().FieldOfView;
            var fieldOfViewHeight = geometry?.FieldOfViewHeight ?? fieldOfViewWidth * height / width;
            var millimetersPerPixelX = fieldOfViewWidth / width;
            var millimetersPerPixelY = fieldOfViewHeight / height;
            if (!double.IsFinite(millimetersPerPixelX) || millimetersPerPixelX <= 0 || !double.IsFinite(millimetersPerPixelY) || millimetersPerPixelY <= 0)
            {
                return NotMeasurable("FieldOfViewInvalid", maxDefectArea);
            }

            var result = Gray8AreaJudge.Judge(pixels, width, height, millimetersPerPixelX, millimetersPerPixelY, maxDefectArea, roi);
            judgment = result.Outcome switch
            {
                Gray8AreaJudgmentOutcome.Pass => ToJudgment(VirtualCameraImageJudgmentOutcome.Pass, result, maxDefectArea),
                Gray8AreaJudgmentOutcome.Fail => ToJudgment(VirtualCameraImageJudgmentOutcome.Fail, result, maxDefectArea),
                _ => NotMeasurable(result.Outcome.ToString(), maxDefectArea),
            };
        }

        // shortcut: 실행 전 동기 디코딩 + 프로세스 안 캐시 — 세트가 커서 첫 적용이 느리면 가져오기 때 판정을 미리 계산해 둔다.
        if (Cache.Count > MaxCacheEntries)
        {
            Cache.Clear();
        }

        Cache[key] = judgment;
        return judgment;
    }

    private static VirtualCameraImageJudgment ToJudgment(VirtualCameraImageJudgmentOutcome outcome, Gray8AreaJudgment result, double maxDefectArea)
    {
        return new VirtualCameraImageJudgment(outcome, result.DefectAreaSquareMillimeters, maxDefectArea, result.DefectPixels)
            .WithProductOffset(result.ProductOffsetXMillimeters, result.ProductOffsetYMillimeters);
    }

    private static VirtualCameraImageJudgment NotMeasurable(string reason, double maxDefectArea)
    {
        return new VirtualCameraImageJudgment(VirtualCameraImageJudgmentOutcome.NotMeasurable, 0, maxDefectArea, 0, reason);
    }

    internal static byte[]? ReadTrialPixels(string projectPath, VirtualCameraFrameEvidence frame)
    {
        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
            var asset = new ProjectAssetPathResolver(root).ResolveExistingFile(frame.SourceRelativePath, out var length);
            if (length != frame.ContentLength) return null;
            var bytes = File.ReadAllBytes(asset.FullPath);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), frame.ContentSha256, StringComparison.OrdinalIgnoreCase))
                return null;

            var pixels = DecodeGray8(bytes, asset.FullPath, out var width, out var height);
            return width == frame.Width && height == frame.Height ? pixels : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static byte[]? DecodeGray8(byte[] bytes, string path, out int width, out int height) =>
        Extensibility.StudioImages.DecodeGray8(bytes, path, out width, out height);
}
