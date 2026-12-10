using System.Collections.Concurrent;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Individuals;

// An in-memory tenant: remembers every individual created, by legacy id, and can be told to misbehave.
internal sealed class FakeCoverGo : IIndividualGateway
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _individuals = new();
    private readonly ConcurrentDictionary<string, byte> _lostResponses = new();
    private int _nextId;
    private int _lookups;

    public ConcurrentQueue<string> Creates { get; } = new();

    public int Lookups => _lookups;

    // Legacy ids CoverGo rejects on create.
    public HashSet<string> Rejected { get; init; } = [];

    public bool FailLookups { get; init; }

    public IReadOnlyList<CustomField> CustomFields { get; init; } = [];

    // The next create of this legacy id goes through, but the caller sees a connection failure.
    public void LoseResponseTo(string legacyId) => _lostResponses[legacyId] = 0;

    public string Seed(string legacyId) => Add(legacyId);

    public int CountOf(string legacyId) => _individuals.TryGetValue(legacyId, out var ids) ? ids.Count : 0;

    public Task<IndividualCreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken)
    {
        var legacyId = individual.Fields!["legacyId"]!.ToString();
        Creates.Enqueue(legacyId);

        if (Rejected.Contains(legacyId))
        {
            return Task.FromResult(new IndividualCreationResult(null, ["rejected"]));
        }

        var id = Add(legacyId);
        return Task.FromResult(_lostResponses.TryRemove(legacyId, out _)
            ? new IndividualCreationResult(null, ["connection reset"])
            : new IndividualCreationResult(id, []));
    }

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _lookups);
        if (FailLookups)
        {
            throw new InvalidOperationException("lookup failed");
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> found = legacyIds
            .Where(_individuals.ContainsKey)
            .ToDictionary(legacyId => legacyId, legacyId => (IReadOnlyList<string>)[.. _individuals[legacyId]]);
        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken) => Task.FromResult(CustomFields);

    private string Add(string legacyId)
    {
        var id = $"individual-{Interlocked.Increment(ref _nextId)}";
        _individuals.GetOrAdd(legacyId, _ => new ConcurrentQueue<string>()).Enqueue(id);
        return id;
    }
}

internal sealed class InMemoryLedger : IIndividualLedger
{
    public ConcurrentDictionary<string, string> Entries { get; } = new();

    public Task WriteAsync(LedgerEntry entry, CancellationToken cancellationToken)
    {
        Entries[entry.LegacyId] = entry.IndividualId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, string>> ReadAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Entries));
}

internal sealed class ListSource(IEnumerable<Individual> individuals) : IIndividualSource
{
    public IAsyncEnumerable<Individual> ReadAsync(CancellationToken cancellationToken) => individuals.ToAsyncEnumerable();
}
