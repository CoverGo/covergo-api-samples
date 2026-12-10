namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public sealed class IndividualImportOptions
{
    public const string SectionName = "IndividualImport";

    public int ChunkSize { get; set; } = 100;

    public int MaxDegreeOfParallelism { get; set; } = 4;

    public int RetryPasses { get; set; } = 2;

    public int DelayPeriod { get; set; } = 2;
}
