using Claims.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Claims.IntegrationTests.Support;

[CollectionDefinition(Name)]
public sealed class IntegrationTestGroup : ICollectionFixture<InfrastructureFixture>
{
    public const string Name = "integration";
}

/// <summary>
/// Starts PostgreSQL, RabbitMQ and Redis once for the whole run and applies the real migrations. Set
/// CLAIMS_TEST_POSTGRES, CLAIMS_TEST_RABBITMQ and CLAIMS_TEST_REDIS to use servers that already run, for
/// example where Docker is not available. A new database is created either way.
/// </summary>
public sealed class InfrastructureFixture : IAsyncLifetime
{
    private readonly List<IAsyncDisposable> _containers = [];
    private ClaimsApiFactory? _api;

    public string Postgres { get; private set; } = null!;

    public string RabbitMq { get; private set; } = null!;

    public string Redis { get; private set; } = null!;

    /// <summary>The API with background workers switched off. Tests run the jobs themselves, so nothing depends on timing.</summary>
    public ClaimsApiFactory Api => _api ??= new ClaimsApiFactory(this);

    public async Task InitializeAsync()
    {
        var servers = await Task.WhenAll(StartPostgresAsync(), StartRabbitMqAsync(), StartRedisAsync());
        RabbitMq = servers[1];
        Redis = servers[2];

        // MigrateAsync creates the database when it does not exist yet.
        Postgres = new NpgsqlConnectionStringBuilder(servers[0]) { Database = $"claims_test_{Guid.NewGuid():N}" }.ConnectionString;
        await using var context = ClaimsDbContextFactory.CreateForMigrations(Postgres);
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        foreach (var container in _containers)
        {
            await container.DisposeAsync();
        }
    }

    private async Task<string> StartPostgresAsync()
    {
        if (Environment.GetEnvironmentVariable("CLAIMS_TEST_POSTGRES") is { Length: > 0 } existing)
        {
            return existing;
        }

        var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        lock (_containers)
        {
            _containers.Add(container);
        }

        await container.StartAsync();
        return container.GetConnectionString();
    }

    private async Task<string> StartRabbitMqAsync()
    {
        if (Environment.GetEnvironmentVariable("CLAIMS_TEST_RABBITMQ") is { Length: > 0 } existing)
        {
            return existing;
        }

        var container = new RabbitMqBuilder("rabbitmq:4-alpine").Build();
        lock (_containers)
        {
            _containers.Add(container);
        }

        await container.StartAsync();
        return container.GetConnectionString();
    }

    private async Task<string> StartRedisAsync()
    {
        if (Environment.GetEnvironmentVariable("CLAIMS_TEST_REDIS") is { Length: > 0 } existing)
        {
            return existing;
        }

        var container = new RedisBuilder("redis:8-alpine").Build();
        lock (_containers)
        {
            _containers.Add(container);
        }

        await container.StartAsync();
        return container.GetConnectionString();
    }
}
