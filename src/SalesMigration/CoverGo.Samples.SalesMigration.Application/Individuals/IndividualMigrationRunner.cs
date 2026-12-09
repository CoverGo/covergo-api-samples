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
        var outcomes = new ConcurrentDictionary<string, Outcome>();
        var failed = new ConcurrentBag<ImportRow>();
        var chunk = new List<ImportRow>(ChunkSize);

        var ledgerEntries = await individualLedger.ReadAsync(cancellationToken);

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

            if (ledgerEntries.GetValueOrDefault(legacyId) is { Outcome: Outcome.Success or Outcome.Existing })
            {
                skipped++;
                continue;
            }

            chunk.Add(new ImportRow(legacyId, individual));
            if (chunk.Count == ChunkSize)
            {
                await ImportChunkAsync(chunk, outcomes, failed, cancellationToken);
                chunk.Clear();
            }
        }

        if (chunk.Count > 0)
        {
            await ImportChunkAsync(chunk, outcomes, failed, cancellationToken);
        }

        for (var pass = 1; pass <= RetryPasses && !failed.IsEmpty; pass++)
        {
            var retrying = failed.ToList();
            failed.Clear();
            logger.LogInformation("Retry pass {Pass}: {Count} failed rows", pass, retrying.Count);
            await Task.Delay(TimeSpan.FromSeconds(DelayPeriod * pass), cancellationToken);

            foreach (var retryChunk in retrying.Chunk(ChunkSize))
            {
                await ImportChunkAsync(retryChunk, outcomes, failed, cancellationToken);
            }
        }

        logger.LogInformation(
            "Import finished: {Skipped} skipped, {Created} created, {Existing} existing, {Failed} failed",
            skipped,
            outcomes.Values.Count(outcome => outcome == Outcome.Success),
            outcomes.Values.Count(outcome => outcome == Outcome.Existing),
            rejected + outcomes.Values.Count(outcome => outcome == Outcome.Failure));
    }

    // Looking up before creating is a safeguard for crashes between creates and ledger writes
    private async Task ImportChunkAsync(IReadOnlyCollection<ImportRow> chunk, ConcurrentDictionary<string, Outcome> outcomes, ConcurrentBag<ImportRow> failed, CancellationToken cancellationToken)
    {
        var existingIds =
            await gateway.FindIdsByLegacyIdsAsync([.. chunk.Select(item => item.LegacyId)], cancellationToken);

        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(chunk, options, async (item, token) =>
        {
            var entry = await ImportRowAsync(item, existingIds.GetValueOrDefault(item.LegacyId) ?? [], token);
            await individualLedger.WriteAsync(entry, token);
            outcomes[item.LegacyId] = entry.Outcome;
            if (entry.Outcome == Outcome.Failure)
            {
                failed.Add(item);
            }
        });
    }

    private async Task<LedgerEntry> ImportRowAsync(ImportRow item, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var (legacyId, individual) = item;
        if (ids.Count == 1)
        {
            return LedgerEntry.Existing(legacyId, ids[0]);
        }

        if (ids.Count > 1)
        {
            return LedgerEntry.Failure(legacyId, $"legacy id matches {ids.Count} individuals: {string.Join(", ", ids)}");
        }

        var result = await gateway.CreateAsync(individual, cancellationToken);
        if (result.Id is null)
        {
            return LedgerEntry.Failure(legacyId, [.. result.Errors]);
        }

        return result.Errors.Count > 0 ?
            LedgerEntry.SuccessWithErrors(legacyId, result.Id, result.Errors) :
            LedgerEntry.Success(legacyId, result.Id);
    }

    private sealed record ImportRow(string LegacyId, Individual Individual);
}
