using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CoverGo.Samples.SalesMigration.Application.Individuals;
using CoverGo.Samples.SalesMigration.Domain.Individuals;
using CoverGo.Samples.SalesMigration.Gateway.ClientV1;
using CoverGo.Samples.SalesMigration.Infrastructure.Individuals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StrawberryShake;
using Xunit;

namespace CoverGo.Samples.SalesMigration.Infrastructure.Tests.Individuals;

// Runs the generated GraphQL client against a stubbed endpoint, so what is tested is the request CoverGo would receive
// and how its responses are read.
public sealed class GatewayIndividualsTargetTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_sends_fields_as_a_JSON_string_and_no_internal_code()
    {
        var endpoint = new GraphQlStub(_ => Created("individual-1"));
        var individual = new Individual
        {
            Type = "CUSTOMER",
            EnglishFirstName = "Jane",
            Fields = new JsonObject { ["legacyId"] = "L1", ["vipTier"] = 2 },
        };

        await CreateTarget(endpoint).CreateAsync(individual, CancellationToken);

        var input = endpoint.Requests.Single()["variables"]!["input"]!;
        Assert.Equal("""{"legacyId":"L1","vipTier":2}""", input["fields"]!.GetValue<string>());
        Assert.Equal("CUSTOMER", input["type"]!.GetValue<string>());
        Assert.Null(input["internalCode"]);
    }

    [Fact]
    public async Task Create_returns_the_id_CoverGo_assigned()
    {
        var result = await CreateTarget(new GraphQlStub(_ => Created("individual-1"))).CreateAsync(Person("L1"), CancellationToken);

        Assert.Equal("individual-1", result.Id);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task Coded_validation_errors_are_reported_with_their_code()
    {
        var endpoint = new GraphQlStub(_ => Json("""
            {"data":{"createIndividual":{"__typename":"createdStatusResult","createdStatus":null,"errors":["bad email"],
              "errors_2":[{"__typename":"errors","code":"INVALID_EMAIL","message":"bad email"}]}}}
            """));

        var result = await CreateTarget(endpoint).CreateAsync(Person("L1"), CancellationToken);

        Assert.Null(result.Id);
        Assert.Equal(["INVALID_EMAIL: bad email"], result.Errors);
    }

    [Fact]
    public async Task A_top_level_GraphQL_error_is_reported_as_a_failed_create()
    {
        var endpoint = new GraphQlStub(_ => Json("""{"errors":[{"message":"not authorized"}],"data":{"createIndividual":null}}"""));

        var result = await CreateTarget(endpoint).CreateAsync(Person("L1"), CancellationToken);

        Assert.Null(result.Id);
        Assert.Equal(["not authorized"], result.Errors);
    }

    [Fact]
    public async Task A_connection_failure_is_reported_as_a_failed_create_rather_than_thrown()
    {
        var endpoint = new GraphQlStub(_ => throw new HttpRequestException("connection reset"));

        var result = await CreateTarget(endpoint).CreateAsync(Person("L1"), CancellationToken);

        Assert.Null(result.Id);
        Assert.Equal(["connection reset"], result.Errors);
    }

    [Fact]
    public async Task Lookup_groups_matches_by_the_legacy_id_in_fields()
    {
        var endpoint = new GraphQlStub(_ => Json("""
            {"data":{"individuals":{"__typename":"individuals","list":[
              {"__typename":"individual","id":"a","fields":"{\"legacyId\":\"L1\"}"},
              {"__typename":"individual","id":"b","fields":"{\"legacyId\":\"L2\"}"},
              {"__typename":"individual","id":"c","fields":"{\"legacyId\":\"L2\"}"}]}}}
            """));

        var found = await CreateTarget(endpoint).FindIdsByLegacyIdsAsync(["L1", "L2", "L3"], CancellationToken);

        Assert.Equal(["a"], found["L1"]);
        Assert.Equal(["b", "c"], found["L2"]);
        Assert.False(found.ContainsKey("L3"));
        var legacyIds = endpoint.Requests.Single()["variables"]!["legacyIds"]!.AsArray();
        Assert.Equal(["L1", "L2", "L3"], legacyIds.Select(value => value!["stringValue"]!.GetValue<string>()));
        Assert.Equal("fields.legacyId", endpoint.Requests.Single()["variables"]!["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task Lookup_uses_the_configured_nested_path()
    {
        var endpoint = new GraphQlStub(_ => Json("""
            {"data":{"individuals":{"__typename":"individuals","list":[
              {"__typename":"individual","id":"a","fields":"{\"legacy\":{\"id\":\"L1\"}}"}]}}}
            """));

        var found = await CreateTarget(endpoint, "legacy.id").FindIdsByLegacyIdsAsync(["L1"], CancellationToken);

        Assert.Equal(["a"], found["L1"]);
        Assert.Equal("fields.legacy.id", endpoint.Requests.Single()["variables"]!["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_lookup_throws_rather_than_reading_as_not_found()
    {
        var endpoint = new GraphQlStub(_ => Json("""{"errors":[{"message":"not authorized"}],"data":null}"""));

        await Assert.ThrowsAsync<GraphQLClientException>(() => CreateTarget(endpoint).FindIdsByLegacyIdsAsync(["L1"], CancellationToken));
    }

    [Fact]
    public async Task Custom_fields_are_read_from_the_tenant_schema()
    {
        var endpoint = new GraphQlStub(_ => Json("""
            {"data":{"dataSchemas":{"__typename":"dataSchemas","list":[{"__typename":"dataSchema",
              "schema":"{\"properties\":{\"phone\":{\"type\":\"string\",\"meta\":{\"required\":true}},\"vipTier\":{\"type\":\"number\"}}}"}]}}}
            """));

        var fields = await CreateTarget(endpoint).GetCustomFieldsAsync(CancellationToken);

        Assert.Equal([new("phone", "string", true), new("vipTier", "number", false)], fields);
    }

    [Fact]
    public async Task A_tenant_without_a_schema_has_no_custom_fields()
    {
        var endpoint = new GraphQlStub(_ => Json("""{"data":{"dataSchemas":{"__typename":"dataSchemas","list":[]}}}"""));

        Assert.Empty(await CreateTarget(endpoint).GetCustomFieldsAsync(CancellationToken));
    }

    private static GatewayIndividualsTarget CreateTarget(GraphQlStub endpoint, string legacyIdField = "legacyId")
    {
        var services = new ServiceCollection();
        services.AddGatewayClientV1()
            .ConfigureHttpClient(
                client => client.BaseAddress = new Uri("https://gateway.example.invalid/graphql"),
                builder => builder.ConfigurePrimaryHttpMessageHandler(() => endpoint));
        return new GatewayIndividualsTarget(
            services.BuildServiceProvider().GetRequiredService<IGatewayClientV1>(),
            Options.Create(new IndividualOptions { LegacyIdField = legacyIdField }));
    }

    private static Individual Person(string legacyId) => new() { Fields = new JsonObject { ["legacyId"] = legacyId } };

    private static HttpResponseMessage Created(string id) => Json("""
        {"data":{"createIndividual":{"__typename":"createdStatusResult","createdStatus":{"__typename":"createdStatus","id":"ID"},
          "errors":[],"errors_2":[]}}}
        """.Replace("ID", id));

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    // Answers every GraphQL request with the given response and keeps the request bodies.
    private sealed class GraphQlStub(Func<JsonNode, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Requests.Add(body);
            return respond(body);
        }
    }
}
