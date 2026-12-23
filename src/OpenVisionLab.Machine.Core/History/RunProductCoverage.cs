namespace OpenVisionLab.Machine.Core.History;

/// <summary>Compares successful feed with the distinct product records for the entire run.</summary>
public sealed record RunProductCoverage(int ActualFeedCount, int RecordedProductCount, int? LedgerProductCount,
    int DuplicateProductRecordCount, int DuplicateLedgerIdCount)
{
    public bool IsIncomplete => RecordedProductCount < ActualFeedCount
        || LedgerProductCount is int ownedCount && (ownedCount != ActualFeedCount || RecordedProductCount != ownedCount)
        || DuplicateProductRecordCount > 0 || DuplicateLedgerIdCount > 0;

    public static RunProductCoverage? From(MachineRunRecord record)
    {
        if (record.Outcome != "Completed" || record.ActualFeedCount is not int actualFeedCount || actualFeedCount <= 0) return null;

        var ledgerIds = record.FinalProductLedger is { IsObserved: true } ledger ? ledger.RunProductIds : null;
        var owned = ledgerIds?.ToHashSet(StringComparer.Ordinal);
        var recorded = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = 0;
        foreach (var product in record.Products)
        {
            if (product.IdentityKind != "Instance" || string.IsNullOrWhiteSpace(product.Id)
                || owned is not null && !owned.Contains(product.Id)) continue;
            if (!recorded.Add(product.Id)) duplicates++;
        }

        // Without an observed ledger the instance count may include products already present at the start.
        var ledgerDuplicates = (ledgerIds?.Count - owned?.Count) ?? 0;
        return new(actualFeedCount, recorded.Count, owned?.Count, duplicates, ledgerDuplicates);
    }
}
