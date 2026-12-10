using System.Collections.Concurrent;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Microsoft.Extensions.Logging;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public sealed class IndividualMigrationRunner(
    IIndividualSource source,
    IIndividualGateway gateway,
    IIndividualLedger individualLedger,
    ILogger<IndividualMigrationRunner> logger) : IMigrationRunner
{
    private const int ChunkSize = 100;
    private const int MaxDegreeOfParallelism = 4;
    private const int RetryPasses = 2;
    private const int DelayPeriod = 2;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        int row = 0, skipped = 0, rejected = 0;

        var legacyIds = new HashSet<string>();
        var counts = new Counts();
        var failed = new ConcurrentBag<ImportRow>();
        var chunk = new List<ImportRow>(ChunkSize);

        var mapped = await individualLedger.ReadAsync(cancellationToken);

        await foreach (var individual in source.ReadAsync(cancellationToken))
        {
            row++;

            var legacyId = individual.Fields?["legacyId"]?.ToString();
            if (legacyId is null)
            {
                rejected++;
                logger.LogError("Row {Row}: missing legacy id", row);
                continue;
            }

            if (!legacyIds.Add(legacyId))
            {
                rejected++;
                logger.LogError("Row {Row}: legacy id {LegacyId} repeats an earlier row", row, legacyId);
                continue;
            }

            if (mapped.ContainsKey(legacyId))
            {
                skipped++;
                continue;
            }

            chunk.Add(new ImportRow(legacyId, individual));
            if (chunk.Count == ChunkSize)
            {
                await ImportChunkAsync(chunk, counts, failed, cancellationToken);
                chunk.Clear();
            }
        }

        if (chunk.Count > 0)
        {
            await ImportChunkAsync(chunk, counts, failed, cancellationToken);
        }

        for (var pass = 1; pass <= RetryPasses && !failed.IsEmpty; pass++)
        {
            var retrying = failed.ToList();
            failed.Clear();
            logger.LogInformation("Retry pass {Pass}: {Count} failed rows", pass, retrying.Count);
            await Task.Delay(TimeSpan.FromSeconds(DelayPeriod * pass), cancellationToken);

            foreach (var retryChunk in retrying.Chunk(ChunkSize))
            {
                await ImportChunkAsync(retryChunk, counts, failed, cancellationToken);
            }
        }

        logger.LogInformation(
            "Import finished: {Skipped} skipped, {Created} created, {Existing} existing, {Failed} failed",
            skipped, counts.Created, counts.Existing, rejected + failed.Count);
    }

    // Rows without a mapping are queried back by legacy id before any create, which also covers a crash between a create and its ledger write
    private async Task ImportChunkAsync(IReadOnlyCollection<ImportRow> chunk, Counts counts, ConcurrentBag<ImportRow> failed, CancellationToken cancellationToken)
    {
        var existingIds =
            await gateway.FindIdsByLegacyIdsAsync([.. chunk.Select(item => item.LegacyId)], cancellationToken);

        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(chunk, options, async (item, token) =>
        {
            var individualId = await ImportRowAsync(item, existingIds.GetValueOrDefault(item.LegacyId) ?? [], counts, token);
            if (individualId is null)
            {
                failed.Add(item);
                return;
            }

            await individualLedger.WriteAsync(new LedgerEntry(item.LegacyId, individualId), token);
        });
    }

    // Returns the CoverGo id the row maps to, or null when it failed.
    private async Task<string?> ImportRowAsync(ImportRow item, IReadOnlyList<string> ids, Counts counts, CancellationToken cancellationToken)
    {
        var (legacyId, individual) = item;
        if (ids.Count == 1)
        {
            Interlocked.Increment(ref counts.Existing);
            return ids[0];
        }

        if (ids.Count > 1)
        {
            logger.LogError("Legacy id {LegacyId} matches {Count} individuals: {Ids}", legacyId, ids.Count, string.Join(", ", ids));
            return null;
        }

        var result = await gateway.CreateAsync(individual, cancellationToken);
        if (result.Id is null)
        {
            logger.LogError("Legacy id {LegacyId}: create failed: {Errors}", legacyId, string.Join("; ", result.Errors));
            return null;
        }

        // Created, but CoverGo also reported errors
        if (result.Errors.Count > 0)
        {
            logger.LogWarning("Legacy id {LegacyId}: created as {Id} with errors: {Errors}", legacyId, result.Id, string.Join("; ", result.Errors));
        }

        Interlocked.Increment(ref counts.Created);
        return result.Id;
    }

    private sealed record ImportRow(string LegacyId, Individual Individual);

    // Incremented from parallel rows, hence fields for Interlocked
    private sealed class Counts
    {
        public int Created;
        public int Existing;
    }
}
