# ProBookz SaaS — React + .NET

A multi-business (multi-tenant) version of ProBookz for typing centres and PRO offices.
Each customer signs up, gets a 14-day trial, and runs their own business on the **Basic** or **Full** plan.
Billing is manual for now: the ProBookz super admin sets each business's plan, status and "paid until" date.

```
api/   ASP.NET Core 10 minimal API + EF Core 10 + PostgreSQL     (C#)
web/   React 19 + TypeScript + Vite single-page app               (TS)
docs/  ARCHITECTURE.md — data model, tenancy, security, formulas
```

> **Status (19-Dec-2026):** first built and run on the owner's PC with .NET SDK 10.0.405 and PostgreSQL 17.7.
> `dotnet build` succeeds, all tests pass (29 after the agent-fee change), the first migration (`Initial`) is generated and applied, sign-up,
> sign-in, cash books, customers, agents, Bulk Entry, the Dashboard and Quick Entry were tried in the browser.
> See section 11 for the fixes that were needed and section 13 for the P01 changes.

---

## 1. Requirements

| Tool | Version |
|---|---|
| .NET SDK | 10.0 (`api/global.json` accepts any 10.0 version from 10.0.100) |
| EF Core CLI | fixed in `api/.config/dotnet-tools.json`; `dotnet tool restore` installs it |
| PostgreSQL | 17. The automated tests also pass on 16 and 18 |
| Node.js | 20 or newer |

## 2. Run the API locally

```powershell
cd api
dotnet restore
dotnet tool restore
dotnet dev-certs https --trust     # once per computer, for https://localhost:7080
```

Store the secrets with user-secrets. Never put them in `appsettings.json`:

```powershell
cd src/ProBookz.Api
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Database=probookz;Username=probookz_app;Password=<app password>"
dotnet user-secrets set "Jwt:Key" "<random string, at least 64 characters>"
cd ../..
```

Create or update the database schema, then make the normal login for the API. `postgres` stands for your administrator login:

```powershell
$env:PROBOOKZ_DB = "Host=localhost;Database=probookz;Username=postgres;Password=<administrator password>"
dotnet ef database update -p src/ProBookz.Infrastructure -s src/ProBookz.Infrastructure
Remove-Item Env:PROBOOKZ_DB
psql -h localhost -U postgres -d probookz -f scripts/create-app-login.sql     # once per database
```

**The API must not sign in to PostgreSQL as a superuser.** PostgreSQL skips row-level security for superusers, so the second
guard between businesses would be off. The API then writes a warning in the log, and `/health/ready` says `bypassed`
(outside Development it also answers 503).

