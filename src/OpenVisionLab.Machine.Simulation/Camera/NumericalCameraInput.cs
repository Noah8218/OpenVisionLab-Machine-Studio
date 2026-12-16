using System.Buffers.Binary;
using System.Security.Cryptography;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Vision.Contracts;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Immutable generated samples and evidence, consumed by the local numerical mock inspector. 2D는 NoiseSigma(가우시안 잡음)와 BlurRadius(박스 평균)를 설정 기준으로 적용한다.</summary>
public sealed class NumericalCameraInput
{
    private readonly byte[] _bytes;
    private readonly byte[] _preview;
    private readonly byte[] _inspectionBytes;
    private NumericalCameraInput(byte[] bytes, byte[] preview, double[] samples, VirtualCameraFrameEvidence frame, VirtualCameraInspectionEvidence? inspection, byte[] inspectionBytes, bool externalInspection)
    {
        _bytes = bytes;
        _preview = preview;
        _inspectionBytes = inspectionBytes;
        IsExternalInspection = externalInspection;
        Samples = Array.AsReadOnly(samples);
        Frame = frame;
        Inspection = inspection;
    }

    public const int Width = 128;
    public const int Height = 128;
    public IReadOnlyList<double> Samples { get; }
    public VirtualCameraFrameEvidence Frame { get; }
    public VirtualCameraInspectionEvidence? Inspection { get; }
    public HeightMapMeasurement? HeightMapMeasurement { get; private init; }
    public double MillimetersPerPixelX { get; private init; }
    public double MillimetersPerPixelY { get; private init; }
    public bool IsExternalInspection { get; }
    internal RegisteredHeightDiagnostics? HeightReference { get; private init; }

    /// <summary>
    /// 2D 내장 판정 가능 조건(dev.21 총괄 결정 2026-12-05: 시야 대비 비율 1~90 % 대신 픽셀 수 기준, 사용자 검토 대기).
    /// 측정 영역 = 제품 마스크 중 제품 경계 상자에서 안쪽 여백(Gray8AreaJudge.InnerMarginPixels = 3 px)을 뺀 부분.
    /// 하한: 측정 영역에 3 × 3 픽셀 덩어리가 들어가고(가로 · 세로 3 px 이상), 픽셀 수가 9와 "불량 기준 mm² ÷ 픽셀 면적"(올림) 중 큰 값 이상이어야 한다.
    /// 9는 문제 목록의 "9픽셀 환산 면적"(CameraSetupProblems area 규칙, 이 분해능에서 잡을 수 있는 가장 작은 결함)과 같은 값이다.
    /// 불량 기준 면적보다 작은 영역은 기준 크기의 결함을 담을 수 없어 OK/NG를 가를 수 없다.
    /// 상한: 제품이 영상 가로 끝에서 끝(또는 세로 끝에서 끝)까지 닿아 그 방향에 배경이 없으면 제품 경계를 잡을 수 없어 판정 불가다.
    /// </summary>
    public const int MinMeasurablePixels = 9;
    public const int MinMeasurableSidePixels = 3;
    /// <summary>예전 시야 비율 기준(3D 경로만 아직 쓴다).</summary>
    public const double MinJudgeableProductCoverage = .01;
    public const double MaxJudgeableProductCoverage = .9;
    /// <summary>합성 결함 밝기(조명 배율 1 기준). 제품 190의 29 %라 Gray8AreaJudge 결함 대역(제품 밝기의 26~47 %) 안에 든다.
    /// 조명이 강해 제품은 255로 포화되고 결함이 대역 위로 벗어나면 판정 불가로 남긴다. 화면 슬라이더 범위(0.3~2)는 모두 대역 안이다.</summary>
    internal const double DefectGray = 55;
    /// <summary>2D 내장 판정을 하지 못한 이유("ProductTooFewPixels" · "ProductFillsFieldOfView" · "LightingOutsideJudgmentRange"). null이면 판정했거나 외부 검사 · 3D다.
    /// 3D 높이 측정 불가는 HeightMapMeasurement.NotMeasurableReason이 맡는다.</summary>
    public string? ImageNotMeasurableReason { get; private init; }
    /// <summary>제품 픽셀 ÷ 전체 픽셀(0~1). 기록 참고값이다.</summary>
    public double ProductCoverage { get; private init; }
    /// <summary>2D 측정 영역 픽셀 수와 판정에 필요한 최소 픽셀 수(MinMeasurablePixels 설명). 판정 불가 이유를 화면에 보일 때 쓴다.</summary>
    public int MeasurablePixels { get; private init; }
    public int RequiredPixels { get; private init; }

