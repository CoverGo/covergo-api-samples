using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using CoverGo.Samples.SalesMigration.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CoverGo.Samples.SalesMigration.IntegrationTests.Companies;

// Creates synthetic companies in a real tenant. CoverGo offers no way to delete them, so each run leaves its
// companies behind, under legacy ids that start with IT-C- and emails at example.com.
public sealed class CompanyImportTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Running_the_import_twice_creates_each_company_exactly_once()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        Assert.SkipWhen(
            string.IsNullOrEmpty(configuration["CoverGo:ClientSecret"]),
            "Set the CoverGo__* environment variables to run against a tenant.");

        // Fresh legacy ids, so the first run has to create every company.
        var runId = Guid.NewGuid().ToString("N")[..12];
        var companies = Enumerable.Range(1, 5).Select(n => new Company
        {
            Type = "CUSTOMER",
            RegistrationNumber = $"IT-{runId}-{n}",
            Email = $"it-c-{runId}-{n}@example.com",
            Source = "integration-test",
            Fields = new JsonObject { ["legacyId"] = $"IT-C-{runId}-{n}" },
        }).ToList();
        var legacyIds = companies.Select(company => company.Fields!["legacyId"]!.ToString()).ToList();

        // Two hosts, as two separate runs of the program would be.
        await RunImportAsync(companies);
        await RunImportAsync(companies);

        using var host = BuildHost(companies);
        var found = await host.Services.GetRequiredService<ICompanyGateway>().FindIdsByLegacyIdsAsync(legacyIds, CancellationToken);
        Assert.All(legacyIds, legacyId => Assert.Single(found[legacyId]));
    }

    private static async Task RunImportAsync(IReadOnlyList<Company> companies)
    {
        using var host = BuildHost(companies);
        await host.StartAsync(CancellationToken);
        await host.Services.GetRequiredService<IMigrationRunner>().RunAsync(CancellationToken);
        await host.StopAsync(CancellationToken);
    }

    // The same registration as the runner's Program.cs, with the source swapped for the synthetic companies.
    private static IHost BuildHost(IReadOnlyList<Company> companies)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddCompaniesImport(builder.Configuration, filePath: null);
        builder.Services.AddSingleton<ICompanySource>(new ListSource(companies));
        return builder.Build();
    }

    private sealed class ListSource(IReadOnlyList<Company> companies) : ICompanySource
    {
        public IAsyncEnumerable<Company> ReadAsync(CancellationToken cancellationToken) => companies.ToAsyncEnumerable();
    }
}
