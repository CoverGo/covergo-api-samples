using System.Collections.Concurrent;
using CoverGo.Samples.SalesMigration.Application.Batching;

namespace CoverGo.Samples.SalesMigration.IntegrationTests;

// Shared between the runs of one test in place of the ledger file, which belongs to real runs. Holds one entity.
internal sealed class InMemoryLedger : IMigrationLedger
{
    private readonly ConcurrentQueue<LedgerEntry> _entries = new();

    public int LastBatchId => _entries.Last(entry => entry.Result == LedgerResult.Created).BatchId;

    public IEnumerable<int> CreatedBatchIds => _entries.Where(entry => entry.Result == LedgerResult.Created).Select(entry => entry.BatchId).Distinct();

    public Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken)
    {
        _entries.Enqueue(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(_entries
            .GroupBy(entry => entry.LegacyId)
            .Select(entries => entries.Last())
            .Where(entry => entry.Result is not (LedgerResult.Reverting or LedgerResult.Reverted))
            .ToDictionary(entry => entry.LegacyId, entry => entry.CoverGoId));

    public Task<IReadOnlyList<LedgerEntry>> ReadEntriesAsync(string entity, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LedgerEntry>>([.. _entries]);
}
