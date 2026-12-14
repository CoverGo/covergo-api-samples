using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Gateway.ClientV1;
using Microsoft.Extensions.Options;
using StrawberryShake;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Individuals;

internal sealed class GatewayIndividualsTarget(IGatewayClientV1 client, IOptions<IndividualOptions> individualOptions) : IIndividualGateway
{
    private readonly string _legacyIdField = individualOptions.Value.LegacyIdField;

    public async Task<CreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken)
    {
        IOperationResult<ICreateIndividualResult> result;
        try
        {
            result = await client.CreateIndividual.ExecuteAsync(ToInput(individual), cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException { InnerException: TimeoutException })
        {
            // The connection failed or timed out, so CoverGo may or may not have created the individual. Reporting a failure
            // sends the row to the retry passes, which look the legacy id up again before creating, so it can't duplicate.
            return new CreationResult(null, [exception.Message]);
        }

        // Some rejections, such as a missing permission, come back as top-level GraphQL errors
        var payload = result.Data?.CreateIndividual;
        List<string> errors = [.. result.Errors.Select(error => error.Message)];
        errors.AddRange(payload?.Errors_2 is { Count: > 0 } codedErrors
            ? codedErrors.Select(error => $"{error.Code}: {error.Message}")
            : payload?.Errors ?? []);

        // CoverGo can create the individual and still report an error, for example when .fields[] isn't a valid JSON
        // The id wins: the individual exists, and recording a failure would make the next run create it again
        var id = payload?.CreatedStatus?.Id;
        if (id is null && errors.Count == 0)
        {
            errors.Add("CoverGo returned neither an id nor an error");
        }

        return new CreationResult(id, errors);
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken)
    {
        var values = legacyIds.Select(legacyId => new scalarValueInput { StringValue = legacyId }).ToList();
        var result = await client.IndividualsByLegacyIds.ExecuteAsync($"fields.{_legacyIdField}", values, cancellationToken);

        // A failed lookup stops the run: reading it as "not found" would create the duplicates this lookup exists to prevent
        result.EnsureNoErrors();

        // fields comes back as a JSON string, so the legacy id is parsed out of it to tell which match belongs to which row
        return result.Data!.Individuals.List!
            .Select(individual => (individual!.Id, LegacyId: FieldPath.Read(JsonNode.Parse(individual.Fields ?? "{}") as JsonObject, _legacyIdField)))
            .Where(match => match.LegacyId is not null)
            .GroupBy(match => match.LegacyId!)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(match => match.Id)]);
    }

    public async Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken)
    {
        var result = await client.ClientIndividualSchema.ExecuteAsync(cancellationToken);
        result.EnsureNoErrors();

        // Each tenant describes its individual form in a data schema named client-individual. Not every tenant has one.
        var schema = result.Data!.DataSchemas?.List?.SingleOrDefault()?.Schema;
        if (schema is null)
        {
            return [];
        }

        // The schema is a JSON string: each property is a key allowed in .fields[]
        var properties = JsonNode.Parse(schema)!["properties"]!.AsObject();
        return [.. properties.Select(property => new CustomField(
            property.Key,
            property.Value!["type"]!.GetValue<string>(),
            property.Value["meta"]?["required"]?.GetValue<bool>() ?? false))];
    }

    private static createIndividualInput ToInput(Individual individual) => new()
    {
        Type = individual.Type is null ? null : Enum.Parse<IndividualTypeEnumeration>(individual.Type, ignoreCase: true),
        EnglishFirstName = individual.EnglishFirstName,
        EnglishLastName = individual.EnglishLastName,
        DateOfBirth = individual.DateOfBirth,
        Gender = individual.Gender,
        Email = individual.Email,
        TelephoneNumber = individual.TelephoneNumber,
        Source = individual.Source,
        Identities = [.. individual.Identities.Select(identity => new addIdentityInput { Type = identity.Type, Value = identity.Value })],
        Contacts = [.. individual.Contacts.Select(contact => new addContactInput { Type = contact.Type, Value = contact.Value })],
        Addresses = [.. individual.Addresses.Select(address => new addressInput
        {
            Type = address.Type,
            Fields = [.. address.Fields.Select(field => new adressFieldInput { Type = field.Type, Value = field.Value })],
        })],
        Fields = individual.Fields?.ToJsonString()
    };
}
