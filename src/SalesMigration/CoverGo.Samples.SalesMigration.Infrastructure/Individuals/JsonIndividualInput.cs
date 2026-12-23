using System.Runtime.CompilerServices;
using System.Text.Json;
using CoverGo.Samples.SalesMigration.Domain.Individuals;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Individuals;

// A sample source that builds an individual from a supplied JSON mirroring the mutation's input structure
internal sealed class JsonIndividualInput(string filePath) : IIndividualSource
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async IAsyncEnumerable<Individual> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        await foreach (var individual in JsonSerializer.DeserializeAsyncEnumerable<Individual>(stream, SerializerOptions, cancellationToken))
        {
            yield return individual!;
        }
    }
}
