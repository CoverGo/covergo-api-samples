using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Domain.Individuals;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

// Individuals are identified by the legacy id stored in their custom fields
public sealed class IndividualBatchHandler(IIndividualGateway gateway) : IBatchHandler<Individual>
{
    public string Entity => "individuals";

    public string? LegacyIdOf(Individual individual) => individual.Fields?["legacyId"]?.ToString();

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindIdsByLegacyIdsAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken) =>
        gateway.FindIdsByLegacyIdsAsync(legacyIds, cancellationToken);

    public Task<CreationResult> CreateAsync(Individual individual, CancellationToken cancellationToken) =>
        gateway.CreateAsync(individual, cancellationToken);
}