    internal NumericalCameraInput BindHeightMeasurement(VirtualCameraFrameEvidence frame,
        VirtualCameraInspectionEvidence? inspection, HeightMapMeasurement measurement, RegisteredHeightDiagnostics? diagnostics = null) =>
        new(_bytes, _preview, Samples.ToArray(), frame, inspection, _bytes, externalInspection: false)
        {
            HeightMapMeasurement = measurement,
            MillimetersPerPixelX = measurement.MillimetersPerPixelX,
            MillimetersPerPixelY = measurement.MillimetersPerPixelY,
            HeightReference = diagnostics,
        };
    public bool IsRegisteredExternalHeight { get; private init; }
    public string? RegisteredExternalPayloadSha256 { get; private init; }

    internal NumericalCameraInput BindExternalRegisteredHeightReference(VirtualCameraFrameEvidence frame, double pitchX, double pitchY)
    {
        var payload = EncodeInspectionSource(_bytes, true, frame.Width, frame.Height);
        int invalid = Samples.Count(double.IsNaN);
        return new(_bytes, _preview, Samples.ToArray(), frame, null, _bytes, externalInspection: true)
        {
            IsRegisteredExternalHeight = true,
            RegisteredExternalPayloadSha256 = Convert.ToHexString(SHA256.HashData(payload)),
            HeightMapMeasurement = new(pitchX, pitchY, Samples.Count - invalid, invalid, null, null),
            MillimetersPerPixelX = pitchX,
            MillimetersPerPixelY = pitchY,
        };
    }

    public byte[] CopyInspectionBytes() => (byte[])_inspectionBytes.Clone();
    public byte[] CopyBytes() => (byte[])_bytes.Clone();
    public byte[] CopyPreview() => (byte[])_preview.Clone();
    public byte[] CopyEncodedInspectionBytes() => IsExternalInspection && !IsRegisteredExternalHeight ? CopyInspectionBytes() : EncodeInspectionSource(_bytes, Frame.PixelFormat == "HeightMapFloat32LE", Frame.Width, Frame.Height);

    internal NumericalCameraInput BindRawRaster(VirtualCameraFrameEvidence frame) =>
        new(_bytes, _preview, Samples.ToArray(), frame, null, _bytes, externalInspection: false);

