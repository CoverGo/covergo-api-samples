namespace CoverGo.Samples.SalesMigration.Application.Batching;

// Maps each source row, by its legacy id, to the CoverGo record it became, separately for each entity
public interface IMigrationLedger
{
    Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken);

    // Legacy id to CoverGo id
    Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken);
}

public sealed record LedgerEntry(string LegacyId, string CoverGoId);
