using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Individuals;

public sealed class IndividualBatchHandlerTests
{
    private readonly RecordingGateway _gateway = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public void The_legacy_id_is_read_from_the_custom_fields()
    {
        var handler = new IndividualBatchHandler(_gateway);

        Assert.Equal("L1", handler.LegacyIdOf(new Individual { Fields = new JsonObject { ["legacyId"] = "L1" } }));
        Assert.Null(handler.LegacyIdOf(new Individual { Fields = new JsonObject() }));
        Assert.Null(handler.LegacyIdOf(new Individual()));
    }

    [Fact]
    public async Task Lookups_and_creates_go_to_the_individuals_gateway()
    {
        var handler = new IndividualBatchHandler(_gateway);
        var individual = new Individual { Fields = new JsonObject { ["legacyId"] = "L1" } };

        var found = await handler.FindIdsByLegacyIdsAsync(["L1"], CancellationToken);
        var created = await handler.CreateAsync(individual, CancellationToken);

        Assert.Equal(["individual-1"], found["L1"]);
        Assert.Equal("individual-2", created.Id);
        Assert.Same(individual, Assert.Single(_gateway.Created));
    }

    private sealed class RecordingGateway : IIndividualGateway
    {
        public List<Individual> Created { get; } = [];

        public Task<CreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken)
        {
            Created.Add(individual);
            return Task.FromResult(new CreationResult("individual-2", []));
        }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(legacyIds.ToDictionary(id => id, IReadOnlyList<string> (_) => ["individual-1"]));

        public Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
