using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Gateway.ClientV1;
using StrawberryShake;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Reverting;

internal sealed class GatewayCompaniesRevert(IGatewayClientV1 client) : IRevertGateway
{
    public string Entity => "companies";

    public async Task<IReadOnlyDictionary<string, RevertCandidate>> FindByIdsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        var result = await client.CompaniesRevertCandidates.ExecuteAsync([.. ids], ids.Count, new claimWhereInput { ClaimantId_in = [.. ids] }, cancellationToken);

        // A failed lookup must not read as "nothing refers to this record"
        result.EnsureNoErrors();

        var claimantIds = result.Data!.Claims!.List!.Select(claim => claim!.Claimant?.Id).ToHashSet();
        return result.Data.Companies.List!
            .Select(record => new RevertCandidate(
                record!.Id,
                HasPolicies: record.HasActivePolicy == true
                    || record.HolderOf is { Count: > 0 }
                    || record.InsuredBy is { Count: > 0 }
                    || record.UninsuredBy is { Count: > 0 },
                HasCases: record.CaseHolderOf is { Count: > 0 },
                HasClaims: claimantIds.Contains(record.Id),
                HasRelationships: record.Relationships is { Count: > 0 } || record.Subsidiaries is { Count: > 0 },
                HasLogin: record.AssociatedLogin is not null))
            .ToDictionary(candidate => candidate.Id);
    }

    public Task<IReadOnlyList<string>> DeleteAsync(string id, CancellationToken cancellationToken) => client.DeleteAsync(id, cancellationToken);
}
