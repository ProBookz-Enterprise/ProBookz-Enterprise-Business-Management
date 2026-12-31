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
    public sealed record WorkUpdate(Guid? AgentId, Guid? CashBookId, decimal AgentCommission, decimal AgentFee, string Action, DateOnly? CompletedOn, string? OverrideReason = null, uint? Version = null, string? CreditReason = null);
    public sealed record PeopleInput(Guid? BeneficiaryId, Guid? RepresentativeId);
    public sealed record RejectRequest(string? Reason, uint? Version = null);
    public sealed record ReasonRequest(string? Reason, uint? Version = null);
    public sealed record RestoreRequest(uint? Version = null, string? CreditReason = null);
    public sealed record InvoiceRow(Guid Id, string Kind, string No, DateOnly Date, Guid? CustomerId, string Customer, string WalkIn, decimal Total, string Status, string Label, decimal Paid, decimal Outstanding, int WorkDone, int Lines, string StatusReason);
    public sealed record RecordEdit(DateOnly Date, Guid? CustomerId, Guid? StaffId, string Application, string? ApplicationNo, decimal Amount, Guid? CashBookId,
        Guid? AgentId, decimal CusDiscount, decimal ServiceCharge, decimal? VatAmount, decimal AgentCommission, decimal AgentFee, string? OverrideReason = null, uint? Version = null, string? CreditReason = null);

    /// <summary>The profit is sent only to roles that may open the profit and loss report (GAP-042).</summary>
    public static object Row(Record r, Ledger l, Application.ITenantContext tc) => new
    {
        r.Id, r.Kind, r.TxnNo, r.Date, r.SubmitDate, r.CustomerId, r.StaffId, r.Application, r.ApplicationNo, r.Amount, r.CashBookId, r.AgentId,
        r.CusDiscount, r.ServiceCharge, r.VatAmount, r.AgentCommission, r.AgentFee, r.Status, r.RejectReason, r.InvoiceId, r.WorkStatus, r.CompletedOn, r.DueDate, r.ExpiryDate, r.ServiceItemId, ruleSnapshot = RuleService.SnapshotFor(tc.Role, r.RuleSnapshot), r.BeneficiaryId, r.RepresentativeId,
        r.ManagerApprovedAt, r.FinalApprovedAt, r.RejectedAt, r.BatchId, r.RowVersion,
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

    /// <summary>The VAT of an entry after its service charge or discount was changed (GAP-080): the same rate as before, found from the old amounts. No VAT stays no VAT.</summary>
    public static decimal VatAfterEdit(Record old, Record now, decimal rateToday)
    {
        decimal was = old.ServiceCharge - old.CusDiscount, net = now.ServiceCharge - now.CusDiscount;
        if (old.VatAmount == 0 || was == net) return old.VatAmount;
        Db.Require(was > 0, "The VAT can't be worked out from the old amounts. Enter it.");
        var rate = R2(was * rateToday / 100) == old.VatAmount ? rateToday : R2(old.VatAmount / was * 100);
        return R2(net * rate / 100);
    }

    private static bool SeesProfit(Application.ITenantContext tc) => Roles.Finance.Contains(tc.Role);

    public static void MapSalesEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("").RequireModule("sales").RequireRoles(Roles.Office).SaveOnce().WithTags("Sales");

        // ---------- invoices & quotations ----------
        static List<InvoiceRow> documents(Ledger l, string? kind, string? status, DateOnly? from, DateOnly? to, string? q, Guid? customer) =>
            l.S.Invoices.Where(i => i.Kind == (kind ?? InvoiceKind.Invoice) && (from == null || i.Date >= from) && (to == null || i.Date <= to) && (customer == null || i.CustomerId == customer))
                .OrderByDescending(i => i.Date).ThenByDescending(i => i.No).Select(i =>
                {
                    var st = i.Status == InvoiceStatus.Void ? new InvoicePaymentState(0, 0, 0) : l.InvoiceState(i);
                    var recs = l.InvoiceRecords(i.Id).ToList();
                    var label = i.Kind == InvoiceKind.Quotation ? i.Status switch { InvoiceStatus.Converted => "Converted", InvoiceStatus.Void => "Cancelled", InvoiceStatus.Closed => "Closed", _ => "Draft" }
                        : i.Status == InvoiceStatus.Void ? "Cancelled" : st!.Outstanding <= 0.005m ? "Paid" : st.Paid > 0 ? "Part paid" : "Unpaid";
                    return new InvoiceRow(i.Id, i.Kind, i.No, i.Date, i.CustomerId, i.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : i.WalkIn, i.WalkIn, i.Total, i.Status, label,
                        st?.Paid ?? 0, st?.Outstanding ?? 0, recs.Count(r => r.WorkStatus == WorkStatus.Completed), recs.Count, i.StatusReason);
                })
                .Where(x => (status == null || x.Label == status) && (q == null || (x.No + " " + x.Customer).Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        g.MapGet("/invoices", async (string? kind, string? status, DateOnly? from, DateOnly? to, string? q, Guid? customer, LedgerLoader loader) =>
            Results.Ok(documents(await loader.LoadAsync(), kind, status, from, to, q, customer)));

        g.MapGet("/invoices/export", async (string? kind, string? status, DateOnly? from, DateOnly? to, string? q, Guid? customer, LedgerLoader loader) =>
        {
            var rows = documents(await loader.LoadAsync(), kind, status, from, to, q, customer);
            return kind == InvoiceKind.Quotation
                ? Csv.File("quotations.csv", "No,Date,Customer,Total,Status,Reason", rows.Select(r => Csv.Line(r.No, r.Date.ToString("yyyy-MM-dd"), r.Customer, r.Total, r.Label, r.StatusReason)))
                : Csv.File("invoices.csv", "No,Date,Customer,Total,Paid,Due,Lines,Work done,Status,Reason", rows.Select(r => Csv.Line(r.No, r.Date.ToString("yyyy-MM-dd"), r.Customer, r.Total, r.Paid, r.Outstanding, r.Lines, r.WorkDone, r.Label, r.StatusReason)));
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
                // a rejected line stays on the issued document but is not charged (GAP-079)
                rejectedLines = l.S.Records.Where(r => r.InvoiceId == id && r.Status == RecordStatus.Rejected && r.InvoiceLineId != null).Select(r => new { lineId = r.InvoiceLineId, reason = r.RejectReason }),
                people = l.S.CompanyEmployees.Where(e => inv.Lines.Any(x => x.BeneficiaryId == e.Id)).ToDictionary(e => e.Id, e => e.Name),
                versions = await db.InvoiceVersions.AsNoTracking().Where(v => v.InvoiceId == id).OrderByDescending(v => v.Revision).Select(v => new { v.Id, v.Revision, v.CreatedAt, v.Reason, v.SavedByName }).ToListAsync(),
                settings = await SettingsService.ForDocumentAsync(db, l.S.Settings, inv.SettingsVersion),
            });
        });

        g.MapPost("/invoices", async (InvoiceInput input, InvoiceService svc) => Results.Ok(await svc.CreateAsync(input)));
        g.MapPut("/invoices/{id:guid}", async (Guid id, InvoiceInput input, InvoiceService svc) => Results.Ok(await svc.UpdateAsync(id, input)));
        // an earlier version of an edited document, as it was
        g.MapGet("/invoices/{id:guid}/versions/{version:guid}", async (Guid id, Guid version, AppDbContext db) =>
            await db.InvoiceVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == version && v.InvoiceId == id) is { } v
                ? Results.Ok(new { v.Id, v.Revision, v.CreatedAt, v.Reason, v.SavedByName, document = System.Text.Json.Nodes.JsonNode.Parse(v.Snapshot) }) : Results.NotFound());
        g.MapPost("/invoices/{id:guid}/convert", async (Guid id, ConvertInput? input, InvoiceService svc) => Results.Ok(await svc.ConvertAsync(id, input ?? new())));
        g.MapPost("/invoices/{id:guid}/close", async (Guid id, ReasonRequest r, InvoiceService svc) => Results.Ok(await svc.CloseQuoteAsync(id, true, r.Reason, r.Version)));
        g.MapPost("/invoices/{id:guid}/reopen", async (Guid id, VersionRequest? r, InvoiceService svc) => Results.Ok(await svc.CloseQuoteAsync(id, false, null, r?.Version)));
        g.MapPost("/invoices/{id:guid}/void", async (Guid id, ReasonRequest? r, InvoiceService svc) => { await svc.VoidAsync(id, r?.Reason); return Results.NoContent(); })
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

        w.MapGet("/work-items", async (string? show, Guid? id, string? q, Guid? customer, string? expiry, int? days, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var today = l.Today;
            // the expiry of the customer's document is another question than the day our work is due
            var soon = today.AddDays(Math.Clamp(days ?? l.S.Settings.ExpiryWarningDays, 0, 3650));
            var list = l.Live.Where(r => r.InvoiceId != null && (id != null ? r.Id == id : (show ?? "pending") switch
            {
                "all" => true,
                "overdue" => r.WorkStatus != WorkStatus.Completed && r.DueDate < today,
                "completed" => r.WorkStatus == WorkStatus.Completed,
                _ => r.WorkStatus != WorkStatus.Completed,
            }) && (customer == null || r.CustomerId == customer)
                && (expiry ?? "") switch { "expired" => r.ExpiryDate < today, "soon" => r.ExpiryDate >= today && r.ExpiryDate <= soon, "none" => r.ExpiryDate == null, _ => true }
                && (q == null || $"{r.Application} {r.ApplicationNo} {r.TxnNo} {(r.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : "")}".Contains(q, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(r => r.DueDate ?? DateOnly.MaxValue).ThenBy(r => r.Date).Take(500).Select(r => Row(r, l, tc)).ToList();
            return Results.Ok(list);
        });

        w.MapPost("/work-items/{id:guid}", async (Guid id, WorkUpdate u, AppDbContext db, RuleService rules, CreditService credit, Application.ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            var r = await db.Records.GetAsync(id, "Work item");
            Db.Expect(r, u.Version);
            credit.Reason = u.CreditReason;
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

        d.MapGet("/records/export", async ([AsParameters] RecordFilter f, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            string name(string type, Guid? id) => id is { } x ? l.PartyName(type, x) : "";
            var rows = Filter(l, f).OrderBy(r => r.Date).ToList();
            var (from, to) = (f.From ?? MonthStart(l.Today), f.To ?? l.Today);
            if (from.Year < 2000 || to.Year > 2100) (from, to) = rows.Count > 0 ? (rows[0].Date, rows[^1].Date) : (l.Today, l.Today); // "all": name the file after what is in it
            return Csv.File($"data-pool-{from:yyyy-MM-dd}-to-{to:yyyy-MM-dd}.csv",
                "Date,No,Customer,Service,Application no,Staff,Agent,Paid from,Govt fee,Discount,Service charge,VAT,Commission,Agent fee,Customer total," + (SeesProfit(tc) ? "Profit," : "") + "Status",
                rows.Select(r => Csv.Line(new object?[] { r.Date.ToString("yyyy-MM-dd"), r.TxnNo, name(PartyType.Customer, r.CustomerId), r.Application, r.ApplicationNo,
                    name(PartyType.Staff, r.StaffId), name(PartyType.Agent, r.AgentId), name(PartyType.CashBook, r.CashBookId), r.Amount, r.CusDiscount, r.ServiceCharge,
                    r.VatAmount, r.AgentCommission, r.AgentFee, R2(l.CustTotal(r)) }.Concat(SeesProfit(tc) ? [R2(Ledger.Profit(r))] : []).Append(r.Status))));
        });

        d.MapPut("/records/{id:guid}", async (Guid id, RecordEdit e, AppDbContext db, RuleService rules, CreditService credit, Application.ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, e.Version);
            credit.Reason = e.CreditReason;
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
                r.Amount = R2(e.Amount); r.CusDiscount = R2(e.CusDiscount); r.ServiceCharge = R2(e.ServiceCharge);
                r.VatAmount = e.VatAmount is { } typed ? R2(typed) : VatAfterEdit(old, r, settings.VatRate);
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
                await PeopleRules.RequireEmployeeAsync(db, b, r.CustomerId);
                r.BeneficiaryId = b;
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
            // the invoice line keeps the same person, so a later edit of the invoice does not bring the old one back
            if (r.InvoiceLineId is { } line && await db.InvoiceLines.FirstOrDefaultAsync(x => x.Id == line) is { } l) l.BeneficiaryId = p.BeneficiaryId;
            await db.SaveChangesAsync();
            return Results.Ok(Saved(r, tc));
        });

        d.MapDelete("/records/{id:guid}", async (Guid id, [Microsoft.AspNetCore.Mvc.FromBody] ReasonRequest? req, AppDbContext db, Application.ITenantContext tc) =>
        {
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, req?.Version);
            Db.Require(r.InvoiceId == null, "This row belongs to an invoice — edit or cancel the invoice instead.");
            Db.RequireMayChange(r, await db.SettingsAsync(), tc);
            db.AddAudit("deleted_because", nameof(Record), id, new { r.TxnNo, reason = Db.Reason(req?.Reason) });
            r.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/restore", async (Guid id, RestoreRequest? req, AppDbContext db, CreditService credit, Application.ITenantContext tc) =>
        {
            await using var tx = await db.BeginAsync();
            var r = await db.Records.GetAsync(id);
            Db.Expect(r, req?.Version);
            credit.Reason = req?.CreditReason;
            Db.Require(r.Status == RecordStatus.Rejected, "Only a rejected entry can be restored.");
            var old = r.Copy();
            r.Restore(Db.NewStatus(await db.SettingsAsync()));
            await credit.CheckChangeAsync(old, r);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(Saved(r, tc));
        }).RequireRoles(Roles.Managers);

        MapReview(d);
        d.MapBulkEndpoints();
    }

    /// <summary>The filters of the data pool. The list, the totals, the export and "choose everything" use the same ones, so they always mean the same rows.</summary>
    public sealed record RecordFilter(DateOnly? From, DateOnly? To, Guid? Customer, Guid? Agent, Guid? Staff, Guid? CashBook, string? Status, string? Kind, string? Q, Guid? Batch);

    private static void MapReview(RouteGroupBuilder d)
    {
        // ---------- pages, exact choice and decisions ----------
        d.MapGet("/records/page", async ([AsParameters] RecordFilter f, int? page, int? size, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var all = Filter(l, f).ToList();
            var n = Math.Clamp(size ?? 100, 1, 500);
            var pages = Math.Max(1, (all.Count + n - 1) / n);
            var p = Math.Clamp(page ?? 1, 1, pages);
            var counted = all.Where(Ledger.Counted).ToList();
            return Results.Ok(new
            {
                page = p, pages, size = n, total = all.Count, rejected = all.Count - counted.Count,
                // a rejected entry is listed but is not money
                totals = new { amount = counted.Sum(r => r.Amount), serviceCharge = counted.Sum(r => r.ServiceCharge), custTotal = R2(counted.Sum(l.CustTotal)), profit = SeesProfit(tc) ? R2(counted.Sum(Ledger.Profit)) : (decimal?)null },
                rows = all.Skip((p - 1) * n).Take(n).Select(r => Row(r, l, tc)),
            });
        });

        // every entry of these filters that this step is for, with its version: the person confirms a number and a sum, and exactly these rows are sent back
        d.MapGet("/records/review-set", async ([AsParameters] RecordFilter f, string step, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var rows = Filter(l, f).Where(r => step switch
            {
                "manager" => r.Status == RecordStatus.Pending, "final" => r.Status == RecordStatus.ManagerApproved,
                "reject" => r.Status != RecordStatus.Rejected, "reopen" => r.Status is RecordStatus.ManagerApproved or RecordStatus.CfoApproved, _ => false,
            }).ToList();
            return Results.Ok(new { total = rows.Count, rows = rows.Take(ReviewService.MaxRows).Select(r => new { r.Id, r.RowVersion, r.TxnNo, r.Status, r.Amount, custTotal = R2(l.CustTotal(r)) }) });
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/review", async (ReviewInput input, ReviewService svc) =>
        {
            var rows = input.Rows ?? [];
            Db.Require(rows.All(r => r.Version != null), "Send the version of every entry, so that nothing is decided that nobody saw.");
            return Results.Ok(new { step = input.Step, decided = (await svc.DecideAsync(input.Step, rows, input.Reason)).Count });
        }).RequireRoles(Roles.Managers);

        d.MapPost("/records/{id:guid}/approve", async (Guid id, VersionRequest? req, ReviewService svc) => Results.Ok(await svc.DecideOneAsync("approve", id, req?.Version, null))).RequireRoles(Roles.Managers);
        d.MapPost("/records/{id:guid}/reject", async (Guid id, RejectRequest req, ReviewService svc) => Results.Ok(await svc.DecideOneAsync("reject", id, req.Version, req.Reason))).RequireRoles(Roles.Managers);
        d.MapPost("/records/{id:guid}/reopen", async (Guid id, RejectRequest req, ReviewService svc) => Results.Ok(await svc.DecideOneAsync("reopen", id, req.Version, req.Reason))).RequireRoles(Roles.Managers);
        d.MapGet("/records/{id:guid}/history", async (Guid id, ReviewService svc) => Results.Ok(await svc.HistoryAsync(id))).RequireRoles(Roles.Managers);

        // the state of a customer's credit before saving; the server checks again when saving
        d.MapGet("/customers/{id:guid}/credit", async (Guid id, decimal? extra, LedgerLoader loader, Application.ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            if (l.S.Customers.All(c => c.Id != id)) return Results.NotFound();
            var s = l.CreditStatus(id, Math.Max(0, extra ?? 0));
            return Results.Ok(new { s.State, s.Owes, s.After, s.Limit, s.Message, s.Block, mayPass = CreditService.MayPass(s, tc.Role) });
        });
    }

    private static IEnumerable<Record> Filter(Ledger l, RecordFilter f) =>
        Filter(l.S.Records, f.From ?? MonthStart(l.Today), f.To ?? l.Today, f.Customer, f.Agent, f.Staff, f.CashBook, f.Status, f.Kind, f.Q).Where(r => f.Batch == null || r.BatchId == f.Batch);

    private static IEnumerable<Record> Filter(IEnumerable<Record> src, DateOnly from, DateOnly to, Guid? customer, Guid? agent, Guid? staff, Guid? cashBook, string? status, string? kind, string? q) =>
        src.Where(r => r.Date >= from && r.Date <= to && (customer == null || r.CustomerId == customer) && (agent == null || r.AgentId == agent)
                && (staff == null || r.StaffId == staff) && (cashBook == null || r.CashBookId == cashBook) && (kind == null || r.Kind == kind)
                && (status == null || (status == "waiting" ? r.Status is RecordStatus.Pending or RecordStatus.ManagerApproved : r.Status == status))
                && (q == null || $"{r.Application} {r.ApplicationNo} {r.TxnNo}".Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.SubmitDate);
}
