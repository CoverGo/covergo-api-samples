using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Gateway.ClientV1;
using CoverGo.Samples.SalesMigration.Infrastructure.Reverting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StrawberryShake;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Tests.Reverting;

// Runs the generated GraphQL client against a stubbed endpoint, for both entities that can be reverted.
public sealed class RevertGatewayTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("companies")]
    [InlineData("individuals")]
    public async Task Lookup_asks_for_every_id_and_leaves_out_the_ones_CoverGo_no_longer_has(string entity)
    {
        var endpoint = new GraphQlStub(Found(entity, Record(entity)));

        var found = await CreateGateway(entity, endpoint).FindByIdsAsync(["id-1", "id-2"], CancellationToken);

        Assert.Equal(["id-1"], found.Keys);
        Assert.Empty(found["id-1"].ReasonsToKeep());
        var variables = endpoint.Requests.Single()["variables"]!;
        Assert.Equal(["id-1", "id-2"], variables["ids"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Equal(2, variables["limit"]!.GetValue<int>());
        Assert.Equal(["id-1", "id-2"], variables["claimsWhere"]!["claimantId_in"]!.AsArray().Select(id => id!.GetValue<string>()));
    }

    [Theory]
    [InlineData("companies", "hasActivePolicy", "true", "has policies")]
    [InlineData("companies", "holderOf", """[{"__typename":"policy","id":"x"}]""", "has policies")]
    [InlineData("companies", "insuredBy", """[{"__typename":"policy","id":"x"}]""", "has policies")]
    [InlineData("companies", "uninsuredBy", """[{"__typename":"policy","id":"x"}]""", "has policies")]
    [InlineData("companies", "caseHolderOf", """[{"__typename":"case","id":"x"}]""", "has cases")]
    [InlineData("companies", "relationships", """[{"__typename":"relationship","id":"x"}]""", "is related to other records")]
    [InlineData("companies", "subsidiaries", """[{"__typename":"subsidiary","id":"x"}]""", "is related to other records")]
    [InlineData("companies", "associatedLogin", """{"__typename":"login","id":"x"}""", "has a login")]
    [InlineData("individuals", "hasActivePolicy", "true", "has policies")]
    [InlineData("individuals", "holderOf", """[{"__typename":"policy","id":"x"}]""", "has policies")]
    [InlineData("individuals", "insuredBy", """[{"__typename":"policy","id":"x"}]""", "has policies")]
    [InlineData("individuals", "uninsuredBy", """[{"__typename":"policy","id":"x"}]""", "has policies")]
    [InlineData("individuals", "caseHolderOf", """[{"__typename":"case","id":"x"}]""", "has cases")]
    [InlineData("individuals", "relationships", """[{"__typename":"relationship","id":"x"}]""", "is related to other records")]
    [InlineData("individuals", "associatedLogin", """{"__typename":"login","id":"x"}""", "has a login")]
    public async Task Anything_that_depends_on_a_record_is_a_reason_to_keep_it(string entity, string field, string value, string reason)
    {
        var record = Record(entity);
        record[field] = JsonNode.Parse(value);

        var found = await CreateGateway(entity, new GraphQlStub(Found(entity, record))).FindByIdsAsync(["id-1"], CancellationToken);

        Assert.Equal([reason], found["id-1"].ReasonsToKeep());
    }

    [Theory]
    [InlineData("companies")]
    [InlineData("individuals")]
    public async Task A_claim_keeps_only_its_claimant(string entity)
    {
        var other = Record(entity);
        other["id"] = "id-2";
        var claimantType = entity == "companies" ? "company" : "individual";
        var claims = JsonNode.Parse($$$"""[{"__typename":"claim","claimant":{"__typename":"{{{claimantType}}}","id":"id-1"}}]""")!.AsArray();

        var found = await CreateGateway(entity, new GraphQlStub(Found(entity, [Record(entity), other], claims))).FindByIdsAsync(["id-1", "id-2"], CancellationToken);

        Assert.Equal(["has claims"], found["id-1"].ReasonsToKeep());
        Assert.Empty(found["id-2"].ReasonsToKeep());
    }

    [Theory]
    [InlineData("companies")]
    [InlineData("individuals")]
    public async Task A_failed_lookup_throws_rather_than_reading_as_gone(string entity)
    {
        var endpoint = new GraphQlStub("""{"errors":[{"message":"not authorized"}],"data":null}""");

        await Assert.ThrowsAsync<GraphQLClientException>(() => CreateGateway(entity, endpoint).FindByIdsAsync(["id-1"], CancellationToken));
    }

    [Theory]
    [InlineData("companies")]
    [InlineData("individuals")]
    public async Task Delete_sends_the_id_and_reports_no_errors_on_success(string entity)
    {
        var endpoint = new GraphQlStub("""{"data":{"deleteEntity":{"__typename":"result","status":"success","errors":null,"errors_2":null}}}""");

        Assert.Empty(await CreateGateway(entity, endpoint).DeleteAsync("id-1", CancellationToken));
        Assert.Equal("id-1", endpoint.Requests.Single()["variables"]!["id"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"data":{"deleteEntity":{"__typename":"result","status":"failure","errors":["in use"],"errors_2":null}}}""", "in use")]
    [InlineData("""{"data":{"deleteEntity":{"__typename":"result","status":"failure","errors":["in use"],"errors_2":[{"__typename":"errors","code":"IN_USE","message":"in use"}]}}}""", "IN_USE: in use")]
    [InlineData("""{"errors":[{"message":"not authorized"}],"data":{"deleteEntity":null}}""", "not authorized")]
    [InlineData("""{"data":{"deleteEntity":{"__typename":"result","status":"failure","errors":null,"errors_2":null}}}""", "CoverGo returned status failure without an error")]
    public async Task A_delete_that_did_not_succeed_always_reports_an_error(string response, string error)
    {
        Assert.Equal([error], await CreateGateway("companies", new GraphQlStub(response)).DeleteAsync("id-1", CancellationToken));
    }

    [Fact]
    public void A_revert_without_a_batch_id_stops_at_startup()
    {
        var services = new ServiceCollection().AddCompaniesRevert(batchId: 0, apply: true).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IStartupValidator>().Validate());
    }

    private static IRevertGateway CreateGateway(string entity, GraphQlStub endpoint)
    {
        var services = new ServiceCollection();
        services.AddGatewayClientV1()
            .ConfigureHttpClient(
                client => client.BaseAddress = new Uri("https://gateway.example.invalid/graphql"),
                builder => builder.ConfigurePrimaryHttpMessageHandler(() => endpoint));
        var client = services.BuildServiceProvider().GetRequiredService<IGatewayClientV1>();
        return entity == "companies" ? new GatewayCompaniesRevert(client) : new GatewayIndividualsRevert(client);
    }

    // A record nothing depends on
    private static JsonObject Record(string entity)
    {
        var record = new JsonObject
        {
            ["__typename"] = entity == "companies" ? "company" : "individual",
            ["id"] = "id-1",
            ["hasActivePolicy"] = false,
            ["holderOf"] = new JsonArray(),
            ["insuredBy"] = new JsonArray(),
            ["uninsuredBy"] = new JsonArray(),
            ["caseHolderOf"] = new JsonArray(),
            ["relationships"] = new JsonArray(),
            ["associatedLogin"] = null,
        };
        if (entity == "companies")
        {
            record["subsidiaries"] = null;
        }

        return record;
    }

    private static string Found(string entity, JsonObject record) => Found(entity, [record], []);

    private static string Found(string entity, JsonArray records, JsonArray claims) => new JsonObject
    {
        ["data"] = new JsonObject
        {
            [entity] = new JsonObject { ["__typename"] = entity, ["list"] = records },
            ["claims"] = new JsonObject { ["__typename"] = "claims", ["list"] = claims },
        },
    }.ToJsonString();

    // Answers every GraphQL request with the given response and keeps the request bodies.
    private sealed class GraphQlStub(string response) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