    public static NumericalCameraInput? TryRestore(VirtualCameraFrameEvidence frame, byte[] artifact, byte[]? preview = null,
        HeightMapMeasurement? heightMapMeasurement = null)
    {
        if (artifact.LongLength != frame.ContentLength || Convert.ToHexString(SHA256.HashData(artifact)) != frame.ContentSha256) return null;
        bool heightMap = frame.PixelFormat == "HeightMapFloat32LE";
        if (!heightMap && frame.PixelFormat != "Gray8") return null;
        int count = checked(frame.Width * frame.Height), length = checked(count * (heightMap ? 4 : 1));
        if (frame.RawRaster is { } raster && (artifact.Length != length
            || !raster.MatchesSamples(frame.ContentSha256) || !raster.MatchesValidityMask(count))) return null;
        int offset = 0;
        if (artifact.Length != length)
        {
            if (heightMap)
            {
                if (artifact.Length != length + 8 || BinaryPrimitives.ReadInt32LittleEndian(artifact) != frame.Width
                    || BinaryPrimitives.ReadInt32LittleEndian(artifact.AsSpan(4)) != frame.Height) return null;
                offset = 8;
            }
            else
            {
                var header = System.Text.Encoding.ASCII.GetBytes($"P5\n{frame.Width} {frame.Height}\n255\n");
                if (artifact.Length != length + header.Length || !artifact.AsSpan(0, header.Length).SequenceEqual(header)) return null;
                offset = header.Length;
            }
        }
        var raw = artifact.AsSpan(offset, length).ToArray();
        var values = new double[count];
        var gray = preview?.Length == count ? (byte[])preview.Clone() : new byte[count];
        var mask = frame.RawRaster?.ValidityMask;
        int invalid = 0;
        for (int index = 0; index < count; index++)
        {
            values[index] = heightMap ? BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(index * 4, 4)) : raw[index];
            if (double.IsInfinity(values[index])) return null;
            if (double.IsNaN(values[index]) || mask?[index] == 0) invalid++;
            else if (preview?.Length != count)
                gray[index] = heightMap ? (byte)Math.Clamp((values[index] + 2) * 25, 0, 255) : raw[index];
        }
        if (heightMapMeasurement is { } measurement && (!heightMap || measurement.InvalidSampleCount != invalid
            || measurement.ValidSampleCount != count - invalid
            || !double.IsFinite(measurement.MillimetersPerPixelX) || measurement.MillimetersPerPixelX <= 0
            || !double.IsFinite(measurement.MillimetersPerPixelY) || measurement.MillimetersPerPixelY <= 0)) return null;

