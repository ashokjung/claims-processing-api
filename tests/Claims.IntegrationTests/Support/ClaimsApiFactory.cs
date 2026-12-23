using Claims.Domain;
using Claims.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Claims.IntegrationTests.Support;

public sealed class ClaimsApiFactory(
    InfrastructureFixture infrastructure,
    bool workers = false,
    Action<IServiceCollection>? configureServices = null,
    Dictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    /// <summary>Controls the application's clock. Starts at the real time, so tokens stay valid.</summary>
    public AdjustableClock Clock { get; } = new();

    public ApiClient As(string user, string role, string branch = "LDN01") => new(CreateClient(), TestTokens.Create(user, role, branch));

    public ApiClient Processor(string branch = "LDN01") => As("processor-1", "CLAIMS_PROCESSOR", branch);

    public async Task<T> WithDbAsync<T>(Func<ClaimsDbContext, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ClaimsDbContext>());
    }

    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, Task<TResult>> work)
        where TService : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Claims", infrastructure.Postgres);
        builder.UseSetting("ConnectionStrings:Redis", string.Empty);
        builder.UseSetting("RabbitMq:Uri", infrastructure.RabbitMq);
        builder.UseSetting("RabbitMq:RetryDelays:0", "00:00:00.100");
        builder.UseSetting("RabbitMq:RetryDelays:1", "00:00:00.200");
        builder.UseSetting("Workers:Enabled", workers.ToString());
        builder.UseSetting("Auth:DevelopmentSigningKey", TestTokens.SigningKey);
        builder.UseSetting("PiiEncryption:ActiveKeyId", "test");
        builder.UseSetting("PiiEncryption:Keys:test", Convert.ToBase64String(new byte[32]));
        builder.UseSetting("RateLimit:PermitLimit", "100000");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        foreach (var (key, value) in settings ?? [])
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
            configureServices?.Invoke(services);
        });
    }
}

/// <summary>The system clock plus an offset, so tests can move time forward without waiting.</summary>
public sealed class AdjustableClock : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}

/// <summary>Shared assertions on persisted state.</summary>
internal static class DbExtensions
{
    public static ClaimId ToClaimId(this Guid id) => new(id);
}
