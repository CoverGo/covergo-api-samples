using System.Text.Json;
using System.Text.Json.Serialization;
using CoverGo.Samples.SalesMigration.Application.Batching;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Batches;

// One JSON-lines file per entity and tenant, e.g. ledger.individuals.localhost_covergo_test_01.json
public sealed class JsonMigrationLedger(IOptions<CoverGoOptions> options) : IMigrationLedger, IAsyncDisposable
{
    private static readonly JsonSerializerOptions _json = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly string _tenant = TenantOf(options.Value.TokenEndpoint);
    private readonly Dictionary<string, StreamWriter> _writers = [];
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            if (!_writers.TryGetValue(entity, out var writer))
            {
                writer = new StreamWriter(new FileStream(FileNameFor(entity), FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
                _writers[entity] = writer;
            }

            await writer.WriteLineAsync(JsonSerializer.Serialize(entry, _json).AsMemory(), cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken)
    {
        var mapped = new Dictionary<string, string>();
        foreach (var entry in await ReadEntriesAsync(entity, cancellationToken))
        {
            // After an unfinished delete the record may be gone, so the import has to look it up again
            if (entry.Result is LedgerResult.Reverting or LedgerResult.Reverted)
            {
                mapped.Remove(entry.LegacyId);
            }
            else
            {
                mapped[entry.LegacyId] = entry.CoverGoId;
            }
        }

        return mapped;
    }

    public async Task<IReadOnlyList<LedgerEntry>> ReadEntriesAsync(string entity, CancellationToken cancellationToken)
    {
        var entries = new List<LedgerEntry>();
        var fileName = FileNameFor(entity);
        if (!File.Exists(fileName))
        {
            return entries;
        }

        await foreach (var line in File.ReadLinesAsync(fileName, cancellationToken))
        {
            entries.Add(JsonSerializer.Deserialize<LedgerEntry>(line, _json)!);
        }

        return entries;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var writer in _writers.Values)
        {
            await writer.DisposeAsync();
        }
    }

    private string FileNameFor(string entity) => $"ledger.{entity}.{_tenant}.json";

    private static string TenantOf(Uri tokenEndpoint)
    {
        var segments = tokenEndpoint.AbsolutePath.Replace("/connect/token", "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('_', [tokenEndpoint.Host, .. segments]);
    }
}