        return new(raw, gray, values, frame, null, (byte[])artifact.Clone(), offset > 0)
        {
            HeightMapMeasurement = heightMapMeasurement,
            MillimetersPerPixelX = heightMapMeasurement?.MillimetersPerPixelX ?? 0,
            MillimetersPerPixelY = heightMapMeasurement?.MillimetersPerPixelY ?? 0
        };
    }

    public static NumericalCameraInput Generate(NumericalCameraSettings settings, string cameraId, string acquisitionId, long ordinal, double axisOffset = 0, bool externalInspection = false, VirtualCameraCaptureInput? captureInput = null, double? scanRange = null, double? heightNominal = null, double? heightTolerance = null, double? maxHeightInvalidRatio = null, double? maxDefectAreaSquareMillimeters = null, bool inspectPartialField = false)
        => GenerateForCamera(null, settings, cameraId, acquisitionId, ordinal, axisOffset, externalInspection, captureInput,
            scanRange, heightNominal, heightTolerance, maxHeightInvalidRatio, maxDefectAreaSquareMillimeters, inspectPartialField);

    internal static NumericalCameraInput GenerateForCamera(SampleSurface? selectedSurface, NumericalCameraSettings settings,
        string cameraId, string acquisitionId, long ordinal, double axisOffset = 0, bool externalInspection = false,
        VirtualCameraCaptureInput? captureInput = null, double? scanRange = null, double? heightNominal = null,
        double? heightTolerance = null, double? maxHeightInvalidRatio = null, double? maxDefectAreaSquareMillimeters = null,
        bool inspectPartialField = false, int? productFeedOrdinal = null)
    {
        if (settings.Validate() is { } error) throw new ArgumentException(error, nameof(settings));
        var specimen = settings.Specimens?.ForFeed(productFeedOrdinal is > 0 ? productFeedOrdinal.Value : (int)Math.Clamp(ordinal, 1, int.MaxValue));
        if (specimen is not null) settings = settings with { Defect = specimen.Kind != SpecimenKind.Normal };
        inspectPartialField &= captureInput is { Mode: VirtualCameraCaptureMode.Scene };
        if (maxDefectAreaSquareMillimeters is { } areaLimit && !(double.IsFinite(areaLimit) && areaLimit > 0))
            throw new ArgumentOutOfRangeException(nameof(maxDefectAreaSquareMillimeters));
        if (!double.IsFinite(axisOffset)) throw new ArgumentOutOfRangeException(nameof(axisOffset));
        if (maxHeightInvalidRatio is { } limit && !(limit is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(maxHeightInvalidRatio));
        if (captureInput is not null && (!Enum.IsDefined(captureInput.Mode)
            || !double.IsFinite(captureInput.RelativeX) || !double.IsFinite(captureInput.RelativeY)))
            throw new ArgumentException("Capture position must be finite and the capture mode must be defined.", nameof(captureInput));
        int width = settings.ResolutionWidth ?? Width, height = settings.ResolutionHeight ?? Height;
        // R5V13: 라인스캔은 영상 가로 범위가 스캔 길이이고 가로 픽셀은 해상도 × 스캔 길이 / 시야 가로(X 픽셀 간격은 일반 카메라와 같다). 세로는 시야 세로 그대로.
        // shortcut: 해상도 최대(4096)에서 자르면 긴 스캔의 X 간격이 거칠어진다, 긴 스캔을 쓰게 되면 최대값을 바꾼다.
        double rangeX = scanRange is { } range && double.IsFinite(range) && range > 0 ? range : settings.FieldOfView;
        if (rangeX != settings.FieldOfView) width = (int)Math.Clamp(Math.Round(width * rangeX / settings.FieldOfView), 1, 4096);
        bool heightMap = settings.InputKind == NumericalCameraInputKind.HeightMap3D;
        var surface = selectedSurface ?? SampleSurface.Resolve(settings.SampleAppearance);
        var samples = new double[width * height];
        var preview = new byte[samples.Length];
        var bytes = new byte[samples.Length * (heightMap ? 4 : 1)];
        int seed = unchecked(settings.Seed + (int)ordinal);
        var random = new Random(seed);
        double invalidRatio = heightMap && !externalInspection ? settings.InvalidSamplePercent / 100 : 0;
        var invalidRandom = invalidRatio > 0 ? new Random(~seed) : null;
        bool relativeCapture = captureInput is { Mode: VirtualCameraCaptureMode.Scene or VirtualCameraCaptureMode.Sample };
        double dx = relativeCapture
            ? settings.OffsetX + captureInput!.RelativeX + (random.NextDouble() * 2 - 1) * settings.Shake
            : settings.OffsetX + settings.CameraOffsetX + axisOffset + (random.NextDouble() * 2 - 1) * settings.Shake;
        double dy = settings.OffsetY + (relativeCapture ? captureInput!.RelativeY : settings.CameraCenterY) + (random.NextDouble() * 2 - 1) * settings.Shake;
        double yaw = settings.Yaw * Math.PI / 180;
        double tilt = Math.Tan(settings.Tilt * Math.PI / 180);
        int objectPixels = 0, invalidSamples = 0;
        bool visibleFlaw = false;
        int boxLeft = width, boxTop = height, boxRight = -1, boxBottom = -1;
        double peak = double.NegativeInfinity;
        // 2D는 제품 영역(마스크)으로 결함 면적을 재므로 블러가 없어도 마스크를 만든다.
        var insideMask = !heightMap ? new bool[samples.Length] : null;
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            int index = row * width + column;
            double x = ((column + .5) / width - .5) * rangeX - dx;
            double y = ((row + .5) / height - .5) * (settings.FieldOfViewHeight ?? settings.FieldOfView) - dy;
            double u = x * Math.Cos(yaw) + y * Math.Sin(yaw);
            double v = -x * Math.Sin(yaw) + y * Math.Cos(yaw);
            bool inside = Math.Abs(u) <= 20 && Math.Abs(v) <= 12;
            double profile = !inside || !settings.Defect ? 0 : specimen?.Kind switch
            {
                SpecimenKind.Scratch => Math.Abs(v - .38 * u) <= .55 && Math.Abs(u) <= 12 ? 1 : 0,
                SpecimenKind.Missing => u >= 7 && u <= 15 && v >= -7 && v <= 1 ? 1 : 0,
                SpecimenKind.Contamination => (u + 5) * (u + 5) + (v - 2) * (v - 2) <= 13
                    || (u + 10) * (u + 10) + v * v <= 3 ? 1 : 0,
                _ => surface is null ? 0 : SampleFlawProfile(u, v)
            };
            double flawCoverage = Math.Clamp(profile / .48, 0, 1);
            bool flaw = inside && settings.Defect && (surface is null && specimen is null ? u > 0 && v > 0 : flawCoverage > 0);
            visibleFlaw |= flaw;
            double surfaceValue;
            if (heightMap)
            {
                surfaceValue = inside ? flaw ? 8 : 5 : 0;
                if (inside && surface is not null)
                {
                    double cleanHeight = surface.HeightMillimeters(u, v);
                    surfaceValue = cleanHeight + (8 - cleanHeight) * flawCoverage;
                }
            }
            else
            {
                surfaceValue = inside ? flaw ? DefectGray : 190 : 25;
                if (!inside && surface is not null)
                    surfaceValue = surface.Background(x + dx, y + dy);
                if (inside && surface is not null)
                {
                    surfaceValue = surface.Brightness(u, v, defect: flawCoverage >= 1);
                    // On photographed parts a deep scratch has a darker core than its worn shoulders.
                    // Blend only within the opaque portion so outline and height coverage stay unchanged.
                    if (surface.IndustrialSampleKey is not null && profile > .62)
                        surfaceValue += (DefectGray - surfaceValue) * Math.Clamp((profile - .62) / .20, 0, 1);
                    if (flawCoverage is > 0 and < 1)
                        surfaceValue += (surface.Brightness(u, v, defect: true) - surfaceValue) * flawCoverage;
                }
            }
            if (flaw && specimen is not null)
                surfaceValue = heightMap ? specimen.Kind == SpecimenKind.Missing ? 0 : 8
                    : specimen.Kind == SpecimenKind.Missing ? 25 : specimen.Kind == SpecimenKind.Contamination ? 75 : DefectGray;
            double value = heightMap ? tilt * x + surfaceValue + (random.NextDouble() * 2 - 1) * .02 / Math.Max(.1, settings.Light)
                : Math.Clamp((surface is null ? surfaceValue * settings.Light : SampleSurface.Expose(surfaceValue, settings.Light))
                    + (settings.NoiseSigma is { } sigma ? sigma * Gaussian(random) : random.NextDouble() * 2), 0, 255);
            bool missing = invalidRandom is not null && invalidRandom.NextDouble() < invalidRatio;
            if (heightMap)
            {
                float heightValue = (float)value;
                if (!float.IsFinite(heightValue)) throw new ArgumentException("Generated height samples must be finite before applying the invalid sample mask.", nameof(settings));
                if (missing) { heightValue = float.NaN; invalidSamples++; }
                else preview[index] = (byte)Math.Clamp((value + 2) * 25, 0, 255);
                samples[index] = heightValue;
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 4, 4), heightValue);
            }
            else
            {
                samples[index] = Math.Round(value);
                preview[index] = bytes[index] = (byte)samples[index];
            }
            if (insideMask is not null) insideMask[index] = inside;
            if (!inside) continue;
            boxLeft = Math.Min(boxLeft, column); boxRight = Math.Max(boxRight, column);
            boxTop = Math.Min(boxTop, row); boxBottom = Math.Max(boxBottom, row);
            objectPixels++;
            if (missing) continue;
            peak = Math.Max(peak, samples[index]);
        }
        if (insideMask is not null && settings.BlurRadius > 0)
        {
            // 박스 평균 후 값이 바뀌므로 preview·bytes와 판정용 집계를 블러 결과로 다시 만든다.
            var source = (double[])samples.Clone();
            int radius = settings.BlurRadius;
            objectPixels = 0;
            peak = double.NegativeInfinity;
            for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
            {
                double sum = 0;
                int count = 0;
                for (int r = Math.Max(0, row - radius); r <= Math.Min(height - 1, row + radius); r++)
                for (int c = Math.Max(0, column - radius); c <= Math.Min(width - 1, column + radius); c++, count++) sum += source[r * width + c];
                int index = row * width + column;
                samples[index] = Math.Round(sum / count);
                preview[index] = bytes[index] = (byte)samples[index];
                if (!insideMask[index]) continue;
                objectPixels++;
                peak = Math.Max(peak, samples[index]);
            }
        }
        double coverage = objectPixels / (double)samples.Length;
        // 레시피 기준이 없으면 기본 5 ± 1. 결과 화면 NG 이유가 같은 상수를 읽으므로 값은 CameraImageJudgmentDefinition에서만 바꾼다.
        double nominal = heightNominal ?? CameraImageJudgmentDefinition.DefaultHeightNominalMillimeters, tolerance = heightTolerance ?? CameraImageJudgmentDefinition.DefaultHeightToleranceMillimeters;
        double pitchX = rangeX / width, pitchY = (settings.FieldOfViewHeight ?? settings.FieldOfView) / height;
        int validSamples = samples.Length - invalidSamples;
        double? validPeak = double.IsFinite(peak) ? peak : null;
        var notMeasurable = validSamples == 0 ? HeightMapNotMeasurableReason.AllSamplesInvalid
            : invalidSamples / (double)samples.Length > (maxHeightInvalidRatio ?? CameraImageJudgmentDefinition.DefaultMaxInvalidRatio) ? HeightMapNotMeasurableReason.InvalidRatioExceeded
            : objectPixels > 0 && validPeak is null ? HeightMapNotMeasurableReason.NoValidProductSamples
            : (HeightMapNotMeasurableReason?)null;
        // 2D 내장 판정: ROI를 쓰는 카메라(Gray8AreaJudge)와 같은 결함 밝기 대역(제품 밝기 97 % 지점의 26~47 %) · 안쪽 여백 3 px ·
        // 불량 기준 mm²(없으면 2)로 판정한다. 합성은 제품 영역을 알기 때문에 영상 전체에서 제품을 찾지 않고 제품 픽셀만 센다.
        // 그래서 ROI가 없어도 불량 기준의 뜻이 같고, 회전한 제품의 경계 상자 모서리(배경)를 결함으로 세지 않는다.
        double defectArea = 0, areaLimit2D = maxDefectAreaSquareMillimeters ?? 2;
        int measurablePixels = 0;
        bool lightingOutsideJudgmentRange = false;
        if (!heightMap && objectPixels > 0)
        {
            var histogram = new long[256];
            for (int index = 0; index < samples.Length; index++)
                if (insideMask![index]) histogram[(int)samples[index]]++;
            // 제품 밝기는 Gray8AreaJudge와 같은 "영상 전체 97 % 지점"이다(그 위 3 %는 제품 픽셀이라 제품 픽셀만 세어도 같은 값이 나온다).
            // 제품이 영상의 6 % 미만이면 그 지점이 결함이나 배경으로 내려가므로 제품 픽셀의 97 % 지점을 쓴다.
            long aboveImagePercentile = samples.Length - (Gray8AreaJudge.ProductPercentile * samples.Length + 99) / 100;
            long required = objectPixels - aboveImagePercentile >= objectPixels / 2
                ? objectPixels - aboveImagePercentile
                : (Gray8AreaJudge.ProductPercentile * objectPixels + 99) / 100;
            int productBrightness = 0;
            for (long cumulative = histogram[0]; cumulative < required; cumulative += histogram[++productBrightness]) { }
            double defectLow = Gray8AreaJudge.DefectLowRatio * productBrightness, defectHigh = Gray8AreaJudge.DefectHighRatio * productBrightness;
            // 제품이 포화되면 결함은 계속 밝아져 고정 판정 대역을 벗어날 수 있다. 정답과 무관한 합성 영상의 판정 가능 조건이다.
            double defectGray = surface is null ? DefectGray * settings.Light : SampleSurface.Expose(surface.DefectGray, settings.Light);
            lightingOutsideJudgmentRange = histogram[255] > 0 && Math.Round(defectGray) > defectHigh;
            int margin = Gray8AreaJudge.InnerMarginPixels, defectPixels = 0;
            for (int row = boxTop + margin; row <= boxBottom - margin; row++)
            for (int column = boxLeft + margin; column <= boxRight - margin; column++)
            {
                int index = row * width + column;
                if (!insideMask![index]) continue;
                measurablePixels++;
                if (samples[index] >= defectLow && samples[index] <= defectHigh) defectPixels++;
            }
            defectArea = defectPixels * pitchX * pitchY;
        }
        // 판정 가능 조건(MinMeasurablePixels 설명): 측정 영역 픽셀 수 · 가로세로 크기, 제품이 시야 한 방향을 끝까지 채우는지.
        // 밖이면 2D 내장 판정을 하지 않는다(판정 불가, NG 아님). 카메라는 3D 측정 불가처럼 Faulted로 끝나고 실행 기록에 이유와 픽셀 수가 남는다.
        // 제품이 시야에 아예 없으면(0 px) 예전처럼 NG다.
        int requiredPixels = Math.Max(MinMeasurablePixels, (int)Math.Ceiling(areaLimit2D / (pitchX * pitchY) - 1e-9));
        int measurableWidth = boxRight - boxLeft + 1 - 2 * Gray8AreaJudge.InnerMarginPixels, measurableHeight = boxBottom - boxTop + 1 - 2 * Gray8AreaJudge.InnerMarginPixels;
        bool fillsView = boxLeft == 0 && boxRight == width - 1 || boxTop == 0 && boxBottom == height - 1;
        string? imageNotMeasurable = !heightMap && !externalInspection && objectPixels > 0
            ? fillsView && !inspectPartialField ? "ProductFillsFieldOfView"
            : measurableWidth < MinMeasurableSidePixels || measurableHeight < MinMeasurableSidePixels || measurablePixels < requiredPixels ? "ProductTooFewPixels"
            : lightingOutsideJudgmentRange ? "LightingOutsideJudgmentRange"
            : null
            : null;
        // 3D는 이번 범위가 아니라 예전 시야 비율 조건(1~90 %)을 그대로 둔다.
        bool passed = objectPixels > 0 && settings.Light > .1
            && (heightMap ? coverage >= MinJudgeableProductCoverage && (inspectPartialField || coverage <= MaxJudgeableProductCoverage) && peak >= nominal - tolerance && peak <= nominal + tolerance
                : defectArea < areaLimit2D);
        var inspectionBytes = externalInspection ? EncodeInspectionSource(bytes, heightMap, width, height) : bytes;
        var evidenceBytes = externalInspection ? inspectionBytes : bytes;
        string hash = Convert.ToHexString(SHA256.HashData(evidenceBytes));
        string sourcePath = externalInspection ? "assets/generated-capture/" + hash + (heightMap ? ".c3d" : ".pgm") : "simulation-input/" + acquisitionId;
        var frame = new VirtualCameraFrameEvidence(acquisitionId, sourcePath, hash, evidenceBytes.Length, width, height,
            heightMap ? "HeightMapFloat32LE" : "Gray8") with
        {
            Truth = specimen?.Expected ?? ((inspectPartialField ? visibleFlaw : settings.Defect) ? "NG" : "OK"),
            ProductSample = specimen is null ? null : new ProductSampleObservation(specimen.Feed, specimen.Kind.ToString(), specimen.Name,
                !settings.Defect ? ProductSampleVisibility.Normal : visibleFlaw ? ProductSampleVisibility.Visible : ProductSampleVisibility.Hidden),
            IndustrialSampleKey = surface?.IndustrialSampleKey
        };
        var metrics = new Dictionary<string, double>
        {
            ["coverage"] = coverage,
            ["dx"] = dx, ["dy"] = dy, ["yaw"] = settings.Yaw, ["tilt"] = settings.Tilt, ["axisOffset"] = axisOffset,
            ["light"] = settings.Light, ["seed"] = settings.Seed, ["recipeVersion"] = settings.Version,
            ["confirmedVersion"] = settings.ConfirmedVersion, ["sampleCount"] = samples.Length
        };
        if (inspectPartialField)
        {
            metrics["partialField"] = 1;
            metrics["validProductLeftPixel"] = objectPixels > 0 ? boxLeft : 0;
            metrics["validProductTopPixel"] = objectPixels > 0 ? boxTop : 0;
            metrics["validProductWidthPixels"] = objectPixels > 0 ? boxRight - boxLeft + 1 : 0;
            metrics["validProductHeightPixels"] = objectPixels > 0 ? boxBottom - boxTop + 1 : 0;
            metrics["fieldWidthMillimeters"] = rangeX;
            metrics["fieldHeightMillimeters"] = settings.FieldOfViewHeight ?? settings.FieldOfView;
            metrics["millimetersPerPixelX"] = pitchX;
            metrics["millimetersPerPixelY"] = pitchY;
        }
        // 시안 judge2D 결과 줄(결함 면적 · 제품 중심 오프셋)을 함께 남긴다. 면적과 기준은 위 판정에 쓴 값 그대로다.
        // 제품이 영상 가장자리에 걸리면 잘린 상자라 오프셋은 뺀다.
        if (!heightMap && objectPixels > 0)
        {
            metrics["defectAreaSquareMillimeters"] = defectArea;
            metrics["maxDefectAreaSquareMillimeters"] = areaLimit2D;
            if (boxLeft > 0 && boxTop > 0 && boxRight < width - 1 && boxBottom < height - 1)
            {
                var offset = Gray8AreaJudge.ProductCenterOffsetMillimeters(boxLeft, boxTop, boxRight - boxLeft + 1, boxBottom - boxTop + 1,
                    width, height, pitchX, pitchY);
                metrics["productOffsetXMillimeters"] = offset.X;
                metrics["productOffsetYMillimeters"] = offset.Y;
            }
        }
        // 내장 3D 판정 기준(기본 peak 4~6 = 5 ± 1)의 기준 높이에서 벗어난 양이라 결과 창이 NG 이유로 보여 준다.
        if (validPeak is { } measuredPeak)
        {
            metrics["peak"] = measuredPeak;
            if (heightMap) metrics["최대 높이 편차 mm"] = Math.Abs(measuredPeak - nominal);
        }
        else if (!heightMap || externalInspection)
        {
            metrics["peak"] = 0;
            if (heightMap) metrics["최대 높이 편차 mm"] = 0;
        }
        var inspection = notMeasurable is not null || imageNotMeasurable is not null ? null : new VirtualCameraInspectionEvidence("numerical-mock/" + acquisitionId, acquisitionId, cameraId, settings.RecipeName, acquisitionId,
            passed ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail,
            heightMap ? "수치 모의 검사 · 실제 Float32 높이 입력 · 외부 AI/교정 검증 아님" : "수치 모의 검사 · 실제 Gray8 입력 · 외부 AI/교정 검증 아님", metrics);
        return new NumericalCameraInput(bytes, preview, samples, frame, inspection, inspectionBytes, externalInspection)
        {
            MillimetersPerPixelX = pitchX,
            MillimetersPerPixelY = pitchY,
            HeightMapMeasurement = heightMap && !externalInspection ? new(pitchX, pitchY, validSamples, invalidSamples, validPeak, notMeasurable) : null,
            ImageNotMeasurableReason = imageNotMeasurable,
            ProductCoverage = coverage,
            MeasurablePixels = measurablePixels,
            RequiredPixels = heightMap ? 0 : requiredPixels
        };
    }

    // A bowed abrasion with a tapered edge. Its core is wide enough for the coarse height sensor to sample the burr.
    private static double SampleFlawProfile(double u, double v)
    {
        double along = u - 4.5;
        double across = v - 1.5 - .23 * along - .028 * along * along;
        double halfWidth = 2.2 + .38 * Math.Sin(1.1 * along);
        double lengthFraction = along / 7;
        double widthFraction = across / halfWidth;
        return 1 - lengthFraction * lengthFraction - widthFraction * widthFraction;
    }

    // Box-Muller; 1 - NextDouble()은 (0,1]이라 Log(0)을 피한다.
    private static double Gaussian(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
    private static byte[] EncodeInspectionSource(byte[] samples, bool heightMap, int width, int height)
    {
        // C3D dimensions + Float32LE, or portable Gray8 PGM for the 2D decoder.
        byte[] header = heightMap ? new byte[8] : System.Text.Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n");
        if (heightMap)
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), height);
        }
        var encoded = new byte[header.Length + samples.Length];
        header.CopyTo(encoded, 0);
        samples.CopyTo(encoded, header.Length);
        return encoded;
    }
}
