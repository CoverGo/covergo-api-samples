using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using Microsoft.Extensions.Logging;

namespace CoverGo.Samples.SalesMigration.Application.Companies;

public sealed class CompanyMigrationRunner(
    ICompanySource source,
    IBatchRunner batchRunner,
    CompanyBatchHandler handler,
    ILogger<CompanyMigrationRunner> logger) : IMigrationRunner
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var result = await batchRunner.RunAsync(source.ReadAsync(cancellationToken), handler, cancellationToken);
        logger.LogInformation(
            "{Entity} import finished: {Skipped} skipped, {Created} created, {Existing} existing, {Failed} failed",
            handler.Entity, result.Skipped, result.Created, result.Existing, result.Failed);
    }
}
