using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CoverGo.Samples.SalesMigration.IntegrationTests.Individuals;

// Creates synthetic individuals in a real tenant, under legacy ids that start with IT- and emails at example.com. Each test's
// imports are reverted when it ends, whether it passed or failed.
public sealed class IndividualImportTests : IAsyncDisposable
{
    private readonly List<InMemoryLedger> _ledgers = [];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Re_running_the_import_never_creates_an_individual_twice()
    {
        SkipWithoutTenant();

        // Fresh legacy ids, so the first run has to create every individual.
        var runId = Guid.NewGuid().ToString("N")[..12];
        var individuals = Enumerable.Range(1, 5).Select(n => Synthetic(runId, n)).ToList();
        var legacyIds = individuals.Select(individual => individual.Fields!["legacyId"]!.ToString()).ToList();

        var ledger = NewLedger();

        // Separate hosts, as separate runs of the program would be. The second run finds every row in the ledger;
        // the third runs as if the ledger were lost, so only the lookup in CoverGo can stop it creating them again.
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 5, Existing: 0, Failed: 0), await RunImportAsync(individuals, ledger));
        Assert.Equal(new BatchRunnerResult(Skipped: 5, Created: 0, Existing: 0, Failed: 0), await RunImportAsync(individuals, ledger));
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 0, Existing: 5, Failed: 0), await RunImportAsync(individuals, NewLedger()));

        var found = await FindAsync(legacyIds);
        Assert.All(legacyIds, legacyId => Assert.Single(found[legacyId]));
    }

    [Fact]
    public async Task Reverting_an_import_deletes_only_the_individuals_it_created()
    {
        SkipWithoutTenant();

        var runId = Guid.NewGuid().ToString("N")[..12];
        var existing = Synthetic(runId, 1);
        var created = Synthetic(runId, 2);
        string[] legacyIds = [$"IT-{runId}-1", $"IT-{runId}-2"];

        // Its own ledger, so the import being reverted finds this individual in CoverGo instead of in the ledger
        var earlierLedger = NewLedger();
        await RunImportAsync([existing], earlierLedger);

        var ledger = NewLedger();
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 1, Existing: 1, Failed: 0), await RunImportAsync([existing, created], ledger));
        var batchId = ledger.LastBatchId;

        await RevertAsync(ledger, batchId, apply: false);
        Assert.Equal(legacyIds, (await FindAsync(legacyIds)).Keys.Order());

        // The second time there is nothing left to revert
        await RevertAsync(ledger, batchId, apply: true);
        await RevertAsync(ledger, batchId, apply: true);
        Assert.Equal([legacyIds[0]], (await FindAsync(legacyIds)).Keys);

        // The reverted individual can be imported again
        Assert.Equal(new BatchRunnerResult(Skipped: 1, Created: 1, Existing: 0, Failed: 0), await RunImportAsync([existing, created], ledger));
    }

    public async ValueTask DisposeAsync()
    {
        var completed = true;
        foreach (var ledger in _ledgers)
        {
            foreach (var batchId in ledger.CreatedBatchIds)
            {
                completed &= await RevertAsync(ledger, batchId, apply: true);
            }
        }

        Assert.True(completed);
    }

    // Every import uses one of these, so that whatever it created is reverted when the test ends
    private InMemoryLedger NewLedger()
    {
        var ledger = new InMemoryLedger();
        _ledgers.Add(ledger);
        return ledger;
    }

    private static void SkipWithoutTenant()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        Assert.SkipWhen(
            string.IsNullOrEmpty(configuration["CoverGo:ClientSecret"]),
            "Set the CoverGo__* environment variables to run against a tenant.");
    }

    private static Individual Synthetic(string runId, int n) => new Individual
    {
        Type = "CUSTOMER",
        EnglishFirstName = $"Integration{n}",
        EnglishLastName = "Test",
        Email = $"it-{runId}-{n}@example.com",
        Source = "integration-test",
        Fields = new JsonObject { ["legacyId"] = $"IT-{runId}-{n}" },
    };

    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindAsync(IReadOnlyCollection<string> legacyIds)
    {
        using var host = BuildHost([], new InMemoryLedger());
        return await host.Services.GetRequiredService<IIndividualGateway>().FindIdsByLegacyIdsAsync(legacyIds, CancellationToken);
    }

    // The same registration as the runner's Program.cs with --revert
    private static async Task<bool> RevertAsync(InMemoryLedger ledger, int batchId, bool apply)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddIndividualsRevert(batchId, apply);
        builder.Services.AddSingleton<IMigrationLedger>(ledger);

        using var host = builder.Build();
        await host.StartAsync(CancellationToken);
        var completed = await host.Services.GetRequiredService<IRevertRunner>().RunAsync(CancellationToken);
        await host.StopAsync(CancellationToken);
        return completed;
    }

    // What IndividualMigrationRunner does, returning the counts it would log.
    private static async Task<BatchRunnerResult> RunImportAsync(IReadOnlyList<Individual> individuals, InMemoryLedger ledger)
    {
        using var host = BuildHost(individuals, ledger);
        await host.StartAsync(CancellationToken);
        var result = await host.Services.GetRequiredService<IBatchRunner>().RunAsync(
            host.Services.GetRequiredService<IIndividualSource>().ReadAsync(CancellationToken),
            host.Services.GetRequiredService<IndividualBatchHandler>(),
            CancellationToken);
        await host.StopAsync(CancellationToken);
        return result;
    }

    // The same registration as the runner's Program.cs, with the source swapped for the synthetic individuals.
    private static IHost BuildHost(IReadOnlyList<Individual> individuals, InMemoryLedger ledger)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddIndividualImport(builder.Configuration, filePath: null);
        builder.Services.AddSingleton<IIndividualSource>(new ListSource(individuals));
        builder.Services.AddSingleton<IMigrationLedger>(ledger);
        return builder.Build();
    }

    private sealed class ListSource(IReadOnlyList<Individual> individuals) : IIndividualSource
    {
        public IAsyncEnumerable<Individual> ReadAsync(CancellationToken cancellationToken) => individuals.ToAsyncEnumerable();
    }
}
