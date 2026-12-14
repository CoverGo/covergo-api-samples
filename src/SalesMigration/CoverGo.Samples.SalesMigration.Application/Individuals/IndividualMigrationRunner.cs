using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Microsoft.Extensions.Logging;

namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public sealed class IndividualMigrationRunner(
    IIndividualSource source,
    IBatchRunner batchRunner,
    IndividualBatchHandler handler,
    ILogger<IndividualMigrationRunner> logger) : IMigrationRunner
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var result = await batchRunner.RunAsync(source.ReadAsync(cancellationToken), handler, cancellationToken);
        logger.LogInformation(
            "{Entity} import finished: {Skipped} skipped, {Created} created, {Existing} existing, {Failed} failed",
            handler.Entity, result.Skipped, result.Created, result.Existing, result.Failed);
    }
}
