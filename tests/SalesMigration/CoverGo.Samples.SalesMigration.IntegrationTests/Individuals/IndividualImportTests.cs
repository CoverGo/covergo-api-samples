using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application;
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
    public async Task Running_the_import_twice_creates_each_individual_exactly_once()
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

        // Two hosts, as two separate runs of the program would be.
        await RunImportAsync(individuals);
        await RunImportAsync(individuals);

        using var host = BuildHost(individuals);
        var found = await host.Services.GetRequiredService<IIndividualGateway>().FindIdsByLegacyIdsAsync(legacyIds, CancellationToken);
        Assert.All(legacyIds, legacyId => Assert.Single(found[legacyId]));
    }

    private static async Task RunImportAsync(IReadOnlyList<Individual> individuals)
    {
        using var host = BuildHost(individuals);
        await host.StartAsync(CancellationToken);
        await host.Services.GetRequiredService<IMigrationRunner>().RunAsync(CancellationToken);
        await host.StopAsync(CancellationToken);
    }

    // The same registration as the runner's Program.cs, with the source swapped for the synthetic individuals.
    private static IHost BuildHost(IReadOnlyList<Individual> individuals)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddIndividualImport(builder.Configuration, filePath: null);
        builder.Services.AddSingleton<IIndividualSource>(new ListSource(individuals));
        return builder.Build();
    }

    private sealed class ListSource(IReadOnlyList<Individual> individuals) : IIndividualSource
    {
        public IAsyncEnumerable<Individual> ReadAsync(CancellationToken cancellationToken) => individuals.ToAsyncEnumerable();
    }
}
