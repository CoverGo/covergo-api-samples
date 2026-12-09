using System.Text.Json;
using CoverGo.Samples.SalesMigration.Application.Individuals;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Individuals;

public sealed class JsonIndividualLedger : IIndividualLedger, IAsyncDisposable
{
    private const string FileName = "ledger.json";
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task WriteAsync(LedgerEntry entry, CancellationToken cancellationToken)
    {
        await  _semaphore.WaitAsync(cancellationToken);
        try
        {
            _writer ??= new StreamWriter(new FileStream(FileName, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
            var json = JsonSerializer.Serialize(entry).AsMemory();
            await _writer.WriteLineAsync(json, cancellationToken);
            await _writer.FlushAsync(cancellationToken);
        }
        finally
        {
            _semaphore.Release();
        }

    }

    public async Task<IReadOnlyDictionary<string, LedgerEntry>> ReadAsync(CancellationToken cancellationToken)
    {
        var entries = new Dictionary<string, LedgerEntry>();
        if (!File.Exists(FileName))
        {
            return entries;
        }

        await foreach (var line in File.ReadLinesAsync(FileName, cancellationToken))
        {
            var entry = JsonSerializer.Deserialize<LedgerEntry>(line)!;
            // Writing over existing entries so that the most recent attempt wins
            entries[entry.LegacyId] = entry;
        }

        return entries;
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer != null) await _writer.DisposeAsync();
    }
}
