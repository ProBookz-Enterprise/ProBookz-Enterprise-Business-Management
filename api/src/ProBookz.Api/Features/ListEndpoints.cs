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
    public static void MapListEndpoints(this RouteGroupBuilder t)
    {
        // ---- lists & openings ----
        t.MapCrud<Department>("/departments", new() { WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name), Module = "hr" });
        t.MapCrud<Staff>("/staff", new()
        {
            WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name),
            // pay, bank and identity details are for managers and finance; everyone else gets the directory (GAP-016)
            View = (s, tc) => Roles.Finance.Contains(tc.Role) ? s : new { s.Id, s.Name, s.Designation, s.DepartmentId, s.Phone, s.Email, s.Status },
            Validate = (s, _) => Task.FromResult(s.Name.Trim() == "" ? "Enter the staff name." : null),
            CanDelete = async (s, db) => await db.Records.AnyAsync(r => r.StaffId == s.Id) || await db.PayrollLines.AnyAsync(l => l.StaffId == s.Id)
                || await db.Expenses.AnyAsync(e => e.HrStaffId == s.Id || (e.PaidFromType == PartyType.Staff && e.PaidFromId == s.Id))
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Staff && p.FromId == s.Id) || (p.ToType == PartyType.Staff && p.ToId == s.Id))
                ? $"{s.Name} has transactions. Set the status to Left instead." : null,
        });
        t.MapCrud<Agent>("/agents", new()
        {
            ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.Name),
            CanDelete = async (a, db) => await db.Records.AnyAsync(r => r.AgentId == a.Id)
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Agent && p.FromId == a.Id) || (p.ToType == PartyType.Agent && p.ToId == a.Id))
                ? $"{a.Name} is used in transactions and can't be deleted." : null,
        });
        t.MapCrud<Customer>("/customers", new()
        {
            ReadRoles = Roles.Office, Order = q => q.OrderBy(x => x.Name),
            Validate = async (c, db) => c.Name.Trim() == "" ? "Enter the customer name."
                : await db.Customers.AnyAsync(x => x.Id != c.Id && x.Name.ToLower() == c.Name.Trim().ToLower()) ? "A customer with this name already exists." : null,
            CanDelete = async (c, db) => await db.Records.AnyAsync(r => r.CustomerId == c.Id) || await db.Invoices.AnyAsync(i => i.CustomerId == c.Id)
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.Customer && p.FromId == c.Id) || (p.ToType == PartyType.Customer && p.ToId == c.Id))
                || await db.ChequesIn.AnyAsync(x => x.CustomerId == c.Id)
                ? $"{c.Name} is used in transactions and can't be deleted." : null,
        });
        t.MapCrud<CashBook>("/cash-books", new()
        {
            ReadRoles = Roles.Office, WriteRoles = Roles.Finance, Order = q => q.OrderBy(x => x.Name),
            Validate = (c, _) => Task.FromResult(
                c.IsCustomerCard && c.IsServiceAgentCard ? "A cash book can't be both a customer card and an agent card."
                : c.Type == CashBookType.Credit && c.CreditLimit <= 0 ? "Enter the card limit."
                : c.Type is not (CashBookType.Debit or CashBookType.Credit or CashBookType.Loan) ? "Unknown cash book type." : null),
            CanDelete = async (c, db) => await db.Records.AnyAsync(r => r.CashBookId == c.Id)
                || await db.Payments.AnyAsync(p => (p.FromType == PartyType.CashBook && p.FromId == c.Id) || (p.ToType == PartyType.CashBook && p.ToId == c.Id))
                || await db.Expenses.AnyAsync(e => e.PaidFromType == PartyType.CashBook && e.PaidFromId == c.Id)
                ? $"{c.Name} has transactions and can't be deleted." : null,
        });
        t.MapCrud<Owner>("/owners", new()
        {
            ReadRoles = Roles.Approvers, WriteRoles = [Roles.Owner], Order = q => q.OrderBy(x => x.Name), Module = "partners",
            CanDelete = async (o, db) => await db.Payments.AnyAsync(p => (p.FromType == PartyType.Owner && p.FromId == o.Id) || (p.ToType == PartyType.Owner && p.ToId == o.Id))
                || await db.Expenses.AnyAsync(e => e.OwnerId == o.Id) ? $"{o.Name} has transactions and can't be deleted." : null,
        });
        t.MapCrud<Package>("/packages", new()
        {
            WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name),
            Validate = (p, _) => Task.FromResult(p.Steps.Count == 0 ? "Add at least one step." : null),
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
            Module = "documents", Order = q => q.OrderBy(x => x.Name),
            CanDelete = async (c, db) => await db.CompanyEmployees.AnyAsync(e => e.CompanyId == c.Id) ? "Remove the company's employees first." : null,
        });
        t.MapCrud<CompanyEmployee>("/company-employees", new() { Module = "documents", Order = q => q.OrderBy(x => x.Name) });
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
        t.MapCrud<ReferralGroup>("/referral-groups", new() { Module = "reports", ReadRoles = Roles.Finance, WriteRoles = Roles.Managers, Order = q => q.OrderBy(x => x.Name) });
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

    public sealed record MoveRequest(string HolderType, string Holder, string? Note);
    public sealed record ArchiveRequest(string? Reason);
    public sealed record ReplyRequest(string Body);
}
