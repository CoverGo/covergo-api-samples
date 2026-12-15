using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

// Individuals are identified by the legacy id stored in their custom fields, at the path set in Individuals:LegacyIdField
public sealed class IndividualBatchHandler(IIndividualGateway gateway, IOptions<IndividualOptions> individualOptions) : IBatchHandler<Individual>
{
    private readonly string _legacyIdField = individualOptions.Value.LegacyIdField;

    public string Entity => "individuals";

    public string? LegacyIdOf(Individual individual) => FieldPath.Read(individual.Fields, _legacyIdField);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
        gateway.FindIdsByLegacyIdsAsync(legacyIds, cancellationToken);

    public Task<CreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken) =>
        gateway.CreateAsync(individual, cancellationToken);
}
