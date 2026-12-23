using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.RateLimiting;
using Claims.Infrastructure.Telemetry;
using Claims.IntegrationTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Claims.IntegrationTests;

/// <summary>Health, metrics, documentation, rate limits and startup safety.</summary>
[Collection(IntegrationTestGroup.Name)]
public sealed class PlatformTests(InfrastructureFixture infrastructure)
{
    [Fact]
    public async Task Health_endpoints_are_open_and_healthy()
    {
        using var client = infrastructure.Api.CreateClient();

        Assert.Equal("Healthy", await client.GetStringAsync(new Uri("/health/live", UriKind.Relative)));
        Assert.Equal("Healthy", await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative)));
    }

    [Fact]
    public async Task A_broker_outage_degrades_readiness_but_keeps_the_pod_in_service()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new() { ["RabbitMq:Uri"] = "amqp://guest:guest@localhost:1/" });
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_database_outage_fails_readiness_but_not_liveness()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new() { ["ConnectionStrings:Claims"] = "Host=localhost;Port=1;Database=x;Username=x;Password=x;Timeout=1" });
        using var client = api.CreateClient();

        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task An_unexpected_failure_returns_a_500_without_internal_details()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new() { ["ConnectionStrings:Claims"] = "Host=localhost;Port=1;Database=x;Username=x;Password=x;Timeout=1" });

        using var response = await api.Processor().Http.GetAsync(new Uri("/api/v1/claims", UriKind.Relative));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.InternalServerError, "server.error");
        var text = await response.Content.ReadAsStringAsync();
        Assert.NotNull(problem.CorrelationId);
        Assert.DoesNotContain("Npgsql", text, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metrics_include_the_custom_counters()
    {
        await using var api = new ClaimsApiFactory(infrastructure);
        await api.Processor().RegisterAsync();
        using var client = api.CreateClient();
        var uri = new Uri("/metrics", UriKind.Relative);

        await api.RunAsync<OutboxPublisher, int>(p => p.RunAsync(CancellationToken.None));

        var metrics = await client.GetStringAsync(uri);

        Assert.Contains("claims_domain_events_total", metrics, StringComparison.Ordinal);
        Assert.Contains("claims_outbox_pending", metrics, StringComparison.Ordinal);
        Assert.Contains("http_server_request_duration_seconds", metrics, StringComparison.Ordinal);
    }

    /// <summary>API-only pods must not report an outbox size. Otherwise the "worker is down" alert could never fire.</summary>
    [Fact]
    public void Outbox_size_is_reported_only_after_a_worker_has_measured_it()
    {
        using var services = new ServiceCollection().AddMetrics().AddSingleton<ClaimsTelemetry>().BuildServiceProvider();
        var telemetry = services.GetRequiredService<ClaimsTelemetry>();
        var factory = services.GetRequiredService<IMeterFactory>();
        var pending = new List<long>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => pending.Add(value));
        listener.Start();

        listener.RecordObservableInstruments();
        Assert.Empty(pending);

        telemetry.OutboxBacklog(7, TimeSpan.FromSeconds(3));
        listener.RecordObservableInstruments();
        Assert.Equal([7L], pending);
    }

    [Fact]
    public async Task Metrics_are_not_served_on_the_public_port()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new() { ["Observability:MetricsPort"] = "9090" });
        using var client = api.CreateClient();

        using var response = await client.GetAsync(new Uri("/metrics", UriKind.Relative));

        // Unknown paths need a sign-in like everything else, so the answer does not even reveal that metrics exist.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_security_headers_and_examples()
    {
        using var client = infrastructure.Api.CreateClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)));

        var register = document.RootElement.GetProperty("paths").GetProperty("/api/v1/claims").GetProperty("post");
        var headers = register.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString());
        Assert.Contains("Idempotency-Key", headers);
        Assert.Contains("If-Match", headers);
        Assert.Equal("LDN01", register.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("example").GetProperty("branchCode").GetString());
        Assert.True(register.GetProperty("security")[0].TryGetProperty("Bearer", out _));
        Assert.Equal("http", document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("type").GetString());
    }

    [Fact]
    public async Task The_home_page_leads_to_swagger_without_a_token()
    {
        using var client = infrastructure.Api.CreateClient();

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/swagger/index.html", response.RequestMessage!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task With_auth_disabled_no_token_is_needed_and_swagger_opens()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new() { ["Auth:Disabled"] = "true" });
        var client = new ApiClient(api.CreateClient(), token: null);

        using var search = await client.Http.GetAsync(new Uri("/api/v1/claims", UriKind.Relative));
        using var register = await client.PostAsync("/api/v1/claims", ApiClient.NewClaim());
        using var swagger = await client.Http.GetAsync(new Uri("/swagger/index.html", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Requests_over_the_limit_get_429_per_user(bool useRedis)
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new()
        {
            ["RateLimit:PermitLimit"] = "3",
            ["ConnectionStrings:Redis"] = useRedis ? infrastructure.Redis : string.Empty,
        });
        Assert.IsType(useRedis ? typeof(RedisRequestThrottle) : typeof(LocalRequestThrottle), api.Services.GetRequiredService<IRequestThrottle>());
        var busy = api.As($"busy-{Guid.NewGuid():N}", "AUDITOR");
        var uri = new Uri("/api/v1/claims?pageSize=1", UriKind.Relative);
        for (var i = 0; i < 3; i++)
        {
            using var allowed = await busy.Http.GetAsync(uri);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await busy.Http.GetAsync(uri);
        await refused.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);

        using var someoneElse = await api.As($"calm-{Guid.NewGuid():N}", "AUDITOR").Http.GetAsync(uri);
        Assert.Equal(HttpStatusCode.OK, someoneElse.StatusCode);
    }

    [Fact]
    public async Task A_redis_outage_falls_back_to_local_limits()
    {
        await using var api = new ClaimsApiFactory(infrastructure, settings: new()
        {
            ["RateLimit:PermitLimit"] = "1",
            ["ConnectionStrings:Redis"] = "localhost:1,connectTimeout=200,syncTimeout=200,asyncTimeout=200",
        });
        var client = api.As($"fallback-{Guid.NewGuid():N}", "AUDITOR");
        var uri = new Uri("/api/v1/claims?pageSize=1", UriKind.Relative);

        using var first = await client.Http.GetAsync(uri);
        using var second = await client.Http.GetAsync(uri);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Theory]
    [InlineData("Production", "Auth:Authority", "https://login.example", "simulated payment gateway")]
    [InlineData("Production", "Payments:AllowSimulated", "true", "Auth:Authority is required")]
    [InlineData("Staging", "Unused", "x", "Auth:Authority is required")]
    [InlineData("Staging", "Auth:Disabled", "true", "Auth:Disabled is accepted only in the Development")]
    public void Unsafe_configuration_stops_startup(string environment, string key, string value, string expected)
    {
        using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Claims", infrastructure.Postgres);
            builder.UseSetting("RabbitMq:Uri", infrastructure.RabbitMq);
            builder.UseSetting("Auth:DevelopmentSigningKey", TestTokens.SigningKey);
            builder.UseSetting(key, value);
        });

        var exception = Assert.ThrowsAny<Exception>(() => api.Services);

        Assert.Contains(expected, exception.ToString(), StringComparison.Ordinal);
    }
}
