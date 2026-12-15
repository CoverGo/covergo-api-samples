namespace CoverGo.Samples.SalesMigration.Domain.Individuals;

// Implement this over your own data store to feed the import
public interface IIndividualSource
{
    IAsyncEnumerable<Individual> ReadAsync(CancellationToken cancellationToken);
}
