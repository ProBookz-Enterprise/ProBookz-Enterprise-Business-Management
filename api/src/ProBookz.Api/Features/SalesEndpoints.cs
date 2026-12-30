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
    public sealed record InvoicePaymentRequest(decimal Amount, Guid Into, DateOnly? Date, string? Note);
    public sealed record WorkUpdate(Guid? AgentId, Guid? CashBookId, decimal AgentCommission, decimal AgentFee, string Action, DateOnly? CompletedOn);
    public sealed record RejectRequest(string? Reason);
    public sealed record ApproveAllRequest(string Step);
    public sealed record RecordEdit(DateOnly Date, Guid? CustomerId, Guid? StaffId, string Application, string? ApplicationNo, decimal Amount, Guid? CashBookId,
        Guid? AgentId, decimal CusDiscount, decimal ServiceCharge, decimal VatAmount, decimal AgentCommission, decimal AgentFee);

    /// <summary>The profit is sent only to roles that may open the profit and loss report (GAP-042).</summary>
    public static object Row(Record r, Ledger l, Application.ITenantContext tc) => new
    {
        r.Id, r.Kind, r.TxnNo, r.Date, r.SubmitDate, r.CustomerId, r.StaffId, r.Application, r.ApplicationNo, r.Amount, r.CashBookId, r.AgentId,
        r.CusDiscount, r.ServiceCharge, r.VatAmount, r.AgentCommission, r.AgentFee, r.Status, r.RejectReason, r.InvoiceId, r.WorkStatus, r.CompletedOn, r.DueDate, r.ExpiryDate,
        custTotal = R2(l.CustTotal(r)), 
        profit = SeesProfit(tc) ? R2(Ledger.Profit(r)) : (decimal?)null, recognizedProfit = SeesProfit(tc) ? R2(Ledger.RecognizedProfit(r)) : (decimal?)null,
        customerCard = l.IsCustCard(r), agentCard = l.IsAgentCard(r),
    };

    private static bool SeesProfit(Application.ITenantContext tc) => Roles.Finance.Contains(tc.Role);

    public static void MapSalesEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("").RequireModule("sales").RequireRoles(Roles.Office).WithTags("Sales");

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
            return Results.Ok(new
            {
                invoice = inv, state = inv.Status == InvoiceStatus.Void ? null : l.InvoiceState(inv),
                customer = inv.CustomerId is { } c ? l.S.Customers.FirstOrDefault(x => x.Id == c) : null,
                records = l.InvoiceRecords(id).Select(r => Row(r, l, tc)), payments,
                settings = l.S.Settings,
            });
        });

        g.MapPost("/invoices", async (InvoiceInput input, InvoiceService svc) => Results.Ok(await svc.CreateAsync(input)));
        g.MapPut("/invoices/{id:guid}", async (Guid id, InvoiceInput input, InvoiceService svc) => Results.Ok(await svc.UpdateAsync(id, input)));
        g.MapPost("/invoices/{id:guid}/convert", async (Guid id, InvoiceService svc) => Results.Ok(await svc.ConvertAsync(id)));
        g.MapPost("/invoices/{id:guid}/void", async (Guid id, InvoiceService svc) => { await svc.VoidAsync(id); return Results.NoContent(); })
            .RequireRoles(Roles.Managers);

        g.MapPost("/invoices/{id:guid}/payments", async (Guid id, InvoicePaymentRequest r, AppDbContext db, MoneyService money, LedgerLoader loader) =>
        {
            var inv = await db.Invoices.GetAsync(id, "Invoice");
            Db.Require(inv.Kind == InvoiceKind.Invoice && inv.Status != InvoiceStatus.Void && inv.CustomerId != null, "Payments can only be taken on open invoices.");
            var st = (await loader.LoadAsync()).InvoiceState(inv)!;
            var pay = await money.AddPaymentAsync(new PaymentInput(PartyType.Customer, inv.CustomerId!.Value, PartyType.CashBook, r.Into, r.Amount, r.Date ?? Db.Today(),
                string.IsNullOrWhiteSpace(r.Note) ? "Payment for " + inv.No : r.Note, [new AllocationInput(inv.Id, Math.Min(R2(r.Amount), Math.Max(0, st.Outstanding)))]));
            await db.SaveChangesAsync();
            return Results.Ok(pay);
        }).RequireRoles(Roles.Office);

        // ---------- daily work ----------
        // PRO logins only get the work items; entries and the data pool are for the office (GAP-022, provisional until PB-Q17 and PB-Q46 are answered)
        var w = t.MapGroup("").RequireModule("daily").WithTags("Daily work");
        var d = t.MapGroup("").RequireModule("daily").RequireRoles(Roles.Office).WithTags("Daily work");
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

        w.MapPost("/work-items/{id:guid}", async (Guid id, WorkUpdate u, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id, "Work item");
            Db.Require(r.InvoiceId != null, "Only invoice lines are work items.");
            // finishing or reopening the work stays possible after the approval; the money fields do not
            if (r.AgentId != u.AgentId || r.CashBookId != u.CashBookId || r.AgentCommission != R2(u.AgentCommission) || r.AgentFee != R2(u.AgentFee))
                Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            r.AgentId = u.AgentId; r.CashBookId = u.CashBookId; r.AgentCommission = R2(u.AgentCommission); r.AgentFee = R2(u.AgentFee);
            if (u.Action == "complete") { r.WorkStatus = WorkStatus.Completed; r.CompletedOn = u.CompletedOn ?? Db.Today(); }
            if (u.Action == "reopen") { r.WorkStatus = WorkStatus.Pending; r.CompletedOn = null; }
            await db.SaveChangesAsync();
            return Results.Ok(r);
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

        d.MapPut("/records/{id:guid}", async (Guid id, RecordEdit e, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            r.StaffId = e.StaffId; r.AgentId = e.AgentId; r.CashBookId = e.CashBookId; r.AgentCommission = R2(e.AgentCommission); r.AgentFee = R2(e.AgentFee);
            if (r.InvoiceId == null)
            {
                Db.Require(e.Application.Trim() != "", "Enter the service.");
                r.Date = e.Date; r.CustomerId = e.CustomerId; r.Application = e.Application.Trim(); r.ApplicationNo = e.ApplicationNo ?? "";
                r.Amount = R2(e.Amount); r.CusDiscount = R2(e.CusDiscount); r.ServiceCharge = R2(e.ServiceCharge); r.VatAmount = R2(e.VatAmount);
            }
            await db.SaveChangesAsync();
            return Results.Ok(r);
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

        d.MapPost("/records/{id:guid}/approve", async (Guid id, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.Require(r.Status is RecordStatus.Pending or RecordStatus.ManagerApproved, "Nothing to approve.");
            // the final approval is for the owner/CFO; managers give the first approval
            Db.Require(r.Status == RecordStatus.Pending || tc.Role is Roles.Owner or Roles.Cfo, "Final approval needs the owner or CFO.");
            r.Status = r.Status == RecordStatus.Pending ? RecordStatus.ManagerApproved : RecordStatus.CfoApproved;
            await db.SaveChangesAsync();
            return Results.Ok(r);
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/reject", async (Guid id, RejectRequest req, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            r.Status = RecordStatus.Rejected; r.RejectReason = req.Reason ?? "";
            await db.SaveChangesAsync();
            return Results.Ok(r);
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/restore", async (Guid id, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            var settings = await db.SettingsAsync();
            Db.RequireMayChange(r, settings, tc);
            r.Status = Db.NewStatus(settings); r.RejectReason = "";
            await db.SaveChangesAsync();
            return Results.Ok(r);
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/approve-all", async (ApproveAllRequest req, AppDbContext db, Application.ITenantContext tc) =>
        {
            var manager = req.Step == "manager";
            Db.Require(manager || tc.Role is Roles.Owner or Roles.Cfo, "Final approval needs the owner or CFO.");
            var from = manager ? RecordStatus.Pending : RecordStatus.ManagerApproved;
            var to = manager ? RecordStatus.ManagerApproved : RecordStatus.CfoApproved;
            var n = await db.Records.Where(r => r.Status == from).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, to));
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
