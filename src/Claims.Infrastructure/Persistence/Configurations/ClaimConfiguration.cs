using System.Linq.Expressions;
using Claims.Domain;
using Claims.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Claims.Infrastructure.Persistence.Configurations;

internal sealed class ClaimConfiguration(IPiiProtector piiProtector) : IEntityTypeConfiguration<Claim>
{
    public const string OpenTransactionIndex = "ux_claims_open_transaction";
    private const int UserIdLength = 100;
    private const int EncryptedLength = 1000;

    public void Configure(EntityTypeBuilder<Claim> builder)
    {
        builder.ToTable("claims", t =>
        {
            t.HasCheckConstraint("ck_claims_claimed_amount", "claimed_amount > 0 AND claimed_amount <= transaction_amount");
            t.HasCheckConstraint("ck_claims_approved_amount", "approved_amount IS NULL OR (approved_amount > 0 AND approved_amount <= claimed_amount)");
        });
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").HasConversion(id => id.Value, value => new ClaimId(value)).ValueGeneratedNever();
        builder.Property(c => c.Reference).HasColumnName("reference").HasMaxLength(30);
        builder.Property(c => c.BranchCode).HasColumnName("branch_code").HasMaxLength(20);
        builder.Property(c => c.Type).HasColumnName("type");
        builder.Property(c => c.Segment).HasColumnName("segment");
        builder.Property(c => c.Status).HasColumnName("status");
        builder.Property(c => c.Description).HasColumnName("description").HasMaxLength(2000);
        builder.Property(c => c.AssignedInvestigatorId).HasColumnName("assigned_investigator_id").HasMaxLength(UserIdLength);
        builder.Property(c => c.CreatedBy).HasColumnName("created_by").HasMaxLength(UserIdLength);
        builder.Property(c => c.CreatedAt).HasColumnName("created_at");
        builder.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        builder.Property(c => c.SlaDueAt).HasColumnName("sla_due_at");
        builder.Property(c => c.EscalationLevel).HasColumnName("escalation_level");
        builder.Property(c => c.Revision).HasColumnName("revision").IsConcurrencyToken();
        builder.Ignore(c => c.DomainEvents);

        ConfigureMoney(builder.ComplexProperty(c => c.ClaimedAmount), "claimed");
        builder.ComplexProperty(c => c.ApprovedAmount, m =>
        {
            m.Property(x => x!.Amount).HasColumnName("approved_amount");
            m.Property(x => x!.Currency).HasColumnName("approved_currency").HasMaxLength(3);
        });
        builder.ComplexProperty(c => c.Transaction, t =>
        {
            t.Property(x => x.Reference).HasColumnName("transaction_reference").HasMaxLength(64);
            t.Property(x => x.PostedOn).HasColumnName("transaction_posted_on");
            ConfigureMoney(t.ComplexProperty(x => x.Amount), "transaction");
        });

        // Claimants are a table of their own so that database grants can restrict it separately from claims.
        builder.OwnsOne(c => c.Claimant, o =>
        {
            o.ToTable("claimants");
            o.WithOwner().HasForeignKey("claim_id");
            o.Property<ClaimId>("claim_id").HasColumnName("claim_id");
            o.Property(x => x.CustomerId).HasColumnName("customer_id").HasMaxLength(64);
            Encrypt(o.Property(x => x.FullName)).HasColumnName("full_name_encrypted");
            Encrypt(o.Property(x => x.Email)).HasColumnName("email_encrypted");
            Encrypt(o.Property(x => x.AccountNumber)).HasColumnName("account_number_encrypted");
            o.HasIndex(x => x.CustomerId).HasDatabaseName("ix_claimants_customer_id");
        });
        builder.Navigation(c => c.Claimant).IsRequired();

        builder.OwnsMany(c => c.Evidence, o =>
        {
            ConfigureChild(o, "evidence", x => x.Id);
            o.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(255);
            o.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(100);
            o.Property(x => x.SizeBytes).HasColumnName("size_bytes");
            o.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength();
            o.Property(x => x.StorageKey).HasColumnName("storage_key").HasMaxLength(500);
            o.Property(x => x.UploadedBy).HasColumnName("uploaded_by").HasMaxLength(UserIdLength);
            o.Property(x => x.UploadedAt).HasColumnName("uploaded_at");
            o.HasIndex("claim_id", nameof(EvidenceItem.Sha256)).IsUnique().HasDatabaseName("ux_evidence_claim_sha256");
        });

        builder.OwnsMany(c => c.Investigations, o =>
        {
            ConfigureChild(o, "investigations", x => x.Id);
            o.Property(x => x.Round).HasColumnName("round");
            o.Property(x => x.InvestigatorId).HasColumnName("investigator_id").HasMaxLength(UserIdLength);
            o.Property(x => x.StartedAt).HasColumnName("started_at");
            o.Property(x => x.CompletedAt).HasColumnName("completed_at");
            o.Property(x => x.Findings).HasColumnName("findings").HasMaxLength(4000);
            o.Property(x => x.Recommendation).HasColumnName("recommendation");
            o.HasIndex("claim_id", nameof(Investigation.Round)).IsUnique().HasDatabaseName("ux_investigations_claim_round");
        });

        builder.OwnsMany(c => c.Decisions, o =>
        {
            ConfigureChild(o, "decisions", x => x.Id);
            o.Property(x => x.Round).HasColumnName("round");
            o.Property(x => x.Outcome).HasColumnName("outcome");
            o.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(2000);
            o.Property(x => x.DecidedBy).HasColumnName("decided_by").HasMaxLength(UserIdLength);
            o.Property(x => x.DecidedAt).HasColumnName("decided_at");
            OwnMoney(o, x => x.ApprovedAmount, "approved");
            o.HasIndex("claim_id", nameof(Decision.Round), nameof(Decision.DecidedBy)).IsUnique().HasDatabaseName("ux_decisions_claim_round_user");
        });

        builder.OwnsMany(c => c.Settlements, o =>
        {
            ConfigureChild(o, "settlements", x => x.Id);
            o.Property(x => x.Status).HasColumnName("status");
            o.Property(x => x.RequestedBy).HasColumnName("requested_by").HasMaxLength(UserIdLength);
            o.Property(x => x.RequestedAt).HasColumnName("requested_at");
            o.Property(x => x.CompletedAt).HasColumnName("completed_at");
            o.Property(x => x.PaymentReference).HasColumnName("payment_reference").HasMaxLength(100);
            o.Property(x => x.FailureReason).HasColumnName("failure_reason").HasMaxLength(500);
            OwnMoney(o, x => x.Amount, string.Empty);
            o.HasIndex("claim_id").IsUnique().HasFilter("status <> 'Failed'").HasDatabaseName("ux_settlements_one_live_per_claim");
            o.HasIndex(x => x.RequestedAt).HasFilter("status = 'Requested'").HasDatabaseName("ix_settlements_requested");
        });

        builder.OwnsMany(c => c.Recoveries, o =>
        {
            ConfigureChild(o, "recoveries", x => x.Id);
            o.Property(x => x.Source).HasColumnName("source");
            o.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(100);
            o.Property(x => x.RecordedBy).HasColumnName("recorded_by").HasMaxLength(UserIdLength);
            o.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            OwnMoney(o, x => x.Amount, string.Empty);
            o.HasIndex("claim_id").HasDatabaseName("ix_recoveries_claim_id");
        });

        builder.OwnsMany(c => c.History, o =>
        {
            ConfigureChild(o, "claim_history", x => x.Id);
            o.Property(x => x.Revision).HasColumnName("revision");
            o.Property(x => x.Action).HasColumnName("action").HasMaxLength(60);
            o.Property(x => x.FromStatus).HasColumnName("from_status");
            o.Property(x => x.ToStatus).HasColumnName("to_status");
            o.Property(x => x.Actor).HasColumnName("actor").HasMaxLength(UserIdLength);
            o.Property(x => x.Note).HasColumnName("note").HasMaxLength(2000);
            o.Property(x => x.OccurredAt).HasColumnName("occurred_at");
            o.HasIndex("claim_id", nameof(ClaimHistoryEntry.Revision)).IsUnique().HasDatabaseName("ux_claim_history_claim_revision");
        });

        builder.HasIndex(c => c.Reference).IsUnique().HasDatabaseName("ux_claims_reference");
        builder.HasIndex(c => new { c.BranchCode, c.Status, c.CreatedAt }).HasDatabaseName("ix_claims_branch_status_created");
        builder.HasIndex(c => c.CreatedAt).HasDatabaseName("ix_claims_created_at");
        builder.HasIndex(c => c.AssignedInvestigatorId).HasDatabaseName("ix_claims_assigned_investigator");
        builder.HasIndex(c => c.SlaDueAt).HasFilter("sla_due_at IS NOT NULL").HasDatabaseName("ix_claims_sla_due_at");
    }

