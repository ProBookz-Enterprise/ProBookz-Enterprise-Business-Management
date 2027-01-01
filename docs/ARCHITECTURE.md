# ProBookz SaaS — React + .NET rebuild

A new, separate product. The current probookz.net (Next.js + Supabase) stays untouched and keeps running.
This file separates what is **built** from what is **planned**. The open points are in the gap register.
The rules and calculations come from the current app and the offline edition
(`al-wafi-platform/offline/full-src/2-core.js` is the reference for every formula).

## Decisions

| Topic | Choice |
|---|---|
| Frontend | React 19 + TypeScript + Vite — no other runtime packages (own small hash router, `useApi` hook, forms and tables in `src/lib.tsx` and `src/ui.tsx`) |
| Backend | ASP.NET Core 10 (LTS) Web API, C# |
| Database | PostgreSQL 17, EF Core 10 (Npgsql), code-first migrations |
| Hosting | Azure: App Service (API), Static Web Apps (React), Azure Database for PostgreSQL Flexible Server, Key Vault (secrets). Files are in PostgreSQL today; Blob Storage is planned |
| Billing | Manual for now: super admin activates a company and sets its plan and expiry after bank transfer. Plan, status and dates are columns of `tenants`; there is no subscriptions table. |
| Scope of version 1 | Full ProBookz — all modules — before launch |

## Solution layout

```
probookz-saas/
  api/
    src/ProBookz.Api/            minimal APIs per module (Features), sign-in and session check (Auth); invoice and money rules are still here (GAP-029)
    src/ProBookz.Application/    ledger, VAT and HR calculations (pure C#, unit-tested)
    src/ProBookz.Domain/         entities, roles, plans
    src/ProBookz.Infrastructure/ EF Core DbContext, reference guard, row-security session, migrations
    tests/ProBookz.Tests/        xUnit: ledger maths, access, business separation, row security
  web/                           React app (Vite)
    src/pages/                   screens, one file per area
    src/nav.ts, Palette.tsx      menu (eight business groups), page rules, search and New
    src/styles.css, icons.tsx    colours, spacing, tables, forms, print; the icons of the menu
    src/i18n.ts, locales/        texts, numbers and dates
    src/ui.tsx, lib.tsx, api.ts  tables, forms, hooks, API client
  docs/
```

## SaaS model

- **Tenant = a business (company).** Every business table has `TenantId`. EF Core global query filters add
  `WHERE TenantId = current tenant` to every query; PostgreSQL row-level security is a second guard (migration `TenantRowSecurity`).
  The API sets `app.tenant_id` on each connection. Not covered, because they are read before a business is chosen: tenants, users, memberships, invitations, refresh_tokens, password_resets.
- **Users** sign up, create a business (trial), and invite staff by email. One user can belong to several businesses.
- **Roles per business:** Owner, Manager, CFO (final approval), Accountant, Staff, PRO. Permissions are checked in the API, never only in the UI. The session check reads user, membership, role and plan from the database on every request; the token only says who and which business.
- **Plans:** Basic and Full. A plan is a list of enabled modules; the API refuses calls to modules not in the plan.
- **Super admin** (you): list businesses, activate/extend/suspend, change plan, see usage. Manual billing lives here.
- **Approved entries:** while a business uses approvals, the final approval locks an entry for everybody; the owner or CFO reopens it with a reason, or rejects it. After the first approval only a manager, the owner or the CFO may change it, and a change of its facts cancels the approval. An invoice follows its entries. Finishing the work stays possible for everyone who does it.
- **Profit** is sent only to the owner, manager, CFO and accountant.
- **Audit log:** who created/changed/deleted every money record, plus access and plan changes. The database only allows adding rows.
- **Numbering** (INV, QUO, PAY, BILL, ADJ, ENQ) per business, with row locks so two users never get the same number.

## Modules (same as the offline Full edition)

| Group | Modules |
|---|---|
| Overview | Dashboard & alerts, My reminders, My leave, Business Hub |
| Sales | Enquiries, Quotations, Invoices (VAT inclusive/exclusive, packages, credit limits) |
| Daily work | Quick entry, Bulk entry, Work items (typing-centre board), Data pool + approvals |
| Customers | Customer portal (planned, SC-01), Companies & employees with documents, Expiry reports, Document tracker |
| Money | Payments & allocations, Receipts, Expenses (input VAT), Credit cards & statements, Reconciliation & adjustments, Bank statement import/matching, Loans |
| Reports | Customers, Agents, Cash book, Staff, Profit & loss, VAT returns, Staff commission (referral groups) |
| Office | Licences & renewals, Rent contracts, Recurring bills, Cheques in/out, HR (staff file, leave, attendance, payroll, WPS SIF, payslips, gratuity), Staff reminders, Partners |
| Manage | Lists & openings, Departments, Settings, Data export/import, Users & roles, Subscription |

