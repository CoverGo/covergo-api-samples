using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Infrastructure.Individuals;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Tests.Individuals;

public sealed class IndividualSourceTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_JSON_source_reads_every_record_in_the_extract()
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, """
            [
              {
                "type": "CUSTOMER",
                "englishFirstName": "Jane",
                "dateOfBirth": "1985-04-12",
                "identities": [{ "type": "passport", "value": "X0000000" }],
                "addresses": [{ "type": "home", "fields": [{ "type": "city", "value": "Sampletown" }] }],
                "fields": { "legacyId": "L1", "vipTier": 2 }
              },
              { "englishFirstName": "John", "fields": { "legacyId": "L2" } }
            ]
            """, CancellationToken);

        try
        {
            var individuals = await new JsonIndividualInput(path).ReadAsync(CancellationToken).ToListAsync(CancellationToken);

            Assert.Equal(2, individuals.Count);
            var jane = individuals[0];
            Assert.Equal(new DateOnly(1985, 4, 12), jane.DateOfBirth);
            Assert.Equal(new TypedValue("passport", "X0000000"), Assert.Single(jane.Identities));
            Assert.Equal("Sampletown", Assert.Single(Assert.Single(jane.Addresses).Fields).Value);
            Assert.Equal("L1", jane.Fields!["legacyId"]!.ToString());
            Assert.Equal(2, jane.Fields["vipTier"]!.GetValue<int>());
            Assert.Empty(individuals[1].Identities);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_in_code_source_fills_every_field_the_tenant_schema_defines()
    {
        var gateway = new SchemaOnlyGateway([new("phone", "string", true), new("vipTier", "number", false), new("consent", "boolean", false)]);

        var individual = Assert.Single(await new InCodeIndividualSource(gateway).ReadAsync(CancellationToken).ToListAsync(CancellationToken));

        var fields = individual.Fields!;
        Assert.Equal(["legacyId", "phone", "vipTier", "consent"], fields.Select(field => field.Key));
        Assert.Equal("sample", fields["phone"]!.GetValue<string>());
        Assert.Equal(0, fields["vipTier"]!.GetValue<int>());
        Assert.False(fields["consent"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_in_code_source_sends_only_the_legacy_id_when_the_tenant_has_no_schema()
    {
        var individual = Assert.Single(await new InCodeIndividualSource(new SchemaOnlyGateway([])).ReadAsync(CancellationToken).ToListAsync(CancellationToken));

        Assert.Equal(["legacyId"], individual.Fields!.Select(field => field.Key));
    }

    private sealed class SchemaOnlyGateway(IReadOnlyList<CustomField> customFields) : IIndividualGateway
    {
        public Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken) => Task.FromResult(customFields);

        public Task<CreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
