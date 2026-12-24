using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;

namespace CoverGo.Samples.SalesMigration.Application.Batching;

// Imports records of any entity in parallel batches in idempotent manner
public sealed class BatchRunner(IMigrationLedger ledger, IOptions<BatchOptions> batchOptions, ILogger<BatchRunner> logger) : IBatchRunner
{
    private readonly BatchOptions _settings = batchOptions.Value;

    public async Task<BatchRunnerResult> RunAsync<TRecord>(IAsyncEnumerable<TRecord> records, IBatchHandler<TRecord> handler, CancellationToken cancellationToken)
    {
        var counts = new Counts();

        var entries = await ledger.ReadEntriesAsync(handler.Entity, cancellationToken);
        var batchId = entries.Select(entry => entry.BatchId).DefaultIfEmpty().Max() + 1;
        logger.LogInformation("{Entity} import started, batch id {BatchId}", handler.Entity, batchId);

        var alreadyMapped = await ledger.ReadAsync(handler.Entity, cancellationToken);
        var retries = new RetryPipelines(BuildLookupRetry(handler.Entity), BuildRowRetry());

        await Parallel.ForEachAsync(
            LoadBatchForImportAsync(records, handler, alreadyMapped, counts, cancellationToken),
            new ParallelOptions { MaxDegreeOfParallelism = _settings.MaxDegreeOfParallelism, CancellationToken = cancellationToken },
            async (batch, ct) => await ImportBatchAsync(batch, batchId, handler, retries, counts, ct));

        return new BatchRunnerResult(counts.Skipped, counts.Created, counts.Existing, counts.Failed);
    }

