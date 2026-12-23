using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using CoverGo.Samples.SalesMigration.Gateway.ClientV1;
using Microsoft.Extensions.Options;
using StrawberryShake;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Companies;

internal sealed class GatewayCompaniesTarget(IGatewayClientV1 client, IOptions<CompaniesOptions> companiesOptions) : ICompanyGateway
{
    private readonly string _legacyIdField = companiesOptions.Value.LegacyIdField;

    public async Task<CreationResult> CreateAsync(Company company, CancellationToken cancellationToken)
    {
        IOperationResult<ICreateCompanyResult> result;
        try
        {
            result = await client.CreateCompany.ExecuteAsync(ToInput(company), cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException { InnerException: TimeoutException })
        {
            // The connection failed or timed out, so CoverGo may or may not have created the company. Reporting a failure
            // sends the row to the retry passes, which look the legacy id up again before creating, so it can't duplicate.
            return new CreationResult(null, [exception.Message]);
        }

        // Some rejections, such as a missing permission, come back as top-level GraphQL errors
        var payload = result.Data?.CreateCompany;
        List<string> errors =
        [
            .. result.Errors.Select(error => error.Message),
            .. payload?.Errors_2 is { Count: > 0 } codedErrors
                ? codedErrors.Select(error => $"{error.Code}: {error.Message}")
                : payload?.Errors ?? []
        ];

        // CoverGo can create the company and still report an error, for example when .fields[] isn't a valid JSON
        // The id wins: the company exists, and recording a failure would make the next run create it again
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
        var result = await client.CompaniesByLegacyIds.ExecuteAsync($"fields.{_legacyIdField}", values, cancellationToken);

        // A failed lookup stops the run: reading it as "not found" would create the duplicates this lookup exists to prevent
        result.EnsureNoErrors();

        // fields comes back as a JSON string, so the legacy id is parsed out of it to tell which match belongs to which row
        return result.Data!.Companies.List!
            .Select(company => (company!.Id, LegacyId: FieldPath.Read(JsonNode.Parse(company.Fields ?? "{}") as JsonObject, _legacyIdField)))
            .Where(match => match.LegacyId is not null)
            .GroupBy(match => match.LegacyId!)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(match => match.Id)]);
    }

    public async Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken)
    {
        var result = await client.ClientCompanySchema.ExecuteAsync(cancellationToken);
        result.EnsureNoErrors();

        // Each tenant describes its company form in a data schema named client. Not every tenant has one.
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

    private static createCompanyInput ToInput(Company company) => new()
    {
        Type = company.Type is null ? null : Enum.Parse<CompanyTypeEnumeration>(company.Type, ignoreCase: true),
        RegistrationNumber = company.RegistrationNumber,
        NatureOfBusiness = company.NatureOfBusiness,
        Email = company.Email,
        TelephoneNumber = company.TelephoneNumber,
        Source = company.Source,
        Identities = [.. company.Identities.Select(identity => new addIdentityInput { Type = identity.Type, Value = identity.Value })],
        Contacts = [.. company.Contacts.Select(contact => new addContactInput { Type = contact.Type, Value = contact.Value })],
        Addresses = [.. company.Addresses.Select(address => new addressInput
        {
            Type = address.Type,
            Fields = [.. address.Fields.Select(field => new adressFieldInput { Type = field.Type, Value = field.Value })],
        })],
        Fields = company.Fields?.ToJsonString()
    };
}
