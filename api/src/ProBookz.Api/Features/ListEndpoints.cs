using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>Lists & openings, documents, office items, reminders, hub — the simple tables.</summary>
public static class ListEndpoints
{
    private static async Task<bool> IsUsedAsync(AppDbContext db, Guid cashBook) => await db.Records.AnyAsync(r => r.CashBookId == cashBook)
        || await db.Payments.AnyAsync(p => (p.FromType == PartyType.CashBook && p.FromId == cashBook) || (p.ToType == PartyType.CashBook && p.ToId == cashBook))
        || await db.Expenses.AnyAsync(e => e.PaidFromType == PartyType.CashBook && e.PaidFromId == cashBook)
        || await db.Adjustments.AnyAsync(a => a.AccountType == PartyType.CashBook && a.AccountId == cashBook);

    public static void MapListEndpoints(this RouteGroupBuilder t)
    {
        // ---- lists & openings ----
        t.MapCrud<CustomerGroup>("/customer-groups", new()
        {
            ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.Name),
            Validate = async (g, db) => (g.Name = g.Name.Trim()) == "" ? "Enter the group name."
                : await db.CustomerGroups.AnyAsync(x => x.Id != g.Id && x.Name.ToLower() == g.Name.ToLower()) ? "A group with this name already exists." : null,
            CanDelete = async (g, db) => await db.ServiceRules.AnyAsync(r => r.GroupId == g.Id) ? "Service rules use this group." : null,
            BeforeDelete = async (g, db) => { foreach (var c in await db.Customers.Where(c => c.GroupId == g.Id).ToListAsync()) c.GroupId = null; },
        });
        t.MapCrud<Representative>("/representatives", new()
        {
            ReadRoles = Roles.Office, Order = q => q.OrderBy(x => x.Name),
            Validate = (r, _) => Task.FromResult((r.Name = r.Name.Trim()) == "" ? "Enter the name." : !r.IsPro && !r.IsReferrer ? "Choose PRO, referrer or both." : null),
            CanDelete = async (r, db) => await db.Records.AnyAsync(x => x.RepresentativeId == r.Id) || await db.ReferralGroups.AnyAsync(g => g.RepresentativeId == r.Id)
                ? $"{r.Name} is used in entries or commission groups. Archive instead." : null,
        });
        t.MapCrud<Department>("/departments", new() { WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name), Module = "hr" });
        t.MapCrud<Staff>("/staff", new()
        {
            LockAccounts = true,
            WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name),
            // pay, bank and identity details are for managers and finance; everyone else gets the directory (GAP-016)
            View = (s, tc) => Roles.Finance.Contains(tc.Role) ? s : new { s.Id, s.Name, s.Designation, s.DepartmentId, s.Phone, s.Email, s.Status },
            Guard = (old, s, _) => old == null ? (s.OpeningBalance != 0 || s.AdvanceOpening != 0 ? Opening : null)
                : s.OpeningBalance != old.OpeningBalance || s.AdvanceOpening != old.AdvanceOpening ? Opening : null,
            Validate = (s, _) => Task.FromResult(s.Name.Trim() == "" ? "Enter the staff name." : null),
            CanDelete = async (s, db) => s.OpeningBalance != 0 || s.AdvanceOpening != 0 || await db.Records.AnyAsync(r => r.StaffId == s.Id) || await db.PayrollLines.AnyAsync(l => l.StaffId == s.Id)
                || await db.Expenses.AnyAsync(e => e.HrStaffId == s.Id || (e.PaidFromType == PartyType.Staff && e.PaidFromId == s.Id))
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Staff && p.FromId == s.Id) || (p.ToType == PartyType.Staff && p.ToId == s.Id))
                ? $"{s.Name} has transactions or an opening balance. Set the status to Left instead." : null,
        });
        t.MapCrud<Agent>("/agents", new()
        {
            LockAccounts = true,
            ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.Name),
            Guard = (old, a, _) => a.OpeningPayable != (old?.OpeningPayable ?? 0) || a.OpeningReceivable != (old?.OpeningReceivable ?? 0) ? Opening : null,
            Validate = (a, _) => Task.FromResult(a.Name.Trim() == "" ? "Enter the agent's name." : a.CommissionSettlement is not ("deducted" or "deferred") ? "Choose how the commission is settled." : null),
            // entries saved so far keep the old settlement; without this, old balances would change
            BeforeUpdate = async (old, a, db) =>
            {
                if (old.CommissionSettlement == a.CommissionSettlement) return;
                var was = old.CommissionSettlement;
                var n = await db.Records.IgnoreQueryFilters().Where(r => r.TenantId == db.TenantId && r.AgentId == old.Id && r.AgentSettlement == null)
                    .ExecuteUpdateAsync(x => x.SetProperty(r => r.AgentSettlement, was));
                db.AddAudit("modified", "AgentSettlement", old.Id, new { from = was, to = a.CommissionSettlement, entriesKeptAsBefore = n });
            },
            CanDelete = async (a, db) => a.OpeningPayable != 0 || a.OpeningReceivable != 0 || await db.ServiceRules.AnyAsync(r => r.AgentId == a.Id) || await db.Records.AnyAsync(r => r.AgentId == a.Id)
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Agent && p.FromId == a.Id) || (p.ToType == PartyType.Agent && p.ToId == a.Id))
                ? $"{a.Name} is used in transactions, rules or opening balances and can't be deleted. Archive instead." : null,
        });
        t.MapCrud<Customer>("/customers", new()
        {
            LockAccounts = true,
            ReadRoles = Roles.Office, Order = q => q.OrderBy(x => x.Name),
            Guard = (old, c, tc) => c.OpeningBalance != (old?.OpeningBalance ?? 0) ? Opening
                : !Roles.Finance.Contains(tc.Role) && (c.CreditLimit != old?.CreditLimit || c.CreditMode != (old?.CreditMode ?? "warn") || c.OnHold != (old?.OnHold ?? false)
                    || c.HoldReason != (old?.HoldReason ?? "") || c.GroupId != old?.GroupId) ? "Only the owner, manager, CFO or accountant can change the credit limit, hold and group." : null,
            Validate = async (c, db) => c.CreditMode is not ("warn" or "block") ? "Choose warn or block." : c.CreditLimit < 0 ? "The credit limit can't be negative." : c.Name.Trim() == "" ? "Enter the customer name."
                : await db.Customers.AnyAsync(x => x.Id != c.Id && x.Name.ToLower() == c.Name.Trim().ToLower()) ? "A customer with this name already exists." : null,
            CanDelete = async (c, db) => c.OpeningBalance != 0 || await db.ServiceRules.AnyAsync(r => r.CustomerId == c.Id) || await db.Companies.AnyAsync(x => x.CustomerId == c.Id)
                || await db.Representatives.AnyAsync(r => r.CustomerIds.Contains(c.Id)) || await db.Records.AnyAsync(r => r.CustomerId == c.Id) || await db.Invoices.AnyAsync(i => i.CustomerId == c.Id)
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Customer && p.FromId == c.Id) || (p.ToType == PartyType.Customer && p.ToId == c.Id))
                || await db.ChequesIn.AnyAsync(x => x.CustomerId == c.Id)
                ? $"{c.Name} is used in transactions, companies, rules or opening balances and can't be deleted. Archive instead." : null,
        });
        t.MapCrud<CashBook>("/cash-books", new()
        {
            LockAccounts = true,
            ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.Name),
            // a card stores the AVAILABLE amount at the start, so a new card without debt starts with its full limit
            Guard = (old, c, _) =>
            {
                if (old != null) return c.OpeningBalance != old.OpeningBalance ? Opening
                    : c.Type != old.Type && Application.Ledger.Ledger.CbOpeningOwed(old) != 0 ? "The type can't change, because this cash book has an opening balance." : null;
                if (c.OpeningBalance != 0 && !(c.Type == CashBookType.Credit && c.OpeningBalance == c.CreditLimit)) return Opening;
                if (c.Type == CashBookType.Credit) c.OpeningBalance = c.CreditLimit;
                return null;
            },
            // what we owed at the start stays the same when the bank changes the limit (or the type of an unused book changes)
            BeforeUpdate = async (old, c, db) =>
            {
                var owed = Application.Ledger.Ledger.CbOpeningOwed(old);
                c.OpeningBalance = c.Type == CashBookType.Credit ? c.CreditLimit - owed : owed;
                // balances are calculated from the entries, so these would change every old balance of the book, its customers and its agents
                if ((c.Type, c.IsCustomerCard, c.IsServiceAgentCard) != (old.Type, old.IsCustomerCard, old.IsServiceAgentCard))
                    Db.Require(!await IsUsedAsync(db, old.Id), $"{old.Name} already has transactions, so its type can't change. Archive it and make a new one.");
            },
            CanArchive = async (c, db) => (await new LedgerLoader(db).LoadAsync()).CashBookBalance(c.Id) is var b && b != 0 ? $"{c.Name} still has a balance of {b:N2}. Move or pay it first." : null,
            Validate = (c, _) => Task.FromResult(
                c.IsCustomerCard && c.IsServiceAgentCard ? "A cash book can't be both a customer card and an agent card."
                : c.Type == CashBookType.Credit && c.CreditLimit <= 0 ? "Enter the card limit."
                : c.Type is not (CashBookType.Debit or CashBookType.Credit or CashBookType.Loan) ? "Unknown cash book type." : null),
            CanDelete = async (c, db) => Application.Ledger.Ledger.CbOpeningOwed(c) != 0 || await IsUsedAsync(db, c.Id)
                ? $"{c.Name} has transactions or an opening balance and can't be deleted. Archive instead." : null,
        });
        t.MapCrud<Owner>("/owners", new()
        {
            LockAccounts = true,
            ReadRoles = Roles.Approvers, WriteRoles = [Roles.Owner], Order = q => q.OrderBy(x => x.Name), Module = "partners",
            Guard = (old, o, _) => o.OpeningBalance != (old?.OpeningBalance ?? 0) ? Opening : null,
            CanDelete = async (o, db) => o.OpeningBalance != 0 || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Owner && p.FromId == o.Id) || (p.ToType == PartyType.Owner && p.ToId == o.Id))
                || await db.Expenses.AnyAsync(e => e.OwnerId == o.Id) ? $"{o.Name} has transactions or an opening balance and can't be deleted. Archive instead." : null,
        });
        t.MapCrud<Package>("/packages", new()
        {
            WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name), AuditWhole = true,
            Validate = (p, _) => Task.FromResult(p.Name.Trim() == "" ? "Enter the package name." : p.Steps.Count == 0 ? "Add at least one step."
                : p.Steps.Any(s => s.Description.Trim() == "") ? "Every step needs a service." : p.Steps.Any(s => s.GovFee < 0 || s.ServiceCharge < 0) ? "Amounts can't be negative." : null),
        });

        // ---- sales ----
        t.MapCrud<Enquiry>("/enquiries", new()
        {
            Module = "sales", ReadRoles = Roles.Office,
            BeforeCreate = async (e, _, numbers) => e.No = await numbers.NextAsync("ENQ"),
            Order = q => q.OrderByDescending(x => x.Date).ThenByDescending(x => x.No),
        });

        // ---- customers' companies & documents ----
        t.MapCrud<Company>("/companies", new()
        {
            LockAccounts = true,
            Module = "documents", Order = q => q.OrderBy(x => x.Name),
            CanDelete = async (c, db) => await db.CompanyEmployees.AnyAsync(e => e.CompanyId == c.Id) ? "Remove the company's employees first."
                : await db.Representatives.AnyAsync(r => r.CompanyIds.Contains(c.Id)) ? $"A PRO is linked to {c.Name}. Remove the link or archive the company." : null,
        });
        t.MapCrud<CompanyEmployee>("/company-employees", new()
        {
            Module = "documents", Order = q => q.OrderBy(x => x.Name),
            CanDelete = async (e, db) => await db.Records.AnyAsync(r => r.BeneficiaryId == e.Id) ? $"{e.Name} is used in entries. Archive instead." : null,
        });
        t.MapCrud<EntityDocument>("/entity-documents", new() { Module = "documents", Order = q => q.OrderBy(x => x.ExpiryDate) });
        t.MapCrud<TrackedDocument>("/tracked-documents", new()
        {
            Module = "documents",
            BeforeCreate = (d, _, _) => { d.Moves = [new TrackedMove { Date = d.ReceivedOn, Holder = d.HolderName, HolderType = d.HolderType, Note = "Received" }]; return Task.CompletedTask; },
        });

        // ---- office ----
        t.MapCrud<OfficeDocument>("/office-documents", new() { Module = "office", ReadRoles = Roles.Office, WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.ExpiryDate) });
        t.MapCrud<Rent>("/rents", new() { Module = "office", ReadRoles = Roles.Office, WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.EndDate) });
        t.MapCrud<Bill>("/bills", new() { Module = "office", ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.NextDue) });
        t.MapCrud<ChequeIn>("/cheques-in", new() { Module = "office", ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.ChequeDate) });
        t.MapCrud<ChequeOut>("/cheques-out", new() { Module = "office", ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.ChequeDate) });

        // ---- reminders & hub ----
        t.MapCrud<Reminder>("/reminders", new()
        {
            Scope = (q, tc) => q.Where(x => x.UserId == null || x.UserId == tc.UserId),
            Order = q => q.OrderBy(x => x.Date),
            BeforeCreate = (r, db, _) => { r.UserId = db.Tenant.UserId; return Task.CompletedTask; },
        });
        t.MapCrud<StaffReminder>("/staff-reminders", new()
        {
            WriteRoles = Roles.Managers,
            Scope = (q, tc) => Roles.Managers.Contains(tc.Role) ? q : q.Where(x => tc.StaffId != null && x.StaffIds.Contains(tc.StaffId.Value)),
        });
        t.MapCrud<HubService>("/hub-services", new() { Module = "hub", Order = q => q.OrderBy(x => x.Title) });
        t.MapCrud<HubContact>("/hub-contacts", new() { Module = "hub", Order = q => q.OrderBy(x => x.Name) });

        // ---- money settings tables ----
        t.MapCrud<ReferralGroup>("/referral-groups", new() { Module = "reports", ReadRoles = Roles.Finance, WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name),
            Validate = async (g, db) =>
            {
                if (g.PerEntry < 0 || g.Percent is < 0 or > 100) return "Check the commission amount and percent.";
                if (g.RepresentativeId is { } rid && await db.Representatives.FirstOrDefaultAsync(r => r.Id == rid) is { } rep) g.To = rep.Name;
                return null;
            },
        });
        t.MapCrud<CardStatement>("/card-statements", new() { Module = "banking", ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderByDescending(x => x.StatementDate) });

        // ---- small workflow actions on these tables ----
        t.MapPost("/tracked-documents/{id:guid}/move", async (Guid id, MoveRequest r, AppDbContext db) =>
        {
            var d = await db.TrackedDocuments.GetAsync(id, "Document");
            Db.Require(!d.Returned, "This document was already returned.");
            d.HolderName = r.Holder.Trim(); d.HolderType = r.HolderType;
            d.Moves = [.. d.Moves, new TrackedMove { Date = Db.Today(), Holder = d.HolderName, HolderType = d.HolderType, Note = r.Note ?? "" }];
            await db.SaveChangesAsync();
            return Results.Ok(d);
        }).RequireModule("documents");

        t.MapPost("/tracked-documents/{id:guid}/return", async (Guid id, AppDbContext db) =>
        {
            var d = await db.TrackedDocuments.GetAsync(id, "Document");
            d.Returned = true; d.ReturnedOn = Db.Today();
            d.Moves = [.. d.Moves, new TrackedMove { Date = Db.Today(), Holder = d.OwnerName, HolderType = "Owner", Note = "Returned" }];
            await db.SaveChangesAsync();
            return Results.Ok(d);
        }).RequireModule("documents");

        t.MapPost("/entity-documents/{id:guid}/archive", async (Guid id, ArchiveRequest r, AppDbContext db) =>
        {
            var d = await db.EntityDocuments.GetAsync(id, "Document");
            d.Archived = !d.Archived;
            d.ArchivedDate = d.Archived ? Db.Today() : null;
            d.ArchivedReason = d.Archived ? r.Reason ?? "" : "";
            await db.SaveChangesAsync();
            return Results.Ok(d);
        }).RequireModule("documents");

        t.MapPost("/staff-reminders/{id:guid}/reply", async (Guid id, ReplyRequest r, AppDbContext db, ITenantContext tc) =>
        {
            var x = await db.StaffReminders.GetAsync(id, "Reminder");
            Db.Require(Roles.Managers.Contains(tc.Role) || (tc.StaffId is { } me && x.StaffIds.Contains(me)), "Reminder not found.");
            var author = await db.Users.Where(u => u.Id == tc.UserId).Select(u => u.Name).FirstAsync(); // the signed-in person, not a name from the request
            Db.Require(!string.IsNullOrWhiteSpace(r.Body), "Type a reply.");
            x.Replies = [.. x.Replies, new StaffReminderReply { Author = author, Body = r.Body.Trim() }];
            await db.SaveChangesAsync();
            return Results.Ok(x);
        });
        t.MapPost("/staff-reminders/{id:guid}/done/{staffId:guid}", async (Guid id, Guid staffId, AppDbContext db, ITenantContext tc) =>
        {
            var x = await db.StaffReminders.GetAsync(id, "Reminder");
            Db.Require(x.StaffIds.Contains(staffId) && (Roles.Managers.Contains(tc.Role) || tc.StaffId == staffId), "Reminder not found.");
            x.DoneStaffIds = x.DoneStaffIds.Contains(staffId) ? x.DoneStaffIds.Where(s => s != staffId).ToList() : [.. x.DoneStaffIds, staffId];
            await db.SaveChangesAsync();
            return Results.Ok(x);
        });
        t.MapPost("/staff-reminders/{id:guid}/close", async (Guid id, AppDbContext db) =>
        {
            var x = await db.StaffReminders.GetAsync(id, "Reminder");
            x.ClosedAt = x.ClosedAt == null ? DateTimeOffset.UtcNow : null;
            await db.SaveChangesAsync();
            return Results.Ok(x);
        }).RequireRoles(Roles.Managers);
    }

    private const string Opening = "Opening balances are entered on the page Opening balances, not here.";

    public sealed record MoveRequest(string HolderType, string Holder, string? Note);
    public sealed record ArchiveRequest(string? Reason);
    public sealed record ReplyRequest(string Body);
}
