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
> See section 11 for the fixes that were needed. The list at the end ("Things to check first") still applies.

---

## 1. Requirements

| Tool | Version |
|---|---|
| .NET SDK | 10.0 |
| EF Core CLI | `dotnet tool install --global dotnet-ef` |
| PostgreSQL | 17 (16 also works) |
| Node.js | 20 or newer |

## 2. Run the API locally

```powershell
cd api
dotnet restore
```

Store the secrets with user-secrets. Never put them in `appsettings.json`:

```powershell
cd src/ProBookz.Api
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Database=probookz;Username=probookz;Password=<your password>"
dotnet user-secrets set "Jwt:Key" "<random string, at least 64 characters>"
cd ../..
```

Create the database schema. The first migration has not been generated yet, so do that once:

```powershell
$env:PROBOOKZ_DB = "Host=localhost;Database=probookz;Username=probookz;Password=<your password>"
dotnet ef migrations add Initial -p src/ProBookz.Infrastructure -s src/ProBookz.Api
dotnet ef database update -p src/ProBookz.Infrastructure -s src/ProBookz.Api
```

Start the API (https://localhost:7080, health check at `/health`, OpenAPI at `/openapi/v1.json` in Development):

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

## 3. Run the web app locally

```powershell
cd web
npm install
npm run dev        # http://localhost:5173 — /api is proxied to https://localhost:7080
npm run typecheck
npm run build      # output in web/dist
```

For a build that talks to an API on another domain, copy `.env.example` to `.env.production` and set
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
| `PROBOOKZ_DB` | env (dev only) | Connection string for `dotnet ef` design-time commands |

Sign-in uses a short-lived JWT access token, kept in memory in the browser, plus a refresh token in an
httpOnly cookie `pb_rt` scoped to `/api/v1/auth`. Refresh tokens are rotated on every use and stored only as
SHA-256 hashes.

## 5. Deploy to Azure

1. **Azure Database for PostgreSQL – Flexible Server** (v17). Create database `probookz` and an app user.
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
     - `dotnet ProBookz.Api.dll --migrate` from the App Service SSH console, or
     - generate an idempotent script with `dotnet ef migrations script --idempotent` and run it.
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

  The exact module list is in `Plans.Modules` (`ProBookz.Domain/Common.cs`) and `PLAN_MODULES` (`web/src/lib.tsx`). Keep the two the same.
- **Manual billing**: the super admin opens *Super admin → businesses* and sets:
  - plan,
  - status (`trial` / `active` / `suspended`),
  - trial end and **paid until**,
  - a note recording the payment received.

  After the trial ends, or after paid-until + `GraceDays`, the business becomes **read-only**: the API returns 402 on writes, and the web shows a banner. A suspended business is read-only straight away.
- **Roles inside a business**: owner, manager, CFO, accountant, staff, PRO.
  - The owner invites people from *Users & roles*. The app makes a link to send by WhatsApp or email.
  - One person can belong to several businesses and switch between them.
- **Audit log**: every change to money, sales, payroll and master records is stored with who did it and the before/after values. File uploads and deletes are logged too.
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

## 8. Things to check first (not yet compiled)

1. **Build the API** and fix any compile errors. The areas most likely to need small fixes:
   - LINQ joins in `AdminEndpoints.cs` (team audit) and `ReportEndpoints.cs`.
   - The reflection-based tenant/soft-delete filter in `AppDbContext.ApplyTenantFilter<T>`.
   - The owned JSON columns (`Package.Steps`, `TrackedDocument.Moves`, `StaffReminder.Replies`) with Npgsql 10.
2. **Generate the first migration** and read it. Check:
   - every business table has `tenant_id` with an index,
   - the unique indexes (invoice no, payroll month, VAT return quarter, number series) look right.
3. **Run `dotnet test`**. The ledger and HR numbers in the tests were matched against the live ProBookz formulas.
4. **Tenant isolation test**: create two businesses and confirm neither can read or write the other's records. Try changing ids in requests.
5. **Number series** under load: `NumberService` uses `INSERT … ON CONFLICT … RETURNING`. Check there are no duplicate invoice numbers when two users save at the same time.
6. **Cookies across domains**: with web and API on different domains, refresh needs `SameSite=None` and HTTPS.
7. **Import**: try a real offline backup file and compare the dashboard totals with the offline app.
8. **WPS SIF**: check the generated file with the bank before the first real salary run.
9. **Security review** before go-live:
   - check the rate limiter, password reset and change password end to end,
   - email verification is not added (there is no email service yet),
   - HTTPS only, and the CSP header on Static Web Apps.
10. **Document scans**: upload a phone photo and a PDF, download them, and check another business gets 404 for the same file id. If storage grows, move `StoredFile.Data` to Azure Blob Storage; the API shape can stay the same.

## 9. Not included yet (future work)

- Online payments or subscriptions (Stripe or a UAE gateway).
- Automatic email or WhatsApp sending (WhatsApp Business API, Azure Communication Services). Today messages go out through wa.me buttons and copied links.
- Self-service "forgot password" by email. Today the owner or ProBookz support makes the reset link.
- Moving scans to Azure Blob Storage once volumes grow.
- Arabic UI.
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

How it was run locally (owner's PC): PostgreSQL 17 portable in `C:\Users\WELLCOME\probookz-saas-local\pgsql`, data in `pgdata`, port 5433, localhost only, no Windows service.
API: `dotnet run --project api/src/ProBookz.Api --no-launch-profile` with `ASPNETCORE_URLS=http://localhost:5080` and `ASPNETCORE_ENVIRONMENT=Development`. Web: `PROBOOKZ_API=http://localhost:5080 npm run dev`.

## 12. Agent fee on the agent's card — 19 Dec 2026

Owner decision (same as probookz.net migration 042): when the agent pays the government fee with their own card and also charges us a fee, the fee is added to what we owe the agent. `Ledger.AgentRowEffect`: deducted → Amount − Commission + Fee; deferred → Amount + Fee (receivable = Commission). Test `Agent_fee_on_agent_card_is_owed_to_the_agent` (Tasheel 76.14, commission 60, fee 5 → we owe 21.14, profit 8).
