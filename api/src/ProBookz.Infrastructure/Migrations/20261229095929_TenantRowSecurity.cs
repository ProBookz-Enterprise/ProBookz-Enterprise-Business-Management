using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProBookz.Infrastructure.Migrations
{
    /// <summary>
    /// 1. users.session_version: a password change ends every open session.
    /// 2. Row-level security: PostgreSQL itself hides rows of other businesses. The API sets app.tenant_id on every connection
    ///    (TenantSessionInterceptor). FORCE is needed because the API login usually owns the tables. A superuser or BYPASSRLS login skips it.
    /// 3. The audit log can only be added to.
    /// Existing rows are not changed.
    /// A new table with a tenant_id needs its own policy in its own migration; the test Every_tenant_table_has_a_policy fails without it.
    /// </summary>
    public partial class TenantRowSecurity : Migration
    {
        // Not here on purpose, because they are needed before a business is chosen: tenants, users, memberships, invitations,
        // refresh_tokens, password_resets.
        private static readonly string[] Tables =
        [
            "adjustments", "agents", "attendance", "audit_logs", "bank_lines", "bills", "card_statements", "cash_books", "cheques_in", "cheques_out",
            "companies", "company_employees", "customers", "departments", "enquiries", "entity_documents", "expenses", "files", "hub_contacts",
            "hub_services", "invoice_lines", "invoices", "leave", "loan_details", "number_series", "office_documents", "owners", "packages",
            "payment_allocations", "payments", "payroll_lines", "payroll_runs", "reconciliations", "records", "referral_groups", "reminders", "renewals",
            "rents", "settings", "staff", "staff_reminders", "tracked_documents", "vat_returns",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(name: "session_version", table: "users", type: "integer", nullable: false, defaultValue: 0);

            foreach (var t in Tables)
                migrationBuilder.Sql($"""
                    ALTER TABLE {t} ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE {t} FORCE ROW LEVEL SECURITY;
                    CREATE POLICY tenant_isolation ON {t}
                        USING (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid))
                        WITH CHECK (tenant_id = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid));
                    """);

            // the super admin's business list counts entries per business
            migrationBuilder.Sql("CREATE POLICY platform_read ON records FOR SELECT USING ((SELECT current_setting('app.platform_read', true)) = 'on');");

            migrationBuilder.Sql("""
                CREATE FUNCTION audit_logs_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'The audit log can only be added to.' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER audit_logs_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON audit_logs
                    FOR EACH STATEMENT EXECUTE FUNCTION audit_logs_append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER audit_logs_append_only ON audit_logs; DROP FUNCTION audit_logs_append_only(); DROP POLICY platform_read ON records;");
            foreach (var t in Tables)
                migrationBuilder.Sql($"DROP POLICY tenant_isolation ON {t}; ALTER TABLE {t} NO FORCE ROW LEVEL SECURITY; ALTER TABLE {t} DISABLE ROW LEVEL SECURITY;");
            migrationBuilder.DropColumn(name: "session_version", table: "users");
        }
    }
}
