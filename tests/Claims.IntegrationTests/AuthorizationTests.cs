using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Claims.API.Contracts.V1;
using Claims.Domain;
using Claims.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace Claims.IntegrationTests;

[Collection(IntegrationTestGroup.Name)]
public sealed class AuthorizationTests(InfrastructureFixture infrastructure)
{
    private static readonly Dictionary<string, string[]> AllowedRoles = new()
    {
        ["POST /"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["POST /{id}/evidence"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["POST /{id}/validate"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["POST /{id}/submit"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["POST /{id}/investigate"] = ["CLAIMS_ADMIN", "INVESTIGATOR"],
        ["POST /{id}/investigation/complete"] = ["INVESTIGATOR"],
        ["POST /{id}/approve"] = ["APPROVER"],
        ["POST /{id}/reject"] = ["APPROVER"],
        ["POST /{id}/dispute"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["POST /{id}/settle"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["POST /{id}/recoveries"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
        ["GET /"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR", "INVESTIGATOR", "APPROVER", "AUDITOR"],
        ["GET /{id}"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR", "INVESTIGATOR", "APPROVER", "AUDITOR"],
        ["GET /{id}/history"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR", "INVESTIGATOR", "APPROVER", "AUDITOR"],
        ["GET /{id}/claimant"] = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR"],
    };

    private readonly ClaimsApiFactory _api = infrastructure.Api;

    public static TheoryData<string, string> EveryEndpointForEveryRole()
    {
        string[] roles = ["CLAIMS_ADMIN", "CLAIMS_PROCESSOR", "INVESTIGATOR", "APPROVER", "AUDITOR", "UNKNOWN_ROLE"];
        var data = new TheoryData<string, string>();
        foreach (var endpoint in AllowedRoles.Keys)
        {
            foreach (var role in roles)
            {
                data.Add(endpoint, role);
            }
        }

        return data;
    }

    /// <summary>The permission matrix. Anything other than 403 means that the policy let the role through.</summary>
    [Theory]
    [MemberData(nameof(EveryEndpointForEveryRole))]
    public async Task Each_role_can_reach_only_its_own_endpoints(string endpoint, string role)
    {
        using var response = await SendAsync(_api.As("matrix-user", role), endpoint);

        Assert.Equal(!AllowedRoles[endpoint].Contains(role), response.StatusCode == HttpStatusCode.Forbidden);
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Every_endpoint_refuses_anonymous_calls()
    {
        foreach (var endpoint in AllowedRoles.Keys)
        {
            using var response = await SendAsync(new ApiClient(_api.CreateClient(), token: null), endpoint);
            await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task Forged_expired_and_misdirected_tokens_are_refused()
    {
        string[] tokens =
        [
            TestTokens.Create("u", "CLAIMS_ADMIN", "LDN01", signingKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            TestTokens.Create("u", "CLAIMS_ADMIN", "LDN01", audience: "another-api"),
            TestTokens.Create("u", "CLAIMS_ADMIN", "LDN01", issuer: "someone-else"),
            TestTokens.Create("u", "CLAIMS_ADMIN", "LDN01", lifetime: TimeSpan.FromMinutes(-5)),
            "not-a-token",
        ];

        foreach (var token in tokens)
        {
            using var response = await new ApiClient(_api.CreateClient(), token).Http.GetAsync(new Uri("/api/v1/claims", UriKind.Relative));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("CLAIMS_PROCESSOR")]
    [InlineData("APPROVER")]
    [InlineData("INVESTIGATOR")]
    public async Task Claims_of_another_branch_look_like_they_do_not_exist(string role)
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Submitted);
        var outsider = _api.As("outsider", role, "NYC01");

        foreach (var path in new[] { $"/api/v1/claims/{id}", $"/api/v1/claims/{id}/history" })
        {
            using var hidden = await outsider.Http.GetAsync(new Uri(path, UriKind.Relative));
            using var missing = await outsider.Http.GetAsync(new Uri(path.Replace(id.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal), UriKind.Relative));

            // Identical answers, so an outsider cannot find out which ids are real.
            var hiddenProblem = await hidden.ShouldBeProblemAsync(HttpStatusCode.NotFound, "claim.not_found");
            var missingProblem = await missing.ShouldBeProblemAsync(HttpStatusCode.NotFound, "claim.not_found");
            Assert.Equal(missingProblem.Detail, hiddenProblem.Detail);
        }

        var list = await outsider.Http.GetFromJsonAsync<PagedResponse<ClaimSummaryResponse>>("/api/v1/claims?pageSize=100", ApiClient.Json);
        Assert.DoesNotContain(list!.Items, c => c.Id == id);
    }

    [Fact]
    public async Task Commands_on_another_branchs_claim_change_nothing()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Validated);
        var before = await _api.Processor().GetClaimAsync(id);

        using var submit = await _api.Processor("NYC01").PostAsync($"/api/v1/claims/{id}/submit");
        using var claimant = await SendAsync(_api.Processor("NYC01"), "GET /{id}/claimant", id);
        using var register = await _api.Processor("NYC01").PostAsync("/api/v1/claims", ApiClient.NewClaim(branch: "LDN01"));

        await submit.ShouldBeProblemAsync(HttpStatusCode.NotFound);
        await claimant.ShouldBeProblemAsync(HttpStatusCode.NotFound);
        await register.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "access.denied");
        Assert.Equal(before.Revision, (await _api.Processor().GetClaimAsync(id)).Revision);
    }

    [Fact]
    public async Task An_investigator_loses_sight_of_a_claim_that_is_assigned_to_someone_else()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.UnderInvestigation);

        Assert.Equal(id, (await _api.As("investigator-1", "INVESTIGATOR").GetClaimAsync(id)).Summary.Id);
        using var other = await _api.As("investigator-2", "INVESTIGATOR").Http.GetAsync(new Uri($"/api/v1/claims/{id}", UriKind.Relative));
        await other.ShouldBeProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Auditors_see_every_branch_but_no_unmasked_data()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Draft);
        var auditor = _api.As("auditor-1", "AUDITOR", "HEAD");

        Assert.Equal(id, (await auditor.GetClaimAsync(id)).Summary.Id);
        using var response = await SendAsync(auditor, "GET /{id}/claimant", id);
        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Reading_personal_data_needs_a_purpose_and_leaves_an_audit_record()
    {
        var client = _api.Processor();
        var id = await _api.ClaimInAsync(ClaimStatus.Draft);
        using var refused = await client.Http.GetAsync(new Uri($"/api/v1/claims/{id}/claimant", UriKind.Relative));
        await refused.ShouldBeProblemAsync(HttpStatusCode.BadRequest);

        using var response = await SendAsync(client, "GET /{id}/claimant", id);

        var claimant = await response.Content.ReadFromJsonAsync<ClaimantResponse>(ApiClient.Json);
        Assert.Equal(new ClaimantResponse("CUST-1", "Asha Example", "asha@example.com", "GB00EXMP00000012345678"), claimant);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var audit = await _api.WithDbAsync(db => db.AccessAudit.SingleAsync(a => a.ClaimId == id));
        Assert.Equal(("processor-1", "ClaimantViewed", "Customer call"), (audit.UserId, audit.Action, audit.Purpose));
    }

    [Fact]
    public async Task Normal_responses_contain_no_personal_data()
    {
        var id = await _api.ClaimInAsync(ClaimStatus.Draft);
        var client = _api.Processor();

        foreach (var path in new[] { $"/api/v1/claims/{id}", $"/api/v1/claims/{id}/history", "/api/v1/claims?pageSize=100" })
        {
            var text = await client.Http.GetStringAsync(new Uri(path, UriKind.Relative));
            Assert.DoesNotContain("Asha", text, StringComparison.Ordinal);
            Assert.DoesNotContain("asha@example.com", text, StringComparison.Ordinal);
            Assert.DoesNotContain("GB00EXMP", text, StringComparison.Ordinal);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(ApiClient client, string endpoint, Guid? id = null)
    {
        var parts = endpoint.Split(' ');
        var path = "/api/v1/claims" + parts[1].Replace("{id}", (id ?? Guid.NewGuid()).ToString(), StringComparison.Ordinal).TrimEnd('/');
        if (parts[0] == "GET")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Access-Purpose", "Customer call");
            return await client.Http.SendAsync(request);
        }

        object? body = parts[1] switch
        {
            "/{id}/evidence" => Journey.Evidence(),
            "/{id}/investigate" => new { },
            "/{id}/investigation/complete" => new { findings = "f", recommendation = "Approve" },
            "/{id}/approve" => Journey.Approval(1),
            "/{id}/reject" or "/{id}/dispute" => new { reason = "r" },
            "/{id}/recoveries" => new { amount = new { amount = 1, currency = "GBP" }, source = "Merchant", reference = "r" },
            "/" => ApiClient.NewClaim(),
            _ => null,
        };
        return await client.PostAsync(path, body);
    }
}
