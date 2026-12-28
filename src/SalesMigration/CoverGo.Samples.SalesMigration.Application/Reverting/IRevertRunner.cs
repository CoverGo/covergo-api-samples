namespace CoverGo.Samples.SalesMigration.Application.Reverting;

public interface IRevertRunner
{
    // False when a record failed or could not be found, so the revert is not known to be complete
    Task<bool> RunAsync(CancellationToken cancellationToken);
}
