namespace CoverGo.Samples.SalesMigration.Application.Batching;

public interface IBatchRunner
{
    Task<BatchRunnerResult> RunAsync<TRecord>(IAsyncEnumerable<TRecord> records, IBatchHandler<TRecord> handler, CancellationToken cancellationToken);
}

public sealed record BatchRunnerResult(int Skipped, int Created, int Existing, int Failed);
