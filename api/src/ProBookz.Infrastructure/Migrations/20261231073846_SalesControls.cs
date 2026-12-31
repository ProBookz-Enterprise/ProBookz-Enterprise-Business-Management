using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProBookz.Infrastructure.Migrations
{
    /// <summary>
    /// P04: bulk entry batches, earlier versions of edited documents, closed quotations, the employee of an invoice line, and two settings that start as before
    /// (credit warning only above the limit, one person may give both approvals). No amount and no status is changed.
    /// </summary>
    public partial class SalesControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "credit_warn_percent",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 100);

            migrationBuilder.AddColumn<bool>(
                name: "two_people",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "batch_id",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "closed_at",
                table: "invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_reason",
                table: "invoices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "beneficiary_id",
                table: "invoice_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "entry_batches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    no = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    original = table.Column<string>(type: "text", nullable: false),
                    received = table.Column<int>(type: "integer", nullable: false),
                    saved = table.Column<int>(type: "integer", nullable: false),
                    saved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    saved_by_name = table.Column<string>(type: "text", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archive_reason = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rows = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_entry_batches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "invoice_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    saved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    saved_by_name = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_versions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_records_tenant_id_batch_id",
                table: "records",
                columns: new[] { "tenant_id", "batch_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_tenant_id_entity_id",
                table: "audit_logs",
                columns: new[] { "tenant_id", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_entry_batches_tenant_id",
                table: "entry_batches",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_entry_batches_tenant_id_no",
                table: "entry_batches",
                columns: new[] { "tenant_id", "no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoice_versions_tenant_id",
                table: "invoice_versions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_versions_tenant_id_invoice_id_revision",
                table: "invoice_versions",
                columns: new[] { "tenant_id", "invoice_id", "revision" },
                unique: true);

            foreach (var t in new[] { "entry_batches", "invoice_versions" })
                migrationBuilder.Sql($"""
                    ALTER TABLE {t} ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE {t} FORCE ROW LEVEL SECURITY;
                    CREATE POLICY tenant_isolation ON {t}
                        USING (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid))
                        WITH CHECK (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid));
                    """);

            // an earlier version of a document is never changed; a batch can be archived but not deleted
            migrationBuilder.Sql("""
                CREATE FUNCTION keep_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'The history in % can not be changed or deleted.', TG_TABLE_NAME USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER keep_history BEFORE UPDATE OR DELETE OR TRUNCATE ON invoice_versions FOR EACH STATEMENT EXECUTE FUNCTION keep_history();
                CREATE TRIGGER keep_history BEFORE DELETE OR TRUNCATE ON entry_batches FOR EACH STATEMENT EXECUTE FUNCTION keep_history();
                """);

            // the invoice line now holds the employee too; take over what was set on the entries
            migrationBuilder.Sql("UPDATE invoice_lines l SET beneficiary_id = r.beneficiary_id FROM records r WHERE r.invoice_line_id = l.id AND r.tenant_id = l.tenant_id AND r.beneficiary_id IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // the version before P04 does not know closed quotations; there they are cancelled ones
            migrationBuilder.Sql("UPDATE invoices SET status = 'void', voided_at = closed_at WHERE status = 'closed';");

            migrationBuilder.DropTable(
                name: "entry_batches");

            migrationBuilder.DropTable(
                name: "invoice_versions");

            migrationBuilder.Sql("DROP FUNCTION keep_history();");

            migrationBuilder.DropIndex(
                name: "ix_records_tenant_id_batch_id",
                table: "records");

            migrationBuilder.DropIndex(
                name: "ix_audit_logs_tenant_id_entity_id",
                table: "audit_logs");

            migrationBuilder.DropColumn(
                name: "credit_warn_percent",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "two_people",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "batch_id",
                table: "records");

            migrationBuilder.DropColumn(
                name: "closed_at",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "status_reason",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "beneficiary_id",
                table: "invoice_lines");
        }
    }
}
