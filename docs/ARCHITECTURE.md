# ProBookz SaaS — React + .NET rebuild

A new, separate product. The current probookz.net (Next.js + Supabase) stays untouched and keeps running.
The rules and calculations come from the current app and the offline edition
(`al-wafi-platform/offline/full-src/2-core.js` is the reference for every formula).

## Decisions

| Topic | Choice |
|---|---|
| Frontend | React 19 + TypeScript + Vite — no other runtime packages (own small hash router, `useApi` hook, forms and tables in `src/lib.tsx` and `src/ui.tsx`) |
| Backend | ASP.NET Core 10 (LTS) Web API, C# |
| Database | PostgreSQL 17, EF Core 10 (Npgsql), code-first migrations |
| Hosting | Azure: App Service (API), Static Web Apps (React), Azure Database for PostgreSQL Flexible Server, Blob Storage (files), Key Vault (secrets) |
| Billing | Manual for now: super admin activates a company and sets its plan and expiry after bank transfer. Stripe can be added later behind the same `Subscription` table. |
| Scope of version 1 | Full ProBookz — all modules — before launch |

## Solution layout

```
probookz-saas/
  api/
    ProBookz.Api/            controllers (minimal APIs grouped by module), auth, middleware
    ProBookz.Application/    use cases, validation, ledger calculations (pure C#, unit-tested)
    ProBookz.Domain/         entities, enums, value objects
    ProBookz.Infrastructure/ EF Core DbContext, migrations, PostgreSQL, Blob storage, email
    ProBookz.Tests/          xUnit: ledger maths, tenant isolation, API tests
  web/                       React app (Vite)
    src/modules/<module>/    pages, forms, API hooks per module
    src/components/          table, money, date, forms, print layouts
  docs/
```

## SaaS model

- **Tenant = a business (company).** Every business table has `TenantId`. EF Core global query filters add
  `WHERE TenantId = current tenant` to every query; PostgreSQL row-level security is a second guard.
- **Users** sign up, create a business (trial), and invite staff by email. One user can belong to several businesses.
- **Roles per business:** Owner, Manager, CFO (final approval), Accountant, Staff, PRO. Permissions are checked in the API, never only in the UI.
- **Plans:** Basic and Full. A plan is a list of enabled modules; the API refuses calls to modules not in the plan.
- **Super admin** (you): list businesses, activate/extend/suspend, change plan, see usage. Manual billing lives here.
- **Audit log:** who created/changed/deleted every money record.
- **Numbering** (INV, QUO, PAY, BILL, ADJ, ENQ) per business, with row locks so two users never get the same number.

## Modules (same as the offline Full edition)

| Group | Modules |
|---|---|
| Overview | Dashboard & alerts, My reminders, My leave, Business Hub |
| Sales | Enquiries, Quotations, Invoices (VAT inclusive/exclusive, packages, credit limits) |
| Daily work | Quick entry, Bulk entry, Work items (typing-centre board), Data pool + approvals |
| Customers | Customer portal (real logins/private links online), Companies & employees with documents, Expiry reports, Document tracker |
| Money | Payments & allocations, Receipts, Expenses (input VAT), Credit cards & statements, Reconciliation & adjustments, Bank statement import/matching, Loans |
| Reports | Customers, Agents, Cash book, Staff, Profit & loss, VAT returns, Staff commission (referral groups) |
| Office | Licences & renewals, Rent contracts, Recurring bills, Cheques in/out, HR (staff file, leave, attendance, payroll, WPS SIF, payslips, gratuity), Staff reminders, Partners |
| Manage | Lists & openings, Departments, Settings, Data export/import, Users & roles, Subscription |

## Core tables (PostgreSQL)

tenants, subscriptions, users, memberships (user × tenant × role), invitations, audit_log, number_series,
settings, staff, departments, agents, customers, cash_books, owners, packages, package_steps,
records (entries + invoice lines), invoices, invoice_lines, payments, payment_allocations, expenses,
adjustments, reconciliations, enquiries, companies, company_employees, documents, tracked_documents, tracked_moves,
card_statements, loan_details, bank_lines, cheques_in, cheques_out, office_documents, renewals, rents, bills,
leave, attendance, payroll_runs, payroll_lines, reminders, staff_reminders, staff_reminder_replies,
referral_groups, referral_group_customers, vat_returns, hub_services, hub_contacts, files.

Money is `numeric(14,2)`, dates are `date`, timestamps `timestamptz`. Soft-delete for money records.

## Ledger rules (ported unchanged)

- profit = agent commission − customer discount − agent fee + service charge; invoice lines count only when work is completed
- customer total = (customer-card ? 0 : govt fee) − discount + service charge + VAT
- cash book balance with liability sign for credit cards and loans; card opening owed = limit − available
- customer balance and oldest-first allocation; agent payable/receivable three-case table (normal / agent card deferred / agent card deducted)
- P&L = recognised profit − referral commission − expenses (amount + advance recovered − VAT)
- VAT by quarter; HR: day rate = gross / 30, overtime on basic, leave accrual, gratuity 21/30 days capped at 2 years' basic
- loans on reducing balance; card status from the latest statement

These live in `ProBookz.Application/Ledger` as pure functions with unit tests that reuse the offline demo
figures as expected values (e.g. Al Noor 1,992.50; Amer payable 2,200; ADCB Visa owed 4,050).

## API conventions

REST under `/api/v1/{module}`; JSON; JWT access token (15 min) + refresh token (httpOnly cookie);
paging, filtering and sorting on every list; validation errors as RFC 7807 problem details;
OpenAPI spec generates the typed React client.

## Build stages (all delivered before launch)

1. Foundation — repo, solution, DB, auth, tenants, roles, plans, super admin, settings, lists & openings
2. Sales & daily work — invoices, quotations, quick/bulk entry, work items, data pool, approvals
3. Money — payments, expenses, cards, reconciliation, statements, loans
4. Customers — companies, employees, documents, expiry, tracker, portal
5. Reports — all seven reports + print/PDF + Excel export
6. Office & HR — office, cheques, HR, payroll, WPS, partners, reminders, hub
7. Hardening — audit log, tenant-isolation tests, backups, Azure deployment, data import from the offline JSON backup
