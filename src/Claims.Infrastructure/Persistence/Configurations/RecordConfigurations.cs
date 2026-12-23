using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Claims.Infrastructure.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(m => m.RoutingKey).HasColumnName("routing_key").HasMaxLength(100);
        builder.Property(m => m.Payload).HasColumnName("payload").HasColumnType("jsonb");
        builder.Property(m => m.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(m => m.TraceParent).HasColumnName("trace_parent").HasMaxLength(60);
        builder.Property(m => m.OccurredAt).HasColumnName("occurred_at");
        builder.Property(m => m.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(m => m.PublishedAt).HasColumnName("published_at");
        builder.Property(m => m.Attempts).HasColumnName("attempts");
        builder.Property(m => m.LastError).HasColumnName("last_error").HasMaxLength(500);

        // A partial index stays small however many published rows the table keeps.
        builder.HasIndex(m => new { m.NextAttemptAt, m.Id }).HasFilter("published_at IS NULL").HasDatabaseName("ix_outbox_pending");
        builder.HasIndex(m => m.PublishedAt).HasFilter("published_at IS NOT NULL").HasDatabaseName("ix_outbox_published");
    }
}

internal sealed class InboxMessageConfiguration : IEntityTypeConfiguration<InboxMessage>
{
    public void Configure(EntityTypeBuilder<InboxMessage> builder)
    {
        builder.ToTable("inbox_messages");
        builder.HasKey(m => new { m.MessageId, m.Consumer });
        builder.Property(m => m.MessageId).HasColumnName("message_id");
        builder.Property(m => m.Consumer).HasColumnName("consumer").HasMaxLength(100);
        builder.Property(m => m.ProcessedAt).HasColumnName("processed_at");
        builder.HasIndex(m => m.ProcessedAt).HasDatabaseName("ix_inbox_processed_at");
    }
}

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_records");
        builder.HasKey(r => new { r.UserId, r.Key });
        builder.Property(r => r.UserId).HasColumnName("user_id").HasMaxLength(100);
        builder.Property(r => r.Key).HasColumnName("key").HasMaxLength(100);
        builder.Property(r => r.RequestHash).HasColumnName("request_hash").HasMaxLength(64);
        builder.Property(r => r.StatusCode).HasColumnName("status_code");
        builder.Property(r => r.ResponseBody).HasColumnName("response_body");
        builder.Property(r => r.Location).HasColumnName("location").HasMaxLength(200);
        builder.Property(r => r.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(r => r.CreatedAt).HasDatabaseName("ix_idempotency_created_at");
    }
}

internal sealed class AccessAuditRecordConfiguration : IEntityTypeConfiguration<AccessAuditRecord>
{
    public void Configure(EntityTypeBuilder<AccessAuditRecord> builder)
    {
        builder.ToTable("access_audit");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(r => r.ClaimId).HasColumnName("claim_id");
        builder.Property(r => r.UserId).HasColumnName("user_id").HasMaxLength(100);
        builder.Property(r => r.Action).HasColumnName("action").HasMaxLength(60);
        builder.Property(r => r.Purpose).HasColumnName("purpose").HasMaxLength(200);
        builder.Property(r => r.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(r => r.OccurredAt).HasColumnName("occurred_at");
        builder.HasIndex(r => new { r.ClaimId, r.OccurredAt }).HasDatabaseName("ix_access_audit_claim");
    }
}
