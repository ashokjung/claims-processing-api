using System.Diagnostics.Metrics;
using Claims.Infrastructure.Security;
using Claims.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Claims.Infrastructure.Persistence;

/// <summary>Creates a context for schema work: "dotnet ef" at design time and the --migrate job at deploy time.</summary>
public sealed class ClaimsDbContextFactory : IDesignTimeDbContextFactory<ClaimsDbContext>
{
    public ClaimsDbContext CreateDbContext(string[] args) =>
        CreateForMigrations(Environment.GetEnvironmentVariable("ConnectionStrings__Claims") ?? "Host=localhost;Database=claims");

    public static ClaimsDbContext CreateForMigrations(string? connectionString)
    {
        if (string.IsNullOrEmpty(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:Claims is required.");
        }

        var options = new DbContextOptionsBuilder<ClaimsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", ClaimsDbContext.Schema))
            .Options;
        return new ClaimsDbContext(options, new NoDataAccess(), new AsyncLocalCorrelationContext(), TimeProvider.System, new ClaimsTelemetry(new PlainMeterFactory()));
    }

    /// <summary>Migrations change the schema and never read personal data, so they get no key.</summary>
    private sealed class NoDataAccess : IPiiProtector
    {
        public string Protect(string plaintext) => throw new NotSupportedException("The migration context has no encryption key.");

        public string Unprotect(string protectedValue) => throw new NotSupportedException("The migration context has no encryption key.");
    }

    private sealed class PlainMeterFactory : IMeterFactory
    {
        public Meter Create(MeterOptions options) => new(options);

        public void Dispose()
        {
        }
    }
}