Start the API (https://localhost:7080, `/health` says it runs, `/health/ready` says that the database, the schema and row security are fine, OpenAPI at `/openapi/v1.json` in Development):

```powershell
dotnet run --project src/ProBookz.Api --launch-profile https
```

Create the ProBookz super admin (your own staff account that manages all businesses). The password is
read only from an environment variable, never from the command line:

```powershell
$env:PROBOOKZ_ADMIN_PASSWORD = "<at least 12 characters>"
dotnet run --project src/ProBookz.Api -- --create-super-admin admin@yourcompany.com "Your Name"
Remove-Item Env:PROBOOKZ_ADMIN_PASSWORD
```

Run the tests (ledger, VAT, payroll, gratuity, loans, bank-statement import):

```powershell
dotnet test
```

The tests for sign-in, roles, plans, business separation and row security need a **local** PostgreSQL. They make their own
database and login and remove both. Without the variable they are reported as skipped, not as passed:

```powershell
$env:PROBOOKZ_TEST_DB = "Host=localhost;Database=postgres;Username=postgres;Password=<administrator password>"
dotnet test
Remove-Item Env:PROBOOKZ_TEST_DB
```

## 3. Run the web app locally

```powershell
cd web
npm ci
npm run dev        # http://localhost:5173 — /api is proxied to https://localhost:7080
npm run typecheck
npm run build      # output in web/dist
```

For a build that talks to an API on another domain, make a file `.env.production` with
`VITE_API_URL=https://api.yourdomain.com`.

## 4. Configuration

| Key | Where | Meaning |
|---|---|---|
| `ConnectionStrings:Default` | secret | PostgreSQL connection |
| `Jwt:Key` | secret | Signing key for access tokens (64+ random characters) |
| `Jwt:Issuer` / `Jwt:Audience` | appsettings | `probookz` / `probookz-web` |
| `Jwt:AccessMinutes` / `Jwt:RefreshDays` | appsettings | 15 / 30 |
| `App:WebUrl` | appsettings | Used to build invitation links (`{WebUrl}/#/invite/{token}`) |
| `App:TrialDays` | appsettings | Trial length for new businesses (14) |
| `App:GraceDays` | appsettings | Days after "paid until" before the business becomes read-only (7) |
| `App:CookieSameSite` | appsettings | `Lax` when web and API share a site; **`None`** when they are on different domains |
| `Cors:Origins` | appsettings | The web app's origin(s), e.g. `https://app.probookz.net` |
| `App:MaxStorageMb` | appsettings | Document-scan storage allowed per business (default 2048) |
| `App:AuthAttemptsPerMinute` | appsettings | Sign-in / sign-up / reset tries allowed per IP per minute (default 10) |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | env (Azure) | `true` behind App Service, so rate limiting sees the real client IP |
| `PROBOOKZ_ADMIN_PASSWORD` | env (one-time) | Only for `--create-super-admin` |
| `PROBOOKZ_DB` | env (dev only) | Administrator connection string for `dotnet ef` commands |
| `PROBOOKZ_TEST_DB` | env (tests only) | Administrator connection string of a local PostgreSQL for the automated tests |
| `VITE_TEST_LOCALES` | env (web, tests only) | `1` keeps the two test languages in a build. Never set it for a release |

Sign-in uses a short-lived JWT access token, kept in memory in the browser, plus a refresh token in an
httpOnly cookie `pb_rt` scoped to `/api/v1/auth`. Refresh tokens are rotated on every use and stored only as
SHA-256 hashes.

## 5. Deploy to Azure

1. **Azure Database for PostgreSQL – Flexible Server** (v17). Create database `probookz`, run the migrations as the administrator, and make the app login with
   `api/scripts/create-app-login.sql`. The app login must not be an administrator.
   Allow access from the App Service (VNet integration or firewall rule).
2. **Key Vault**: add the secrets `ConnectionStrings--Default` and `Jwt--Key`.
3. **App Service (Linux, .NET 10)** for the API.
   - Turn on a system-assigned managed identity and grant it *Key Vault Secrets User*.
   - App settings: `ASPNETCORE_ENVIRONMENT=Production`, plus Key Vault references:
     - `ConnectionStrings__Default=@Microsoft.KeyVault(SecretUri=...)`
     - `Jwt__Key=@Microsoft.KeyVault(...)`
   - Also set `App__WebUrl`, `Cors__Origins__0`, `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, and `App__CookieSameSite=None` if the web app is on a different domain.
   - Deploy with `dotnet publish src/ProBookz.Api -c Release`, either zip-deploy or from GitHub Actions.
   - Run migrations once per release. Either:
     - generate an idempotent script with `dotnet ef migrations script --idempotent` and run it as the administrator (recommended), or
     - `dotnet ProBookz.Api.dll --migrate`, only if the login in use owns the tables.
   - Do not put a PgBouncer in transaction mode between the API and PostgreSQL: the business is set per connection.
4. **Static Web Apps** for `web/`: app location `web`, output `dist`, build env `VITE_API_URL=https://<api host>`.
   - Add a custom domain (e.g. `app.probookz.net`).
   - Or put the API behind the same domain with Front Door and keep `SameSite=Lax`.
5. Create the super admin once, from the App Service console, with `--create-super-admin` (see section 2).
6. Turn on PostgreSQL automated backups (point-in-time restore) and Application Insights.

## 6. How businesses, plans and billing work

- **Sign up** (`/register`) creates:
  - a user,
  - a business on a 14-day trial of the Full plan (the super admin switches it to Basic or Full when it pays),
  - the owner membership,
  - default settings and a "Cash" book.
- **Basic plan**: invoices (VAT inclusive or exclusive), quick and bulk entry, work board, payments, expenses, cash books, customers, agents, reports, departments, HR & payroll.
- **Full plan** adds:
  - the quarterly VAT return screen,
  - banking: cards, loans, bank statement import,
  - office admin: licences, rent, bills, cheques,
  - companies and employee documents, the document tracker,
  - partners, services hub, enquiries, approvals.

  The exact module list is in `Plans.Modules` (`ProBookz.Domain/Common.cs`). The web app gets it from the API with the session.
  Enquiries and approvals are available on Basic too in the code; which is right is an open question (PB-Q48).
- **Manual billing**: the super admin opens *Super admin → businesses* and sets:
  - plan,
  - status (`trial` / `active` / `suspended`),
  - trial end and **paid until**,
  - a note recording the payment received.

  After the trial ends, or after paid-until + `GraceDays`, the business becomes **read-only**: the API returns 402 on writes, and the web shows a banner. A suspended business is read-only straight away.
- **Roles inside a business**: owner, manager, CFO, accountant, staff, PRO.
  - What each role may see and do is a provisional table (test `Role_table`, open question PB-Q46). Only the owner can make an owner or CFO.
  - Pay, IBAN and identity details are for owner, manager, CFO and accountant. Other people see their own file only.
  - Removing a person, changing a role or plan, or changing a password works on the next click, not after 15 minutes.
  - The ProBookz super admin manages plans but cannot open a business unless its owner invites them.
  - The owner invites people from *Users & roles*. The app makes a link to send by WhatsApp or email.
  - One person can belong to several businesses and switch between them.
- **Audit log**: every change to money, sales, payroll and master records is stored with who did it and the before/after values. File uploads and deletes, invitations, role changes, removed access, reset links and plan changes are logged too. The database refuses to change or delete audit rows.
- **Forgotten passwords** (no email service yet):
  - The owner opens *Users & roles → Reset link* for a team member. This is refused if that person also works in another business.
  - For anyone else, the super admin uses *Super admin → Password reset for any user*.
  - Either way, the link is valid for 24 hours, works once, and is sent by Copy or by WhatsApp. Using it signs that person out everywhere.
- **Change password**: click your name at the top → *My account*.
- **Sign-in protection**: sign-in, sign-up, invite and reset pages allow 10 tries per minute per IP, then answer 429 "Too many attempts".
- **Document scans**: passport, visa, EID and licence copies, and expense receipts.
  - Attach them with the *Scans* / *Receipt* buttons on: customers, staff, company and employee documents, employees, tracked documents, office licences and expenses.
  - Allowed types are PDF, JPG, PNG and WEBP, up to 10 MB each. The type is checked from the file's content, not its name.
  - Files are stored in PostgreSQL (table `files`) and are not included in the JSON backup.
  - Staff files can be seen only by managers, or by that staff member.
- **WhatsApp**: buttons on invoices and quotations, receipts, customer statements, invite links and reset links. They open WhatsApp with the message ready (wa.me links, no API or cost). UAE numbers like 050… are converted to 971….

## 7. Moving data from the offline app or old system

*Backup → Import* (owner only, new empty business) accepts:

- the JSON backup file from the ProBookz offline HTML app, or
- a backup downloaded from another ProBookz SaaS business.

All IDs are re-created. *Backup → Download* exports the business in the same layout, so the data can always be taken back offline.

## 8. Still to check

The current list of open points is the gap register in the engineering repository. The ones that matter before go-live:

1. **Import**: try a real offline backup file and compare the dashboard totals with the offline app.
2. **WPS SIF**: check the generated file with the bank before the first real salary run.
3. **Cookies across domains**: with web and API on different domains, refresh needs `SameSite=None` and HTTPS.
4. **Email verification** is not there (no email service yet). Set a CSP header on Static Web Apps.
5. **Document scans**: if storage grows, move `StoredFile.Data` to Azure Blob Storage; the API shape can stay the same.

## 9. Not included yet (future work)

- Online payments or subscriptions (Stripe or a UAE gateway).
- Automatic email or WhatsApp sending (WhatsApp Business API, Azure Communication Services). Today messages go out through wa.me buttons and copied links.
- Self-service "forgot password" by email. Today the owner or ProBookz support makes the reset link.
- Moving scans to Azure Blob Storage once volumes grow.
- Arabic UI. The base is ready (section 13), but the languages are an open question (PB-Q49) and most screens still have English text inside.
- Mobile app.

## 10. Updates matching probookz.net

- **18 Dec 2026, New Sale fix (probookz.net PR #37, database update 041).** No change needed here. This code keeps the govt fee (`Amount`), service charge and discount as separate fields on every invoice-line record, so the cash book, agent and customer-card results already match Bulk Entry. Rejected rows already count nowhere (`Ledger.Counted`).
- **19 Dec 2026, warnings (probookz.net PR #38).** Added to match:
  - `Ledger.Alerts()` (Dashboard): a bank / cash book below zero; a credit card with no limit, minus owed or over its limit; jobs that lost money in the last 30 days (flags commission 0).
  - Quick Entry and Bulk Entry (`web/src/pages/Sales.tsx`, `lossText` in `web/src/lib.tsx`): a job whose discount is bigger than commission + service charge asks "Save anyway?".
  - Payments (`web/src/pages/Money.tsx`): asks before a bank goes below zero or a card goes over its limit.
- **Still open (owner to decide):** whether the agent fee should be added to what we owe the agent on agent's-card work (P4), and whether a fixed referral commission should wait until the job is completed (P7).

## 11. First build and run — 19 Dec 2026

Fixes needed to compile and run (nothing else was changed):

- `ProBookz.Domain/Entities/Office.cs`: removed a second, older `StoredFile` class (the real one is in `Files.cs`).
- `ProBookz.Infrastructure/AppDbContext.cs`: removed a duplicate `DbSet<StoredFile> Files` line.
- `tests/ProBookz.Tests/LedgerTests.cs`: `using Record = ProBookz.Domain.Entities.Record;` (clashed with `Xunit.Record`).
- `ProBookz.Infrastructure/Migrations`: the `Initial` migration, generated with `dotnet ef migrations add Initial`.
- `web/src/pages/Dashboard.tsx`: the API sends urgent alerts as level `"neg"`; the screen only knew `"danger"`, so urgent alerts showed as "Info". Both now show "Urgent".
- `web/vite.config.ts`: `PROBOOKZ_API=http://localhost:5080` lets the dev server use the plain-http API, so no development certificate has to be trusted.

To do for the team:

- `Microsoft.Bcl.Cryptography` 10.0.2 (pulled in by a package) has a known high-severity advisory (GHSA-jhxf-6qff-p2jg): add a direct reference to the patched version.
- VAT is worked out on (service charge − discount). With a discount and no service charge it goes negative (e.g. −2.00). probookz.net does the same; decide whether VAT should stop at 0.
- The new-business sign-up already creates a "Cash" cash book.

How it was run locally (owner's PC): portable PostgreSQL 17, port 5433, localhost only, no Windows service.
API: `dotnet run --project api/src/ProBookz.Api --no-launch-profile` with `ASPNETCORE_URLS=http://localhost:5080` and `ASPNETCORE_ENVIRONMENT=Development`. Web: `PROBOOKZ_API=http://localhost:5080 npm run dev`.

## 12. Agent fee on the agent's card — 19 Dec 2026

Owner decision (same as probookz.net migration 042): when the agent pays the government fee with their own card and also charges us a fee, the fee is added to what we owe the agent. `Ledger.AgentRowEffect`: deducted → Amount − Commission + Fee; deferred → Amount + Fee (receivable = Commission). Test `Agent_fee_on_agent_card_is_owed_to_the_agent` (Tasheel 76.14, commission 60, fee 5 → we owe 21.14, profit 8).

## 13. P01 changes (application shell, tenancy and permissions)

- **Upgrade**: run the migration `TenantRowSecurity` (section 2). It does not change existing rows. Everybody must sign in once again.
- **Business separation**: the API checks the user, membership, role and plan in the database on every request; every id sent by a user must belong to the same business and be of the right kind (`ReferenceGuard`; only an unchanged id in the same column of an old row is left alone); PostgreSQL row-level security is the second guard.
- **New tables**: a table with `tenant_id` needs its own row-security policy in its migration, and its references need a line in `ReferenceGuard.Of`. Tests fail when either is forgotten.
- **Database work by hand**: with row security on, a query in psql shows no business rows until you run `SET app.tenant_id = '<business id>';`. Make backups as an administrator, or `pg_dump` stops with an error.
- **Search** (Ctrl+K) and **+ New** show only what the role and plan allow. The rules for menu, New list and pages are together in `web/src/nav.ts`.
- **Texts** of the shell, sign-in pages and dashboard are in `web/src/locales/en.ts`. `npm run strings` counts the texts still inside other screens. In development, `?lang=x-long` and `?lang=x-rtl` before the `#` show long text and a right-to-left layout for testing.
- **Packages**: all versions are exact, in `api/Directory.Packages.props`.

## 14. P02 changes (master data, service rules and opening balances)

- **Upgrade**: make a backup, then run the migration `MasterDataAndOpenings` (section 2). It adds six tables and new columns and changes no existing row or figure.
- **Opening balances** are on their own page (owner and CFO). One date for the whole business, a table for each kind of account, paste from Excel or a CSV file, preview, then everything or nothing is saved. A later correction needs a reason and stays in the log. The normal forms no longer change opening balances.
- **Service list and service rules**: names with other spellings, commission and fee by agent, prices by customer or group, and steps by government fee. A rule counts only after the owner or CFO approves it, from its first day. The pure logic is `ServiceRules.Resolve`.
- **Automatic rules are off** until the owner or CFO switches them on in Service rules (section 15). When on, saving checks service charge, discount, commission and agent fee on the server; only owner, manager and CFO can save other values, with a reason. A saved entry keeps its values and the rules it used (`Record.RuleSnapshot`).
- **Settings** have versions. Tax, bank, approval and default amounts need the owner or CFO; a manager can ask for a change. A change can start on a later day. An issued invoice keeps the business name, address, TRN and wording of its day.
- **Archive**: a customer, agent, cash book, partner, company, employee, PRO or service that was used is archived with a reason, not deleted. `IArchivable` rows can't be chosen for new work (`ReferenceGuard`).
- **PRO & referrers** are a list of their own, with many companies and customers each. They are not logins.
- **CSV columns** for opening balances: `type,name,phone,owes_us,we_owe,balance,limit,customer`; types `customer, agent, cash, card, loan, partner, staff, company`.

## 15. P03 changes (money engine)

- **Upgrade**: make a backup, then run the migration `MoneySafety` (section 2). It adds one table and new empty columns; no amount, balance or report changes.
- **One meaning for every amount**: `Ledger.Effect` gives what an entry does to the customer, our own money, the agent, VAT and profit. For every entry: customer + own money + agent owes us − we owe agent = VAT + profit. `GET /reports/finance-check?from&to` (finance roles, no screen yet) lists every entry with its effect and dates, checks opening + movements = closing, and shows income by entry date and by completion date.
- **Refused when saving** (`EntryRules`, checked inside SaveChanges, so no route can skip it): negative fee, charge, discount, commission or agent fee; negative VAT (the rule is not decided); an agent's card without an agent. Old rows can still be opened and corrected. A backup is imported as it is.
- **Double saves**: the web app sends an `Idempotency-Key` with each POST. The same key gives the stored answer and saves nothing (`SaveOnceFilter`, 30 days). Other programs may send the header too. Limits: without the header, or after 30 days, the same request is saved again; a repeat after the role changed is refused (`access_changed`), and so is a repeat of a request that an older version saved without the role (`access_unknown`). Routes without this protection are listed with the reason in the test `Every_saving_route_has_the_protection_or_is_on_this_list`.
- **Two people at once**: rows with money have a version (`xmin`). Who saves an old page gets 409 "Someone else changed this record". A quotation gives one invoice only.
- **Credit limit and hold** are checked on every route that makes the customer owe more, also bulk entry and corrections (`CreditService`).
- **Issued invoices** keep their VAT rate and the customer's name, TRN and address. Documents from before P03 show the present customer details, as before. An invoice that goes back to an earlier customer gets the details of that time.
- **Service rules** (when they are on): the service charge and the discount are checked on every route, also in the invoice form. An amount that no rule sets is typed by hand. A package in Quick entry keeps the prices of the package, and a quotation keeps the price it promised.
- **Switching the rules on** needs a record of who confirmed them, when and where it is written (`POST /service-rules/switch`, owner or CFO). The log keeps the exact list of rules. A rule that is approved later needs the same. After a backup import the rules are off.
- **Who sees the rules**: finance roles everything; staff the amounts for the job; a PRO only commission and agent fee. While the rules are off, only finance roles get an answer.
- **Settings**: every save must send the current `version`; an old, missing or 0 version is refused. A planned change that meets another value on its first day does not start. It gets the status "conflict", and the owner or CFO decides again.
- **Opening balances**: saving waits for changes of customers, agents, cash books, partners, staff and companies, and the other way round. A correction must send the amounts that the person saw (`seen`).
- **Dates**: entry, saved, work finished, manager approval, final approval and rejection are separate. `Ledger.AsOf(day)` works out the books at the end of a day from the entries as they are today. It is a provisional view, not a stored history: an entry that was rejected or deleted later is gone from the old day too. The profit and loss, partners and VAT pages say so for a period that has ended.
- **Not decided yet** (supplied behaviour is kept): fixed commission on unfinished work, negative VAT, income by entry date or completion date.
- **Reference cases** in `api/tests/ProBookz.Tests/Fixtures` are copied unchanged from the project documents. Finance has not signed them.

## 16. P04 changes (entry, approvals and credit)

- **Upgrade**: make a backup, then run the migration `SalesControls` (section 2). It adds two tables and new columns; no amount, balance or report changes. Going back turns closed quotations into cancelled ones and removes the saved batches and earlier versions.
- **Bulk entry**: type, paste a block from Excel, or import a CSV with the template. The server checks every row first (`/bulk-entry/preview`, saves nothing). Rows with a problem and jobs that are already saved stay on the screen with the reason; the good ones can be saved alone. Up to 1,000 rows. `.xlsx` files are not read. Only blank rows are skipped: a row with one filled field, also only a date or a customer, must be completed or removed. A date cell that is empty in the file is asked for and never filled with today.
- **Batches**: each save is kept with its file, rows and results. Archiving hides a batch and never touches entries. There is no delete.
- **Approvals** (when switched on): pending, first approval (manager, owner, CFO), final approval (owner, CFO), which locks the entry for everybody. The owner or CFO reopens it with a reason; then both approvals are needed again. A change of money, date, customer, service, agent, staff or cash book after the first approval cancels it. Rejecting, reopening, deleting, cancelling and closing need a reason.
- **Deciding many rows**: the screen sends exactly the chosen rows with their versions (`POST /records/review`, up to 1,000). If one of them changed, nothing is decided. `/records/approve-all` is gone.
- **Every decision needs the version** that was on the screen: approve, reject, reopen, restore and delete of an entry, cancelling an invoice or quotation, and approving or rejecting an adjustment. Without it the answer is 400 with the code `version_missing`, with an old one 409. Other programs must read the entry first and send its `rowVersion` as `version`. Editing still works without a version; an approval is protected there by the lock and by the cancelling of the first approval.
- **Switching approvals off** changes no entry. Who changes an approved entry while they are off removes the names of the people who approved it; the log says so. An entry with only the first approval goes back to pending.
- **Two people** is a setting, off by default: when on, the two approvals must come from two people.
- **Credit**: warning from a chosen percent of the limit (default 100), block or warning above it, and hold. A manager, the owner or the CFO may pass a limit, only the owner or CFO a hold, with a reason of at least 10 letters; it goes into the audit log.
- **Quotations** can be closed as not accepted, with a reason, and opened again. If the VAT rate changed since the quotation, converting asks for a yes to the new total.
- **Invoices** keep every earlier version. A rejected line stays on the document, struck through and not charged.
- **Data pool**: 100 rows a page, totals for all rows found, 3 months, 12 months and all, entry date and job date, history of each entry.
- **Not decided yet**: who approves, two people or one, credit thresholds and overrides (PB-Q14 to Q19, Q57, Q60, Q61). The above are provisional.

## 17. P04.1 changes (screens only)

- **Nothing to upgrade**: no change to the API, the database, calculations, roles or packages. Only the web app changed.
- **Menu**: the dashboard and eight business groups. A group without a page for the role or plan is not shown. The same pages, rules and addresses as before; old links still work. Each page has one place, in `MENU` in `web/src/nav.ts`; a new page needs a line there.
- **The role** next to the name is the role of the signed-in person in this business. It can't be switched.
- **Colours, spacing and sizes** are variables at the top of `web/src/styles.css`. Use logical properties (`margin-inline-start`, not `margin-left`), so that right-to-left keeps working.
- **Languages**: English only. Arabic waits for the customer's answer (PB-Q49); right-to-left was checked with the test language `?lang=x-rtl`.
