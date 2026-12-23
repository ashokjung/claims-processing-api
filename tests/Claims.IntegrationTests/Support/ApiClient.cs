using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Claims.API.Contracts.V1;
using Claims.Domain;

namespace Claims.IntegrationTests.Support;

/// <summary>A signed-in caller. Sends commands with an Idempotency-Key and reads typed responses.</summary>
public sealed class ApiClient
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public ApiClient(HttpClient http, string? token)
    {
        Http = http;
        if (token is not null)
        {
            Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    public HttpClient Http { get; }

    public static object NewClaim(string? transaction = null, decimal amount = 250m, string branch = "LDN01", string account = "GB00EXMP00000012345678") => new
    {
        branchCode = branch,
        type = "CardDispute",
        segment = "Consumer",
        claimant = new { customerId = "CUST-1", fullName = "Asha Example", email = "asha@example.com", accountNumber = account },
        transaction = new { reference = transaction ?? NewReference(), amount, postedOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5) },
        claimedAmount = new { amount, currency = "GBP" },
        description = "Goods never arrived.",
    };

    public static string NewReference() => $"TXN-{Guid.NewGuid():N}".ToUpperInvariant();

    public async Task<HttpResponseMessage> PostAsync(string path, object? body = null, string? key = null, int? ifMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        if (ifMatch is { } revision)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{revision.ToString(CultureInfo.InvariantCulture)}\""));
        }

        request.Content = body is null ? null : JsonContent.Create(body);
        return await Http.SendAsync(request);
    }

    public async Task<ClaimStatusResponse> CommandAsync(string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await PostAsync(path, body);
        Assert.True(response.StatusCode == expected, $"{path} returned {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ClaimStatusResponse>(Json))!;
    }

    public Task<ClaimStatusResponse> RegisterAsync(object? claim = null) => CommandAsync("/api/v1/claims", claim ?? NewClaim(), HttpStatusCode.Created);

    public async Task<ClaimResponse> GetClaimAsync(Guid id) => (await Http.GetFromJsonAsync<ClaimResponse>($"/api/v1/claims/{id}", Json))!;
}

public sealed record Problem(int Status, string? Code, string? Title, string? Detail, string? CorrelationId, JsonElement? Errors, JsonElement? Violations);

internal static class ResponseExtensions
{
    public static async Task<Problem> ShouldBeProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status} but got {response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonSerializer.Deserialize<Problem>(text, ApiClient.Json)!;
        Assert.Equal((int)status, problem.Status);
        if (code is not null)
        {
            Assert.Equal(code, problem.Code);
        }

        return problem;
    }
}

/// <summary>Drives a claim through the public API to a given status.</summary>
internal static class Journey
{
    public static async Task<Guid> ClaimInAsync(this ClaimsApiFactory api, ClaimStatus status, object? claim = null, decimal amount = 250m)
    {
        var processor = api.Processor();
        var id = (await processor.RegisterAsync(claim ?? ApiClient.NewClaim(amount: amount))).Id;
        await processor.CommandAsync($"/api/v1/claims/{id}/evidence", Evidence());
        if (status == ClaimStatus.Draft)
        {
            return id;
        }

        await processor.CommandAsync($"/api/v1/claims/{id}/validate");
        if (status == ClaimStatus.Validated)
        {
            return id;
        }

        await processor.CommandAsync($"/api/v1/claims/{id}/submit");
        if (status == ClaimStatus.Submitted)
        {
            return id;
        }

        var investigator = api.As("investigator-1", "INVESTIGATOR");
        await investigator.CommandAsync($"/api/v1/claims/{id}/investigate", new { });
        if (status == ClaimStatus.UnderInvestigation)
        {
            return id;
        }

        await investigator.CommandAsync($"/api/v1/claims/{id}/investigation/complete", new { findings = "Not delivered.", recommendation = "Approve" });
        if (status == ClaimStatus.PendingDecision)
        {
            return id;
        }

        var approver = api.As("approver-1", "APPROVER");
        if (status == ClaimStatus.Rejected)
        {
            await approver.CommandAsync($"/api/v1/claims/{id}/reject", new { reason = "Not supported." });
            return id;
        }

        await approver.CommandAsync($"/api/v1/claims/{id}/approve", Approval(amount));
        if (status == ClaimStatus.Approved)
        {
            return id;
        }

        await api.As("processor-2", "CLAIMS_PROCESSOR").CommandAsync($"/api/v1/claims/{id}/settle", expected: HttpStatusCode.Accepted);
        return id;
    }

    public static object Evidence(char hash = 'a') => new { fileName = "receipt.pdf", contentType = "application/pdf", sizeBytes = 1024, sha256 = new string(hash, 64), storageKey = "evidence/receipt.pdf" };

    public static object Approval(decimal amount) => new { approvedAmount = new { amount, currency = "GBP" }, reason = "Supported by evidence." };
}
