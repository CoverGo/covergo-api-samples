using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Companies;

// A sample source that builds a company in code
internal sealed class InCodeCompanySource(ICompanyGateway gateway, IOptions<CompaniesOptions> companiesOptions) : ICompanySource
{
    public async IAsyncEnumerable<Company> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var fields = new JsonObject();

        // The custom field keys come from the tenant's data schema rather than from this code
        foreach (var field in await gateway.GetCustomFieldsAsync(cancellationToken))
        {
            fields[field.Key] = Placeholder(field.Type);
        }

        // Last, so a schema key on the same path can't replace it with a placeholder
        FieldPath.Write(fields, companiesOptions.Value.LegacyIdField, "LEGACY-INCODE-C001");

        yield return new Company
        {
            Type = "CUSTOMER",
            RegistrationNumber = "REG-0000001",
            NatureOfBusiness = "Sample trading",
            Email = "info@example.com",
            Source = "legacy-crm",
            Fields = fields
        };
    }

    // A value of the JSON Schema type the field declares. Put your own data here.
    private static JsonNode Placeholder(string type) => type switch
    {
        "number" or "integer" => 0,
        "boolean" => false,
        _ => "sample"
    };
}
