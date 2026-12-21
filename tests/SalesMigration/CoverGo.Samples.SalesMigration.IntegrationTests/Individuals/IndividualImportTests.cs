using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CoverGo.Samples.SalesMigration.IntegrationTests.Individuals;

// Creates synthetic individuals in a real tenant. CoverGo offers no way to delete them, so each run leaves its
// individuals behind, under legacy ids that start with IT- and emails at example.com.
public sealed class IndividualImportTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Re_running_the_import_never_creates_an_individual_twice()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        Assert.SkipWhen(
            string.IsNullOrEmpty(configuration["CoverGo:ClientSecret"]),
            "Set the CoverGo__* environment variables to run against a tenant.");

        // Fresh legacy ids, so the first run has to create every individual.
        var runId = Guid.NewGuid().ToString("N")[..12];
        var individuals = Enumerable.Range(1, 5).Select(n => new Individual
        {
            Type = "CUSTOMER",
            EnglishFirstName = $"Integration{n}",
            EnglishLastName = "Test",
            Email = $"it-{runId}-{n}@example.com",
            Source = "integration-test",
            Fields = new JsonObject { ["legacyId"] = $"IT-{runId}-{n}" },
        }).ToList();
        var legacyIds = individuals.Select(individual => individual.Fields!["legacyId"]!.ToString()).ToList();

        // Separate hosts, as separate runs of the program would be. The second run finds every row in the ledger;
        // the third runs as if the ledger file were lost, so only the lookup in CoverGo can stop it creating them again.
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 5, Existing: 0, Failed: 0), await RunImportAsync(individuals));
        Assert.Equal(new BatchRunnerResult(Skipped: 5, Created: 0, Existing: 0, Failed: 0), await RunImportAsync(individuals));
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 0, Existing: 5, Failed: 0), await RunImportAsync(individuals, withoutLedger: true));

        using var host = BuildHost(individuals);
        var found = await host.Services.GetRequiredService<IIndividualGateway>().FindIdsByLegacyIdsAsync(legacyIds, CancellationToken);
        Assert.All(legacyIds, legacyId => Assert.Single(found[legacyId]));
    }

    // What IndividualMigrationRunner does, returning the counts it would log.
    private static async Task<BatchRunnerResult> RunImportAsync(IReadOnlyList<Individual> individuals, bool withoutLedger = false)
    {
        using var host = BuildHost(individuals, withoutLedger);
        await host.StartAsync(CancellationToken);
        var result = await host.Services.GetRequiredService<IBatchRunner>().RunAsync(
            host.Services.GetRequiredService<IIndividualSource>().ReadAsync(CancellationToken),
            host.Services.GetRequiredService<IndividualBatchHandler>(),
            CancellationToken);
        await host.StopAsync(CancellationToken);
        return result;
    }

    // The same registration as the runner's Program.cs, with the source swapped for the synthetic individuals.
    private static IHost BuildHost(IReadOnlyList<Individual> individuals, bool withoutLedger = false)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddIndividualImport(builder.Configuration, filePath: null);
        builder.Services.AddSingleton<IIndividualSource>(new ListSource(individuals));
        if (withoutLedger)
        {
            builder.Services.AddSingleton<IMigrationLedger>(new EmptyLedger());
        }

        return builder.Build();
    }

    private sealed class ListSource(IReadOnlyList<Individual> individuals) : IIndividualSource
    {
        public IAsyncEnumerable<Individual> ReadAsync(CancellationToken cancellationToken) => individuals.ToAsyncEnumerable();
    }

    // Stands in for a deleted ledger file without touching the real one.
    private sealed class EmptyLedger : IMigrationLedger
    {
        public Task WriteAsync(string entity, LedgerEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, string>> ReadAsync(string entity, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
    }
}
