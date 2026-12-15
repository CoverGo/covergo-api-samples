using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Infrastructure.Batches;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Tests.Batches;

public sealed class JsonMigrationLedgerTests : IDisposable
{
    // A host of its own, so these tests never read or delete a ledger from a real run.
    private readonly string _host = $"ledger-test-{Guid.NewGuid():N}.example.invalid";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_ledger_maps_nothing()
    {
        await using var ledger = CreateLedger("tenant");

        Assert.Empty(await ledger.ReadAsync("individuals", CancellationToken));
    }

    [Fact]
    public async Task Mappings_written_in_one_run_are_read_by_the_next()
    {
        await using (var firstRun = CreateLedger("tenant"))
        {
            await firstRun.WriteAsync("individuals", new LedgerEntry("L1", "individual-1"), CancellationToken);
            await firstRun.WriteAsync("individuals", new LedgerEntry("L2", "individual-2"), CancellationToken);
        }

        await using var secondRun = CreateLedger("tenant");
        var mapped = await secondRun.ReadAsync("individuals", CancellationToken);

        Assert.Equal(new Dictionary<string, string> { ["L1"] = "individual-1", ["L2"] = "individual-2" }, mapped);
    }

    [Fact]
    public async Task Each_tenant_has_its_own_ledger_named_after_the_entity_and_its_token_endpoint()
    {
        await using (var ledger = CreateLedger("tenant-a"))
        {
            await ledger.WriteAsync("individuals", new LedgerEntry("L1", "individual-1"), CancellationToken);
        }

        await using var otherTenant = CreateLedger("tenant-b");

        Assert.True(File.Exists($"ledger.individuals.{_host}_tenant-a.json"));
        Assert.Empty(await otherTenant.ReadAsync("individuals", CancellationToken));
    }

    [Fact]
    public async Task Each_entity_has_its_own_ledger()
    {
        await using (var ledger = CreateLedger("tenant"))
        {
            await ledger.WriteAsync("individuals", new LedgerEntry("L1", "individual-1"), CancellationToken);
            await ledger.WriteAsync("companies", new LedgerEntry("L1", "company-1"), CancellationToken);
        }

        await using var nextRun = CreateLedger("tenant");

        Assert.Equal("individual-1", (await nextRun.ReadAsync("individuals", CancellationToken))["L1"]);
        Assert.Equal("company-1", (await nextRun.ReadAsync("companies", CancellationToken))["L1"]);
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(".", $"ledger.*.{_host}_*.json"))
        {
            File.Delete(file);
        }
    }

    private JsonMigrationLedger CreateLedger(string tenant) => new(Options.Create(new CoverGoOptions
    {
        TokenEndpoint = new Uri($"https://{_host}/{tenant}/connect/token"),
    }));
}