    private static void ConfigureMoney(ComplexPropertyBuilder<Money> money, string prefix)
    {
        money.Property(x => x.Amount).HasColumnName($"{prefix}_amount");
        money.Property(x => x.Currency).HasColumnName($"{prefix}_currency").HasMaxLength(3);
    }

    private static void ConfigureChild<TChild>(OwnedNavigationBuilder<Claim, TChild> child, string table, Expression<Func<TChild, object?>> key)
        where TChild : class
    {
        child.ToTable(table);
        child.WithOwner().HasForeignKey("claim_id");
        child.Property<ClaimId>("claim_id").HasColumnName("claim_id");
        child.HasKey(key);

        // Ids are created in the domain. Without this, EF would treat a new child with a set key as an update.
        child.Property(key).HasColumnName("id").ValueGeneratedNever();
        child.UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void OwnMoney<TChild>(OwnedNavigationBuilder<Claim, TChild> child, Expression<Func<TChild, Money?>> money, string prefix)
        where TChild : class
    {
        var column = prefix.Length == 0 ? string.Empty : $"{prefix}_";
        child.OwnsOne(money, m =>
        {
            m.Property(x => x.Amount).HasColumnName($"{column}amount");
            m.Property(x => x.Currency).HasColumnName($"{column}currency").HasMaxLength(3);
        });
    }

    private PropertyBuilder<string> Encrypt(PropertyBuilder<string> property) =>
        property.HasConversion(plain => piiProtector.Protect(plain), stored => piiProtector.Unprotect(stored)).HasMaxLength(EncryptedLength);
}
