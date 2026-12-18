using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Domain.Individuals;

namespace CoverGo.Samples.SalesMigration.Domain.Companies;

// One company (a corporate client) to create in CoverGo. Map each row of your own source onto this record.
// internalCode is deliberately absent: CoverGo assigns it on create.
public sealed record Company
{
    // CUSTOMER, LEAD or UNDEFINED.
    public string? Type { get; init; }

    public string? RegistrationNumber { get; init; }

    public string? NatureOfBusiness { get; init; }

    public string? Email { get; init; }

    public string? TelephoneNumber { get; init; }

    public string? Source { get; init; }

    // Identity, contact and address types are configured per tenant; use the values your tenant defines.
    public IReadOnlyList<TypedValue> Identities { get; init; } = [];

    public IReadOnlyList<TypedValue> Contacts { get; init; } = [];

    public IReadOnlyList<Address> Addresses { get; init; } = [];

    public JsonObject? Fields { get; init; }
}
