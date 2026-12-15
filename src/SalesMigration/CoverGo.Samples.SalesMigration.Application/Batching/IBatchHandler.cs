namespace CoverGo.Samples.SalesMigration.Application.Batching;

public interface IBatchHandler<in TRecord>
{
    // Names the entity in the ledger and the logs, e.g. "individuals"
    string Entity { get; }

    // The record's identifier in the source system
    string? LegacyIdOf(TRecord record);

    // CoverGo ids by legacy id; a legacy id with no match is absent
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken);

    Task<CreationResult> CreateAsync(TRecord record, CancellationToken cancellationToken);
}

public sealed record CreationResult(string? Id, IReadOnlyList<string> Errors);
