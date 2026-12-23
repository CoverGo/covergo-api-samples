namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public sealed class IndividualOptions
{
    public const string SectionName = "Individuals";

    // Where the legacy id sits inside .fields[]: a key, or a dotted path such as "legacy.id".
    public string LegacyIdField { get; set; } = "legacyId";
}
