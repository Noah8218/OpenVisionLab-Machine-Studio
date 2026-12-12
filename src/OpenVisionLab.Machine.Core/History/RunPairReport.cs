using System.Collections.ObjectModel;
using System.Text.Json;

namespace OpenVisionLab.Machine.Core.History;

/// <summary>Two independent snapshots of captures selected from different runs.</summary>
public sealed record RunPairReport(RunPairSide Compared, RunPairSide Selected);

public sealed class RunPairSide
{
    public RunPairSide(string RunId, string ProjectId, string CameraId, string AcquisitionId, string? FrameId,
        int CaptureIndex, RunPairOriginal Original, IReadOnlyDictionary<string, JsonElement> Facts)
    {
        this.RunId = RunId;
        this.ProjectId = ProjectId;
        this.CameraId = CameraId;
        this.AcquisitionId = AcquisitionId;
        this.FrameId = FrameId;
        this.CaptureIndex = CaptureIndex;
        this.Original = Original;
        this.Facts = new ReadOnlyDictionary<string, JsonElement>(
            Facts.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal));
    }

    public string RunId { get; }
    public string ProjectId { get; }
    public string CameraId { get; }
    public string AcquisitionId { get; }
    public string? FrameId { get; }
    public int CaptureIndex { get; }
    public RunPairOriginal Original { get; }
    public IReadOnlyDictionary<string, JsonElement> Facts { get; }
}

public sealed class RunPairOriginal
{
    public RunPairOriginal(string Encoding, string PixelFormat, int Width, int Height, string Sha256, ReadOnlyMemory<byte> Bytes)
    {
        this.Encoding = Encoding;
        this.PixelFormat = PixelFormat;
        this.Width = Width;
        this.Height = Height;
        this.Sha256 = Sha256;
        this.Bytes = Bytes.ToArray();
    }

    public string Encoding { get; }
    public string PixelFormat { get; }
    public int Width { get; }
    public int Height { get; }
    public string Sha256 { get; }

    /// <summary>Report-owned source bytes, copied from the selected run or package.</summary>
    public ReadOnlyMemory<byte> Bytes { get; }
}
