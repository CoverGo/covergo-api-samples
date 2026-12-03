using System.Net.Http.Headers;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Authentication;

// Attaches the bearer token to every gateway request. Both gateways accept the same token, and the
// tenant comes from its tenantId claim, so no tenant header or argument is ever sent.
internal sealed class ClientCredentialsHandler(AccessTokenProvider tokenProvider) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var accessToken = await tokenProvider.GetAccessTokenAsync(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await base.SendAsync(request, cancellationToken);
    }
}
