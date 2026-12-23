using System.Globalization;
using Claims.Infrastructure.RateLimiting;
using Claims.Infrastructure.Telemetry;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Claims.API.Middleware;

/// <summary>Limits each authenticated user, or each address for anonymous calls. Probes and metrics are exempt.</summary>
public sealed class RateLimitMiddleware(RequestDelegate next, IRequestThrottle throttle, ClaimsTelemetry telemetry)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var user = context.User.FindFirst("sub")?.Value;
        var partition = user is null ? $"ip:{context.Connection.RemoteIpAddress}" : $"user:{user}";
        var decision = await throttle.AcquireAsync(partition, context.RequestAborted);
        if (decision.Allowed)
        {
            await next(context);
            return;
        }

        telemetry.Throttled();
        context.Response.Headers.RetryAfter = Math.Ceiling(Math.Max(1, decision.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        ProblemHttpResult problem = TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests", type: "https://claims.example/problems/rate-limited");
        await problem.ExecuteAsync(context);
    }
}
