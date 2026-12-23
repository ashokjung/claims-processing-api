using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.Persistence;
using Claims.Infrastructure.Telemetry;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Claims.API.Observability;

public static class ObservabilitySetup
{
    private const string Ready = "ready";

    public static WebApplicationBuilder AddClaimsObservability(this WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment())
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(o =>
            {
                o.IncludeScopes = true;
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "O";
            });
        }

        var exportOtlp = !string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "claims-processing-api"))
            .WithTracing(tracing =>
            {
                // "Npgsql" is the driver's built-in ActivitySource, so database spans need no extra package.
                tracing.AddSource(ClaimsTelemetry.Name, "Npgsql")
                    .AddAspNetCoreInstrumentation(o => o.Filter = http => http.Request.Path.StartsWithSegments("/api"))
                    .AddHttpClientInstrumentation();
                if (exportOtlp)
                {
                    tracing.AddOtlpExporter();
                }
            })
            .WithMetrics(metrics => metrics
                .AddMeter(ClaimsTelemetry.Name, "Npgsql", "System.Runtime")
                .AddAspNetCoreInstrumentation()
                .AddPrometheusExporter());

        builder.Services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("postgres", tags: [Ready])
            .AddCheck<BrokerHealthCheck>("rabbitmq", tags: [Ready]);
        return builder;
    }

    public static WebApplication MapClaimsObservability(this WebApplication app)
    {
        // Liveness runs no checks on purpose. Restarting pods because a dependency is down only makes an outage worse.
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(Ready) }).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// Serves /metrics on the management port only, before authentication. The port is not exposed by the
    /// public Service or Ingress. Port 0 turns the port check off, for local runs.
    /// </summary>
    public static WebApplication UseClaimsMetrics(this WebApplication app)
    {
        var port = app.Configuration.GetValue("Observability:MetricsPort", 0);
        app.UseOpenTelemetryPrometheusScrapingEndpoint(context => context.Request.Path == "/metrics" && (port == 0 || context.Connection.LocalPort == port));
        return app;
    }
}

internal sealed class DatabaseHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ClaimsDbContext>().Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("PostgreSQL is not reachable.");
    }
}

/// <summary>Reports Degraded, which still counts as ready: the outbox stores messages until the broker is back.</summary>
internal sealed class BrokerHealthCheck(RabbitMqConnection connection) : IHealthCheck
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (connection.IsOpen)
        {
            return HealthCheckResult.Healthy();
        }

        try
        {
            await connection.GetAsync(cancellationToken).WaitAsync(Timeout, cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Degraded("RabbitMQ is not reachable. Messages are waiting in the outbox.", exception);
        }
    }
}
