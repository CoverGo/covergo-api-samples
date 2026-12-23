namespace CoverGo.Samples.SalesMigration.Application.Reverting;

public interface IRevertRunner
{
    Task RunAsync(CancellationToken cancellationToken);
}
