using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Domain.Individuals;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public interface IIndividualGateway
{
    Task<CreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken);

    // The custom fields the tenant defines for individuals. Empty when the tenant has no schema for them.
    Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken);
}

// A key allowed to exist inside .fields[]
public sealed record CustomField(string Key, string Type, bool Required);
