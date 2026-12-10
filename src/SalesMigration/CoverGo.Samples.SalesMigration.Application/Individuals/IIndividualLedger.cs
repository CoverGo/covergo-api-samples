namespace CoverGo.Samples.SalesMigration.Application.Individuals;

// Maps each source row, by its legacy id, to the CoverGo individual it became
public interface IIndividualLedger
{
    Task WriteAsync(LedgerEntry entry, CancellationToken cancellationToken);

    // Legacy id to CoverGo individual id
    Task<IReadOnlyDictionary<string, string>> ReadAsync(CancellationToken cancellationToken);
}

public sealed record LedgerEntry(string LegacyId, string IndividualId);
