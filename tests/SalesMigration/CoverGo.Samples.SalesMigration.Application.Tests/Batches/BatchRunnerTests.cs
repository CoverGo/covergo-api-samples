using System.Collections.Concurrent;
using CoverGo.Samples.SalesMigration.Application.Batching;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Batches;

public sealed class BatchRunnerTests
{
    private readonly FakeTarget _coverGo = new();
    private readonly InMemoryLedger _ledger = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_row_is_created_and_mapped_to_its_CoverGo_id()
    {
        await RunAsync("L1");

        Assert.Equal(1, _coverGo.CountOf("L1"));
        Assert.StartsWith("thing-", Mapped["L1"]);
    }

    [Fact]
    public async Task A_second_run_creates_nothing()
    {
        string?[] rows = ["L1", "L2", "L3"];

        await RunAsync(rows);
        await RunAsync(rows);

        Assert.Equal(3, _coverGo.Creates.Count);
        Assert.All(rows, row => Assert.Equal(1, _coverGo.CountOf(row!)));
    }

    [Fact]
    public async Task A_mapped_row_is_skipped_without_calling_CoverGo()
    {
        Mapped["L1"] = "thing-0";

        await RunAsync("L1");

        Assert.Empty(_coverGo.Creates);
        Assert.Equal(0, _coverGo.Lookups);
    }

    [Fact]
    public async Task A_row_CoverGo_already_has_is_mapped_instead_of_created()
    {
        // As after a run that stopped between a create and its ledger write.
        var existingId = _coverGo.Seed("L1");

        await RunAsync("L1");

        Assert.Empty(_coverGo.Creates);
        Assert.Equal(existingId, Mapped["L1"]);
    }

    [Fact]
    public async Task A_legacy_id_matching_several_individuals_is_neither_created_nor_mapped()
    {
        _coverGo.Seed("L1");
        _coverGo.Seed("L1");

        await RunAsync("L1");

        Assert.Empty(_coverGo.Creates);
        Assert.False(Mapped.ContainsKey("L1"));
    }

    [Fact]
    public async Task A_legacy_id_repeated_in_the_source_is_created_once()
    {
        await RunAsync("L1", "L1");

        Assert.Equal(1, _coverGo.CountOf("L1"));
    }

    [Fact]
    public async Task A_row_without_a_legacy_id_is_never_sent()
    {
        await RunAsync(null, "L1");

        Assert.Equal(["L1"], _coverGo.Creates);
    }

    [Fact]
    public async Task A_create_lost_in_transit_is_found_on_retry_instead_of_created_again()
    {
        _coverGo.LoseResponseTo("L1");

        await RunAsync("L1");

        Assert.Equal(1, _coverGo.CountOf("L1"));
        Assert.True(Mapped.ContainsKey("L1"));
    }

    [Fact]
    public async Task A_rejected_row_is_tried_once_per_attempt_and_never_mapped()
    {
        var coverGo = new FakeTarget { Rejected = ["L1"] };

        await RunAsync(coverGo, new BatchOptions { RetryAttempts = 2, DelayPeriod = 0 }, "L1");

        Assert.Equal(3, coverGo.Creates.Count);
        Assert.False(Mapped.ContainsKey("L1"));
    }

    [Fact]
    public async Task Parallel_batches_create_every_legacy_id_exactly_once()
    {
        var rows = Enumerable.Range(1, 500).Select(n => $"L{n}").ToArray();

        await RunAsync(_coverGo, new BatchOptions { BatchSize = 7, MaxDegreeOfParallelism = 8, DelayPeriod = 0 }, rows);

        Assert.Equal(500, _coverGo.Creates.Count);
        Assert.All(rows, row => Assert.Equal(1, _coverGo.CountOf(row!)));
        Assert.Equal(500, Mapped.Count);
    }

