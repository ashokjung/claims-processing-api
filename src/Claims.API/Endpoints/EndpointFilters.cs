using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Claims.API.Contracts.V1;
using Claims.Application.Security;
using Claims.Infrastructure.Persistence;
using FluentValidation;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;

namespace Claims.API.Endpoints;

/// <summary>Runs the FluentValidation validator for the request body, if there is one.</summary>
public sealed class ValidationFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        foreach (var body in context.Arguments.OfType<IRequestBody>())
        {
            var validator = (IValidator)context.HttpContext.RequestServices.GetRequiredService(typeof(IValidator<>).MakeGenericType(body.GetType()));
            var result = await validator.ValidateAsync(new ValidationContext<object>(body), context.HttpContext.RequestAborted);
            if (!result.IsValid)
            {
                return TypedResults.ValidationProblem(
                    result.ToDictionary(),
                    title: "The request is not valid",
                    type: "https://claims.example/problems/request.invalid",
                    extensions: new Dictionary<string, object?> { ["code"] = "request.invalid" });
            }
        }

        return await next(context);
    }
}

/// <summary>Marks endpoints that need an Idempotency-Key, so that OpenAPI can document the header.</summary>
public sealed class IdempotentCommandMetadata;

/// <summary>
/// Makes a command safe to retry. The stored response and the command's own changes commit in one transaction,
/// so a retry never sees "in progress" or a half-finished result. Only successful responses are stored.
/// </summary>
public sealed class IdempotencyFilter(IdempotencyStore store, IActorProvider actors, IOptions<JsonOptions> json) : IEndpointFilter
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeaderName = "Idempotency-Replayed";
    private const int MaxKeyLength = 100;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var key = http.Request.Headers[HeaderName].ToString();
        if (key.Length is < 8 or > MaxKeyLength || key.Any(c => c is < '!' or > '~'))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Idempotency-Key required",
                detail: $"Send an {HeaderName} header of 8 to {MaxKeyLength} printable characters. A new UUID for each logical request works well.",
                type: "https://claims.example/problems/idempotency.key_required",
                extensions: new Dictionary<string, object?> { ["code"] = "idempotency.key_required" });
        }

        var userId = actors.Current.UserId;
        var stored = await store.BeginAsync(userId, key, Hash(context), http.RequestAborted);
        if (stored is not null)
        {
            http.Response.Headers[ReplayedHeaderName] = "true";
            return Replay(http, stored);
        }

        var result = await next(context);
        if (result is not IStatusCodeHttpResult { StatusCode: >= 200 and < 300 } success)
        {
            return result;
        }

        var body = result is IValueHttpResult { Value: { } value } ? JsonSerializer.Serialize(value, value.GetType(), json.Value.SerializerOptions) : null;

        // Not cancellable: once the command has run, a client disconnect must not decide whether it commits.
        await store.CompleteAsync(userId, key, new StoredResponse(success.StatusCode!.Value, body, http.Response.Headers.Location), CancellationToken.None);
        return result;
    }

    private static IResult Replay(HttpContext http, StoredResponse stored)
    {
        if (stored.Location is not null)
        {
            http.Response.Headers.Location = stored.Location;
        }

        if (stored.Body is null)
        {
            return TypedResults.StatusCode(stored.StatusCode);
        }

        using var document = JsonDocument.Parse(stored.Body);
        if (document.RootElement.TryGetProperty("revision", out var revision))
        {
            http.Response.Headers.ETag = $"\"{revision.GetInt32()}\"";
        }

        return TypedResults.Text(stored.Body, "application/json", Encoding.UTF8, stored.StatusCode);
    }

    private string Hash(EndpointFilterInvocationContext context)
    {
        var request = context.HttpContext.Request;
        var text = new StringBuilder(request.Method).Append(' ').Append(request.Path);
        foreach (var body in context.Arguments.OfType<IRequestBody>())
        {
            text.Append('\n').Append(JsonSerializer.Serialize(body, body.GetType(), json.Value.SerializerOptions));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
