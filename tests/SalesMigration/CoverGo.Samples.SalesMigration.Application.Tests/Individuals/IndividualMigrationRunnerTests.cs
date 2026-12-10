using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Individuals;

public sealed class IndividualMigrationRunnerTests
{
    private readonly FakeCoverGo _coverGo = new();
    private readonly InMemoryLedger _ledger = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_row_is_created_and_mapped_to_its_CoverGo_id()
    {
        await RunAsync(Person("L1"));

        Assert.Equal(1, _coverGo.CountOf("L1"));
        Assert.StartsWith("individual-", _ledger.Entries["L1"]);
    }

    [Fact]
    public async Task A_second_run_creates_nothing()
    {
        Individual[] rows = [Person("L1"), Person("L2"), Person("L3")];

        await RunAsync(rows);
        await RunAsync(rows);

        Assert.Equal(3, _coverGo.Creates.Count);
        Assert.All(rows, row => Assert.Equal(1, _coverGo.CountOf(LegacyIdOf(row))));
    }

    [Fact]
    public async Task A_mapped_row_is_skipped_without_calling_CoverGo()
    {
        _ledger.Entries["L1"] = "individual-0";

        await RunAsync(Person("L1"));

        Assert.Empty(_coverGo.Creates);
        Assert.Equal(0, _coverGo.Lookups);
    }

    [Fact]
    public async Task A_row_CoverGo_already_has_is_mapped_instead_of_created()
    {
        // As after a run that stopped between a create and its ledger write.
        var existingId = _coverGo.Seed("L1");

        await RunAsync(Person("L1"));

        Assert.Empty(_coverGo.Creates);
        Assert.Equal(existingId, _ledger.Entries["L1"]);
    }

    [Fact]
    public async Task A_legacy_id_matching_several_individuals_is_neither_created_nor_mapped()
    {
        _coverGo.Seed("L1");
        _coverGo.Seed("L1");

        await RunAsync(Person("L1"));

        Assert.Empty(_coverGo.Creates);
        Assert.False(_ledger.Entries.ContainsKey("L1"));
    }

    [Fact]
    public async Task A_legacy_id_repeated_in_the_source_is_created_once()
    {
        await RunAsync(Person("L1"), Person("L1"));

        Assert.Equal(1, _coverGo.CountOf("L1"));
    }

    [Fact]
    public async Task A_row_without_a_legacy_id_is_never_sent()
    {
        await RunAsync(Person(null), Person("L1"));

        Assert.Equal(["L1"], _coverGo.Creates);
    }

    [Fact]
    public async Task A_create_lost_in_transit_is_found_on_retry_instead_of_created_again()
    {
        _coverGo.LoseResponseTo("L1");

        await RunAsync(Person("L1"));

        Assert.Equal(1, _coverGo.CountOf("L1"));
        Assert.True(_ledger.Entries.ContainsKey("L1"));
    }

    [Fact]
    public async Task A_rejected_row_is_tried_once_per_pass_and_never_mapped()
    {
        var coverGo = new FakeCoverGo { Rejected = ["L1"] };

        await RunAsync(coverGo, new IndividualImportOptions { RetryPasses = 2, DelayPeriod = 0 }, Person("L1"));

        Assert.Equal(3, coverGo.Creates.Count);
        Assert.False(_ledger.Entries.ContainsKey("L1"));
    }

    [Fact]
    public async Task Parallel_chunks_create_every_legacy_id_exactly_once()
    {
        var rows = Enumerable.Range(1, 500).Select(n => Person($"L{n}")).ToArray();

        await RunAsync(_coverGo, new IndividualImportOptions { ChunkSize = 7, MaxDegreeOfParallelism = 8, DelayPeriod = 0 }, rows);

        Assert.Equal(500, _coverGo.Creates.Count);
        Assert.All(rows, row => Assert.Equal(1, _coverGo.CountOf(LegacyIdOf(row))));
        Assert.Equal(500, _ledger.Entries.Count);
    }

    [Fact]
    public async Task A_failed_lookup_stops_the_run()
    {
        var coverGo = new FakeCoverGo { FailLookups = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(coverGo, new IndividualImportOptions(), Person("L1")));

        Assert.Empty(coverGo.Creates);
    }

    private Task RunAsync(params Individual[] rows) => RunAsync(_coverGo, new IndividualImportOptions { DelayPeriod = 0 }, rows);

    private Task RunAsync(FakeCoverGo coverGo, IndividualImportOptions options, params Individual[] rows)
    {
        var runner = new IndividualMigrationRunner(
            new ListSource(rows),
            coverGo,
            _ledger,
            Options.Create(options),
            NullLogger<IndividualMigrationRunner>.Instance);
        return runner.RunAsync(CancellationToken);
    }

    private static Individual Person(string? legacyId) => new()
    {
        Type = "CUSTOMER",
        EnglishFirstName = "Test",
        Fields = legacyId is null ? [] : new JsonObject { ["legacyId"] = legacyId },
    };

    private static string LegacyIdOf(Individual individual) => individual.Fields!["legacyId"]!.ToString();
}
