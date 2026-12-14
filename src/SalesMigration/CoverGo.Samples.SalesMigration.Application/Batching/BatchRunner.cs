using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Application.Batching;

// Imports records of any entity in parallel batches in idempotent maner
public sealed class BatchRunner(IMigrationLedger ledger, IOptions<BatchOptions> batchOptions, ILogger<BatchRunner> logger) : IBatchRunner
{
    private readonly BatchOptions _settings = batchOptions.Value;

    public async Task<BatchResult> RunAsync<TRecord>(IAsyncEnumerable<TRecord> records, IBatchHandler<TRecord> handler, CancellationToken cancellationToken)
    {
        var counts = new Counts();
        var failed = new ConcurrentBag<Row<TRecord>>();
        var mapped = await ledger.ReadAsync(handler.Entity, cancellationToken);
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = _settings.MaxDegreeOfParallelism, CancellationToken = cancellationToken };

        await Parallel.ForEachAsync(
            ReadBatchesAsync(records, handler, mapped, counts, cancellationToken),
            parallelOptions,
            async (batch, token) => await ImportBatchAsync(batch, handler, counts, failed, token));

        for (var pass = 1; pass <= _settings.RetryPasses && !failed.IsEmpty; pass++)
        {
            var retrying = failed.ToList();
            failed.Clear();
            logger.LogInformation("{Entity} retry pass {Pass}: {Count} failed rows", handler.Entity, pass, retrying.Count);
            await Task.Delay(TimeSpan.FromSeconds(_settings.DelayPeriod * pass), cancellationToken);

            await Parallel.ForEachAsync(
                retrying.Chunk(_settings.BatchSize),
                parallelOptions,
                async (batch, token) => await ImportBatchAsync(batch, handler, counts, failed, token));
        }

        var result = new BatchResult(counts.Skipped, counts.Created, counts.Existing, counts.Rejected + failed.Count);
        return result;
    }

    private async IAsyncEnumerable<Row<TRecord>[]> ReadBatchesAsync<TRecord>(
        IAsyncEnumerable<TRecord> records,
        IBatchHandler<TRecord> handler,
        IReadOnlyDictionary<string, string> mapped,
        Counts counts,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var row = 0;
        var legacyIds = new HashSet<string>();
        var batch = new List<Row<TRecord>>(_settings.BatchSize);

        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            row++;

            var legacyId = handler.LegacyIdOf(record);
            if (legacyId is null)
            {
                counts.Rejected++;
                logger.LogError("{Entity} row {Row}: missing legacy id", handler.Entity, row);
                continue;
            }

            // Also keeps two parallel batches from creating the same record
            if (!legacyIds.Add(legacyId))
            {
                counts.Rejected++;
                logger.LogError("{Entity} row {Row}: legacy id {LegacyId} repeats an earlier row", handler.Entity, row, legacyId);
                continue;
            }

            if (mapped.ContainsKey(legacyId))
            {
                counts.Skipped++;
                continue;
            }

            batch.Add(new Row<TRecord>(legacyId, record));
            if (batch.Count == _settings.BatchSize)
            {
                yield return [.. batch];
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            yield return [.. batch];
        }
    }

    // Rows without a mapping are queried back by legacy id before any create, which also covers a crash between a create and its ledger write
    private async Task ImportBatchAsync<TRecord>(
        IReadOnlyCollection<Row<TRecord>> batch,
        IBatchHandler<TRecord> handler,
        Counts counts,
        ConcurrentBag<Row<TRecord>> failed,
        CancellationToken cancellationToken)
    {
        var existingIds = await handler.FindIdsByLegacyIdsAsync([.. batch.Select(row => row.LegacyId)], cancellationToken);

        foreach (var row in batch)
        {
            var id = await ImportRowAsync(row, handler, existingIds.GetValueOrDefault(row.LegacyId) ?? [], counts, cancellationToken);
            if (id is null)
            {
                failed.Add(row);
                continue;
            }

            await ledger.WriteAsync(handler.Entity, new LedgerEntry(row.LegacyId, id), cancellationToken);
        }
    }

    // Returns the CoverGo id the row maps to, or null when it failed
    private async Task<string?> ImportRowAsync<TRecord>(Row<TRecord> row, IBatchHandler<TRecord> handler, IReadOnlyList<string> ids, Counts counts, CancellationToken cancellationToken)
    {
        if (ids.Count == 1)
        {
            Interlocked.Increment(ref counts.Existing);
            return ids[0];
        }

        if (ids.Count > 1)
        {
            logger.LogError("{Entity} legacy id {LegacyId} matches {Count} records: {Ids}", handler.Entity, row.LegacyId, ids.Count, string.Join(", ", ids));
            return null;
        }

        var result = await handler.CreateAsync(row.Record, cancellationToken);
        if (result.Id is null)
        {
            logger.LogError("{Entity} legacy id {LegacyId}: create failed: {Errors}", handler.Entity, row.LegacyId, string.Join("; ", result.Errors));
            return null;
        }

        // Created, but CoverGo also reported errors
        if (result.Errors.Count > 0)
        {
            logger.LogWarning("{Entity} legacy id {LegacyId}: created as {Id} with errors: {Errors}", handler.Entity, row.LegacyId, result.Id, string.Join("; ", result.Errors));
        }

        Interlocked.Increment(ref counts.Created);
        return result.Id;
    }

    private sealed record Row<TRecord>(string LegacyId, TRecord Record);

    private sealed class Counts
    {
        public int Created;
        public int Existing;
        public int Skipped;
        public int Rejected;
    }
}
