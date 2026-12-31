using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProBookz.Infrastructure.Migrations
{
    /// <summary>
    /// P02: customer groups, PRO people, service list and rules, opening balance batches, settings history. Only new tables and new empty columns:
    /// existing rows keep their values, so balances and reports stay the same.
    /// </summary>
    public partial class MasterDataAndOpenings : Migration
    {
        private static readonly string[] NewTables = ["customer_groups", "opening_batches", "representatives", "service_items", "service_rules", "settings_revisions"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "next_settings_on",
                table: "tenants",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "auto_rules",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "opening_date",
                table: "settings",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "representative_id",
                table: "referral_groups",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "agent_settlement",
                table: "records",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "beneficiary_id",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "representative_id",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rule_snapshot",
                table: "records",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "service_item_id",
                table: "records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "archive_reason",
                table: "owners",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "owners",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "settings_version",
                table: "invoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "archive_reason",
                table: "customers",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "group_id",
                table: "customers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "archive_reason",
                table: "company_employees",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "company_employees",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "archive_reason",
                table: "companies",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "companies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "archive_reason",
                table: "cash_books",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "cash_books",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "archive_reason",
                table: "agents",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "customer_groups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    note = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_groups", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "opening_batches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    opening_date = table.Column<DateOnly>(type: "date", nullable: false),
                    hash = table.Column<string>(type: "text", nullable: false),
                    accounts = table.Column<int>(type: "integer", nullable: false),
                    owes_us = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    we_owe = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    cash = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    capital = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    saved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    saved_by_name = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rows = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_batches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "representatives",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    phone = table.Column<string>(type: "text", nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    is_pro = table.Column<bool>(type: "boolean", nullable: false),
                    is_referrer = table.Column<bool>(type: "boolean", nullable: false),
                    company_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    customer_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    note = table.Column<string>(type: "text", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archive_reason = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_representatives", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "service_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    category = table.Column<string>(type: "text", nullable: false),
                    aliases = table.Column<List<string>>(type: "text[]", nullable: false),
                    note = table.Column<string>(type: "text", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archive_reason = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_items", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "service_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    service_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    commission = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    agent_fee = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    service_charge = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    discount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    from_amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    target_service_id = table.Column<Guid>(type: "uuid", nullable: true),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "settings_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    changes = table.Column<string>(type: "jsonb", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    proposed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_note = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settings_revisions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_customer_groups_tenant_id",
                table: "customer_groups",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_opening_batches_tenant_id",
                table: "opening_batches",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_opening_batches_tenant_id_hash",
                table: "opening_batches",
                columns: new[] { "tenant_id", "hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_representatives_tenant_id",
                table: "representatives",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_items_tenant_id",
                table: "service_items",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_rules_one_approved",
                table: "service_rules",
                columns: new[] { "tenant_id", "kind", "service_item_id", "agent_id", "customer_id", "group_id", "from_amount", "effective_from" },
                unique: true,
                filter: "status = 'approved'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_service_rules_tenant_id",
                table: "service_rules",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_settings_revisions_tenant_id",
                table: "settings_revisions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_settings_revisions_tenant_id_version",
                table: "settings_revisions",
                columns: new[] { "tenant_id", "version" },
                unique: true,
                filter: "version > 0");

            foreach (var t in NewTables)
                migrationBuilder.Sql($"""
                    ALTER TABLE {t} ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE {t} FORCE ROW LEVEL SECURITY;
                    CREATE POLICY tenant_isolation ON {t}
                        USING (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid))
                        WITH CHECK (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid));
                    """);

            // the opening log can only be added to, like the audit log
            migrationBuilder.Sql("""
                CREATE FUNCTION opening_batches_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'The opening balance log can only be added to.' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER opening_batches_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON opening_batches
                    FOR EACH STATEMENT EXECUTE FUNCTION opening_batches_append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_groups");

            migrationBuilder.DropTable(
                name: "opening_batches");

            migrationBuilder.DropTable(
                name: "representatives");

            migrationBuilder.DropTable(
                name: "service_items");

            migrationBuilder.DropTable(
                name: "service_rules");

            migrationBuilder.DropTable(
                name: "settings_revisions");

            migrationBuilder.DropColumn(
                name: "next_settings_on",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "auto_rules",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "opening_date",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "version",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "representative_id",
                table: "referral_groups");

            migrationBuilder.DropColumn(
                name: "agent_settlement",
                table: "records");

            migrationBuilder.DropColumn(
                name: "beneficiary_id",
                table: "records");

            migrationBuilder.DropColumn(
                name: "representative_id",
                table: "records");

            migrationBuilder.DropColumn(
                name: "rule_snapshot",
                table: "records");

            migrationBuilder.DropColumn(
                name: "service_item_id",
                table: "records");

            migrationBuilder.DropColumn(
                name: "archive_reason",
                table: "owners");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "owners");

            migrationBuilder.DropColumn(
                name: "settings_version",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "archive_reason",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "group_id",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "archive_reason",
                table: "company_employees");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "company_employees");

            migrationBuilder.DropColumn(
                name: "archive_reason",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "archive_reason",
                table: "cash_books");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "cash_books");

            migrationBuilder.DropColumn(
                name: "archive_reason",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "agents");
            migrationBuilder.Sql("DROP FUNCTION opening_batches_append_only();"); // the trigger and the policies went with their tables
        }
    }
}
