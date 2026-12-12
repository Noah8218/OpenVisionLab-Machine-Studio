using System.Collections.Immutable;
using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.Machine.Simulation.History;

public sealed record ActiveRunCaptureSnapshot(string ProjectId, long RuntimeGeneration, string RunId, long Revision,
    ImmutableArray<RunCaptureSnapshot> Captures);

/// <summary>Detached immutable bytes; the persistence DTO's mutable arrays never escape the worker.</summary>
public sealed class RunCaptureSnapshot
{
    private readonly byte[]? _sourcePixels;
    private readonly byte[]? _sourcePreview;

    internal RunCaptureSnapshot(RunCaptureRecord record, RunCaptureSnapshot? previous)
    {
        Metadata = record with { Pixels = null, PreviewGray8 = null };
        _sourcePixels = record.Pixels;
        _sourcePreview = record.PreviewGray8;
        Pixels = previous is not null && ReferenceEquals(_sourcePixels, previous._sourcePixels) ? previous.Pixels : record.Pixels?.ToImmutableArray() ?? default;
        PreviewGray8 = previous is not null && ReferenceEquals(_sourcePreview, previous._sourcePreview) ? previous.PreviewGray8 : record.PreviewGray8?.ToImmutableArray() ?? default;
    }

    public RunCaptureRecord Metadata { get; }
    public ImmutableArray<byte> Pixels { get; }
    public ImmutableArray<byte> PreviewGray8 { get; }
    public RunCaptureRecord ToRecord() => Metadata with
    {
        Pixels = Pixels.IsDefault ? null : Pixels.ToArray(),
        PreviewGray8 = PreviewGray8.IsDefault ? null : PreviewGray8.ToArray()
    };
}
