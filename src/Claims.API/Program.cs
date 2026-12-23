using System.Text.Json.Serialization;
using Claims.API.Contracts.V1;
using Claims.API.Endpoints;
using Claims.API.Middleware;
using Claims.API.Observability;
using Claims.API.OpenApi;
using Claims.API.Security;
using Claims.Application;
using Claims.Infrastructure;
using Claims.Infrastructure.Persistence;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
if (args.Contains("--migrate"))
{
    // The migration job needs a connection string and nothing else: no keys, no broker, no identity provider.
    await using var db = ClaimsDbContextFactory.CreateForMigrations(builder.Configuration.GetConnectionString("Claims"));
    await db.Database.MigrateAsync();
    return;
}

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 256 * 1024;
});

builder.AddClaimsObservability();
builder.Services.AddClaimsApplication();
builder.Services.AddClaimsInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddClaimsSecurity(builder.Configuration, builder.Environment);
builder.Services.AddClaimsOpenApi(builder.Configuration.GetValue<bool>("Auth:Disabled"));
builder.Services.AddValidatorsFromAssemblyContaining<RegisterClaimValidator>();
builder.Services.AddExceptionHandler<ExceptionHandler>();
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
    context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.RequestServices.GetRequiredService<ICorrelationContext>().CorrelationId);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)));

// Always throw for unreadable requests, so that Development and Production answer in the same format.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

var app = builder.Build();
app.UseClaimsMetrics();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();

var openApiEnabled = app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment());
if (app.Environment.IsDevelopment() && openApiEnabled)
{
    // Before authentication, so that the page opens without a token.
    app.UseSwaggerUI(ui => ui.SwaggerEndpoint("/openapi/v1.json", "Claims Processing API v1"));
    app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();
}

app.UseAuthentication();
app.UseMiddleware<RateLimitMiddleware>();
app.UseAuthorization();

app.MapClaimsObservability();
app.MapClaimsV1();
if (openApiEnabled)
{
    app.MapOpenApi().AllowAnonymous();
}

await app.RunAsync();

/// <summary>Visible to WebApplicationFactory in the integration tests.</summary>
public partial class Program
{
    protected Program()
    {
    }
}
