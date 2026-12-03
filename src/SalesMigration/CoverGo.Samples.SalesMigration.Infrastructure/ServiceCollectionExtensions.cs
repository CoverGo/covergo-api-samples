using CoverGo.Samples.SalesMigration.Infrastructure.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CoverGo.Samples.SalesMigration.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCoverGoAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // ValidateOnStart stops the run at startup and names the missing setting, instead of
        // failing later with an opaque rejection from the token endpoint.
        services.AddOptions<CoverGoOptions>()
            .Bind(configuration.GetSection(CoverGoOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient(nameof(AccessTokenProvider));
        services.AddSingleton<AccessTokenProvider>();
        services.AddTransient<ClientCredentialsHandler>();
        return services;
    }

    public static IServiceCollection AddGatewayV1(this IServiceCollection services)
    {
        // Every generated operation goes through the same handler, so each call carries the cached token.
        services.AddGatewayClientV1()
            .ConfigureHttpClient(
                (serviceProvider, client) => client.BaseAddress = serviceProvider.GetRequiredService<IOptions<CoverGoOptions>>().Value.GatewayV1Url,
                builder => builder.AddHttpMessageHandler<ClientCredentialsHandler>());
        return services;
    }

    public static IServiceCollection AddGatewayV2(this IServiceCollection services)
    {
        // The same token works on both gateways, so V2 shares the handler and its cache with V1.
        services.AddGatewayClientV2()
            .ConfigureHttpClient(
                (serviceProvider, client) => client.BaseAddress = serviceProvider.GetRequiredService<IOptions<CoverGoOptions>>().Value.GatewayV2Url,
                builder => builder.AddHttpMessageHandler<ClientCredentialsHandler>());
        return services;
    }
}