    private async IAsyncEnumerable<Row<TRecord>[]> LoadBatchForImportAsync<TRecord>(
        IAsyncEnumerable<TRecord> source,
        IBatchHandler<TRecord> handler,
        IReadOnlyDictionary<string, string> alreadyMapped,
        Counts counts,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var row = 0;
        var legacyIds = new HashSet<string>();
        var batch = new List<Row<TRecord>>(_settings.BatchSize);

        await foreach (var record in source.WithCancellation(cancellationToken))
        {
            row++;

            var legacyId = handler.LegacyIdOf(record);
            if (legacyId is null)
            {
                Interlocked.Increment(ref counts.Failed);
                logger.LogError("{Entity} row {Row}: missing legacy id, or it isn't a JSON string", handler.Entity, row);
                continue;
            }

            // Also keeps two parallel batches from creating the same record
            if (!legacyIds.Add(legacyId))
            {
                Interlocked.Increment(ref counts.Failed);
                logger.LogError("{Entity} row {Row}: legacy id {LegacyId} repeats an earlier row", handler.Entity, row, legacyId);
                continue;
            }

            if (alreadyMapped.ContainsKey(legacyId))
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
        int batchId,
        IBatchHandler<TRecord> handler,
        RetryPipelines retryPipelines,
        Counts counts,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> existingIds;
        try
        {
            existingIds = await retryPipelines.Lookup.ExecuteAsync(
                async token => await handler.FindIdsByLegacyIdsAsync([.. batch.Select(row => row.LegacyId)], token),
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Interlocked.Add(ref counts.Failed, batch.Count);
            logger.LogError(exception, "{Entity} lookup failed, {Count} rows not imported: {LegacyIds}", handler.Entity, batch.Count, string.Join(", ", batch.Select(row => row.LegacyId)));
            return;
        }

        foreach (var row in batch)
        {
            try
            {
                var result = await ImportRowWithRetriesAsync(row, handler, retryPipelines, existingIds.GetValueOrDefault(row.LegacyId) ?? [], cancellationToken);
                if (result.Id is null)
                {
                    Interlocked.Increment(ref counts.Failed);
                    continue;
                }

                var ledgerResult = result.Created ? LedgerResult.Created : LedgerResult.Existing;
                await ledger.WriteAsync(handler.Entity, new LedgerEntry(row.LegacyId, result.Id, batchId, ledgerResult), cancellationToken);

                // Counted only once mapped, so a failed ledger write counts the row as failed and nothing else
                if (result.Created)
                {
                    Interlocked.Increment(ref counts.Created);
                }
                else
                {
                    Interlocked.Increment(ref counts.Existing);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref counts.Failed);
                logger.LogError(exception, "{Entity} legacy id {LegacyId}: import failed", handler.Entity, row.LegacyId);
            }
        }
    }

    // The first attempt uses the batch lookup. A retry looks the legacy id up again, because a create whose connection
    // failed may still have reached CoverGo.
    private async Task<RowAttempt> ImportRowWithRetriesAsync<TRecord>(
        Row<TRecord> row,
        IBatchHandler<TRecord> handler,
        RetryPipelines retryPipelines,
        IReadOnlyList<string> batchIds,
        CancellationToken cancellationToken)
    {
        var retry = 0;
        return await retryPipelines.Row.ExecuteAsync(
            async ct =>
            {
                var ids = batchIds;
                if (retry > 0)
                {
                    logger.LogInformation("{Entity} legacy id {LegacyId}: retry {Retry} of {RetryAttempts}", handler.Entity, row.LegacyId, retry, _settings.RetryAttempts);
                    var found = await retryPipelines.Lookup.ExecuteAsync(async lookupToken => await handler.FindIdsByLegacyIdsAsync([row.LegacyId], lookupToken), ct);
                    ids = found.GetValueOrDefault(row.LegacyId) ?? [];
                }

                retry++;
                return await ImportRowAsync(row, handler, ids, ct);
            },
            cancellationToken);
    }

    private async Task<RowAttempt> ImportRowAsync<TRecord>(Row<TRecord> row, IBatchHandler<TRecord> handler, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 1)
        {
            return new RowAttempt(ids[0]);
        }
        if (ids.Count > 1)
        {
            logger.LogError("{Entity} legacy id {LegacyId} matches {Count} records: {Ids}", handler.Entity, row.LegacyId, ids.Count, string.Join(", ", ids));
            return new RowAttempt(null, CanRetry: false);
        }

        var result = await handler.CreateAsync(row.Record, cancellationToken);
        if (result.Id is null)
        {
            logger.LogError("{Entity} legacy id {LegacyId}: create failed: {Errors}", handler.Entity, row.LegacyId, string.Join("; ", result.Errors));
            return new RowAttempt(null);
        }

        // Created, but CoverGo also reported errors
        if (result.Errors.Count > 0)
        {
            logger.LogWarning("{Entity} legacy id {LegacyId}: created as {Id} with errors: {Errors}", handler.Entity, row.LegacyId, result.Id, string.Join("; ", result.Errors));
        }

        return new RowAttempt(result.Id, Created: true);
    }

    private ResiliencePipeline<RowAttempt> BuildRowRetry()
    {
        return _settings.RetryAttempts == 0
            ? ResiliencePipeline<RowAttempt>.Empty
            : new ResiliencePipelineBuilder<RowAttempt>()
                .AddRetry(new RetryStrategyOptions<RowAttempt>
                {
                    MaxRetryAttempts = _settings.RetryAttempts,
                    Delay = TimeSpan.FromSeconds(_settings.DelayPeriod),
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    ShouldHandle = args => ValueTask.FromResult(
                        !args.Context.CancellationToken.IsCancellationRequested
                        && (args.Outcome.Exception is not null || args.Outcome.Result is { Id: null, CanRetry: true })),
                })
                .Build();
    }

    private ResiliencePipeline BuildLookupRetry(string entity) => _settings.RetryAttempts == 0
        ? ResiliencePipeline.Empty
        : new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = _settings.RetryAttempts,
                Delay = TimeSpan.FromSeconds(_settings.DelayPeriod),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is not null && !args.Context.CancellationToken.IsCancellationRequested),
                OnRetry = args =>
                {
                    logger.LogWarning(args.Outcome.Exception, "{Entity} lookup failed, retry {Attempt} of {RetryAttempts}", entity, args.AttemptNumber + 1, _settings.RetryAttempts);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();

    private sealed record Row<TRecord>(string LegacyId, TRecord Record);

    private sealed record RetryPipelines(ResiliencePipeline Lookup, ResiliencePipeline<RowAttempt> Row);

    // The CoverGo id the row maps to, or null when the attempt failed; Created when this attempt made the record
    private sealed record RowAttempt(string? Id, bool CanRetry = true, bool Created = false);

    private sealed class Counts
    {
        public int Created;
        public int Existing;
        public int Skipped;
        public int Failed;
    }
}
