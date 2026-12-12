using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>A bounded, verified, project-owned Float32LE reference. This is modeled input, not calibration.</summary>
internal sealed class RegisteredHeightReference(
    NumericalCameraInput prepared, double pitchX, double pitchY, double nominal, double tolerance, double maxInvalid) : IRegisteredHeightReference
{
    internal const string PixelFormat = "HeightMapFloat32LE";
    private const int MaximumSamples = 65536;

    internal static RegisteredHeightReference Prepare(MachineProjectDocument? project, DeviceDefinition device, VirtualCameraDefinition camera,
        ImageSetItemDefinition item, VirtualCameraExternalSource source, Func<string, int, byte[]>? read)
    {
        var layout = project?.Layouts.FirstOrDefault(candidate => candidate.Id == project.Simulation.ActiveLayoutId)
            ?? (project?.Layouts.Count == 1 ? project.Layouts[0] : null);
        bool external = camera.Inspection is { Provider: CameraInspectionProvider.External3D, Mode: CameraInspectionResultMode.Block }
            && project is not null && OwnedHeightInspectionRoute.Resolve(project).Any(route => route.CameraId == device.Id);
        var mounted = layout?.Components.Where(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == device.Id).ToArray();
        if (mounted is not [{ Preset: { } preset }]
            || LayoutComponentPresetCatalog.Find(preset)?.CameraInputKind != NumericalCameraInputKind.HeightMap3D
            || camera.Geometry is not { } geometry
            || camera.ScanLength is not null
            || !external && (camera.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) != CameraInspectionProvider.BuiltIn
            || (camera.Inspection?.Mode ?? CameraInspectionResultMode.Block) != CameraInspectionResultMode.Block
            || camera.ImageJudgment is not { HeightNominalMillimeters: double nominal,
                HeightToleranceMillimeters: double tolerance, MaxInvalidRatio: double maxInvalid, Roi2D: null }
            || !double.IsFinite(nominal) || !double.IsFinite(tolerance) || tolerance <= 0
            || maxInvalid is not (>= 0 and <= 1))
            throw new ArgumentException("HeightReferenceCamera: a fixed, local HeightMap3D camera with authored nominal/tolerance/invalid limit is required.");

        if (device.Properties.GetValueOrDefault("heightReference.unit") != "mm"
            || !ReadPitch("heightReference.pitchX", out var pitchX) || !ReadPitch("heightReference.pitchY", out var pitchY))
            throw new ArgumentException("HeightReferenceUnits: millimeters and independent positive X/Y pitch are required.");

        if (item.PixelFormat != PixelFormat || !string.Equals(Path.GetExtension(item.File), ".c3d", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("HeightReferenceFormat: a registered Float32LE C3D source is required.");
        if (item.Width != geometry.ResolutionWidth || item.Height != geometry.ResolutionHeight
            || item.Width < 5 || item.Height < 5 || (long)item.Width * item.Height > MaximumSamples)
            throw new ArgumentException("HeightReferenceShape: dimensions must match the camera with at most 65,536 samples.");
        if (!MatchPitch(pitchX, geometry.FieldOfViewWidth / item.Width) || !MatchPitch(pitchY, geometry.FieldOfViewHeight / item.Height))
            throw new ArgumentException("HeightReferencePitch: the registered axes must match the camera FOV and resolution.");

        int bytes = checked(item.Width * item.Height * sizeof(float));
        if (source.ContentLength != bytes + 8)
            throw new ArgumentException("HeightReferenceLength: registration must include the eight-byte C3D header.");
        if (read is null)
            throw new ArgumentException("HeightReferenceReader: a project-owned asset reader is required.");
        byte[] payload;
        try { payload = read(source.SourceRelativePath, bytes + 8); }
        catch (FileNotFoundException ex) { throw new ArgumentException("HeightReferenceMissing: registered file not found.", ex); }
        catch (IOException ex) { throw new ArgumentException("HeightReferenceRead: registered byte count or read failed.", ex); }
        catch (UnauthorizedAccessException ex) { throw new ArgumentException("HeightReferenceRead: access to the registered asset was denied.", ex); }
        if (payload.Length != bytes + 8)
            throw new ArgumentException("HeightReferenceLength: actual file length differs from the registration.");
        if (BinaryPrimitives.ReadInt32LittleEndian(payload) != item.Width || BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4)) != item.Height)
            throw new ArgumentException("HeightReferenceShape: C3D header dimensions differ from the registration.");
        if (Convert.ToHexString(SHA256.HashData(payload)) != source.ContentSha256)
            throw new ArgumentException("HeightReferencePayloadSha: C3D digest differs from the registration.");

        var raw = payload.AsSpan(8).ToArray();
        var rawHash = Convert.ToHexString(SHA256.HashData(raw));
        if (!string.Equals(rawHash, device.Properties.GetValueOrDefault("heightReference.rawSha256"), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("HeightReferenceRawSha: unwrapped Float32LE digest differs from the registration.");
        var inertFrame = new VirtualCameraFrameEvidence("registered-height-source", source.SourceRelativePath, rawHash,
            bytes, item.Width, item.Height, PixelFormat);
        var prepared = NumericalCameraInput.TryRestore(inertFrame, raw)
            ?? throw new ArgumentException("HeightReferenceSamples: infinity or invalid Float32LE contents.");
        return new RegisteredHeightReference(prepared, pitchX, pitchY, nominal, tolerance, maxInvalid);

        bool ReadPitch(string key, out double value) => double.TryParse(device.Properties.GetValueOrDefault(key),
            NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value > 0;
        static bool MatchPitch(double a, double b) => double.IsFinite(b) && Math.Abs(a - b) < 1e-9;
    }

    public NumericalCameraInput Acquire(string cameraId, string acquisitionId, string recipeId,
        string setId, int itemIndex, string? truth, bool external)
    {
        var source = prepared.Frame;
        var frame = new VirtualCameraFrameEvidence(acquisitionId, source.SourceRelativePath, source.ContentSha256,
            source.ContentLength, source.Width, source.Height, PixelFormat)
        { ImageSetId = setId, ImageSetItemIndex = itemIndex, Truth = truth };

        if (external)
            return prepared.BindExternalRegisteredHeightReference(frame, pitchX, pitchY);

        var diagnostics = Measure(prepared.Samples, source.Width, source.Height);
        var reason = diagnostics.Reason switch
        {
            "AllSamplesInvalid" => HeightMapNotMeasurableReason.AllSamplesInvalid,
            "RoiInvalidRatioExceeded" => HeightMapNotMeasurableReason.InvalidRatioExceeded,
            null => (HeightMapNotMeasurableReason?)null,
            _ => HeightMapNotMeasurableReason.NoValidProductSamples,
        };
        var measurement = new HeightMapMeasurement(pitchX, pitchY, diagnostics.FiniteCount,
            prepared.Samples.Count - diagnostics.FiniteCount, diagnostics.Peak, reason);
        var inspection = reason is null ? new VirtualCameraInspectionEvidence("registered-height/" + acquisitionId,
            acquisitionId, cameraId, recipeId, acquisitionId,
            diagnostics.MaxDeviation <= tolerance ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail,
            "Registered Float32LE modeled reference; independent local top-surface rule",
            new Dictionary<string,double>
            {
                ["peak"] = diagnostics.Peak!.Value, ["최대 높이 편차 mm"] = diagnostics.MaxDeviation!.Value,
                ["평균 높이 mm"] = diagnostics.Mean!.Value, ["무효 픽셀 비율 %"] = 100 * diagnostics.RoiNaN / (double)diagnostics.RoiCount
            }) : null;
        return prepared.BindHeightMeasurement(frame, inspection, measurement, diagnostics);
    }

    private RegisteredHeightDiagnostics Measure(IReadOnlyList<double> samples, int width, int height)
    {
        var finite = new byte[samples.Count];
        var seeds = new byte[samples.Count];
        var roi = new byte[samples.Count];
        var top = new byte[samples.Count];
        int left = width, right = -1, low = height, high = -1, finiteCount = 0, seedCount = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            if (!double.IsFinite(samples[i])) continue;
            finite[i] = 1;
            finiteCount++;
            if (samples[i] <= 3) continue;
            seeds[i] = 1;
            seedCount++;
            int x = i % width, y = i / width;
            (left, right, low, high) = (Math.Min(left,x), Math.Max(right,x), Math.Min(low,y), Math.Max(high,y));
        }
        bool edge = right >= 0 && (left == 0 || right == width - 1 || low == 0 || high == height - 1);
        int roiCount = 0, roiNaN = 0, selected = 0;
        double sum = 0, least = double.PositiveInfinity, peak = double.NegativeInfinity;
        for (int y = low; y <= high; y++)
        for (int x = left; x <= right; x++)
        {
            int i = y * width + x;
            roi[i] = 1;
            roiCount++;
            if (finite[i] == 0) roiNaN++;
            if (edge || seeds[i] == 0 || x <= left + 1 || x >= right - 1 || y <= low + 1 || y >= high - 1)
                continue;
            top[i] = 1;
            selected++;
            sum += samples[i];
            least = Math.Min(least, samples[i]);
            peak = Math.Max(peak, samples[i]);
        }
        var reason = finiteCount == 0 ? "AllSamplesInvalid"
            : right < 0 ? "NoTopSurface"
            : edge ? "SurfaceTouchesFrameBoundary"
            : roiNaN / (double)roiCount > maxInvalid ? "RoiInvalidRatioExceeded"
            : selected == 0 ? "NoInteriorTopSurface" : null;
        return new RegisteredHeightDiagnostics(right < 0 ? null : [left, low, right, high], finiteCount, seedCount, roiCount, roiNaN, selected,
            selected == 0 ? null : sum / selected, selected == 0 ? null : peak,
            selected == 0 ? null : HeightMapMeasurement.MaximumDeviation(least, peak, nominal),
            nominal, tolerance, maxInvalid, reason, Sha(finite), Sha(seeds), Sha(roi), Sha(top));

        static string Sha(byte[] mask) => Convert.ToHexString(SHA256.HashData(mask));
    }
}
