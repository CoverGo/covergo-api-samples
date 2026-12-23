namespace CoverGo.Samples.SalesMigration.Application.Companies;

public sealed class CompaniesOptions
{
    public const string SectionName = "Companies";

    // Where the legacy id sits inside .fields[]: a key, or a dotted path such as "legacy.id".
    public string LegacyIdField { get; set; } = "legacyId";
}
