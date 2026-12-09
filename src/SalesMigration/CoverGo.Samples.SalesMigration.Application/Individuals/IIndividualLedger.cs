namespace CoverGo.Samples.SalesMigration.Application.Individuals;

public interface IIndividualLedger
{
    Task WriteAsync(LedgerEntry entry, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, LedgerEntry>> ReadAsync(CancellationToken cancellationToken);
}

public sealed record LedgerEntry(
    string LegacyId,
    Outcome Outcome,
    string? ResultId,
    IReadOnlyList<string>? Errors,
    DateTimeOffset CreatedAt)
{
    public static LedgerEntry Success(string legacyId, string resultId) =>
        new(legacyId, Outcome.Success, resultId, [], DateTimeOffset.Now);

    public static LedgerEntry SuccessWithErrors(string legacyId, string resultId, IReadOnlyList<string> errors) =>
        new(legacyId, Outcome.Success, resultId, errors, DateTimeOffset.Now);

    public static LedgerEntry Existing(string legacyId, string resultId) =>
        new(legacyId, Outcome.Existing, resultId, [], DateTimeOffset.Now);

    public static LedgerEntry Failure(string legacyId, params string[] errors)
        => new(legacyId, Outcome.Failure, null, errors, DateTimeOffset.Now);
}

public enum Outcome
{
    Success,
    Existing,
    Failure
}
