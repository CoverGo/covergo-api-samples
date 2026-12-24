using System.ComponentModel.DataAnnotations;

namespace CoverGo.Samples.SalesMigration.Application.Reverting;

public sealed class RevertOptions
{
    [Range(1, int.MaxValue)]
    public int BatchId { get; set; }
    public bool Apply { get; set; }
}
