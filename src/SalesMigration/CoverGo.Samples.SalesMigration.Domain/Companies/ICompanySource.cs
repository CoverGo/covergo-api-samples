namespace CoverGo.Samples.SalesMigration.Domain.Companies;

// Implement this over your own data store to feed the import
public interface ICompanySource
{
    IAsyncEnumerable<Company> ReadAsync(CancellationToken cancellationToken);
}
