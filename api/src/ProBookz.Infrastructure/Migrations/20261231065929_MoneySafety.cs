using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProBookz.Infrastructure.Migrations
{
    /// <summary>
    /// P03: answers of saved requests (no double saves), approval times, one invoice per quotation, customer details on documents. New columns start empty,
    /// so balances and reports stay the same. The row version is PostgreSQL's own xmin column and needs no change of the tables.
    /// </summary>
    public partial class MoneySafety : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "final_approved_at",
                table: "records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "final_approved_by",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "manager_approved_at",
                table: "records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "manager_approved_by",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "rejected_at",
                table: "records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rejected_by",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "bill_to_address",
                table: "invoices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "bill_to_name",
                table: "invoices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "bill_to_trn",
                table: "invoices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "quote_claim_id",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "revision",
                table: "invoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "saved_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    request = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    response = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_saved_requests", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_invoices_one_per_quotation",
                table: "invoices",
                columns: new[] { "tenant_id", "quote_claim_id" },
                unique: true,
                filter: "quote_claim_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_saved_requests_tenant_id",
                table: "saved_requests",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_saved_requests_tenant_id_created_at",
                table: "saved_requests",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_saved_requests_tenant_id_key",
                table: "saved_requests",
                columns: new[] { "tenant_id", "key" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE saved_requests ENABLE ROW LEVEL SECURITY;
                ALTER TABLE saved_requests FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON saved_requests
                    USING (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid))
                    WITH CHECK (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid));
                """);

            // the invoice that a converted quotation points to. Extra invoices of the same quotation (GAP-013) are left alone and stay visible.
            migrationBuilder.Sql("UPDATE invoices i SET quote_claim_id = q.id FROM invoices q WHERE q.converted_to_id = i.id AND q.tenant_id = i.tenant_id AND q.kind = 'quotation' AND i.from_quote_id = q.id;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "saved_requests");

            migrationBuilder.DropIndex(
                name: "ix_invoices_one_per_quotation",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "final_approved_at",
                table: "records");

            migrationBuilder.DropColumn(
                name: "final_approved_by",
                table: "records");

            migrationBuilder.DropColumn(
                name: "manager_approved_at",
                table: "records");

            migrationBuilder.DropColumn(
                name: "manager_approved_by",
                table: "records");

            migrationBuilder.DropColumn(
                name: "rejected_at",
                table: "records");

            migrationBuilder.DropColumn(
                name: "rejected_by",
                table: "records");

            migrationBuilder.DropColumn(
                name: "bill_to_address",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "bill_to_name",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "bill_to_trn",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "quote_claim_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "revision",
                table: "invoices");
        }
    }
}