## Core tables (PostgreSQL)

tenants, users, memberships (user × tenant × role), invitations, password_resets, refresh_tokens, audit_logs, number_series,
settings, staff, departments, agents, customers, cash_books, owners, packages (steps as JSON),
records (entries + invoice lines), invoices, invoice_lines, payments, payment_allocations, expenses,
adjustments, reconciliations, enquiries, companies, company_employees, entity_documents, tracked_documents (moves as JSON),
card_statements, loan_details, bank_lines, cheques_in, cheques_out, office_documents, renewals, rents, bills,
leave, attendance, payroll_runs, payroll_lines, reminders, staff_reminders (replies as JSON),
referral_groups, vat_returns, hub_services, hub_contacts, files.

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

## Master data, rules and openings (P02)

- **Separate parties**: customer, company, employee (beneficiary), agent, PRO / referrer (`Representative`), staff, partner and user login are separate records. A record can carry a beneficiary and a PRO.
- **Rules** (`ServiceRule`: agent, customer, amount) are drafted, approved and stopped, never edited after approval. Order: the amount step picks the service; then customer before group before all, agent before every agent; the latest first day on or before the entry date wins. "Not set" and 0 are different.
- **Snapshots**: an entry keeps its amounts, its agent settlement (`AgentSettlement`) and the rules used. Later changes of a rule, name or agent never recalculate it.
- **Settings** change only through `SettingsService`: one `SettingsRevision` per change with old and new values, proposer, decider and first day. Planned changes start with the first request of that day.
- **Openings** change only through `OpeningService`: preview gives a hash, saving needs the same hash, and each saving is one `OpeningBatch` that the database refuses to change or delete.

## Money engine (P03)

- `Ledger.Effect(record)` is the only place that turns an entry into effects; balances, invoices, reports and the finance check use the same functions.
- `EntryRules` (pure) says which amounts an entry may hold; `EntryGuard` applies it in SaveChanges, `CreditService` checks hold and limit under a lock on the customer.
- `SaveOnceFilter` keeps key, data and answer in one transaction. A new route group that saves money needs `.SaveOnce()`; `MapCrud` lists have it. It checks the roles and plan of the endpoint before it gives a stored answer.
- Entities with money implement `IVersioned` (PostgreSQL `xmin`); edits may send the version they were based on, decisions must (`Db.Seen`).
- `Db.LockBusinessAsync` makes settings, account lists (`LockAccounts` in `MapCrud`) and opening balances wait for each other. Take it before reading. Order of locks: business, then customer, then number series.
- A settings revision holds from and to of each field. `SettingsService` applies it only while "from" is still the present value.
- `Record.Approve/Reject/Restore` are the only state changes of an entry, with person and time.

## Sales and approvals (P04)

- `ApprovalRules` (pure) says which changes break an approval and what is locked; `EntryGuard` applies it in SaveChanges, so no route can skip it. `ReviewService` is the only way to approve, reject or reopen, for one row and for many, and refuses a row without its version.
- `BulkService` checks and saves with the same code: the preview runs it without saving. One batch is one transaction. A row of a file that can't be matched is sent as `unknown` and is an error of that row.
- `InvoiceService` writes an `InvoiceVersion` before each edit. A trigger refuses every change of a version and deleting a batch.
- `CreditService` holds the thresholds and who may pass them. The answer has a `code` (`credit_block`, `credit_hold`, `total_changed`), so that the web app can offer the next step.

## API conventions

REST under `/api/v1/{module}`; JSON; JWT access token (15 min) + refresh token (httpOnly cookie);
errors as `{ "error": "text", "code": "..." }`. Planned, not built: paging and sorting on every list, a React client generated from OpenAPI.

## Build stages (all delivered before launch)

1. Foundation — repo, solution, DB, auth, tenants, roles, plans, super admin, settings, lists & openings
2. Sales & daily work — invoices, quotations, quick/bulk entry, work items, data pool, approvals
3. Money — payments, expenses, cards, reconciliation, statements, loans
4. Customers — companies, employees, documents, expiry, tracker, portal
5. Reports — all seven reports + print (Excel export is planned)
6. Office & HR — office, cheques, HR, payroll, WPS, partners, reminders, hub
7. Hardening — audit log, tenant-isolation tests, backups, Azure deployment, data import from the offline JSON backup
