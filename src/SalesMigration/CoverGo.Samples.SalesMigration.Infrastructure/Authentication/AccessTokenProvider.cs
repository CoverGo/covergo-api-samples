using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Authentication;

// Registered as a singleton so the cached token outlives the HttpClient handlers, which
// IHttpClientFactory recycles every few minutes. A token lasts 600 s, so one serves a whole batch.
internal sealed class AccessTokenProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<CoverGoOptions> options,
    ILogger<AccessTokenProvider> logger)
{
    // Renew shortly before expiry so a token never lapses between being attached and being checked.
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromSeconds(30);

    // Serialises renewal: concurrent requests that find the token expired share a single fetch.
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Token and renewal time live in one immutable object, so a reader outside the lock sees
    // either the old pair or the new one, never a token matched with the wrong expiry.
    private CachedToken? _token;

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        // Almost every call lands here: the token is still valid and no lock is taken.
        var token = _token;
        if (token is not null && DateTimeOffset.UtcNow < token.RenewAt)
        {
            return token.Value;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            // Another caller may have renewed the token while this one waited for the lock.
            token = _token;
            if (token is not null && DateTimeOffset.UtcNow < token.RenewAt)
            {
                return token.Value;
            }

            var response = await RequestTokenAsync(cancellationToken);
            _token = new CachedToken(response.AccessToken, DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn) - ExpiryMargin);
            logger.LogInformation("Acquired an access token valid for {ExpiresIn} s", response.ExpiresIn);
            return _token.Value;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<TokenResponse> RequestTokenAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
        };
        if (settings.Scope.Length > 0)
        {
            form["scope"] = settings.Scope;
        }

        var httpClient = httpClientFactory.CreateClient(nameof(AccessTokenProvider));
        using var response = await httpClient.PostAsync(settings.TokenEndpoint, new FormUrlEncodedContent(form), cancellationToken);

        // The body of a rejection is an OAuth error such as "invalid_client" or "invalid_scope". It
        // carries no credential, and it is the fastest way to tell a wrong secret from a missing scope.
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Token request failed with {(int)response.StatusCode}: {error}");
        }

        return (await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken))!;
    }

    private sealed record CachedToken(string Value, DateTimeOffset RenewAt);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
