using Claims.Application.Messaging;
using Claims.Domain;
using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.Persistence.Configurations;
using Claims.Infrastructure.Security;
using Claims.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Persistence;

public sealed class ClaimsDbContext(
    DbContextOptions<ClaimsDbContext> options,
    IPiiProtector piiProtector,
    ICorrelationContext correlation,
    TimeProvider clock,
    ClaimsTelemetry telemetry) : DbContext(options)
{
    public const string Schema = "claims";

    public DbSet<Claim> Claims => Set<Claim>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<AccessAuditRecord> AccessAudit => Set<AccessAuditRecord>();

    /// <summary>
    /// Copies domain events into the outbox before saving, so the state change and its messages commit or roll
    /// back together. This is the whole outbox write side. There is no separate unit of work.
    /// </summary>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        foreach (var claim in ChangeTracker.Entries<Claim>().Select(e => e.Entity).ToList())
        {
            foreach (var domainEvent in claim.DequeueDomainEvents())
            {
                AddToOutbox(IntegrationEventMapper.Map(domainEvent), domainEvent.OccurredAt);
            }
        }

        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public void AddToOutbox(IntegrationEvent integrationEvent, DateTimeOffset occurredAt)
    {
        var message = MessageSerializer.ToOutbox(integrationEvent, occurredAt, clock.GetUtcNow(), correlation.CorrelationId);
        Outbox.Add(message);
        telemetry.EventSaved(message.RoutingKey);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new ClaimConfiguration(piiProtector));
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());
        modelBuilder.ApplyConfiguration(new AccessAuditRecordConfiguration());
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Enums are stored by name: readable in SQL, and safe if someone reorders the C# members.
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }
}
