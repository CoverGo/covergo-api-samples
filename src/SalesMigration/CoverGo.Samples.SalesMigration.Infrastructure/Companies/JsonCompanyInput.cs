using System.Runtime.CompilerServices;
using System.Text.Json;
using CoverGo.Samples.SalesMigration.Domain.Companies;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Companies;

// A sample source that builds a company from a supplied JSON mirroring the mutation's input structure
internal sealed class JsonCompanyInput(string filePath) : ICompanySource
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async IAsyncEnumerable<Company> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        await foreach (var company in JsonSerializer.DeserializeAsyncEnumerable<Company>(stream, SerializerOptions, cancellationToken))
        {
            yield return company!;
        }
    }
}
