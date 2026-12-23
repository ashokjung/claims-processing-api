using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Claims.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Rules the database enforces by itself, whatever the application does. They are raw SQL because EF Core
    /// cannot express an index on a complex property or a trigger.
    /// </summary>
    public partial class AddIntegrityGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only one live claim per disputed transaction. A rejected claim does not block a new one.
            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX ux_claims_open_transaction ON claims.claims (transaction_reference) WHERE status <> 'Rejected';");

            // Audit tables are append-only.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION claims.reject_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '% is append-only', TG_TABLE_NAME USING ERRCODE = 'restrict_violation';
                END;
                $$;
                """);
            migrationBuilder.Sql(
                "CREATE TRIGGER trg_claim_history_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON claims.claim_history FOR EACH STATEMENT EXECUTE FUNCTION claims.reject_change();");
            migrationBuilder.Sql(
                "CREATE TRIGGER trg_access_audit_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON claims.access_audit FOR EACH STATEMENT EXECUTE FUNCTION claims.reject_change();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER trg_access_audit_append_only ON claims.access_audit;");
            migrationBuilder.Sql("DROP TRIGGER trg_claim_history_append_only ON claims.claim_history;");
            migrationBuilder.Sql("DROP FUNCTION claims.reject_change();");
            migrationBuilder.Sql("DROP INDEX claims.ux_claims_open_transaction;");
        }
    }
}
