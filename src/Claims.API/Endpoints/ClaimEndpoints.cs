using System.ComponentModel;
using System.Globalization;
using Claims.API.Contracts.V1;
using Claims.API.Security;
using Claims.Application.Commands;
using Claims.Application.Queries;
using Claims.Application.Security;
using Claims.Domain;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Claims.API.Endpoints;

/// <summary>Version 1 of the claims API. A breaking change gets a V2 folder and a /api/v2 group next to this one.</summary>
public static class ClaimEndpoints
{
    private const string GetClaimRoute = "GetClaimV1";
    private const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapClaimsV1(this IEndpointRouteBuilder app)
    {
        var claims = app.MapGroup("/api/v1/claims")
            .WithTags("Claims")
            .AddEndpointFilter<ValidationFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        claims.MapGet("/", SearchAsync).RequireAuthorization(Policies.ReadClaims).WithSummary("Search claims you are allowed to see").ProducesValidationProblem();
        claims.MapGet("/{id:guid}", GetAsync).RequireAuthorization(Policies.ReadClaims).WithName(GetClaimRoute).WithSummary("Get one claim").ProducesProblem(404);
        claims.MapGet("/{id:guid}/history", HistoryAsync).RequireAuthorization(Policies.ReadClaims).WithSummary("Get the audit history of a claim").ProducesProblem(404).ProducesValidationProblem();
        claims.MapGet("/{id:guid}/claimant", ClaimantAsync).RequireAuthorization(Policies.ViewPersonalData).WithSummary("Get unmasked claimant data (every read is audited)").ProducesProblem(404).ProducesValidationProblem();

        Command(claims.MapPost("/", RegisterAsync), Policies.ManageIntake, "Register a claim as a draft");
        Command(claims.MapPost("/{id:guid}/evidence", AttachEvidenceAsync), Policies.ManageIntake, "Attach evidence metadata");
        Command(claims.MapPost("/{id:guid}/validate", ValidateAsync), Policies.ManageIntake, "Check a draft against the intake rules");
        Command(claims.MapPost("/{id:guid}/submit", SubmitAsync), Policies.ManageIntake, "Submit a validated claim for investigation");
        Command(claims.MapPost("/{id:guid}/investigate", InvestigateAsync), Policies.StartInvestigation, "Start an investigation");
        Command(claims.MapPost("/{id:guid}/investigation/complete", CompleteInvestigationAsync), Policies.CompleteInvestigation, "Record findings and send the claim for a decision");
        Command(claims.MapPost("/{id:guid}/approve", ApproveAsync), Policies.Decide, "Approve a claim (large claims need two approvers)");
        Command(claims.MapPost("/{id:guid}/reject", RejectAsync), Policies.Decide, "Reject a claim");
        Command(claims.MapPost("/{id:guid}/dispute", DisputeAsync), Policies.ManageIntake, "Record that the customer disputes a rejection");
        Command(claims.MapPost("/{id:guid}/settle", SettleAsync), Policies.Settle, "Request payment (completes asynchronously)");
        Command(claims.MapPost("/{id:guid}/recoveries", RecordRecoveryAsync), Policies.Settle, "Record money recovered from a third party");
        return app;
    }

