using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

[JsonConverter(typeof(JsonStringEnumConverter<SpecimenKind>))]
public enum SpecimenKind { Normal, Scratch, Missing, Contamination }

public sealed record CameraSpecimen(int Feed, string Name, SpecimenKind Kind, string Expected);

/// <summary>Per-camera virtual specimens. Named products take precedence over the seeded mix.</summary>
public sealed record CameraSpecimenPlan(int Ok, int Scratch, int Missing, int Contamination, int Seed,
    int ReferenceExposureUs, IReadOnlyList<CameraSpecimen> References)
{
    public bool IsValid() =>
        Ok is >= 0 and <= 100 && Scratch is >= 0 and <= 100 && Missing is >= 0 and <= 100 && Contamination is >= 0 and <= 100
        && Ok + Scratch + Missing + Contamination == 100 && Seed >= 0 && ReferenceExposureUs is >= 1 and <= 1000000
        && References is not null && References.All(item => item is { Feed: > 0, Expected: "OK" or "NG", Name.Length: <= 80 }
            && !string.IsNullOrWhiteSpace(item.Name) && Enum.IsDefined(item.Kind))
        && References.Select(item => item.Feed).Distinct().Count() == References.Count;

    // Each block contains exactly the requested percentages before explicit overrides.
    // Resolve by feed, not by capture count, so retries and multiple views of one product agree.
    public CameraSpecimen ForFeed(int feed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(feed, 1);
        if (References.FirstOrDefault(item => item.Feed == feed) is { } reference) return reference;
        Span<int> order = stackalloc int[100];
        for (int index = 0; index < order.Length; index++) order[index] = index;
        new Random(unchecked(Seed + (feed - 1) / 100)).Shuffle(order);
        int draw = order[(feed - 1) % 100];
        var kind = draw < Ok ? SpecimenKind.Normal : draw < Ok + Scratch ? SpecimenKind.Scratch
            : draw < Ok + Scratch + Missing ? SpecimenKind.Missing : SpecimenKind.Contamination;
        return new(feed, string.Empty, kind, kind == SpecimenKind.Normal ? "OK" : "NG");
    }
}
