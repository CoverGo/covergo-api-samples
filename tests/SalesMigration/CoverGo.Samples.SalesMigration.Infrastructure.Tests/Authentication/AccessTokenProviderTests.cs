using System.Net;
using System.Text;
using CoverGo.Samples.SalesMigration.Infrastructure.Authentication;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Tests.Authentication;

public sealed class AccessTokenProviderTests
{
    [Fact]
    public async Task A_batch_of_concurrent_requests_shares_a_single_token()
    {
        var tokenEndpoint = new TokenEndpointStub(expiresIn: 600);
        var provider = CreateProvider(tokenEndpoint);

        var tokens = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => provider.GetAccessTokenAsync(TestContext.Current.CancellationToken)));

        Assert.Equal(1, tokenEndpoint.RequestCount);
        Assert.All(tokens, token => Assert.Equal("token-1", token));
    }

    [Fact]
    public async Task An_expired_token_is_replaced_on_the_next_request()
    {
        // 30 s is the provider's renewal margin, so the token is due for renewal as soon as it arrives.
        var tokenEndpoint = new TokenEndpointStub(expiresIn: 30);
        var provider = CreateProvider(tokenEndpoint);

        var first = await provider.GetAccessTokenAsync(TestContext.Current.CancellationToken);
        var second = await provider.GetAccessTokenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, tokenEndpoint.RequestCount);
        Assert.NotEqual(first, second);
    }

    private static AccessTokenProvider CreateProvider(TokenEndpointStub tokenEndpoint)
    {
        var options = Options.Create(new CoverGoOptions
        {
            TokenEndpoint = new Uri("https://identity.example.invalid/tenant/connect/token"),
            GatewayV1Url = new Uri("https://gateway.example.invalid/graphql"),
            ClientId = "test-client",
            ClientSecret = "test-secret",
        });

        return new AccessTokenProvider(new StubHttpClientFactory(tokenEndpoint), options, NullLogger<AccessTokenProvider>.Instance);
    }

    private sealed class TokenEndpointStub(int expiresIn) : HttpMessageHandler
    {
        private int _requestCount;

        public int RequestCount => _requestCount;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _requestCount);

            // Slow enough that the concurrent callers all arrive while the first fetch is in flight.
            await Task.Delay(50, cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"access_token":"token-{{count}}","expires_in":{{expiresIn}},"token_type":"Bearer"}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