    private static void Command(RouteHandlerBuilder endpoint, string policy, string summary) => endpoint
        .RequireAuthorization(policy)
        .AddEndpointFilter<IdempotencyFilter>()
        .WithMetadata(new IdempotentCommandMetadata())
        .WithSummary(summary)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status412PreconditionFailed)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    private static async Task<Results<Ok<PagedResponse<ClaimSummaryResponse>>, ValidationProblem>> SearchAsync(
        IClaimQueries queries,
        IActorProvider actors,
        ClaimStatus? status,
        ClaimType? type,
        string? branchCode,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdTo,
        bool? overdue,
        [Description("createdAt, updatedAt, claimedAmount or slaDueAt. Prefix with - for descending.")] string? sort,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 20)
    {
        var errors = CheckPaging(page, pageSize);
        var descending = sort is null || sort.StartsWith('-');
        var sortBy = ClaimSortField.CreatedAt;
        if (sort is not null && (!Enum.TryParse(sort.TrimStart('-'), ignoreCase: true, out sortBy) || !Enum.IsDefined(sortBy) || char.IsAsciiDigit(sort.TrimStart('-')[0])))
        {
            errors["sort"] = ["Sort must be createdAt, updatedAt, claimedAmount or slaDueAt, with an optional leading minus sign."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // PostgreSQL's timestamptz accepts UTC only, and callers may send any offset.
        var search = new ClaimSearch(status, type, branchCode?.ToUpperInvariant(), createdFrom?.ToUniversalTime(), createdTo?.ToUniversalTime(), overdue, sortBy, descending, page, pageSize);
        var result = await queries.SearchAsync(search, actors.Current, cancellationToken);
        return TypedResults.Ok(PagedResponse.From(result, ClaimSummaryResponse.From));
    }

    private static async Task<Ok<ClaimResponse>> GetAsync(Guid id, IClaimQueries queries, IActorProvider actors, HttpContext http, CancellationToken cancellationToken)
    {
        var claim = await queries.GetAsync(id, actors.Current, cancellationToken);
        SetETag(http, claim.Revision);
        return TypedResults.Ok(ClaimResponse.From(claim));
    }

    private static async Task<Results<Ok<PagedResponse<HistoryEntryResponse>>, ValidationProblem>> HistoryAsync(
        Guid id, IClaimQueries queries, IActorProvider actors, CancellationToken cancellationToken, int page = 1, int pageSize = 50)
    {
        var errors = CheckPaging(page, pageSize);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await queries.GetHistoryAsync(id, actors.Current, page, pageSize, cancellationToken);
        return TypedResults.Ok(PagedResponse.From(result, HistoryEntryResponse.From));
    }

    private static async Task<Results<Ok<ClaimantResponse>, ValidationProblem>> ClaimantAsync(
        Guid id,
        IClaimQueries queries,
        IActorProvider actors,
        HttpContext http,
        [FromHeader(Name = "X-Access-Purpose")] string? purpose,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(purpose) || purpose.Length > 200)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["X-Access-Purpose"] = ["Say why you need this data, in at most 200 characters. The reason is stored in the access audit."] });
        }

        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(ClaimantResponse.From(await queries.GetClaimantAsync(id, actors.Current, purpose, cancellationToken)));
    }

    private static async Task<Created<ClaimStatusResponse>> RegisterAsync(RegisterClaimRequest request, RegisterClaim useCase, LinkGenerator links, HttpContext http, CancellationToken cancellationToken)
    {
        var claim = await useCase.ExecuteAsync(request.ToCommand(), cancellationToken);
        SetETag(http, claim.Revision);

        // Set now as well as by the result, so the idempotency filter can store it.
        var location = links.GetPathByName(GetClaimRoute, new { id = claim.Id })!;
        http.Response.Headers.Location = location;
        return TypedResults.Created(location, ClaimStatusResponse.From(claim));
    }

    private static Task<Ok<ClaimStatusResponse>> AttachEvidenceAsync(Guid id, AttachEvidenceRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.AttachEvidenceAsync(id, request.ToCommand(), revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> ValidateAsync(Guid id, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.ValidateAsync(id, revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> SubmitAsync(Guid id, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.SubmitAsync(id, revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> InvestigateAsync(Guid id, StartInvestigationRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.StartInvestigationAsync(id, request.InvestigatorId, revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> CompleteInvestigationAsync(Guid id, CompleteInvestigationRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.CompleteInvestigationAsync(id, request.ToCommand(), revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> ApproveAsync(Guid id, ApproveClaimRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.ApproveAsync(id, request.ToCommand(), revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> RejectAsync(Guid id, RejectClaimRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.RejectAsync(id, request.Reason, revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> DisputeAsync(Guid id, DisputeClaimRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.DisputeAsync(id, request.Reason, revision, cancellationToken));

    private static Task<Ok<ClaimStatusResponse>> RecordRecoveryAsync(Guid id, RecordRecoveryRequest request, ClaimCommands commands, HttpContext http, CancellationToken cancellationToken) =>
        RunAsync(http, revision => commands.RecordRecoveryAsync(id, request.ToCommand(), revision, cancellationToken));

    /// <summary>202, not 200: the payment has only been requested. Location points at the claim, where the outcome will appear.</summary>
    private static async Task<Accepted<ClaimStatusResponse>> SettleAsync(Guid id, ClaimCommands commands, LinkGenerator links, HttpContext http, CancellationToken cancellationToken)
    {
        var claim = await commands.RequestSettlementAsync(id, ReadIfMatch(http), cancellationToken);
        SetETag(http, claim.Revision);
        var location = links.GetPathByName(GetClaimRoute, new { id })!;
        http.Response.Headers.Location = location;
        return TypedResults.Accepted(location, ClaimStatusResponse.From(claim));
    }

    private static async Task<Ok<ClaimStatusResponse>> RunAsync(HttpContext http, Func<int?, Task<ClaimSnapshot>> command)
    {
        var claim = await command(ReadIfMatch(http));
        SetETag(http, claim.Revision);
        return TypedResults.Ok(ClaimStatusResponse.From(claim));
    }

    private static void SetETag(HttpContext http, int revision) => http.Response.Headers.ETag = $"\"{revision}\"";

    private static int? ReadIfMatch(HttpContext http)
    {
        var value = http.Request.Headers.IfMatch.ToString();
        if (value.Length == 0 || value == "*")
        {
            return null;
        }

        return int.TryParse(value.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            ? revision
            : throw new BadHttpRequestException("If-Match must be an ETag returned by this API.");
    }

    private static Dictionary<string, string[]> CheckPaging(int page, int pageSize)
    {
        var errors = new Dictionary<string, string[]>();
        if (page is < 1 or > 10_000)
        {
            errors["page"] = ["Page must be between 1 and 10000."];
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [$"Page size must be between 1 and {MaxPageSize}."];
        }

        return errors;
    }
}
