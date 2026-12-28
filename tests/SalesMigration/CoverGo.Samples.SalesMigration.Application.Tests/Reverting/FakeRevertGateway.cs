using System.Collections.Concurrent;
using CoverGo.Samples.SalesMigration.Application.Reverting;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Reverting;

// An in-memory CoverGo that records can be deleted from, and that can be told to misbehave.
internal sealed class FakeRevertGateway : IRevertGateway
{
    private readonly ConcurrentDictionary<string, RevertCandidate> _records = new();
    private readonly ConcurrentDictionary<string, byte> _lostResponses = new();
    private readonly ConcurrentDictionary<string, RevertCandidate> _changedByFailedDelete = new();

    public string Entity => "things";

    // Every delete CoverGo received, whether or not it went through.
    public ConcurrentQueue<string> Deletes { get; } = new();

    // Ids CoverGo refuses to delete.
    public HashSet<string> Rejected { get; init; } = [];

    // Ids CoverGo deletes while the answer still reads as a rejection, as when a proxy times out.
    public HashSet<string> DeletedButRejected { get; init; } = [];

    // A lookup that includes any of these ids always throws.
    public HashSet<string> BrokenLookups { get; init; } = [];

    // Every lookup after the first delete throws.
    public bool LookupsFailAfterDelete { get; init; }

    public void Seed(RevertCandidate record) => _records[record.Id] = record;

    public bool Has(string id) => _records.ContainsKey(id);

    // The next delete of this id goes through, but the caller sees a connection failure.
    public void LoseResponseTo(string id) => _lostResponses[id] = 0;

    // The next delete of this record fails without going through, and the record has changed to this by the retry.
    public void ChangeDuringFailedDelete(RevertCandidate record) => _changedByFailedDelete[record.Id] = record;

    public Task<IReadOnlyDictionary<string, RevertCandidate>> FindByIdsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Any(BrokenLookups.Contains) || (LookupsFailAfterDelete && !Deletes.IsEmpty))
        {
            throw new InvalidOperationException("lookup failed");
        }

        return Task.FromResult<IReadOnlyDictionary<string, RevertCandidate>>(ids.Where(_records.ContainsKey).ToDictionary(id => id, id => _records[id]));
    }

    public Task<IReadOnlyList<string>> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        Deletes.Enqueue(id);
        if (Rejected.Contains(id))
        {
            return Task.FromResult<IReadOnlyList<string>>(["not authorized"]);
        }

        if (_changedByFailedDelete.TryRemove(id, out var changed))
        {
            Seed(changed);
            throw new HttpRequestException("connection refused");
        }

        var deleted = _records.TryRemove(id, out _);
        if (DeletedButRejected.Contains(id))
        {
            return Task.FromResult<IReadOnlyList<string>>(["504 (Gateway Timeout)"]);
        }

        if (_lostResponses.TryRemove(id, out _))
        {
            throw new HttpRequestException("connection reset");
        }

        return Task.FromResult<IReadOnlyList<string>>(deleted ? [] : ["not found"]);
    }
}
