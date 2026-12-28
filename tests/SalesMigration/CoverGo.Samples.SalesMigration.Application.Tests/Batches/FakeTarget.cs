using System.Collections.Concurrent;
using CoverGo.Samples.SalesMigration.Application.Batching;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Batches;

// An in-memory CoverGo for an entity whose records are just their legacy ids (null when missing): remembers every
// record created, by legacy id, and can be told to misbehave.
internal sealed class FakeTarget : IBatchHandler<string?>
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _records = new();
    private readonly ConcurrentDictionary<string, byte> _lostResponses = new();
    private readonly ConcurrentDictionary<string, byte> _failingLookups = new();
    private int _nextId;
    private int _lookups;

    public string Entity => "things";

    public ConcurrentQueue<string> Creates { get; } = new();

    public int Lookups => _lookups;

    // Legacy ids CoverGo rejects on create.
    public HashSet<string> Rejected { get; init; } = [];

    // A lookup that includes any of these legacy ids always throws.
    public HashSet<string> BrokenLookups { get; init; } = [];

    // Creating any of these legacy ids always throws.
    public HashSet<string> Throwing { get; init; } = [];

    // The next create of this legacy id goes through, but the caller sees a connection failure.
    public void LoseResponseTo(string legacyId) => _lostResponses[legacyId] = 0;

    // The next lookup that includes this legacy id throws.
    public void FailNextLookupOf(string legacyId) => _failingLookups[legacyId] = 0;

    public string Seed(string legacyId) => Add(legacyId);

    public int CountOf(string legacyId) => _records.TryGetValue(legacyId, out var ids) ? ids.Count : 0;

    public string? LegacyIdOf(string? record) => record;

    public Task<CreationResult> CreateAsync(string? record, CancellationToken cancellationToken)
    {
        var legacyId = record!;
        Creates.Enqueue(legacyId);

        if (Throwing.Contains(legacyId))
        {
            throw new InvalidOperationException("create failed");
        }

        if (Rejected.Contains(legacyId))
        {
            return Task.FromResult(new CreationResult(null, ["rejected"]));
        }

        var id = Add(legacyId);
        return Task.FromResult(_lostResponses.TryRemove(legacyId, out _)
            ? new CreationResult(null, ["connection reset"])
            : new CreationResult(id, []));
    }

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _lookups);
        if (legacyIds.Any(BrokenLookups.Contains) || legacyIds.Count(legacyId => _failingLookups.TryRemove(legacyId, out _)) > 0)
        {
            throw new InvalidOperationException("lookup failed");
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> found = legacyIds
            .Where(_records.ContainsKey)
            .ToDictionary(legacyId => legacyId, legacyId => (IReadOnlyList<string>)[.. _records[legacyId]]);
        return Task.FromResult(found);
    }

    private string Add(string legacyId)
    {
        var id = $"thing-{Interlocked.Increment(ref _nextId)}";
        _records.GetOrAdd(legacyId, _ => new ConcurrentQueue<string>()).Enqueue(id);
        return id;
    }
}

internal sealed class InMemoryLedger : IMigrationLedger
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _entities = new();
    private readonly ConcurrentQueue<(string Entity, LedgerEntry Entry)> _written = new();

    public ConcurrentDictionary<string, string> EntriesOf(string entity) => _entities.GetOrAdd(entity, _ => new());

    public Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken)
    {
        _written.Enqueue((entity, entry));
        EntriesOf(entity)[entry.LegacyId] = entry.CoverGoId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(EntriesOf(entity)));

    public Task<IReadOnlyList<LedgerEntry>> ReadEntriesAsync(string entity, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LedgerEntry>>([.. _written.Where(written => written.Entity == entity).Select(written => written.Entry)]);
}
