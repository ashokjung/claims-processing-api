using System.Text.RegularExpressions;
using Claims.Infrastructure.Persistence;

namespace Claims.API.Middleware;

/// <summary>
/// Accepts or creates X-Correlation-ID, returns it, and adds it to every log line and outbox message. Values
/// that do not match the pattern are replaced, which prevents log injection.
/// </summary>
public sealed partial class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var supplied = context.Request.Headers[HeaderName].ToString();
        var correlationId = Pattern().IsMatch(supplied) ? supplied : Guid.CreateVersion7().ToString("N");

        AsyncLocalCorrelationContext.Set(correlationId);

        // Set at the last moment, because the exception handler clears headers that were set earlier.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await next(context);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{8,64}$")]
    private static partial Regex Pattern();
}
