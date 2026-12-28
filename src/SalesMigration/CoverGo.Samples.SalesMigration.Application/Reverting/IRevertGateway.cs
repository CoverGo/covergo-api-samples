namespace CoverGo.Samples.SalesMigration.Application.Reverting;

public interface IRevertGateway
{
    string Entity { get; }

    // Records by CoverGo id; an id is absent when CoverGo no longer has it or the client may not read it
    Task<IReadOnlyDictionary<string, RevertCandidate>> FindByIdsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);

    // The errors CoverGo reported; empty when the record was deleted
    Task<IReadOnlyList<string>> DeleteAsync(string id, CancellationToken cancellationToken);
}
