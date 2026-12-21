using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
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
    public async Task Re_running_the_import_never_creates_a_company_twice()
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

        // Separate hosts, as separate runs of the program would be. The second run finds every row in the ledger;
        // the third runs as if the ledger file were lost, so only the lookup in CoverGo can stop it creating them again.
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 5, Existing: 0, Failed: 0), await RunImportAsync(companies));
        Assert.Equal(new BatchRunnerResult(Skipped: 5, Created: 0, Existing: 0, Failed: 0), await RunImportAsync(companies));
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 0, Existing: 5, Failed: 0), await RunImportAsync(companies, withoutLedger: true));

        using var host = BuildHost(companies);
        var found = await host.Services.GetRequiredService<ICompanyGateway>().FindIdsByLegacyIdsAsync(legacyIds, CancellationToken);
        Assert.All(legacyIds, legacyId => Assert.Single(found[legacyId]));
    }

    // What CompanyMigrationRunner does, returning the counts it would log.
    private static async Task<BatchRunnerResult> RunImportAsync(IReadOnlyList<Company> companies, bool withoutLedger = false)
    {
        using var host = BuildHost(companies, withoutLedger);
        await host.StartAsync(CancellationToken);
        var result = await host.Services.GetRequiredService<IBatchRunner>().RunAsync(
            host.Services.GetRequiredService<ICompanySource>().ReadAsync(CancellationToken),
            host.Services.GetRequiredService<CompanyBatchHandler>(),
            CancellationToken);
        await host.StopAsync(CancellationToken);
        return result;
    }

    // The same registration as the runner's Program.cs, with the source swapped for the synthetic companies.
    private static IHost BuildHost(IReadOnlyList<Company> companies, bool withoutLedger = false)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddCompaniesImport(builder.Configuration, filePath: null);
        builder.Services.AddSingleton<ICompanySource>(new ListSource(companies));
        if (withoutLedger)
        {
            builder.Services.AddSingleton<IMigrationLedger>(new EmptyLedger());
        }

        return builder.Build();
    }

    private sealed class ListSource(IReadOnlyList<Company> companies) : ICompanySource
    {
        public IAsyncEnumerable<Company> ReadAsync(CancellationToken cancellationToken) => companies.ToAsyncEnumerable();
    }

    // Stands in for a deleted ledger file without touching the real one.
    private sealed class EmptyLedger : IMigrationLedger
    {
        public Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
    }
}
