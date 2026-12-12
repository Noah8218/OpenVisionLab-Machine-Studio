using System.Security.Cryptography;
using System.Text.Json;

namespace OpenVisionLab.Machine.Core.Devices;

/// <summary>Evidence copied from an approved raw image set. Frame content SHA-256 covers unwrapped samples.</summary>
public sealed record CameraRasterEvidence(string ArchiveSha256, string MetadataSha256, JsonElement Metadata, byte[]? ValidityMask)
{
    public static string Fingerprint(JsonElement metadata) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(metadata)));

    public bool MatchesSamples(string sha256) => Metadata.ValueKind == JsonValueKind.Object
        && Metadata.TryGetProperty("RawSha256", out var digest) && digest.ValueKind == JsonValueKind.String
        && string.Equals(digest.GetString(), sha256, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Fingerprint(Metadata), MetadataSha256, StringComparison.OrdinalIgnoreCase);

    public bool MatchesValidityMask(int sampleCount)
    {
        if (Metadata.ValueKind != JsonValueKind.Object || !Metadata.TryGetProperty("MaskSha256", out var digest))
            return false;
        return digest.ValueKind == JsonValueKind.Null ? ValidityMask is null
            : digest.ValueKind == JsonValueKind.String && ValidityMask is { } mask && mask.Length == sampleCount
                && !mask.AsSpan().ContainsAnyExcept((byte)0, (byte)1)
                && string.Equals(Convert.ToHexString(SHA256.HashData(mask)), digest.GetString(), StringComparison.OrdinalIgnoreCase);
    }
}
