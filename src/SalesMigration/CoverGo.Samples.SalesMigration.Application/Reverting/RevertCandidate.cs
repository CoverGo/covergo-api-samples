namespace CoverGo.Samples.SalesMigration.Application.Reverting;

// Covers the common ways a record can be used, not all of them
// The sample app assumes that the run is being run on a fresh env with no conflicting work running in parallel
public sealed record RevertCandidate(
    string Id,
    bool HasPolicies,
    bool HasCases,
    bool HasClaims,
    bool HasRelationships,
    bool HasLogin)
{
    public IReadOnlyList<string> ReasonsToKeep()
    {
        var reasons = new List<string>();
        if (HasPolicies)
        {
            reasons.Add("has policies");
        }
        if (HasCases)
        {
            reasons.Add("has cases");
        }
        if (HasClaims)
        {
            reasons.Add("has claims");
        }
        if (HasRelationships)
        {
            reasons.Add("is related to other records");
        }
        if (HasLogin)
        {
            reasons.Add("has a login");
        }

        return reasons;
    }
}
