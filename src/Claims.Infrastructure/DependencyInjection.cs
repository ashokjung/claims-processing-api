using Claims.Application;
using Claims.Application.Queries;
using Claims.Application.Settlements;
using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.Payments;
using Claims.Infrastructure.Persistence;
using Claims.Infrastructure.RateLimiting;
using Claims.Infrastructure.Security;
using Claims.Infrastructure.Telemetry;
using Claims.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Claims.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddClaimsInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddMetrics();
        services.AddSingleton<ClaimsTelemetry>();
        services.AddSingleton<ICorrelationContext, AsyncLocalCorrelationContext>();
        AddPersistence(services, configuration);
        AddMessaging(services, configuration);
        AddRateLimiting(services, configuration);
        AddPayments(services, configuration, environment);

        if (configuration.GetValue("Workers:Enabled", true))
        {
            AddWorkers(services);
        }

        return services;
    }

    private static void AddPersistence(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PiiEncryptionOptions>(configuration.GetSection(PiiEncryptionOptions.Section));
        services.AddSingleton<IPiiProtector, AesGcmPiiProtector>();

        // Connection-level retries are deliberately off. The idempotency transaction spans the whole command, and
        // clients retry safely with the same Idempotency-Key.
        services.AddDbContext<ClaimsDbContext>((_, options) => options.UseNpgsql(
            configuration.GetConnectionString("Claims") ?? throw new InvalidOperationException("ConnectionStrings:Claims is required."),
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", ClaimsDbContext.Schema)));
        services.AddScoped<IClaimRepository, ClaimRepository>();
        services.AddScoped<IClaimQueries, ClaimQueries>();
        services.AddScoped<IdempotencyStore>();
    }

    private static void AddMessaging(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.Section))
            .Validate(o => o.Uri is not null, "RabbitMq:Uri is required.")
            .ValidateOnStart();
        services.AddSingleton<RabbitMqConnection>();
        services.AddScoped<OutboxPublisher>();
        services.AddScoped<SettlementMessageHandler>();
        services.AddScoped<SlaEscalationJob>();
        services.AddScoped<SettlementReconciliationJob>();
        services.AddScoped<RetentionJob>();
    }

    private static void AddRateLimiting(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RateLimitOptions>()
            .Bind(configuration.GetSection(RateLimitOptions.Section))
            .Validate(o => o.PermitLimit > 0 && o.Window > TimeSpan.Zero, "RateLimit values must be positive.")
            .ValidateOnStart();
        services.AddSingleton<LocalRequestThrottle>();

        if (configuration.GetConnectionString("Redis") is { Length: > 0 } redis)
        {
            services.AddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redis);
                options.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(options);
            });
            services.AddSingleton<IRequestThrottle, RedisRequestThrottle>();
        }
        else
        {
            services.AddSingleton<IRequestThrottle>(provider => provider.GetRequiredService<LocalRequestThrottle>());
        }
    }

    private static void AddPayments(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        if (environment.IsProduction() && !configuration.GetValue<bool>("Payments:AllowSimulated"))
        {
            throw new InvalidOperationException("Only the simulated payment gateway is available. Register a real IPaymentGateway before running in Production.");
        }

        services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();
    }

    private static void AddWorkers(IServiceCollection services)
    {
        AddPeriodic<OutboxPublisher>(services, TimeSpan.FromSeconds(1));
        AddPeriodic<SlaEscalationJob>(services, TimeSpan.FromMinutes(5));
        AddPeriodic<SettlementReconciliationJob>(services, SettlementReconciliationJob.StuckAfter);
        AddPeriodic<RetentionJob>(services, TimeSpan.FromHours(6));
        services.AddHostedService<SettlementConsumer>();
    }

    private static void AddPeriodic<TJob>(IServiceCollection services, TimeSpan interval)
        where TJob : IPeriodicJob
    {
        services.AddSingleton(new WorkerSchedule<TJob>(interval));
        services.AddHostedService<PeriodicWorker<TJob>>();
    }
}
