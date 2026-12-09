using System.Text.Json.Nodes;

namespace CoverGo.Samples.SalesMigration.Domain.Individuals;

// One person (a member or client) to create in CoverGo. Map each row of your own source onto this record.
// internalCode is deliberately absent: CoverGo assigns it on create.
public sealed record Individual
{
    // CUSTOMER, LEAD, BENEFICIARY, PROCESSING, PIPELINE or UNDEFINED.
    public string? Type { get; init; }

    public string? EnglishFirstName { get; init; }

    public string? EnglishLastName { get; init; }

    public DateOnly? DateOfBirth { get; init; }

    public string? Gender { get; init; }

    public string? Email { get; init; }

    public string? TelephoneNumber { get; init; }

    public string? Source { get; init; }

    // Identity, contact and address types are configured per tenant; use the values your tenant defines.
    public IReadOnlyList<TypedValue> Identities { get; init; } = [];

    public IReadOnlyList<TypedValue> Contacts { get; init; } = [];

    public IReadOnlyList<Address> Addresses { get; init; } = [];

    public JsonObject? Fields { get; init; }
}

public sealed record TypedValue(string Type, string? Value);

public sealed record Address(string Type, IReadOnlyList<TypedValue> Fields);
