using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

/// <summary>A modeled defect assigned when a physical product enters the run.</summary>
public sealed record ProductDefectSample(
    [property: JsonPropertyName("feedOrdinal")] int FeedOrdinal,
    [property: JsonPropertyName("defectKind")] string DefectKind,
    [property: JsonPropertyName("sampleKey")] string SampleKey);

/// <summary>The exact approved image that a camera can see for the product's sample.</summary>
public sealed record ProductSampleCameraView(
    [property: JsonPropertyName("sampleKey")] string SampleKey,
    [property: JsonPropertyName("setId")] string SetId,
    [property: JsonPropertyName("input")] ImageSetRunInputItem Input,
    [property: JsonPropertyName("defectVisible")] bool DefectVisible);

[JsonConverter(typeof(JsonStringEnumConverter<ProductSampleVisibility>))]
public enum ProductSampleVisibility { Normal, Visible, Hidden }

/// <summary>Product assignment and the camera's observation of it, separate from image truth and the inspection result.</summary>
public sealed record ProductSampleObservation(int FeedOrdinal, string? DefectKind, string? SampleKey, ProductSampleVisibility Visibility);
