namespace CoverGo.Samples.SalesMigration.Application.Batching;

public sealed class BatchOptions
{
    public const string SectionName = "Batch";

    public int BatchSize { get; set; } = 100;

    public int MaxDegreeOfParallelism { get; set; } = 4;

    public int RetryAttempts { get; set; } = 2;

    public int DelayPeriod { get; set; } = 2;
}
