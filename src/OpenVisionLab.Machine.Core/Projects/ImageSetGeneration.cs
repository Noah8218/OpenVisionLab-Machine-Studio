using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed record ImageSetGeneration(
    [property: JsonPropertyName("requestId")] string RequestId,
    [property: JsonPropertyName("cameraId")] string CameraId,
    [property: JsonPropertyName("requestedCount")] int RequestedCount,
    [property: JsonPropertyName("generatedCount")] int GeneratedCount,
    [property: JsonPropertyName("seed")] int Seed,
    [property: JsonPropertyName("source")] ImageSetGenerationSource? Source,
    [property: JsonPropertyName("mode")] string? Mode,
    [property: JsonPropertyName("conditions")] JsonElement? Conditions,
    [property: JsonPropertyName("skipped")] IReadOnlyList<ImageSetGenerationExclusion> Skipped);

/// <summary>Project-owned original samples submitted for generation. The digest covers raw pixels.</summary>
public sealed record ImageSetGenerationSource(
    [property: JsonPropertyName("file")] string? File,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("pixelFormat")] string PixelFormat,
    [property: JsonPropertyName("scopeId")] string ScopeId,
    [property: JsonPropertyName("acquisitionId")] string AcquisitionId,
    [property: JsonPropertyName("frameId")] string FrameId)
{
    [JsonPropertyName("raster")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Raster { get; init; }
}

public sealed record ImageSetGenerationExclusion(
    [property: JsonPropertyName("item")] long? Item,
    [property: JsonPropertyName("file")] string? File,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("detail")] string? Detail,
    [property: JsonPropertyName("requestedDefect")] bool? RequestedDefect);

/// <summary>Responder evidence. Encoded source and output digests are distinct from the request's raw digest.</summary>
public sealed record ImageSetGenerationOutput(
    [property: JsonPropertyName("encodedSourceSha256")] string? EncodedSourceSha256,
    [property: JsonPropertyName("reportedOutputSha256")] string? ReportedOutputSha256,
    [property: JsonPropertyName("seed")] string? Seed,
    [property: JsonPropertyName("stageSeed")] string? StageSeed,
    [property: JsonPropertyName("mode")] string? Mode,
    [property: JsonPropertyName("requestedDefect")] bool? RequestedDefect,
    [property: JsonPropertyName("conditions")] JsonElement? Conditions,
    [property: JsonPropertyName("blockedReason")] string? BlockedReason)
{
    [JsonPropertyName("raster")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Raster { get; init; }
}

/// <summary>A person's decision about one file version. Approved null records a label before a decision.</summary>
public sealed record ImageSetItemReview(
    [property: JsonPropertyName("outputSha256")] string OutputSha256,
    [property: JsonPropertyName("approved")] bool? Approved,
    [property: JsonPropertyName("truth")] string? Truth,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("reviewedAt")] DateTimeOffset ReviewedAt)
{
    [JsonPropertyName("rasterMetadataSha256")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RasterMetadataSha256 { get; init; }
}

/// <summary>File identities and reviewed labels captured only when a camera input is explicitly applied.</summary>
public sealed record ImageSetRunInput(
    [property: JsonPropertyName("setId")] string SetId,
    [property: JsonPropertyName("items")] IReadOnlyList<ImageSetRunInputItem> Items);

public sealed record ImageSetRunInputItem(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("truth")] string? Truth)
{
    [JsonPropertyName("rasterMetadataSha256")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RasterMetadataSha256 { get; init; }
}

public interface IGeneratedImageSetPolicy
{
    bool IsApproved(ImageSetItemDefinition item);
    string? RasterMetadataFingerprint(ImageSetItemDefinition item);
    bool IsExcludedFromReview(ImageSetItemDefinition item);
    ImageSetRunInput? CreateRunInput(ImageSetDefinition set);
    bool Matches(ImageSetRunInput? first, ImageSetRunInput? second);
    IReadOnlyList<ImageSetItemDefinition> GetRunItems(ImageSetDefinition set, ImageSetRunInput? input);
}

public static class GeneratedImageSetRunInput
{
    private static IGeneratedImageSetPolicy? _policy;
    private static IGeneratedImageSetPolicy? Policy => Volatile.Read(ref _policy);
    public static void Use(IGeneratedImageSetPolicy? policy) => Volatile.Write(ref _policy, policy);

    public static bool IsApproved(this ImageSetItemDefinition item) => Policy?.IsApproved(item) == true;
    public static string? RasterMetadataFingerprint(this ImageSetItemDefinition item) => Policy?.RasterMetadataFingerprint(item);
    public static bool IsExcludedFromReview(this ImageSetItemDefinition item) => Policy?.IsExcludedFromReview(item) ?? true;
    public static ImageSetRunInput? CreateRunInput(this ImageSetDefinition set) => Policy?.CreateRunInput(set);
    public static bool Matches(this ImageSetRunInput? first, ImageSetRunInput? second) => Policy?.Matches(first, second) == true;

    public static IReadOnlyList<ImageSetItemDefinition> GetRunItems(this ImageSetDefinition set, ImageSetRunInput? input) =>
        set.Generation is null ? (set.Items ?? []).Where(static item => item is not null && item.Excluded != true).ToArray()
            : Policy?.GetRunItems(set, input) ?? [];
}
