using Claims.Application;
using Claims.Domain;
using Claims.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Claims.API.Middleware;

/// <summary>
/// Turns known exceptions into RFC 9457 problem details with a stable code. Unknown exceptions are logged in
/// full, and the client gets a generic 500 with a correlation id and no internal details.
/// </summary>
public sealed class ExceptionHandler(IProblemDetailsService problemDetails, ILogger<ExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = Map(exception);
        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled exception");
        }
        else
        {
            logger.LogInformation("Request refused with {Status}: {Code}", problem.Status, problem.Extensions["code"]);
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem });
    }

    private static ProblemDetails Map(Exception exception) => exception switch
    {
        ClaimValidationException e => WithViolations(Create(StatusCodes.Status422UnprocessableEntity, e.Code, "The claim did not pass validation", e.Message), e),
        InvalidClaimTransitionException e => Create(StatusCodes.Status409Conflict, e.Code, "Action not allowed in the current status", e.Message),
        DomainException e => Create(StatusCodes.Status422UnprocessableEntity, e.Code, "A business rule was not met", e.Message),
        ClaimNotFoundException => Create(StatusCodes.Status404NotFound, "claim.not_found", "Claim not found", "The claim does not exist or you do not have access to it."),
        AccessDeniedException e => Create(StatusCodes.Status403Forbidden, "access.denied", "Access denied", e.Message),
        DuplicateClaimException e => Create(StatusCodes.Status409Conflict, "claim.duplicate", "Duplicate claim", e.Message),
        ConcurrencyConflictException e => Create(StatusCodes.Status409Conflict, "claim.concurrency_conflict", "The claim has changed", e.Message),
        StaleRevisionException e => Create(StatusCodes.Status412PreconditionFailed, "claim.stale_revision", "The claim has changed", e.Message),
        IdempotencyKeyReusedException e => Create(StatusCodes.Status422UnprocessableEntity, "idempotency.key_reused", "Idempotency-Key already used", e.Message),
        BadHttpRequestException e => Create(e.StatusCode, "request.malformed", "Malformed request", "The request could not be read. Check the JSON body and parameters."),
        _ => Create(StatusCodes.Status500InternalServerError, "server.error", "Unexpected error", "Something went wrong. Quote the correlation id when you contact support."),
    };

    private static ProblemDetails Create(int status, string code, string title, string detail) => new()
    {
        Status = status,
        Title = title,
        Detail = detail,
        Type = $"https://claims.example/problems/{code}",
        Extensions = { ["code"] = code },
    };

    private static ProblemDetails WithViolations(ProblemDetails problem, ClaimValidationException exception)
    {
        problem.Extensions["violations"] = exception.Violations;
        return problem;
    }
}
