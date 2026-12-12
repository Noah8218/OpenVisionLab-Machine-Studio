using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Examples.MeanInspection;

internal sealed record InspectionReply(
    [property: JsonRequired] Guid TransactionId,
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] Guid AcknowledgementId,
    [property: JsonRequired] Guid ResultId,
    [property: JsonRequired] string InputSha256,
    [property: JsonRequired] int Width,
    [property: JsonRequired] int Height,
    [property: JsonRequired] byte Threshold,
    [property: JsonRequired] double Mean,
    [property: JsonRequired] string Decision);
