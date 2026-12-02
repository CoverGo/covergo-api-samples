using System.ComponentModel.DataAnnotations;

namespace CoverGo.Samples.SalesMigration.Infrastructure;

public sealed class CoverGoOptions
{
    public const string SectionName = "CoverGo";

    [Required]
    public Uri TokenEndpoint { get; set; } = null!;

    [Required]
    public Uri GatewayV1Url { get; set; } = null!;

    [Required]
    public Uri GatewayV2Url { get; set; } = null!;

    [Required]
    public string ClientId { get; set; } = "";

    [Required]
    public string ClientSecret { get; set; } = "";

    // Space-separated. Leave empty to be granted every scope CoverGo provisioned on your client.
    public string Scope { get; set; } = "";
}
