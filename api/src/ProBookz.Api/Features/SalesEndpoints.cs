using System.Text;
using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public static class SalesEndpoints
{
    /// <summary>The version of the entry that the person saw. Optional.</summary>
    public sealed record VersionRequest(uint? Version);
    public sealed record InvoicePaymentRequest(decimal Amount, Guid Into, DateOnly? Date, string? Note);
    public sealed record WorkUpdate(Guid? AgentId, Guid? CashBookId, decimal AgentCommission, decimal AgentFee, string Action, DateOnly? CompletedOn, string? OverrideReason = null, uint? Version = null);
    public sealed record PeopleInput(Guid? BeneficiaryId, Guid? RepresentativeId);
    public sealed record RejectRequest(string? Reason, uint? Version = null);
    public sealed record ApproveAllRequest(string Step);
    public sealed record RecordEdit(DateOnly Date, Guid? CustomerId, Guid? StaffId, string Application, string? ApplicationNo, decimal Amount, Guid? CashBookId,
        Guid? AgentId, decimal CusDiscount, decimal ServiceCharge, decimal VatAmount, decimal AgentCommission, decimal AgentFee, string? OverrideReason = null, uint? Version = null);

    /// <summary>The profit is sent only to roles that may open the profit and loss report (GAP-042).</summary>
    public static object Row(Record r, Ledger l, Application.ITenantContext tc) => new
    {
        r.Id, r.Kind, r.TxnNo, r.Date, r.SubmitDate, r.CustomerId, r.StaffId, r.Application, r.ApplicationNo, r.Amount, r.CashBookId, r.AgentId,
        r.CusDiscount, r.ServiceCharge, r.VatAmount, r.AgentCommission, r.AgentFee, r.Status, r.RejectReason, r.InvoiceId, r.WorkStatus, r.CompletedOn, r.DueDate, r.ExpiryDate, r.ServiceItemId, ruleSnapshot = RuleService.SnapshotFor(tc.Role, r.RuleSnapshot), r.BeneficiaryId, r.RepresentativeId,
        r.ManagerApprovedAt, r.FinalApprovedAt, r.RejectedAt, r.RowVersion,
        custTotal = R2(l.CustTotal(r)), 
        profit = SeesProfit(tc) ? R2(Ledger.Profit(r)) : (decimal?)null, recognizedProfit = SeesProfit(tc) ? R2(Ledger.RecognizedProfit(r)) : (decimal?)null,
        customerCard = l.IsCustCard(r), agentCard = l.IsAgentCard(r),
    };

    /// <summary>The saved entry as the answer to a change. The rule details are only for the finance roles (GAP-097).</summary>
    private static Record Saved(Record r, Application.ITenantContext tc)
    {
        var x = r.Copy();
        x.RuleSnapshot = RuleService.SnapshotFor(tc.Role, r.RuleSnapshot);
        return x;
    }

    /// <summary>An invoice line: the price belongs to the invoice, so only the agent's side is checked.</summary>
    private static async Task ApplyAgentRulesAsync(RuleService rules, Record r, string? reason) =>
        await rules.ApplyAsync(r, r.Application, null, (await rules.ResolveAsync(r.Application, r.Amount, r.Date, r.AgentId, r.CustomerId)).Discount ?? 0, reason);

    private static bool SeesProfit(Application.ITenantContext tc) => Roles.Finance.Contains(tc.Role);

    public static void MapSalesEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("").RequireModule("sales").RequireRoles(Roles.Office).SaveOnce().WithTags("Sales");

        // ---------- invoices & quotations ----------
        g.MapGet("/invoices", async (string? kind, string? status, DateOnly? from, DateOnly? to, string? q, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var k = kind ?? InvoiceKind.Invoice;
            var list = l.S.Invoices.Where(i => i.Kind == k && (from == null || i.Date >= from) && (to == null || i.Date <= to))
                .OrderByDescending(i => i.Date).ThenByDescending(i => i.No).Select(i =>
                {
                    var st = i.Status == InvoiceStatus.Void ? new InvoicePaymentState(0, 0, 0) : l.InvoiceState(i);
                    var recs = l.InvoiceRecords(i.Id).ToList();
                    var label = i.Kind == InvoiceKind.Quotation ? (i.Status == InvoiceStatus.Converted ? "Converted" : i.Status == InvoiceStatus.Void ? "Cancelled" : "Draft")
                        : i.Status == InvoiceStatus.Void ? "Cancelled" : st!.Outstanding <= 0.005m ? "Paid" : st.Paid > 0 ? "Part paid" : "Unpaid";
                    return new
                    {
                        i.Id, i.Kind, i.No, i.Date, i.CustomerId, customer = i.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : i.WalkIn, i.WalkIn,
                        i.Total, i.Status, label, paid = st?.Paid ?? 0, outstanding = st?.Outstanding ?? 0,
                        workDone = recs.Count(r => r.WorkStatus == WorkStatus.Completed), lines = recs.Count,
                    };
                })
                .Where(x => (status == null || x.label == status) && (q == null || (x.No + " " + x.customer).Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            return Results.Ok(list);
        });

        g.MapGet("/invoices/{id:guid}", async (Guid id, AppDbContext db, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var inv = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id);
            if (inv == null) return Results.NotFound();
            inv.Lines = inv.Lines.OrderBy(x => x.Position).ToList();
            var l = await loader.LoadAsync();
            var payments = l.S.Payments.Where(p => p.Allocations.Any(a => a.TargetId == id))
                .Select(p => new { p.Id, p.No, p.Date, p.Amount, into = l.PartyName(p.ToType, p.ToId), allocated = p.Allocations.Where(a => a.TargetId == id).Sum(a => a.Amount) });
            var customer = inv.CustomerId is { } c ? l.S.Customers.FirstOrDefault(x => x.Id == c) : null;
            return Results.Ok(new
            {
                billTo = inv.BillToName != "" ? new { name = inv.BillToName, vatTrn = inv.BillToTrn, address = inv.BillToAddress }
                    : customer == null ? null : new { name = customer.Name, vatTrn = customer.VatTrn, address = customer.Address },
                invoice = inv, state = inv.Status == InvoiceStatus.Void ? null : l.InvoiceState(inv),
                customer,
                records = l.InvoiceRecords(id).Select(r => Row(r, l, tc)), payments,
                settings = await SettingsService.ForDocumentAsync(db, l.S.Settings, inv.SettingsVersion),
            });
        });

        g.MapPost("/invoices", async (InvoiceInput input, InvoiceService svc) => Results.Ok(await svc.CreateAsync(input)));
        g.MapPut("/invoices/{id:guid}", async (Guid id, InvoiceInput input, InvoiceService svc) => Results.Ok(await svc.UpdateAsync(id, input)));
        g.MapPost("/invoices/{id:guid}/convert", async (Guid id, InvoiceService svc) => Results.Ok(await svc.ConvertAsync(id)));
        g.MapPost("/invoices/{id:guid}/void", async (Guid id, InvoiceService svc) => { await svc.VoidAsync(id); return Results.NoContent(); })
            .RequireRoles(Roles.Managers);

        g.MapPost("/invoices/{id:guid}/payments", async (Guid id, InvoicePaymentRequest r, AppDbContext db, MoneyService money, LedgerLoader loader, InvoiceService svc) =>
        {
            await using var tx = await db.BeginAsync();
            await svc.LockAsync(id); // two payments at the same moment: the second one sees the first
            var inv = await db.Invoices.GetAsync(id, "Invoice");
            Db.Require(inv.Kind == InvoiceKind.Invoice && inv.Status != InvoiceStatus.Void && inv.CustomerId != null, "Payments can only be taken on open invoices.");
            var st = (await loader.LoadAsync()).InvoiceState(inv)!;
            var pay = await money.AddPaymentAsync(new PaymentInput(PartyType.Customer, inv.CustomerId!.Value, PartyType.CashBook, r.Into, r.Amount, r.Date ?? Db.Today(),
                string.IsNullOrWhiteSpace(r.Note) ? "Payment for " + inv.No : r.Note, [new AllocationInput(inv.Id, Math.Min(R2(r.Amount), Math.Max(0, st.Outstanding)))]));
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(pay);
        }).RequireRoles(Roles.Office);

        // ---------- daily work ----------
        // PRO logins only get the work items; entries and the data pool are for the office (GAP-022, provisional until PB-Q17 and PB-Q46 are answered)
        var w = t.MapGroup("").RequireModule("daily").SaveOnce().WithTags("Daily work");
        var d = t.MapGroup("").RequireModule("daily").RequireRoles(Roles.Office).SaveOnce().WithTags("Daily work");
        d.MapPost("/quick-entry", async (QuickEntryInput input, InvoiceService svc) => Results.Ok(await svc.QuickEntryAsync(input)));
        d.MapPost("/bulk-entry", async (List<BulkRow> rows, InvoiceService svc) => Results.Ok(new { saved = await svc.BulkAsync(rows) }));

        w.MapGet("/work-items", async (string? show, Guid? id, string? q, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var today = l.Today;
            var list = l.Live.Where(r => r.InvoiceId != null && (id != null ? r.Id == id : (show ?? "pending") switch
            {
                "all" => true,
                "overdue" => r.WorkStatus != WorkStatus.Completed && r.DueDate < today,
                "completed" => r.WorkStatus == WorkStatus.Completed,
                _ => r.WorkStatus != WorkStatus.Completed,
            }) && (q == null || $"{r.Application} {r.ApplicationNo} {r.TxnNo} {(r.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : "")}".Contains(q, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(r => r.DueDate ?? DateOnly.MaxValue).ThenBy(r => r.Date).Take(500).Select(r => Row(r, l, tc)).ToList();
            return Results.Ok(list);
        });

        w.MapPost("/work-items/{id:guid}", async (Guid id, WorkUpdate u, AppDbContext db, RuleService rules, CreditService credit, Application.ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            var r = await db.Records.GetAsync(id, "Work item");
            Db.Expect(r, u.Version);
            Db.Require(r.InvoiceId != null, "Only invoice lines are work items.");
            Db.Require(r.Status != RecordStatus.Rejected, "This line was rejected. Restore it before you work on it.");
            Db.Require(u.CompletedOn == null || u.CompletedOn <= Db.Today(), "The work can't be finished on a day in the future.");
            var old = r.Copy();
            // finishing or reopening the work stays possible after the approval; the money fields do not
            if (r.AgentId != u.AgentId || r.CashBookId != u.CashBookId || r.AgentCommission != R2(u.AgentCommission) || r.AgentFee != R2(u.AgentFee))
                Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            var priced = (r.AgentId, r.AgentCommission, r.AgentFee) != (u.AgentId, R2(u.AgentCommission), R2(u.AgentFee));
            r.AgentId = u.AgentId; r.CashBookId = u.CashBookId; r.AgentCommission = R2(u.AgentCommission); r.AgentFee = R2(u.AgentFee);
            if (priced && (await db.SettingsAsync()).AutoRules) await ApplyAgentRulesAsync(rules, r, u.OverrideReason);
            if (u.Action == "complete") { r.WorkStatus = WorkStatus.Completed; r.CompletedOn = u.CompletedOn ?? r.CompletedOn ?? Db.Today(); }
            if (u.Action == "reopen") { r.WorkStatus = WorkStatus.Pending; r.CompletedOn = null; }
            await credit.CheckChangeAsync(old, r);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(Saved(r, tc));
        });

        // ---------- data pool ----------
        d.MapGet("/records", async (DateOnly? from, DateOnly? to, Guid? customer, Guid? agent, Guid? staff, Guid? cashBook, string? status, string? kind, string? q, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            var list = Filter(l.S.Records, f, tt, customer, agent, staff, cashBook, status, kind, q).Take(1000).Select(r => Row(r, l, tc)).ToList();
            return Results.Ok(list);
        });

        d.MapGet("/records/export", async (DateOnly? from, DateOnly? to, Guid? customer, Guid? agent, Guid? staff, Guid? cashBook, string? status, string? kind, string? q, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            var sb = new StringBuilder("Date,No,Customer,Service,Application no,Staff,Agent,Paid from,Govt fee,Discount,Service charge,VAT,Commission,Agent fee,Customer total," + (SeesProfit(tc) ? "Profit," : "") + "Status\n");
            string cell(object? v) { var s = v?.ToString() ?? ""; return s.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
            string name(string type, Guid? id) => id is { } x ? l.PartyName(type, x) : "";
            foreach (var r in Filter(l.S.Records, f, tt, customer, agent, staff, cashBook, status, kind, q).OrderBy(r => r.Date))
                sb.AppendLine(string.Join(",", new object?[] { r.Date.ToString("yyyy-MM-dd"), r.TxnNo, name(PartyType.Customer, r.CustomerId), r.Application, r.ApplicationNo,
                    name(PartyType.Staff, r.StaffId), name(PartyType.Agent, r.AgentId), name(PartyType.CashBook, r.CashBookId), r.Amount, r.CusDiscount, r.ServiceCharge,
                    r.VatAmount, r.AgentCommission, r.AgentFee, R2(l.CustTotal(r)) }.Concat(SeesProfit(tc) ? [R2(Ledger.Profit(r))] : []).Append(r.Status).Select(cell)));
            return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"data-pool-{f:yyyy-MM-dd}-to-{tt:yyyy-MM-dd}.csv");
        });

        d.MapPut("/records/{id:guid}", async (Guid id, RecordEdit e, AppDbContext db, RuleService rules, CreditService credit, Application.ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, e.Version);
            var old = r.Copy();
            var settings = await db.SettingsAsync();
            Db.RequireMayChange(r, settings, tc);
            object Priced() => (r.Date, r.CustomerId, r.AgentId, r.Application, r.Amount, r.AgentCommission, r.AgentFee, r.CusDiscount, r.ServiceCharge);
            var before = Priced();
            r.StaffId = e.StaffId; r.AgentId = e.AgentId; r.CashBookId = e.CashBookId; r.AgentCommission = R2(e.AgentCommission); r.AgentFee = R2(e.AgentFee);
            if (r.InvoiceId == null)
            {
                Db.Require(e.Application.Trim() != "", "Enter the service.");
                r.Date = e.Date; r.CustomerId = e.CustomerId; r.Application = e.Application.Trim(); r.ApplicationNo = e.ApplicationNo ?? "";
                r.Amount = R2(e.Amount); r.CusDiscount = R2(e.CusDiscount); r.ServiceCharge = R2(e.ServiceCharge); r.VatAmount = R2(e.VatAmount);
            }
            // the rules are asked again only when something they depend on was changed
            if (settings.AutoRules && !Priced().Equals(before))
                if (r.InvoiceId == null) await rules.ApplyAsync(r, r.Application, r.ServiceCharge, r.CusDiscount, e.OverrideReason);
                else await ApplyAgentRulesAsync(rules, r, e.OverrideReason);
            await credit.CheckChangeAsync(old, r);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(Saved(r, tc));
        });

        // who the work is for; no amounts, so it stays possible after the approval
        d.MapPut("/records/{id:guid}/people", async (Guid id, PeopleInput p, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            if (p.BeneficiaryId is { } b && b != r.BeneficiaryId)
            {
                var company = await (from e in db.CompanyEmployees join c in db.Companies on e.CompanyId equals c.Id where e.Id == b select c).FirstOrDefaultAsync();
                Db.Require(company != null, "The selected employee was not found.");
                Db.Require(company!.CustomerId == null || company.CustomerId == r.CustomerId, $"This employee works for {company.Name}, which belongs to another customer.");
            }
            if (p.RepresentativeId is { } rep && rep != r.RepresentativeId)
            {
                var x = await db.Representatives.FirstOrDefaultAsync(x => x.Id == rep);
                Db.Require(x != null, "The selected PRO was not found.");
                Db.Require(x!.IsPro, $"{x.Name} is a referrer, not a PRO.");
                Db.Require(r.CustomerId is { } cid && (x.CustomerIds.Contains(cid) || await db.Companies.AnyAsync(c => c.CustomerId == cid && x.CompanyIds.Contains(c.Id))),
                    $"{x.Name} is not linked to this customer or one of its companies.");
            }
            r.BeneficiaryId = p.BeneficiaryId; r.RepresentativeId = p.RepresentativeId;
            await db.SaveChangesAsync();
            return Results.Ok(Saved(r, tc));
        });

        d.MapDelete("/records/{id:guid}", async (Guid id, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.Require(r.InvoiceId == null, "This row belongs to an invoice — edit or cancel the invoice instead.");
            Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            r.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/approve", async (Guid id, VersionRequest? req, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, req?.Version);
            Db.Require(r.Status is RecordStatus.Pending or RecordStatus.ManagerApproved, "Nothing to approve.");
            // the final approval is for the owner/CFO; managers give the first approval
            Db.Require(r.Status == RecordStatus.Pending || tc.Role is Roles.Owner or Roles.Cfo, "Final approval needs the owner or CFO.");
            r.Approve(tc.UserId, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            return Results.Ok(Saved(r, tc));
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/reject", async (Guid id, RejectRequest req, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, req.Version);
            Db.Require(r.Status != RecordStatus.Rejected, "This entry is already rejected.");
            Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            r.Reject(tc.UserId, DateTimeOffset.UtcNow, req.Reason ?? "");
            await db.SaveChangesAsync();
            return Results.Ok(Saved(r, tc));
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/restore", async (Guid id, VersionRequest? req, AppDbContext db, CreditService credit, Application.ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, req?.Version);
            Db.Require(r.Status == RecordStatus.Rejected, "Only a rejected entry can be restored.");
            var old = r.Copy();
            r.Restore(Db.NewStatus(await db.SettingsAsync()));
            await credit.CheckChangeAsync(old, r);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(Saved(r, tc));
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/approve-all", async (ApproveAllRequest req, AppDbContext db, Application.ITenantContext tc) =>
        {
            var manager = req.Step == "manager";
            Db.Require(manager || tc.Role is Roles.Owner or Roles.Cfo, "Final approval needs the owner or CFO.");
            var (now, user) = (DateTimeOffset.UtcNow, tc.UserId);
            var n = manager
                ? await db.Records.Where(r => r.Status == RecordStatus.Pending).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RecordStatus.ManagerApproved)
                    .SetProperty(r => r.ManagerApprovedAt, now).SetProperty(r => r.ManagerApprovedBy, user))
                : await db.Records.Where(r => r.Status == RecordStatus.ManagerApproved).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RecordStatus.CfoApproved)
                    .SetProperty(r => r.FinalApprovedAt, now).SetProperty(r => r.FinalApprovedBy, user));
            return Results.Ok(new { approved = n });
        }).RequireRoles(Roles.Managers);
    }

    private static IEnumerable<Record> Filter(IEnumerable<Record> src, DateOnly from, DateOnly to, Guid? customer, Guid? agent, Guid? staff, Guid? cashBook, string? status, string? kind, string? q) =>
        src.Where(r => r.Date >= from && r.Date <= to && (customer == null || r.CustomerId == customer) && (agent == null || r.AgentId == agent)
                && (staff == null || r.StaffId == staff) && (cashBook == null || r.CashBookId == cashBook) && (kind == null || r.Kind == kind)
                && (status == null || (status == "waiting" ? r.Status is RecordStatus.Pending or RecordStatus.ManagerApproved : r.Status == status))
                && (q == null || $"{r.Application} {r.ApplicationNo} {r.TxnNo}".Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.SubmitDate);
}
