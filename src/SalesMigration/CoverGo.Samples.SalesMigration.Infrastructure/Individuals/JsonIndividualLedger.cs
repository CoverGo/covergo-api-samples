using System.Text.Json;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Individuals;

public sealed class JsonIndividualLedger(IOptions<CoverGoOptions> options) : IIndividualLedger, IAsyncDisposable
{
    private readonly string _fileName = FileNameFor(options.Value.TokenEndpoint);
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task WriteAsync(LedgerEntry entry, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            _writer ??= new StreamWriter(new FileStream(_fileName, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
            var json = JsonSerializer.Serialize(entry).AsMemory();
            await _writer.WriteLineAsync(json, cancellationToken);
            await _writer.FlushAsync(cancellationToken);
        }
        finally
        {
            _semaphore.Release();
        }

    }

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(CancellationToken cancellationToken)
    {
        var entries = new Dictionary<string, string>();
        if (!File.Exists(_fileName))
        {
            return entries;
        }

        await foreach (var line in File.ReadLinesAsync(_fileName, cancellationToken))
        {
            var entry = JsonSerializer.Deserialize<LedgerEntry>(line)!;
            entries[entry.LegacyId] = entry.IndividualId;
        }

        return entries;
    }

    private static string FileNameFor(Uri tokenEndpoint)
    {
        var segments = tokenEndpoint.AbsolutePath.Replace("/connect/token", "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return $"ledger.{string.Join('_', [tokenEndpoint.Host, .. segments])}.json";
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer != null) await _writer.DisposeAsync();
    }
}
