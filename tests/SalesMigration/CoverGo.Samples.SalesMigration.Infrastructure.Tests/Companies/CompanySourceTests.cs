using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Infrastructure.Companies;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Tests.Companies;

public sealed class CompanySourceTests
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
                "registrationNumber": "REG-1",
                "natureOfBusiness": "Sample manufacturing",
                "identities": [{ "type": "taxId", "value": "TAX-0000000" }],
                "addresses": [{ "type": "office", "fields": [{ "type": "city", "value": "Sampletown" }] }],
                "fields": { "legacyId": "L1", "employeeCount": 50 }
              },
              { "registrationNumber": "REG-2", "fields": { "legacyId": "L2" } }
            ]
            """, CancellationToken);

        try
        {
            var companies = await new JsonCompanyInput(path).ReadAsync(CancellationToken).ToListAsync(CancellationToken);

            Assert.Equal(2, companies.Count);
            var first = companies[0];
            Assert.Equal("REG-1", first.RegistrationNumber);
            Assert.Equal("Sample manufacturing", first.NatureOfBusiness);
            Assert.Equal(new TypedValue("taxId", "TAX-0000000"), Assert.Single(first.Identities));
            Assert.Equal("Sampletown", Assert.Single(Assert.Single(first.Addresses).Fields).Value);
            Assert.Equal("L1", first.Fields!["legacyId"]!.ToString());
            Assert.Equal(50, first.Fields["employeeCount"]!.GetValue<int>());
            Assert.Empty(companies[1].Identities);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_in_code_source_fills_every_field_the_tenant_schema_defines()
    {
        var gateway = new SchemaOnlyGateway([new("industryCode", "string", true), new("employeeCount", "integer", false), new("listed", "boolean", false)]);

        var company = Assert.Single(await InCode(gateway).ReadAsync(CancellationToken).ToListAsync(CancellationToken));

        var fields = company.Fields!;
        Assert.Equal(["industryCode", "employeeCount", "listed", "legacyId"], fields.Select(field => field.Key));
        Assert.Equal("sample", fields["industryCode"]!.GetValue<string>());
        Assert.Equal(0, fields["employeeCount"]!.GetValue<int>());
        Assert.False(fields["listed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_in_code_source_sends_only_the_legacy_id_when_the_tenant_has_no_schema()
    {
        var company = Assert.Single(await InCode(new SchemaOnlyGateway([])).ReadAsync(CancellationToken).ToListAsync(CancellationToken));

        Assert.Equal(["legacyId"], company.Fields!.Select(field => field.Key));
    }

    [Fact]
    public async Task The_in_code_source_puts_the_legacy_id_at_the_configured_nested_path()
    {
        var company = Assert.Single(await InCode(new SchemaOnlyGateway([]), "legacy.id").ReadAsync(CancellationToken).ToListAsync(CancellationToken));

        Assert.Equal("""{"legacy":{"id":"LEGACY-INCODE-C001"}}""", company.Fields!.ToJsonString());
    }

    [Fact]
    public async Task A_schema_key_on_the_legacy_id_path_does_not_replace_the_legacy_id()
    {
        var company = Assert.Single(await InCode(new SchemaOnlyGateway([new("legacyId", "string", true)])).ReadAsync(CancellationToken).ToListAsync(CancellationToken));

        Assert.Equal("LEGACY-INCODE-C001", company.Fields!["legacyId"]!.GetValue<string>());
    }

    private static InCodeCompanySource InCode(ICompanyGateway gateway, string legacyIdField = "legacyId") =>
        new(gateway, Options.Create(new CompaniesOptions { LegacyIdField = legacyIdField }));

    private sealed class SchemaOnlyGateway(IReadOnlyList<CustomField> customFields) : ICompanyGateway
    {
        public Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken) => Task.FromResult(customFields);

        public Task<CreationResult> CreateAsync(Company company, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
