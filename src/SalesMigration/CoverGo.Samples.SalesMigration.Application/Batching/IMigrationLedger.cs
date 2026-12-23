namespace CoverGo.Samples.SalesMigration.Application.Batching;

// Maps each source row, by its legacy id, to the CoverGo record it became, separately for each entity
public interface IMigrationLedger
{
    Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken);

    // Legacy id to CoverGo id, without records that were reverted or may have been
    Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken);

    // Every entry in the order it was written
    Task<IReadOnlyList<LedgerEntry>> ReadEntriesAsync(string entity, CancellationToken cancellationToken);
}

public sealed record LedgerEntry(string LegacyId, string CoverGoId, int BatchId, LedgerResult Result);

public enum LedgerResult
{
    Existing,
    Created,
    // A delete was about to be sent; as the latest entry, its outcome is unknown
    Reverting,
    // Still in CoverGo after a delete was started
    Kept,
    Reverted
}
