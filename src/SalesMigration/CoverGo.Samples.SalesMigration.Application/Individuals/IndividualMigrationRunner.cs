using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public sealed class IndividualMigrationRunner(
    IIndividualSource source,
    IIndividualGateway gateway,
    IIndividualLedger individualLedger,
    IOptions<IndividualImportOptions> importOptions,
    ILogger<IndividualMigrationRunner> logger) : IMigrationRunner
{
    private readonly IndividualImportOptions _settings = importOptions.Value;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var counts = new Counts();
        var failed = new ConcurrentBag<ImportRow>();
        var mapped = await individualLedger.ReadAsync(cancellationToken);
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = _settings.MaxDegreeOfParallelism, CancellationToken = cancellationToken };

        await Parallel.ForEachAsync(
            ReadChunksAsync(mapped, counts, cancellationToken),
            parallelOptions,
            async (chunk, token) => await ImportChunkAsync(chunk, counts, failed, token));

        for (var pass = 1; pass <= _settings.RetryPasses && !failed.IsEmpty; pass++)
        {
            var retrying = failed.ToList();
            failed.Clear();
            logger.LogInformation("Retry pass {Pass}: {Count} failed rows", pass, retrying.Count);
            await Task.Delay(TimeSpan.FromSeconds(_settings.DelayPeriod * pass), cancellationToken);

            await Parallel.ForEachAsync(
                retrying.Chunk(_settings.ChunkSize),
                parallelOptions,
                async (chunk, token) => await ImportChunkAsync(chunk, counts, failed, token));
        }

        logger.LogInformation(
            "Import finished: {Skipped} skipped, {Created} created, {Existing} existing, {Failed} failed",
            counts.Skipped, counts.Created, counts.Existing, counts.Rejected + failed.Count);
    }

    private async IAsyncEnumerable<ImportRow[]> ReadChunksAsync(
        IReadOnlyDictionary<string, string> mapped,
        Counts counts,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var row = 0;
        var legacyIds = new HashSet<string>();
        var chunk = new List<ImportRow>(_settings.ChunkSize);

        await foreach (var individual in source.ReadAsync(cancellationToken))
        {
            row++;

            var legacyId = individual.Fields?["legacyId"]?.ToString();
            if (legacyId is null)
            {
                counts.Rejected++;
                logger.LogError("Row {Row}: missing legacy id", row);
                continue;
            }

            if (!legacyIds.Add(legacyId))
            {
                counts.Rejected++;
                logger.LogError("Row {Row}: legacy id {LegacyId} repeats an earlier row", row, legacyId);
                continue;
            }

            if (mapped.ContainsKey(legacyId))
            {
                counts.Skipped++;
                continue;
            }

            chunk.Add(new ImportRow(legacyId, individual));
            if (chunk.Count == _settings.ChunkSize)
            {
                yield return [.. chunk];
                chunk.Clear();
            }
        }

        if (chunk.Count > 0)
        {
            yield return [.. chunk];
        }
    }

    // Rows without a mapping are queried back by legacy id before any create, which also covers a crash between a create and its ledger write
    private async Task ImportChunkAsync(IReadOnlyCollection<ImportRow> chunk, Counts counts, ConcurrentBag<ImportRow> failed, CancellationToken cancellationToken)
    {
        var existingIds =
            await gateway.FindIdsByLegacyIdsAsync([.. chunk.Select(item => item.LegacyId)], cancellationToken);

        foreach (var item in chunk)
        {
            var individualId = await ImportRowAsync(item, existingIds.GetValueOrDefault(item.LegacyId) ?? [], counts, cancellationToken);
            if (individualId is null)
            {
                failed.Add(item);
                continue;
            }

            await individualLedger.WriteAsync(new LedgerEntry(item.LegacyId, individualId), cancellationToken);
        }
    }

    // Returns the CoverGo id the row maps to, or null when it failed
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

    private sealed class Counts
    {
        public int Created;
        public int Existing;
        public int Skipped;
        public int Rejected;
    }
}
