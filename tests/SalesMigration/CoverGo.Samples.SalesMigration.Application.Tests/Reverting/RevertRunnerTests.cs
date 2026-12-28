using CoverGo.Samples.SalesMigration.Application.Batching;
using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Application.Tests.Batches;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Application.Tests.Reverting;

public sealed class RevertRunnerTests
{
    private readonly InMemoryLedger _ledger = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_record_the_batch_created_is_deleted_and_marked_reverted()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");

        await RevertAsync(coverGo);

        Assert.False(coverGo.Has("1"));
        Assert.Equal(["1"], await RevertedAsync());
    }

    [Fact]
    public async Task A_preview_changes_nothing()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        await ImportedAsync(coverGo, "2");
        await coverGo.DeleteAsync("2", CancellationToken);
        coverGo.Deletes.Clear();

        await RevertAsync(coverGo, apply: false);

        Assert.Empty(coverGo.Deletes);
        Assert.Empty(await RevertedAsync());
    }

    [Fact]
    public async Task Records_of_other_batches_and_records_that_already_existed_are_left_alone()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        await ImportedAsync(coverGo, "2", batchId: 2);
        await ImportedAsync(coverGo, "3", result: LedgerResult.Existing);

        await RevertAsync(coverGo);

        Assert.Equal(["1"], coverGo.Deletes);
    }

    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    public async Task A_record_something_depends_on_is_kept(bool hasPolicies, bool hasCases, bool hasClaims, bool hasRelationships, bool hasLogin)
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        coverGo.Seed(new RevertCandidate("1", hasPolicies, hasCases, hasClaims, hasRelationships, hasLogin));
        await ImportedAsync(coverGo, "2");

        Assert.True(await RevertAsync(coverGo));

        Assert.Equal(["2"], coverGo.Deletes);
        Assert.Equal(["2"], await RevertedAsync());
    }

    [Fact]
    public async Task A_record_the_lookup_does_not_return_is_neither_deleted_nor_marked_reverted()
    {
        // Either already deleted, or hidden because the client may not read it.
        await _ledger.WriteAsync("things", new LedgerEntry("L1", "1", 1, LedgerResult.Created), CancellationToken);
        var coverGo = new FakeRevertGateway();

        Assert.False(await RevertAsync(coverGo));

        Assert.Empty(coverGo.Deletes);
        Assert.Empty(await RevertedAsync());
    }

    [Fact]
    public async Task A_record_gone_after_an_interrupted_delete_is_marked_reverted()
    {
        await _ledger.WriteAsync("things", new LedgerEntry("L1", "1", 1, LedgerResult.Created), CancellationToken);
        await _ledger.WriteAsync("things", new LedgerEntry("L1", "1", 1, LedgerResult.Reverting), CancellationToken);
        var coverGo = new FakeRevertGateway();

        await RevertAsync(coverGo);

        Assert.Empty(coverGo.Deletes);
        Assert.Equal(["1"], await RevertedAsync());
    }

    [Fact]
    public async Task A_second_revert_does_nothing()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");

        await RevertAsync(coverGo);
        await RevertAsync(coverGo);

        Assert.Equal(["1"], coverGo.Deletes);
        Assert.Equal(["1"], await RevertedAsync());
    }

    [Fact]
    public async Task A_delete_lost_in_transit_is_found_done_on_retry_instead_of_sent_again()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        coverGo.LoseResponseTo("1");

        await RevertAsync(coverGo);

        Assert.Equal(["1"], coverGo.Deletes);
        Assert.Equal(["1"], await RevertedAsync());
    }

    [Fact]
    public async Task A_record_something_came_to_depend_on_before_the_retry_is_kept()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        coverGo.ChangeDuringFailedDelete(new RevertCandidate("1", HasPolicies: true, HasCases: false, HasClaims: false, HasRelationships: false, HasLogin: false));

        await RevertAsync(coverGo);

        Assert.True(coverGo.Has("1"));
        Assert.Equal(["1"], coverGo.Deletes);
        Assert.Empty(await RevertedAsync());
    }

    [Fact]
    public async Task A_rejected_delete_fails_alone_without_a_retry_and_is_not_marked_reverted()
    {
        var coverGo = new FakeRevertGateway { Rejected = ["1"] };
        await ImportedAsync(coverGo, "1");
        await ImportedAsync(coverGo, "2");

        Assert.False(await RevertAsync(coverGo));

        Assert.Equal(1, coverGo.Deletes.Count(id => id == "1"));
        Assert.Equal(["2"], await RevertedAsync());
    }

    [Fact]
    public async Task A_delete_that_went_through_but_read_as_rejected_is_settled_by_the_next_revert()
    {
        var coverGo = new FakeRevertGateway { DeletedButRejected = ["1"] };
        await ImportedAsync(coverGo, "1");

        Assert.False(await RevertAsync(coverGo));
        Assert.Empty(await RevertedAsync());

        Assert.True(await RevertAsync(coverGo));
        Assert.Equal(["1"], await RevertedAsync());
        Assert.Single(coverGo.Deletes);
    }

    // An empty CoverGo in the second revert stands for a client that may no longer read the record
    [Fact]
    public async Task A_record_whose_delete_was_rejected_is_not_marked_reverted_once_it_can_not_be_read()
    {
        var coverGo = new FakeRevertGateway { Rejected = ["1"] };
        await ImportedAsync(coverGo, "1");

        await RevertAsync(coverGo);
        await RevertAsync(new FakeRevertGateway());

        Assert.Empty(await RevertedAsync());
    }

    [Fact]
    public async Task A_record_kept_on_retry_is_not_marked_reverted_once_it_can_not_be_read()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        coverGo.ChangeDuringFailedDelete(new RevertCandidate("1", HasPolicies: true, HasCases: false, HasClaims: false, HasRelationships: false, HasLogin: false));

        await RevertAsync(coverGo);
        await RevertAsync(new FakeRevertGateway());

        Assert.Empty(await RevertedAsync());
    }

    [Fact]
    public async Task A_record_found_in_use_after_an_interrupted_delete_is_not_marked_reverted_once_it_can_not_be_read()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        await _ledger.WriteAsync("things", new LedgerEntry("L1", "1", 1, LedgerResult.Reverting), CancellationToken);
        coverGo.Seed(new RevertCandidate("1", HasPolicies: true, HasCases: false, HasClaims: false, HasRelationships: false, HasLogin: false));

        await RevertAsync(coverGo);
        await RevertAsync(new FakeRevertGateway());

        Assert.Empty(await RevertedAsync());
    }

    [Fact]
    public async Task A_delete_whose_outcome_stayed_unknown_is_settled_by_the_next_revert()
    {
        var coverGo = new FakeRevertGateway { LookupsFailAfterDelete = true };
        await ImportedAsync(coverGo, "1");
        coverGo.LoseResponseTo("1");

        await RevertAsync(coverGo);
        Assert.Empty(await RevertedAsync());

        await RevertAsync(new FakeRevertGateway());
        Assert.Equal(["1"], await RevertedAsync());
    }

    [Fact]
    public async Task Nothing_is_deleted_from_a_batch_that_could_not_be_looked_up()
    {
        // Batches of two: the lookup fails for the first, not for the second.
        var coverGo = new FakeRevertGateway { BrokenLookups = ["1"] };
        foreach (var id in new[] { "1", "2", "3" })
        {
            await ImportedAsync(coverGo, id);
        }

        await RevertAsync(coverGo);

        Assert.Equal(["3"], coverGo.Deletes);
        Assert.Equal(["3"], await RevertedAsync());
    }

    [Fact]
    public async Task A_stopped_revert_still_logs_its_totals()
    {
        var coverGo = new FakeRevertGateway();
        await ImportedAsync(coverGo, "1");
        var logger = new ListLogger();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateRunner(coverGo, logger: logger).RunAsync(new CancellationToken(canceled: true)));

        Assert.Equal("things batch 1 revert stopped: 0 reverted, 0 not found, 0 skipped, 0 failed", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task Parallel_batches_delete_every_record_exactly_once()
    {
        var coverGo = new FakeRevertGateway();
        var ids = Enumerable.Range(1, 50).Select(n => n.ToString()).ToList();
        foreach (var id in ids)
        {
            await ImportedAsync(coverGo, id);
        }

        await RevertAsync(coverGo);

        Assert.Equal(ids.Order(), coverGo.Deletes.Order());
        Assert.Equal(ids.Order(), (await RevertedAsync()).Order());
    }

    private async Task ImportedAsync(FakeRevertGateway coverGo, string id, int batchId = 1, LedgerResult result = LedgerResult.Created)
    {
        coverGo.Seed(new RevertCandidate(id, HasPolicies: false, HasCases: false, HasClaims: false, HasRelationships: false, HasLogin: false));
        await _ledger.WriteAsync(coverGo.Entity, new LedgerEntry($"L{id}", id, batchId, result), CancellationToken);
    }

    private async Task<IReadOnlyList<string>> RevertedAsync() =>
        [.. (await _ledger.ReadEntriesAsync("things", CancellationToken)).Where(entry => entry.Result == LedgerResult.Reverted).Select(entry => entry.CoverGoId)];

    private Task<bool> RevertAsync(FakeRevertGateway coverGo, bool apply = true) => CreateRunner(coverGo, apply).RunAsync(CancellationToken);

    private RevertRunner CreateRunner(FakeRevertGateway coverGo, bool apply = true, ILogger<RevertRunner>? logger = null) => new(
        coverGo,
        _ledger,
        Options.Create(new BatchOptions { BatchSize = 2, RetryAttempts = 2, DelayPeriod = 0 }),
        Options.Create(new RevertOptions { BatchId = 1, Apply = apply }),
        logger ?? NullLogger<RevertRunner>.Instance);

    private sealed class ListLogger : ILogger<RevertRunner>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
