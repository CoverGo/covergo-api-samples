using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Companies;

public sealed class CompanyBatchHandlerTests
{
    private readonly RecordingGateway _gateway = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public void The_entity_is_named_companies()
    {
        Assert.Equal("companies", Handler().Entity);
    }

    [Fact]
    public void The_legacy_id_is_read_from_the_custom_fields()
    {
        var handler = Handler();

        Assert.Equal("L1", handler.LegacyIdOf(new Company { Fields = new JsonObject { ["legacyId"] = "L1" } }));
        Assert.Null(handler.LegacyIdOf(new Company { Fields = new JsonObject() }));
        Assert.Null(handler.LegacyIdOf(new Company()));
    }

    [Fact]
    public void A_legacy_id_that_is_not_a_JSON_string_is_treated_as_missing()
    {
        var handler = Handler();

        Assert.Null(handler.LegacyIdOf(new Company { Fields = new JsonObject { ["legacyId"] = 123 } }));
        Assert.Null(handler.LegacyIdOf(new Company { Fields = JsonNode.Parse("""{"legacyId":123}""")!.AsObject() }));
        Assert.Null(handler.LegacyIdOf(new Company { Fields = new JsonObject { ["legacyId"] = true } }));
    }

    [Fact]
    public async Task Lookups_and_creates_go_to_the_companies_gateway()
    {
        var handler = Handler();
        var company = new Company { Fields = new JsonObject { ["legacyId"] = "L1" } };

        var found = await handler.FindIdsByLegacyIdsAsync(["L1"], CancellationToken);
        var created = await handler.CreateAsync(company, CancellationToken);

        Assert.Equal(["company-1"], found["L1"]);
        Assert.Equal("company-2", created.Id);
        Assert.Same(company, Assert.Single(_gateway.Created));
    }

    [Fact]
    public void The_legacy_id_is_read_from_a_configured_nested_path()
    {
        var handler = Handler("legacy.id");

        Assert.Equal("L1", handler.LegacyIdOf(new Company { Fields = new JsonObject { ["legacy"] = new JsonObject { ["id"] = "L1" } } }));
        Assert.Null(handler.LegacyIdOf(new Company { Fields = new JsonObject { ["legacyId"] = "L1" } }));
        Assert.Null(handler.LegacyIdOf(new Company { Fields = new JsonObject { ["legacy"] = "L1" } }));
    }

    private CompanyBatchHandler Handler(string legacyIdField = "legacyId") =>
        new(_gateway, Options.Create(new CompaniesOptions { LegacyIdField = legacyIdField }));

    private sealed class RecordingGateway : ICompanyGateway
    {
        public List<Company> Created { get; } = [];

        public Task<CreationResult> CreateAsync(Company company, CancellationToken cancellationToken)
        {
            Created.Add(company);
            return Task.FromResult(new CreationResult("company-2", []));
        }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(legacyIds.ToDictionary(id => id, IReadOnlyList<string> (_) => ["company-1"]));

        public Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