    [Fact]
    public async Task A_lookup_that_keeps_failing_fails_its_batch_after_its_retries()
    {
        var coverGo = new FakeTarget { BrokenLookups = ["L1"] };

        var result = await RunAsync(coverGo, new BatchOptions { RetryAttempts = 2, DelayPeriod = 0 }, "L1");

        Assert.Equal(3, coverGo.Lookups);
        Assert.Empty(coverGo.Creates);
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 0, Existing: 0, Failed: 1), result);
    }

    [Fact]
    public async Task Failed_batches_dont_stop_the_others()
    {
        var coverGo = new FakeTarget { BrokenLookups = ["L1", "L3"] };

        var result = await RunAsync(coverGo, new BatchOptions { BatchSize = 1, DelayPeriod = 0 }, "L1", "L2", "L3", "L4");

        Assert.Equal(["L2", "L4"], coverGo.Creates.Order());
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 2, Existing: 0, Failed: 2), result);
    }

    [Fact]
    public async Task A_row_that_keeps_throwing_fails_alone_after_its_retries()
    {
        var coverGo = new FakeTarget { Throwing = ["L1"] };

        var result = await RunAsync(coverGo, new BatchOptions { RetryAttempts = 2, DelayPeriod = 0 }, "L1", "L2");

        Assert.Equal(3, coverGo.Creates.Count(legacyId => legacyId == "L1"));
        Assert.False(Mapped.ContainsKey("L1"));
        Assert.Equal(1, coverGo.CountOf("L2"));
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 1, Existing: 0, Failed: 1), result);
    }

    [Fact]
    public async Task Each_lookup_has_its_own_retries()
    {
        // One retry is enough for each batch, as the count isn't shared between them
        _coverGo.FailNextLookupOf("L1");
        _coverGo.FailNextLookupOf("L2");

        var result = await RunAsync(_coverGo, new BatchOptions { BatchSize = 1, RetryAttempts = 1, DelayPeriod = 0 }, "L1", "L2");

        Assert.Equal(4, _coverGo.Lookups);
        Assert.Equal(new BatchRunnerResult(Skipped: 0, Created: 2, Existing: 0, Failed: 0), result);
    }

    [Fact]
    public async Task The_result_counts_every_outcome()
    {
        Mapped["L1"] = "thing-0";
        _coverGo.Seed("L2");
        var coverGo = new FakeTarget { Rejected = ["L4"] };
        coverGo.Seed("L2");

        var result = await RunAsync(coverGo, new BatchOptions { RetryAttempts = 0 }, "L1", "L2", "L3", "L4", null, "L3");

        Assert.Equal(new BatchRunnerResult(Skipped: 1, Created: 1, Existing: 1, Failed: 3), result);
    }

    [Fact]
    public async Task Every_entry_of_a_run_says_whether_the_run_created_the_record_and_shares_its_batch_id()
    {
        _coverGo.Seed("L1");

        await RunAsync("L1", "L2");

        var entries = await _ledger.ReadEntriesAsync(_coverGo.Entity, CancellationToken);
        Assert.Equal(LedgerResult.Existing, entries.Single(entry => entry.LegacyId == "L1").Result);
        Assert.Equal(LedgerResult.Created, entries.Single(entry => entry.LegacyId == "L2").Result);
        Assert.Equal(1, Assert.Single(entries.Select(entry => entry.BatchId).Distinct()));
    }

    [Fact]
    public async Task Each_run_takes_the_next_batch_id()
    {
        await RunAsync("L1");
        await RunAsync("L1", "L2");

        var entries = await _ledger.ReadEntriesAsync(_coverGo.Entity, CancellationToken);
        Assert.Equal(["L1", "L2"], entries.Select(entry => entry.LegacyId));
        Assert.Equal([1, 2], entries.Select(entry => entry.BatchId));
    }

    [Fact]
    public async Task Each_entity_has_its_own_mappings()
    {
        _ledger.EntriesOf("other things")["L1"] = "other-1";

        await RunAsync("L1");

        Assert.Equal(1, _coverGo.CountOf("L1"));
        Assert.Equal("other-1", _ledger.EntriesOf("other things")["L1"]);
    }

    private ConcurrentDictionary<string, string> Mapped => _ledger.EntriesOf(_coverGo.Entity);

    private Task<BatchRunnerResult> RunAsync(params string?[] rows) => RunAsync(_coverGo, new BatchOptions { DelayPeriod = 0 }, rows);

    private Task<BatchRunnerResult> RunAsync(FakeTarget coverGo, BatchOptions options, params string?[] rows)
    {
        var runner = new BatchRunner(_ledger, Options.Create(options), NullLogger<BatchRunner>.Instance);
        return runner.RunAsync(rows.ToAsyncEnumerable(), coverGo, CancellationToken);
    }
}
