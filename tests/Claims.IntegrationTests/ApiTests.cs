using System.Net;
using System.Net.Http.Json;
using System.Text;
using Claims.API.Contracts.V1;
using Claims.Domain;
using Claims.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace Claims.IntegrationTests;

[Collection(IntegrationTestGroup.Name)]
public sealed class ApiTests(InfrastructureFixture infrastructure)
{
    private readonly ClaimsApiFactory _api = infrastructure.Api;

    [Fact]
    public async Task Registering_returns_201_with_location_etag_and_a_masked_view()
    {
        var client = _api.Processor();

        using var response = await client.PostAsync("/api/v1/claims", ApiClient.NewClaim());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        var claim = await client.Http.GetFromJsonAsync<ClaimResponse>(response.Headers.Location, ApiClient.Json);
        Assert.NotNull(claim);
        Assert.Equal(ClaimStatus.Draft, claim.Summary.Status);
        Assert.Equal("******************5678", claim.MaskedAccountNumber);
        Assert.Equal(new MoneyDto(250m, "GBP"), claim.Summary.ClaimedAmount);
    }

    [Fact]
    public async Task An_invalid_body_returns_400_with_one_entry_per_field()
    {
        var body = new
        {
            branchCode = "",
            type = "CardDispute",
            segment = "Consumer",
            claimant = new { customerId = "C", fullName = "N", email = "not-an-email", accountNumber = "1" },
            transaction = new { reference = "T", amount = 10.123, postedOn = "2026-01-01" },
            claimedAmount = new { amount = -1, currency = "POUNDS" },
            description = "x",
        };

        using var response = await _api.Processor().PostAsync("/api/v1/claims", body);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "request.invalid");
        var fields = problem.Errors!.Value.EnumerateObject().Select(p => p.Name).Order();
        Assert.Equal(["BranchCode", "Claimant.AccountNumber", "Claimant.Email", "ClaimedAmount.Amount", "ClaimedAmount.Currency", "Transaction.Amount"], fields);
    }

    [Fact]
    public async Task Missing_nested_objects_return_400_and_not_500()
    {
        using var response = await _api.Processor().PostAsync("/api/v1/claims", new { branchCode = "LDN01", type = "CardDispute", segment = "Consumer", description = "x" });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "request.invalid");
        Assert.Equal(["Claimant", "ClaimedAmount", "Transaction"], problem.Errors!.Value.EnumerateObject().Select(p => p.Name).Order());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "type": "Nonsense" }""")]
    [InlineData("""{ "type": 1 }""")]
    public async Task Unreadable_json_returns_a_safe_400(string json)
    {
        var client = _api.Processor();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/claims") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.Http.SendAsync(request);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "request.malformed");
        Assert.DoesNotContain("System.", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_failures_list_every_broken_business_rule()
    {
        var client = _api.Processor();
        var id = (await client.RegisterAsync()).Id;

        using var response = await client.PostAsync($"/api/v1/claims/{id}/validate");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "claim.validation_failed");
        Assert.Equal("evidence.required", problem.Violations!.Value[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_action_in_the_wrong_status_returns_409()
    {
        var client = _api.Processor();
        var id = (await client.RegisterAsync()).Id;

        using var response = await client.PostAsync($"/api/v1/claims/{id}/submit");

        await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "claim.invalid_transition");
    }

    [Fact]
    public async Task A_second_open_claim_for_the_same_transaction_returns_409()
    {
        var client = _api.Processor();
        var reference = ApiClient.NewReference();
        await client.RegisterAsync(ApiClient.NewClaim(reference));

        using var response = await client.PostAsync("/api/v1/claims", ApiClient.NewClaim(reference));

        await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "claim.duplicate");
    }

    [Fact]
    public async Task Simultaneous_duplicates_are_stopped_by_the_database()
    {
        var client = _api.Processor();
        var reference = ApiClient.NewReference();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => client.PostAsync("/api/v1/claims", ApiClient.NewClaim(reference))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_retry_with_the_same_key_returns_the_first_response_and_creates_nothing()
    {
        var client = _api.Processor();
        var key = Guid.NewGuid().ToString();
        var reference = ApiClient.NewReference();
        var body = ApiClient.NewClaim(reference);

        using var first = await client.PostAsync("/api/v1/claims", body, key);
        using var second = await client.PostAsync("/api/v1/claims", body, key);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));
        Assert.False(first.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal(first.Headers.ETag, second.Headers.ETag);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, await CountClaimsAsync(reference));
    }

    [Fact]
    public async Task Simultaneous_requests_with_one_key_run_the_command_once()
    {
        var client = _api.Processor();
        var key = Guid.NewGuid().ToString();
        var reference = ApiClient.NewReference();
        var body = ApiClient.NewClaim(reference);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => client.PostAsync("/api/v1/claims", body, key)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Single(responses, r => !r.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(1, await CountClaimsAsync(reference));
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_request_returns_422()
    {
        var client = _api.Processor();
        var key = Guid.NewGuid().ToString();
        (await client.PostAsync("/api/v1/claims", ApiClient.NewClaim(), key)).Dispose();

        using var response = await client.PostAsync("/api/v1/claims", ApiClient.NewClaim(), key);

        await response.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity, "idempotency.key_reused");
    }

    [Fact]
    public async Task A_failed_command_does_not_use_up_its_key()
    {
        var client = _api.Processor();
        var id = (await client.RegisterAsync()).Id;
        var key = Guid.NewGuid().ToString();
        using var failed = await client.PostAsync($"/api/v1/claims/{id}/validate", key: key);
        await failed.ShouldBeProblemAsync(HttpStatusCode.UnprocessableEntity);
        await client.CommandAsync($"/api/v1/claims/{id}/evidence", Journey.Evidence());

        using var retried = await client.PostAsync($"/api/v1/claims/{id}/validate", key: key);

        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.False(retried.Headers.Contains("Idempotency-Replayed"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    [InlineData("has a space")]
    public async Task Commands_need_a_usable_idempotency_key(string? key)
    {
        var client = _api.Processor();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/claims") { Content = JsonContent.Create(ApiClient.NewClaim()) };
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        using var response = await client.Http.SendAsync(request);

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "idempotency.key_required");
    }

    [Fact]
    public async Task If_match_protects_against_lost_updates()
    {
        var client = _api.Processor();
        var claim = await client.RegisterAsync();
        await client.CommandAsync($"/api/v1/claims/{claim.Id}/evidence", Journey.Evidence());

        using var stale = await client.PostAsync($"/api/v1/claims/{claim.Id}/validate", ifMatch: claim.Revision);
        await stale.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "claim.stale_revision");

        using var current = await client.PostAsync($"/api/v1/claims/{claim.Id}/validate", ifMatch: claim.Revision + 1);
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
    }

    [Fact]
    public async Task Search_filters_sorts_and_pages()
    {
        const string Branch = "PAGE01";
        var admin = _api.As("admin-1", "CLAIMS_ADMIN");
        foreach (var amount in new[] { 30m, 10m, 50m, 20m, 40m })
        {
            await admin.RegisterAsync(ApiClient.NewClaim(amount: amount, branch: Branch));
        }

        var first = await SearchAsync(admin, $"branchCode={Branch}&sort=claimedAmount&page=1&pageSize=2");
        var last = await SearchAsync(admin, $"branchCode={Branch}&sort=claimedAmount&page=3&pageSize=2");
        var descending = await SearchAsync(admin, $"branchCode={Branch}&sort=-claimedAmount");

        Assert.Equal([10m, 20m], first.Items.Select(i => i.ClaimedAmount.Amount));
        Assert.Equal((5, 3), (first.TotalItems, first.TotalPages));
        Assert.Equal([50m], last.Items.Select(i => i.ClaimedAmount.Amount));
        Assert.Equal([50m, 40m, 30m, 20m, 10m], descending.Items.Select(i => i.ClaimedAmount.Amount));
        Assert.Empty((await SearchAsync(admin, $"branchCode={Branch}&status=Settled")).Items);
        Assert.Equal(5, (await SearchAsync(admin, $"branchCode={Branch}&type=CardDispute&overdue=false&createdFrom=2020-01-01T00:00:00%2B05:30&createdTo=2099-01-01T00:00:00Z")).TotalItems);
        Assert.Empty((await SearchAsync(admin, $"branchCode={Branch}&overdue=true")).Items);
        foreach (var sort in new[] { "createdAt", "-createdAt", "updatedAt", "-updatedAt", "slaDueAt", "-slaDueAt" })
        {
            Assert.Equal(5, (await SearchAsync(admin, $"branchCode={Branch}&sort={sort}")).Items.Count);
        }
    }

    [Theory]
    [InlineData("page=0", "page")]
    [InlineData("pageSize=101", "pageSize")]
    [InlineData("sort=password", "sort")]
    [InlineData("sort=1", "sort")]
    [InlineData("sort=-", "sort")]
    public async Task Bad_search_parameters_return_400(string query, string field)
    {
        using var response = await _api.Processor().Http.GetAsync(new Uri($"/api/v1/claims?{query}", UriKind.Relative));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest);
        Assert.Equal([field], problem.Errors!.Value.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task History_lists_every_change_in_order()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Submitted);

        var history = await _api.Processor().Http.GetFromJsonAsync<PagedResponse<HistoryEntryResponse>>($"/api/v1/claims/{id}/history", ApiClient.Json);

        Assert.Equal(["Registered", "EvidenceAttached", "Validated", "Submitted"], history!.Items.Select(h => h.Action));
        using var badPage = await _api.Processor().Http.GetAsync(new Uri($"/api/v1/claims/{id}/history?page=0", UriKind.Relative));
        await badPage.ShouldBeProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Correlation_ids_are_echoed_when_safe_and_replaced_when_not()
    {
        var client = _api.Processor();
        Assert.Equal("trace-me-12345", await SendAsync("trace-me-12345"));
        Assert.Matches("^[0-9a-f]{32}$", await SendAsync("bad value; DROP"));

        async Task<string> SendAsync(string correlationId)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/claims/{Guid.NewGuid()}");
            request.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationId);
            using var response = await client.Http.SendAsync(request);

            // A 404 also proves that the header and the problem body survive the exception handler.
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "claim.not_found");
            var header = Assert.Single(response.Headers.GetValues("X-Correlation-ID"));
            Assert.Equal(header, problem.CorrelationId);
            return header;
        }
    }

    private static async Task<PagedResponse<ClaimSummaryResponse>> SearchAsync(ApiClient client, string query) =>
        (await client.Http.GetFromJsonAsync<PagedResponse<ClaimSummaryResponse>>($"/api/v1/claims?{query}", ApiClient.Json))!;

    private Task<int> CountClaimsAsync(string reference) =>
        _api.WithDbAsync(db => db.Claims.CountAsync(c => c.Transaction.Reference == reference));
}
