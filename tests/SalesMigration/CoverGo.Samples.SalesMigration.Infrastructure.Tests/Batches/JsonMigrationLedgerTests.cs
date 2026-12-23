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
            await firstRun.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Created), CancellationToken);
            await firstRun.WriteAsync("individuals", new LedgerEntry("L2", "individual-2", 1, LedgerResult.Created), CancellationToken);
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
            await ledger.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Created), CancellationToken);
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
            await ledger.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Created), CancellationToken);
            await ledger.WriteAsync("companies", new LedgerEntry("L1", "company-1", 1, LedgerResult.Created), CancellationToken);
        }

        await using var nextRun = CreateLedger("tenant");

        Assert.Equal("individual-1", (await nextRun.ReadAsync("individuals", CancellationToken))["L1"]);
        Assert.Equal("company-1", (await nextRun.ReadAsync("companies", CancellationToken))["L1"]);
    }

    [Fact]
    public async Task Entries_are_read_back_as_they_were_written_and_in_order()
    {
        LedgerEntry[] written =
        [
            new("L1", "individual-1", 1, LedgerResult.Created),
            new("L2", "individual-2", 1, LedgerResult.Existing),
            new("L1", "individual-1", 1, LedgerResult.Reverted),
        ];
        await using (var firstRun = CreateLedger("tenant"))
        {
            foreach (var entry in written)
            {
                await firstRun.WriteAsync("individuals", entry, CancellationToken);
            }
        }

        await using var secondRun = CreateLedger("tenant");

        Assert.Equal(written, await secondRun.ReadEntriesAsync("individuals", CancellationToken));
    }

    [Fact]
    public async Task A_reverted_record_is_not_mapped_until_it_is_imported_again()
    {
        // A ledger per run, as in the program: each run reads before it writes
        await using (var import = CreateLedger("tenant"))
        {
            await import.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Created), CancellationToken);
        }

        await using (var revert = CreateLedger("tenant"))
        {
            await revert.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Reverted), CancellationToken);
        }

        await using (var secondImport = CreateLedger("tenant"))
        {
            Assert.Empty(await secondImport.ReadAsync("individuals", CancellationToken));
            await secondImport.WriteAsync("individuals", new LedgerEntry("L1", "individual-2", 2, LedgerResult.Created), CancellationToken);
        }

        await using var nextRun = CreateLedger("tenant");
        Assert.Equal("individual-2", (await nextRun.ReadAsync("individuals", CancellationToken))["L1"]);
    }

    [Theory]
    [InlineData(LedgerResult.Reverting, false)]
    [InlineData(LedgerResult.Kept, true)]
    public async Task A_record_whose_delete_was_started_is_mapped_only_once_known_to_be_kept(LedgerResult latest, bool isMapped)
    {
        await using (var revert = CreateLedger("tenant"))
        {
            await revert.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Created), CancellationToken);
            await revert.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, LedgerResult.Reverting), CancellationToken);
            await revert.WriteAsync("individuals", new LedgerEntry("L1", "individual-1", 1, latest), CancellationToken);
        }

        await using var nextRun = CreateLedger("tenant");

        Assert.Equal(isMapped, (await nextRun.ReadAsync("individuals", CancellationToken)).ContainsKey("L1"));
    }

    [Fact]
    public async Task An_entry_from_before_batch_ids_is_still_mapped_but_never_counts_as_created()
    {
        await File.WriteAllTextAsync($"ledger.individuals.{_host}_tenant.json", """{"LegacyId":"L1","CoverGoId":"individual-1"}""" + "\n", CancellationToken);
        await using var ledger = CreateLedger("tenant");

        Assert.Equal("individual-1", (await ledger.ReadAsync("individuals", CancellationToken))["L1"]);
        var entry = Assert.Single(await ledger.ReadEntriesAsync("individuals", CancellationToken));
        Assert.Equal(0, entry.BatchId);
        Assert.Equal(LedgerResult.Existing, entry.Result);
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
