using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Application.Companies;

// Companies are identified by the legacy id stored in their custom fields, at the path set in Companies:LegacyIdField
public sealed class CompanyBatchHandler(ICompanyGateway gateway, IOptions<CompaniesOptions> companiesOptions) : IBatchHandler<Company>
{
    private readonly string _legacyIdField = companiesOptions.Value.LegacyIdField;

    public string Entity => "companies";

    public string? LegacyIdOf(Company company) => FieldPath.Read(company.Fields, _legacyIdField);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
        gateway.FindIdsByLegacyIdsAsync(legacyIds, cancellationToken);

    public Task<CreationResult> CreateAsync(Company company, CancellationToken cancellationToken) =>
        gateway.CreateAsync(company, cancellationToken);
}
