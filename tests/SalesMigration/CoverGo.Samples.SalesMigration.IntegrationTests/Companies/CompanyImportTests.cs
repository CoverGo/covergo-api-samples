using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Companies;
using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Domain.Companies;
using CoverGo.Samples.SalesMigration.Gateway.ClientV1;
using CoverGo.Samples.SalesMigration.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CoverGo.Samples.SalesMigration.IntegrationTests.Companies;

// Creates synthetic companies in a real tenant. Each test's records are deleted when it ends.
// The ledger file goes to the working directory, which the whole process shares, so the classes in this collection never
// run at the same time.
[Collection("Working directory")]
public sealed class CompanyImportTests : IAsyncDisposable
{
    private readonly List<string> _ledgers = [];
    private readonly List<string> _legacyIds = [];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Re_running_the_import_never_creates_a_company_twice()
    {
        SkipWithoutTenant();

        // Fresh legacy ids, so the first run has to create every company.
        var runId = Guid.NewGuid().ToString("N")[..12];
        var companies = Enumerable.Range(1, 5).Select(n => Synthetic(runId, n)).ToList();
        var legacyIds = companies.Select(company => company.Fields!["legacyId"]!.ToString()).ToList();

        var ledger = NewLedger();

        // Separate hosts, as separate runs of the program would be. The second run finds every row in the ledger;
        // the third runs as if the ledger were lost, so only the lookup in CoverGo can stop it creating them again.
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 5, Existing: 0, Failed: 0), await RunImportAsync(companies, ledger));
        Assert.Equal(new BatchRunnerResult(Skipped: 5, Created: 0, Existing: 0, Failed: 0), await RunImportAsync(companies, ledger));
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 0, Existing: 5, Failed: 0), await RunImportAsync(companies, NewLedger()));

        var found = await FindAsync(legacyIds, CancellationToken);
        Assert.All(legacyIds, legacyId => Assert.Single(found[legacyId]));
    }

    [Fact]
    public async Task Reverting_an_import_deletes_only_the_companies_it_created()
    {
        SkipWithoutTenant();

        var runId = Guid.NewGuid().ToString("N")[..12];
        var existing = Synthetic(runId, 1);
        var created = Synthetic(runId, 2);
        string[] legacyIds = [$"IT-C-{runId}-1", $"IT-C-{runId}-2"];

        // Its own ledger, so the import being reverted finds this company in CoverGo instead of in the ledger
        var earlierLedger = NewLedger();
        await RunImportAsync([existing], earlierLedger);

        var ledger = NewLedger();
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 1, Existing: 1, Failed: 0), await RunImportAsync([existing, created], ledger));
        var batchId = await LastBatchIdAsync(ledger);

        await RevertAsync(ledger, batchId, apply: false);
        Assert.Equal(legacyIds, (await FindAsync(legacyIds, CancellationToken)).Keys.Order());

        // The second time there is nothing left to revert
        await RevertAsync(ledger, batchId, apply: true);
        await RevertAsync(ledger, batchId, apply: true);
        Assert.Equal([legacyIds[0]], (await FindAsync(legacyIds, CancellationToken)).Keys);

        // The reverted company can be imported again
        Assert.Equal(new BatchRunnerResult(Skipped: 1, Created: 1, Existing: 0, Failed: 0), await RunImportAsync([existing, created], ledger));
    }

    [Fact]
    public async Task Reverting_an_import_keeps_a_company_that_has_a_subsidiary()
    {
        SkipWithoutTenant();

        var runId = Guid.NewGuid().ToString("N")[..12];
        string[] legacyIds = [$"IT-C-{runId}-1", $"IT-C-{runId}-2"];
        var ledger = NewLedger();
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 2, Existing: 0, Failed: 0), await RunImportAsync([Synthetic(runId, 1), Synthetic(runId, 2)], ledger));
        var masterId = Assert.Single((await FindAsync(legacyIds, CancellationToken))[legacyIds[0]]);

        // Created directly, as someone using the imported company would
        using var host = BuildHost([]);
        var client = host.Services.GetRequiredService<IGatewayClientV1>();
        var company = Synthetic(runId, 3);
        var subsidiary = await client.CreateCompany.ExecuteAsync(
            new createCompanyInput { Type = CompanyTypeEnumeration.Customer, RegistrationNumber = company.RegistrationNumber, Source = company.Source, Fields = company.Fields!.ToJsonString(), Master = masterId },
            CancellationToken);
        var subsidiaryId = subsidiary.Data!.CreateCompany!.CreatedStatus!.Id!;

        await RevertAsync(ledger, await LastBatchIdAsync(ledger), apply: true);
        Assert.Equal([legacyIds[0]], (await FindAsync(legacyIds, CancellationToken)).Keys);

        var deleted = await client.DeleteEntity.ExecuteAsync(subsidiaryId, CancellationToken);
        Assert.Equal("success", deleted.Data?.DeleteEntity?.Status);

        // Without the subsidiary, the same revert can delete the company it kept
        await RevertAsync(ledger, await LastBatchIdAsync(ledger), apply: true);
        Assert.Empty(await FindAsync(legacyIds, CancellationToken));
    }

    // Looks the records up instead of reverting the ledgers: a create whose response was lost is in the ledger as existing,
    // and a revert keeps records that are in use
    public async ValueTask DisposeAsync()
    {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        foreach (var ledger in _ledgers)
        {
            Directory.Delete(ledger, recursive: true);
        }

        if (_legacyIds.Count == 0)
        {
            return;
        }

        // Not the test's token, which is already cancelled when the run is being stopped
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var host = BuildHost([]);
        var client = host.Services.GetRequiredService<IGatewayClientV1>();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                foreach (var id in (await FindAsync(_legacyIds, timeout.Token)).Values.SelectMany(ids => ids))
                {
                    await client.DeleteEntity.ExecuteAsync(id, timeout.Token);
                }

                break;
            }
            catch (Exception) when (attempt < 3 && !timeout.IsCancellationRequested)
            {
                // A lost connection; the next attempt looks up what is left
            }
        }

        // Names the records left in the tenant
        Assert.Empty(await FindAsync(_legacyIds, timeout.Token));
    }

    // A folder for the ledger file, deleted when the test ends
    private string NewLedger()
    {
        var ledger = Directory.CreateTempSubdirectory("covergo-ledger-").FullName;
        _ledgers.Add(ledger);
        return ledger;
    }

    private static async Task<int> LastBatchIdAsync(string ledger) => (await CreatedBatchIdsAsync(ledger)).Last();

    private static async Task<IReadOnlyList<int>> CreatedBatchIdsAsync(string ledger)
    {
        Directory.SetCurrentDirectory(ledger);
        using var host = BuildHost([]);
        var entries = await host.Services.GetRequiredService<IMigrationLedger>().ReadEntriesAsync("companies", CancellationToken);
        return [.. entries.Where(entry => entry.Result == LedgerResult.Created).Select(entry => entry.BatchId).Distinct()];
    }

    private static void SkipWithoutTenant()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        Assert.SkipWhen(
            string.IsNullOrEmpty(configuration["CoverGo:ClientSecret"]),
            "Set the CoverGo__* environment variables to run against a tenant.");
    }

    private Company Synthetic(string runId, int n)
    {
        var legacyId = $"IT-C-{runId}-{n}";
        _legacyIds.Add(legacyId);
        return new Company
        {
            Type = "CUSTOMER",
            RegistrationNumber = $"IT-{runId}-{n}",
            Email = $"it-c-{runId}-{n}@example.com",
            Source = "integration-test",
            Fields = new JsonObject { ["legacyId"] = legacyId },
        };
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FindAsync(IReadOnlyCollection<string> legacyIds, CancellationToken cancellationToken)
    {
        using var host = BuildHost([]);
        return await host.Services.GetRequiredService<ICompanyGateway>().FindIdsByLegacyIdsAsync(legacyIds, cancellationToken);
    }

    // The same registration as the runner's Program.cs with --revert
    private static async Task<bool> RevertAsync(string ledger, int batchId, bool apply)
    {
        Directory.SetCurrentDirectory(ledger);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Services
            .AddCoverGoAuthentication(builder.Configuration)
            .AddGatewayV1()
            .AddBatchRunner(builder.Configuration)
            .AddCompaniesRevert(batchId, apply);

        using var host = builder.Build();
        await host.StartAsync(CancellationToken);
        var completed = await host.Services.GetRequiredService<IRevertRunner>().RunAsync(CancellationToken);
        await host.StopAsync(CancellationToken);
        return completed;
    }

    // What CompanyMigrationRunner does, returning the counts it would log.
    private static async Task<BatchRunnerResult> RunImportAsync(IReadOnlyList<Company> companies, string ledger)
    {
        Directory.SetCurrentDirectory(ledger);
        using var host = BuildHost(companies);
        await host.StartAsync(CancellationToken);
        var result = await host.Services.GetRequiredService<IBatchRunner>().RunAsync(
            host.Services.GetRequiredService<ICompanySource>().ReadAsync(CancellationToken),
            host.Services.GetRequiredService<CompanyBatchHandler>(),
            CancellationToken);
        await host.StopAsync(CancellationToken);
        return result;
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
