namespace CoverGo.Samples.SalesMigration.Application;

public interface IMigrationRunner
{
    Task RunAsync(CancellationToken cancellationToken);
}
