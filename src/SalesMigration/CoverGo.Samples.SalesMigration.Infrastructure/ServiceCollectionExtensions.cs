using CoverGo.Samples.SalesMigration.Application;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Infrastructure.Authentication;
using CoverGo.Samples.SalesMigration.Infrastructure.Batches;
using CoverGo.Samples.SalesMigration.Infrastructure.Companies;
using CoverGo.Samples.SalesMigration.Infrastructure.Individuals;
using CoverGo.Samples.SalesMigration.Infrastructure.Reverting;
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

    public static IServiceCollection AddBatchRunner(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BatchOptions>()
            .Bind(configuration.GetSection(BatchOptions.SectionName));

        services.AddSingleton<IMigrationLedger, JsonMigrationLedger>();
        services.AddSingleton<IBatchRunner, BatchRunner>();
        return services;
    }

    public static IServiceCollection AddIndividualImport(this IServiceCollection services, IConfiguration configuration, string? filePath)
    {
        services.AddOptions<IndividualOptions>()
            .Bind(configuration.GetSection(IndividualOptions.SectionName));

        if (filePath is null)
        {
            services.AddSingleton<IIndividualSource, InCodeIndividualSource>();
        }
        else
        {
            services.AddSingleton<IIndividualSource>(_ => new JsonIndividualInput(filePath));
        }

        services.AddSingleton<IIndividualGateway, GatewayIndividualsTarget>();
        services.AddSingleton<IMigrationRunner, IndividualMigrationRunner>();
        services.AddSingleton<IndividualBatchHandler>();
        return services;
    }

    public static IServiceCollection AddCompaniesImport(this IServiceCollection services, IConfiguration configuration,
        string? filePath)
    {
        services.AddOptions<CompaniesOptions>()
            .Bind(configuration.GetSection(CompaniesOptions.SectionName));

        if (filePath is null)
        {
            services.AddSingleton<ICompanySource, InCodeCompanySource>();
        }
        else
        {
            services.AddSingleton<ICompanySource>(_ => new JsonCompanyInput(filePath));
        }

        services.AddSingleton<ICompanyGateway, GatewayCompaniesTarget>();
        services.AddSingleton<IMigrationRunner, CompanyMigrationRunner>();
        services.AddSingleton<CompanyBatchHandler>();
        return services;
    }

    public static IServiceCollection AddIndividualsRevert(this IServiceCollection services, int batchId, bool apply)
    {
        services.AddSingleton<IRevertGateway, GatewayIndividualsRevert>();
        return services.AddRevertRunner(batchId, apply);
    }

    public static IServiceCollection AddCompaniesRevert(this IServiceCollection services, int batchId, bool apply)
    {
        services.AddSingleton<IRevertGateway, GatewayCompaniesRevert>();
        return services.AddRevertRunner(batchId, apply);
    }

    private static IServiceCollection AddRevertRunner(this IServiceCollection services, int batchId, bool apply)
    {
        services.AddOptions<RevertOptions>()
            .Configure(options =>
            {
                options.BatchId = batchId;
                options.Apply = apply;
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IRevertRunner, RevertRunner>();
        return services;
    }
}
