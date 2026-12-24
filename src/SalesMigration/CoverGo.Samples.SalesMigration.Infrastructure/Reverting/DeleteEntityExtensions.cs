using CoverGo.Samples.SalesMigration.Gateway.ClientV1;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Reverting;

internal static class DeleteEntityExtensions
{
    // CoverGo deletes individuals and companies through the same mutation
    public static async Task<IReadOnlyList<string>> DeleteAsync(this IGatewayClientV1 client, string id, CancellationToken cancellationToken)
    {
        var result = await client.DeleteEntity.ExecuteAsync(id, cancellationToken);
        var payload = result.Data?.DeleteEntity;
        if (result.Errors.Count == 0 && payload?.Status == "success")
        {
            return [];
        }

        // Some rejections, such as a missing permission, come back as top-level GraphQL errors
        List<string> errors =
        [
            .. result.Errors.Select(error => error.Message),
            .. payload?.Errors_2 is { Count: > 0 } codedErrors
                ? codedErrors.Select(error => $"{error.Code}: {error.Message}")
                : payload?.Errors ?? []
        ];
        return errors.Count > 0 ? errors : [$"CoverGo returned status {payload?.Status ?? "none"} without an error"];
    }
}
