using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Companies;

namespace CoverGo.Samples.SalesMigration.Application.Companies;

public interface ICompanyGateway
{
    Task<CreationResult> CreateAsync(Company company, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken);

    // The custom fields the tenant defines for companies. Empty when the tenant has no schema for them.
    Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken);
}
