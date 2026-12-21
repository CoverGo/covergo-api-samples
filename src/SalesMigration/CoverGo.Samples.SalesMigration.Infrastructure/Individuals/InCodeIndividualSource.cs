using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Individuals;

// A sample source that builds an individual in code
internal sealed class InCodeIndividualSource(IIndividualGateway gateway, IOptions<IndividualOptions> individualOptions) : IIndividualSource
{
    public async IAsyncEnumerable<Individual> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var fields = new JsonObject();

        // The custom field keys come from the tenant's data schema rather than from this code
        foreach (var field in await gateway.GetCustomFieldsAsync(cancellationToken))
        {
            fields[field.Key] = Placeholder(field.Type);
        }

        // Last, so a schema key on the same path can't replace it with a placeholder
        FieldPath.Write(fields, individualOptions.Value.LegacyIdField, "LEGACY-INCODE-001");

        yield return new Individual
        {
            Type = "CUSTOMER",
            EnglishFirstName = "Devon",
            EnglishLastName = "Mercer",
            DateOfBirth = new DateOnly(1985, 3, 14),
            Email = "devon.mercer@example.com",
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
