namespace OpenVisionLab.Machine.Core.History;

public sealed record RunFinalProductLocation(string Id, bool IsUnit, IReadOnlyList<string> ProductIds);

public sealed record RunFinalProductLedger(IReadOnlyList<string> RunProductIds,
    IReadOnlyList<RunFinalProductLocation> Locations, IReadOnlyList<string> ExitedProductIds, bool IsObserved = true);
