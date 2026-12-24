using CoverGo.Samples.SalesMigration.Application.Batching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;

namespace CoverGo.Samples.SalesMigration.Application.Reverting;

// Deletes the records one import created, except those other records or a login depend on
public sealed class RevertRunner(
    IRevertGateway gateway,
    IMigrationLedger ledger,
    IOptions<BatchOptions> batchOptions,
    IOptions<RevertOptions> revertOptions,
    ILogger<RevertRunner> logger) : IRevertRunner
{
    private readonly BatchOptions _settings = batchOptions.Value;
    private readonly RevertOptions _revert = revertOptions.Value;

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var ledgerEntries = await ledger.ReadEntriesAsync(gateway.Entity, cancellationToken);
        var revertedIds = ledgerEntries.Where(entry => entry.Result == LedgerResult.Reverted).Select(entry => entry.CoverGoId).ToHashSet();
        var startedIds = ledgerEntries.GroupBy(entry => entry.CoverGoId).Where(entries => entries.Last().Result == LedgerResult.Reverting).Select(entries => entries.Key).ToHashSet();
        var created = ledgerEntries
            .Where(entry => entry.BatchId == _revert.BatchId && entry.Result == LedgerResult.Created && !revertedIds.Contains(entry.CoverGoId))
            .ToList();
        if (created.Count == 0)
        {
            logger.LogWarning("{Entity} batch {BatchId}: the ledger has no created records left to revert", gateway.Entity, _revert.BatchId);
            return true;
        }

        var counts = new Counts();
        var retry = BuildRetry();
        try
        {
            await Parallel.ForEachAsync(
                created.Chunk(_settings.BatchSize),
                new ParallelOptions { MaxDegreeOfParallelism = _settings.MaxDegreeOfParallelism, CancellationToken = cancellationToken },
                async (batch, ct) => await RevertBatchAsync(batch, startedIds, retry, counts, ct));
        }
        finally
        {
            // Also when stopped, because the records deleted until then can't be brought back
            logger.LogInformation(
                _revert.Apply
                    ? "{Entity} batch {BatchId} revert {State}: {Reverted} reverted, {Missing} not found, {Skipped} skipped, {Failed} failed"
                    : "{Entity} batch {BatchId} revert preview {State}, nothing was deleted: {Reverted} to revert, {Missing} not found, {Skipped} to skip, {Failed} failed",
                gateway.Entity, _revert.BatchId, cancellationToken.IsCancellationRequested ? "stopped" : "finished", counts.Reverted, counts.Missing, counts.Skipped, counts.Failed);
        }

        return counts.Failed == 0 && counts.Missing == 0;
    }

    private async Task RevertBatchAsync(IReadOnlyCollection<LedgerEntry> batch, IReadOnlySet<string> startedIds, ResiliencePipeline retry, Counts counts, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, RevertCandidate> candidates;
        try
        {
            candidates = await retry.ExecuteAsync(
                async token => await gateway.FindByIdsAsync([.. batch.Select(entry => entry.CoverGoId)], token),
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // One record CoverGo can't resolve, such as one with two logins, fails its whole batch; a batch size of 1 isolates it
            Interlocked.Add(ref counts.Failed, batch.Count);
            logger.LogError(exception, "{Entity} lookup failed, {Count} records not reverted: {Ids}", gateway.Entity, batch.Count, string.Join(", ", batch.Select(entry => entry.CoverGoId)));
            return;
        }

        foreach (var entry in batch)
        {
            try
            {
                await RevertRecordAsync(entry, candidates.GetValueOrDefault(entry.CoverGoId), startedIds.Contains(entry.CoverGoId), retry, counts, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref counts.Failed);
                logger.LogError(exception, "{Entity} legacy id {LegacyId} ({Id}): revert failed", gateway.Entity, entry.LegacyId, entry.CoverGoId);
            }
        }
    }

    private async Task RevertRecordAsync(LedgerEntry entry, RevertCandidate? candidate, bool deleteStarted, ResiliencePipeline retry, Counts counts, CancellationToken cancellationToken)
    {
        // Not marked reverted: CoverGo also leaves out records the client may not read, without an error.
        // When an earlier revert started the delete and never learned its outcome, a missing record is taken as deleted by it.
        if (candidate is null && !deleteStarted)
        {
            Interlocked.Increment(ref counts.Missing);
            logger.LogWarning("{Entity} legacy id {LegacyId} ({Id}): not found, either already deleted or not readable by this client", gateway.Entity, entry.LegacyId, entry.CoverGoId);
            return;
        }

        var reasons = candidate?.ReasonsToKeep() ?? [];
        if (candidate is not null && reasons.Count == 0 && _revert.Apply)
        {
            await ledger.WriteAsync(gateway.Entity, entry with { Result = LedgerResult.Reverting }, cancellationToken);
            deleteStarted = true;
            try
            {
                reasons = await DeleteAsync(entry.CoverGoId, retry, cancellationToken);
            }
            catch (DeleteRejectedException)
            {
                await ledger.WriteAsync(gateway.Entity, entry with { Result = LedgerResult.Kept }, cancellationToken);
                throw;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The error doesn't say whether the delete went through, so only a record found again is known to be kept.
                // Not retried on purpose: if this lookup fails too, its error is the one logged and the outcome stays unknown.
                if ((await gateway.FindByIdsAsync([entry.CoverGoId], cancellationToken)).ContainsKey(entry.CoverGoId))
                {
                    await ledger.WriteAsync(gateway.Entity, entry with { Result = LedgerResult.Kept }, cancellationToken);
                }

                throw;
            }
        }

        if (reasons.Count > 0)
        {
            // Otherwise a later revert that can't read the record would take it as deleted
            if (_revert.Apply && deleteStarted)
            {
                await ledger.WriteAsync(gateway.Entity, entry with { Result = LedgerResult.Kept }, cancellationToken);
            }

            Interlocked.Increment(ref counts.Skipped);
            logger.LogWarning("{Entity} legacy id {LegacyId} ({Id}): skipped, it {Reasons}", gateway.Entity, entry.LegacyId, entry.CoverGoId, string.Join(", ", reasons));
            return;
        }

        if (_revert.Apply)
        {
            // Not cancellable: the record is already deleted, and without this entry its outcome would stay unknown
            await ledger.WriteAsync(gateway.Entity, entry with { Result = LedgerResult.Reverted }, CancellationToken.None);
        }

        Interlocked.Increment(ref counts.Reverted);
        logger.LogInformation("{Entity} legacy id {LegacyId} ({Id}): {Outcome}", gateway.Entity, entry.LegacyId, entry.CoverGoId, _revert.Apply ? "reverted" : "would be reverted");
    }

    // The reasons the record was kept; empty when it was deleted. A retry looks the record up again, because a delete
    // whose connection failed may still have reached CoverGo, and something may depend on the record by now.
    private async Task<IReadOnlyList<string>> DeleteAsync(string id, ResiliencePipeline retry, CancellationToken cancellationToken)
    {
        var firstAttempt = true;
        return await retry.ExecuteAsync<IReadOnlyList<string>>(
            async token =>
            {
                if (!firstAttempt)
                {
                    var candidate = (await gateway.FindByIdsAsync([id], token)).GetValueOrDefault(id);
                    if (candidate is null)
                    {
                        return [];
                    }

                    var reasons = candidate.ReasonsToKeep();
                    if (reasons.Count > 0)
                    {
                        return reasons;
                    }
                }

                firstAttempt = false;
                var errors = await gateway.DeleteAsync(id, token);
                if (errors.Count > 0)
                {
                    throw new DeleteRejectedException($"CoverGo rejected the delete: {string.Join("; ", errors)}");
                }

                return [];
            },
            cancellationToken);
    }

    private ResiliencePipeline BuildRetry() => _settings.RetryAttempts == 0
        ? ResiliencePipeline.Empty
        : new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = _settings.RetryAttempts,
                Delay = TimeSpan.FromSeconds(_settings.DelayPeriod),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                // CoverGo would reject the same delete again
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is not null and not DeleteRejectedException && !args.Context.CancellationToken.IsCancellationRequested),
                OnRetry = args =>
                {
                    logger.LogWarning(args.Outcome.Exception, "{Entity} revert call failed, retry {Attempt} of {RetryAttempts}", gateway.Entity, args.AttemptNumber + 1, _settings.RetryAttempts);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();

    private sealed class DeleteRejectedException(string message) : Exception(message);

    private sealed class Counts
    {
        public int Reverted;
        public int Missing;
        public int Skipped;
        public int Failed;
    }
}
