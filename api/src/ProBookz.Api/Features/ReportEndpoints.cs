using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Application;
using ProBookz.Application.Ledger;
using ProBookz.Domain;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;
using static ProBookz.Application.Ledger.Calc;

namespace ProBookz.Api.Features;

public static class ReportEndpoints
{
    public sealed record VatReturnInput(DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly? FiledOn, DateOnly? PaidOn, string? Reference, string? Note, Guid? PayFrom);
    public sealed record CommissionPayInput(Guid GroupId, DateOnly From, DateOnly To, Guid PaidFrom, DateOnly Date, decimal Amount);

    /// <summary>Only alerts the user can act on: their role and the plan must include the screen behind the link.</summary>
    private static IEnumerable<object> VisibleAlerts(Ledger l, ITenantContext tc) =>
        l.Alerts(tc.UserId).Where(a => a.VisibleTo(tc.Role, tc.Plan)).Select(a => new { a.Level, a.Text, a.Link });

    public static void MapReportEndpoints(this RouteGroupBuilder t)
    {
        var g = t.MapGroup("/reports").RequireModule("reports").RequireRoles(Roles.Office).SaveOnce().WithTags("Reports");

        // ---------- dashboard ----------
        t.MapGet("/dashboard", async (LedgerLoader loader, ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var today = l.Today; var ms = MonthStart(today);
            var todayRecs = l.S.Records.Where(r => r.Date == today && l.Reportable(r)).ToList();
            var monthPl = l.BusinessPl(ms, today);
            var collectedToday = l.S.Payments.Where(p => p.Date == today && p.FromType == PartyType.Customer).Sum(p => p.Amount);
            var receivable = l.S.Customers.Sum(c => Math.Max(0, l.CustomerBalance(c.Id)));
            var cash = l.S.CashBooks.Where(c => c.Type == CashBookType.Debit && !c.IsCustomerCard && !c.IsServiceAgentCard)
                .Select(c => new { c.Id, c.Name, balance = l.CashBookBalance(c.Id) }).ToList();
            var cards = l.S.CashBooks.Where(c => c.Type == CashBookType.Credit).Select(l.CardStatus).ToList();
            var pendingWork = l.Live.Count(r => r.InvoiceId != null && r.WorkStatus != WorkStatus.Completed);
            var overdueWork = l.Live.Count(r => r.InvoiceId != null && r.WorkStatus != WorkStatus.Completed && r.DueDate < today);
            var waiting = l.S.Records.Count(r => r.Status is RecordStatus.Pending or RecordStatus.ManagerApproved);
            var last7 = Enumerable.Range(0, 7).Select(i => today.AddDays(-6 + i)).Select(d => new
            {
                date = d,
                sales = R2(l.S.Records.Where(r => r.Date == d && l.Reportable(r)).Sum(l.CustTotal)),
                profit = R2(l.S.Records.Where(r => r.Date == d && l.Reportable(r)).Sum(Ledger.RecognizedProfit)),
            }).ToList();
            var managers = Roles.Managers.Contains(tc.Role);
            var office = Roles.Office.Contains(tc.Role); // PRO gets work, alerts and reminders, no sales or cash figures
            return new
            {
                today,
                todaySales = office ? R2(todayRecs.Sum(l.CustTotal)) : (decimal?)null, todayCount = office ? todayRecs.Count : (int?)null,
                todayProfit = managers ? R2(todayRecs.Sum(Ledger.RecognizedProfit)) : (decimal?)null,
                collectedToday = office ? R2(collectedToday) : (decimal?)null,
                monthProfit = managers ? monthPl.Profit : (decimal?)null, monthExpenses = managers ? monthPl.ExpenseTotal : (decimal?)null,
                monthNet = managers ? monthPl.Net : (decimal?)null,
                receivable = office ? R2(receivable) : (decimal?)null, cash = office ? cash : [], cards = office && Plans.Includes(tc.Plan, "banking") ? cards : [],
                pendingWork, overdueWork, waitingApproval = managers ? waiting : 0,
                last7 = office ? last7.Select(d => new { d.date, d.sales, profit = managers ? d.profit : (decimal?)null }).ToList() : [],
                alerts = VisibleAlerts(l, tc),
                reminders = l.S.Reminders.Where(r => !r.Done && r.Date <= today.AddDays(7) && (r.UserId == null || r.UserId == tc.UserId)).OrderBy(r => r.Date).Take(10),
            };
        });

        t.MapGet("/alerts", async (LedgerLoader loader, ITenantContext tc) => VisibleAlerts(await loader.LoadAsync(), tc));

        // ---------- customers ----------
        g.MapGet("/customers", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            return l.S.Customers.OrderBy(c => c.Name).Select(c =>
            {
                var recs = l.Live.Where(r => r.CustomerId == c.Id).ToList();
                return new
                {
                    c.Id, c.Name, c.Phone, c.Tier, c.CreditLimit, c.OnHold,
                    balance = l.CustomerBalance(c.Id), entries = recs.Count, lastDate = recs.Count > 0 ? recs.Max(r => r.Date) : (DateOnly?)null,
                    billed = R2(recs.Sum(l.CustTotal)),
                };
            }).ToList();
        });

        g.MapGet("/customers/{id:guid}/statement", async (Guid id, DateOnly? from, DateOnly? to, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var c = l.S.Customers.FirstOrDefault(x => x.Id == id);
            if (c == null) return Results.NotFound();
            var f = from ?? new DateOnly(l.Today.Year, 1, 1); var tt = to ?? l.Today;
            var rows = new List<(DateOnly Date, string Ref, string Detail, decimal Debit, decimal Credit)>();
            var invoiceIds = new HashSet<Guid>();
            foreach (var r in l.Live.Where(r => r.CustomerId == id))
            {
                if (r.InvoiceId is { } iid)
                {
                    if (!invoiceIds.Add(iid)) continue;
                    var inv = l.S.Invoices.First(i => i.Id == iid);
                    rows.Add((inv.Date, inv.No, "Invoice", R2(l.InvoiceRecords(iid).Sum(l.CustTotal)), 0));
                }
                else rows.Add((r.Date, r.TxnNo, r.Application + (r.ApplicationNo != "" ? " #" + r.ApplicationNo : ""), R2(l.CustTotal(r)), 0));
            }
            foreach (var p in l.S.Payments)
            {
                if (p.FromType == PartyType.Customer && p.FromId == id) rows.Add((p.Date, p.No, "Payment received" + (p.Note != "" ? " · " + p.Note : ""), 0, p.Amount));
                if (p.ToType == PartyType.Customer && p.ToId == id) rows.Add((p.Date, p.No, "Refund / paid to customer" + (p.Note != "" ? " · " + p.Note : ""), p.Amount, 0));
            }
            var before = rows.Where(r => r.Date < f).Sum(r => r.Debit - r.Credit) + c.OpeningBalance;
            var running = R2(before);
            var lines = rows.Where(r => r.Date >= f && r.Date <= tt).OrderBy(r => r.Date).ThenBy(r => r.Credit).Select(r =>
            {
                running = R2(running + r.Debit - r.Credit);
                return new { r.Date, r.Ref, r.Detail, r.Debit, r.Credit, balance = running };
            }).ToList();
            var alloc = l.Allocate(id);
            var openItems = alloc.Units.Where(u => alloc.Outstanding.GetValueOrDefault(u.Id) > 0.005m)
                .Select(u => new { u.Id, u.Kind, u.Number, u.Date, u.Total, outstanding = alloc.Outstanding[u.Id], days = DaysBetween(u.Date, l.Today) }).ToList();
            return Results.Ok(new { customer = c, from = f, to = tt, opening = R2(before), closing = running, lines, openItems, balance = l.CustomerBalance(id), settings = l.S.Settings });
        });

        g.MapGet("/receivables", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            return l.S.Customers.Select(c => new { c, bal = l.CustomerBalance(c.Id) }).Where(x => x.bal > 0.005m).Select(x =>
            {
                var a = l.Allocate(x.c.Id);
                decimal b0 = 0, b30 = 0, b60 = 0, b90 = 0;
                foreach (var u in a.Units)
                {
                    var o = a.Outstanding.GetValueOrDefault(u.Id);
                    if (o <= 0) continue;
                    var d = DaysBetween(u.Date, l.Today);
                    if (d <= 30) b0 += o; else if (d <= 60) b30 += o; else if (d <= 90) b60 += o; else b90 += o;
                }
                b90 += a.OpeningOutstanding + a.Deficit;
                return new { x.c.Id, x.c.Name, x.c.Phone, balance = x.bal, d0_30 = R2(b0), d31_60 = R2(b30), d61_90 = R2(b60), over90 = R2(b90) };
            }).OrderByDescending(x => x.balance).ToList();
        });

        // ---------- agents ----------
        g.MapGet("/agents", async (LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            return l.S.Agents.OrderBy(a => a.Name).Select(a =>
            {
                var bal = l.AgentBalanceOf(a.Id);
                var recs = l.Live.Where(r => r.AgentId == a.Id).ToList();
                return new { a.Id, a.Name, a.CommissionSettlement, bal.Payable, bal.Receivable, net = R2(bal.Payable - bal.Receivable), entries = recs.Count, commission = R2(recs.Sum(r => r.AgentCommission)) };
            }).ToList();
        });

        g.MapGet("/agents/{id:guid}/statement", async (Guid id, DateOnly? from, DateOnly? to, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var a = l.S.Agents.FirstOrDefault(x => x.Id == id);
            if (a == null) return Results.NotFound();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            var rows = l.Live.Where(r => r.AgentId == id).Select(r =>
            {
                var (pay, rec) = l.AgentRowEffect(r);
                return new { r.Date, kind = "Entry", reference = r.TxnNo, detail = $"{r.Application} · {(r.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : "")}", r.Amount, r.AgentCommission, r.AgentFee, payable = pay, receivable = rec, card = l.IsAgentCard(r) };
            })
            .Concat(l.S.Payments.Where(p => (p.ToType == PartyType.Agent && p.ToId == id) || (p.FromType == PartyType.Agent && p.FromId == id)).Select(p =>
            {
                var toAgent = p.ToType == PartyType.Agent;
                return new { p.Date, kind = toAgent ? "Paid to agent" : "Received from agent", reference = p.No, detail = p.Note, Amount = p.Amount, AgentCommission = 0m, AgentFee = 0m,
                    payable = toAgent ? -p.Amount : 0, receivable = toAgent ? 0 : -p.Amount, card = false };
            }))
            .Where(x => x.Date >= f && x.Date <= tt).OrderBy(x => x.Date).ToList();
            return Results.Ok(new { agent = a, balance = l.AgentBalanceOf(id), rows });
        });

        // ---------- staff ----------
        g.MapGet("/staff", async (DateOnly? from, DateOnly? to, LedgerLoader loader, ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            return l.S.Staff.Where(s => Roles.Finance.Contains(tc.Role) || s.Id == tc.StaffId).OrderBy(s => s.Name).Select(s =>
            {
                var recs = l.S.Records.Where(r => r.StaffId == s.Id && r.Date >= f && r.Date <= tt && l.Reportable(r)).ToList();
                return new
                {
                    s.Id, s.Name, s.Status, entries = recs.Count, sales = R2(recs.Sum(l.CustTotal)), serviceCharge = R2(recs.Sum(r => r.ServiceCharge)),
                    profit = Roles.Finance.Contains(tc.Role) ? R2(recs.Sum(Ledger.RecognizedProfit)) : (decimal?)null, cashHeld = l.StaffBalance(s.Id), advance = Hr.AdvanceOutstanding(s, l.S.Expenses),
                };
            }).ToList();
        });

        // ---------- profit & loss ----------
        g.MapGet("/profit-loss", async (DateOnly? from, DateOnly? to, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            var pl = l.BusinessPl(f, tt);
            var byService = pl.Records.GroupBy(r => r.Application).Select(x => new { service = x.Key, count = x.Count(), serviceCharge = R2(x.Sum(r => r.ServiceCharge)), profit = R2(x.Sum(Ledger.RecognizedProfit)) })
                .OrderByDescending(x => x.profit).ToList();
            var byCategory = pl.Expenses.GroupBy(e => e.Category).Select(x => new { category = x.Key, amount = R2(x.Sum(Ledger.PlAmount)) }).OrderByDescending(x => x.amount).ToList();
            var unrecognized = R2(pl.Records.Sum(Ledger.Profit) - pl.Profit);
            var months = Enumerable.Range(0, 12).Select(i => MonthStart(tt).AddMonths(-11 + i)).Select(m =>
            {
                var x = l.BusinessPl(m, MonthEnd(m));
                return new { month = MonthKey(m), x.Profit, x.ExpenseTotal, x.Referral, x.Net };
            }).ToList();
            return new
            {
                from = f, to = tt, income = new
                {
                    serviceCharge = R2(pl.Records.Sum(r => r.ServiceCharge)), discount = R2(pl.Records.Sum(r => r.CusDiscount)),
                    agentCommission = R2(pl.Records.Sum(r => r.AgentCommission)), agentFee = R2(pl.Records.Sum(r => r.AgentFee)),
                },
                pl.Profit, unrecognized, referral = pl.Referral, pl.ReferralNotFinished, expenses = pl.ExpenseTotal, net = pl.Net, byService, byCategory, months,
            };
        }).RequireRoles(Roles.Finance);

        // ---------- for the finance reviewer: every effect of a period, checked against the balances ----------
        g.MapGet("/finance-check", async (DateOnly? from, DateOnly? to, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var (f, tt) = (from ?? MonthStart(l.Today), to ?? l.Today);
            Db.Require(f <= tt, "The first day is after the last day.");
            return Results.Ok(l.Check(f, tt));
        }).RequireRoles(Roles.Finance);

        // ---------- commission (staff / PRO referral) ----------
        g.MapGet("/commission", async (DateOnly? from, DateOnly? to, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? MonthStart(l.Today); var tt = to ?? l.Today;
            var recs = l.S.Records.Where(r => r.Date >= f && r.Date <= tt).ToList();
            return l.S.ReferralGroups.Select(gr =>
            {
                var earned = l.ReferralEarnings(recs, [gr]);
                var paid = l.S.Expenses.Where(e => e.CommissionGroupId == gr.Id && e.Date >= f && e.Date <= tt).Sum(e => e.Amount);
                return new
                {
                    group = gr, entries = earned.Count, earned = R2(earned.Sum(x => x.Amount)), paid = R2(paid), due = R2(earned.Sum(x => x.Amount) - paid),
                    rows = earned.Select(x => new { x.Record.Date, x.Record.TxnNo, customer = x.Record.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : "", x.Record.Application, x.Amount }),
                };
            }).ToList();
        }).RequireRoles(Roles.Finance);

        g.MapPost("/commission/pay", async (CommissionPayInput p, AppDbContext db, MoneyService money) =>
        {
            var gr = await db.ReferralGroups.GetAsync(p.GroupId, "Commission group");
            money.AddExpense(new Expense
            {
                Date = p.Date, Category = "Staff commission", Amount = p.Amount, PaidFromType = PartyType.CashBook, PaidFromId = p.PaidFrom,
                CommissionGroupId = gr.Id, Note = $"Commission {gr.To} {p.From:dd MMM}–{p.To:dd MMM yyyy}",
            });
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireRoles(Roles.Finance);

        // ---------- expiry ----------
        t.MapGet("/reports/expiry", async (int? days, LedgerLoader loader, ITenantContext tc) =>
        {
            var l = await loader.LoadAsync();
            var limit = days ?? l.S.Settings.ExpiryWarningDays;
            // each person sees the expiry dates of the records they can open
            bool may(string group) => group switch
            {
                "Staff" => Roles.Managers.Contains(tc.Role),
                "Company" or "Employee" => Plans.Includes(tc.Plan, "documents"),
                "Office" => Plans.Includes(tc.Plan, "office") && Roles.Office.Contains(tc.Role),
                _ => Roles.Office.Contains(tc.Role),
            };
            return l.ExpiryItems().Where(x => x.Days != null && x.Days <= limit && may(x.Group)).OrderBy(x => x.Days).ToList();
        }).RequireModule("reports").WithTags("Reports");

        // ---------- partners ----------
        t.MapGet("/reports/partners", async (DateOnly? from, DateOnly? to, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var f = from ?? new DateOnly(l.Today.Year, 1, 1); var tt = to ?? l.Today;
            var pl = l.BusinessPl(f, tt);
            var totalShare = l.S.Owners.Sum(o => o.Share);
            return new
            {
                from = f, to = tt, net = pl.Net,
                partners = l.S.Owners.OrderBy(o => o.Name).Select(o =>
                {
                    var share = totalShare > 0 ? R2(pl.Net * o.Share / totalShare) : 0;
                    var withdrawn = l.S.Expenses.Where(e => e.Type == ExpenseType.OwnerWithdrawal && e.OwnerId == o.Id && e.Date >= f && e.Date <= tt).Sum(e => e.Amount);
                    var invested = l.S.Payments.Where(p => p.FromType == PartyType.Owner && p.FromId == o.Id && p.Date >= f && p.Date <= tt).Sum(p => p.Amount);
                    var paidOut = l.S.Payments.Where(p => p.ToType == PartyType.Owner && p.ToId == o.Id && p.Date >= f && p.Date <= tt).Sum(p => p.Amount);
                    return new { o.Id, o.Name, o.Share, profitShare = share, invested = R2(invested), withdrawn = R2(withdrawn + paidOut), balance = R2(o.OpeningBalance + share + invested - withdrawn - paidOut) };
                }).ToList(),
            };
        }).RequireModule("partners").RequireRoles(Roles.Approvers);

        // ---------- VAT ----------
        var v = t.MapGroup("/vat").RequireModule("vat").RequireRoles(Roles.Finance).SaveOnce().WithTags("VAT");
        v.MapGet("", async (DateOnly? date, LedgerLoader loader) =>
        {
            var l = await loader.LoadAsync();
            var period = Ledger.VatPeriodOf(date ?? l.Today, l.S.Settings.VatQuarterEndMonth);
            var sum = l.VatFor(period.Start, period.End);
            return new
            {
                period, sum.Output, sum.Taxable, sum.Input, sum.Net,
                sales = sum.Records.Where(r => r.VatAmount > 0).OrderBy(r => r.Date).Select(r => new { r.Date, r.TxnNo, customer = r.CustomerId is { } c ? l.PartyName(PartyType.Customer, c) : "", taxable = R2(r.ServiceCharge - r.CusDiscount), vat = r.VatAmount }),
                purchases = sum.Expenses.OrderBy(e => e.Date).Select(e => new { e.Date, e.Category, e.SupplierTrn, e.SupplierBillNo, net = R2(e.Amount - e.VatAmount), vat = e.VatAmount }),
                filed = l.S.VatReturns.FirstOrDefault(x => x.PeriodEnd == period.End),
            };
        });
        v.MapGet("/returns", async (AppDbContext db) => await db.VatReturns.AsNoTracking().OrderByDescending(x => x.PeriodEnd).ToListAsync());
        v.MapPost("/returns", async (VatReturnInput input, AppDbContext db, LedgerLoader loader, MoneyService money) =>
        {
            var l = await loader.LoadAsync();
            var sum = l.VatFor(input.PeriodStart, input.PeriodEnd);
            var ret = await db.VatReturns.FirstOrDefaultAsync(x => x.PeriodEnd == input.PeriodEnd);
            if (ret == null) { ret = new VatReturn { PeriodStart = input.PeriodStart, PeriodEnd = input.PeriodEnd }; db.VatReturns.Add(ret); }
            var newlyPaid = ret.PaidOn == null && input.PaidOn != null;
            ret.Output = sum.Output; ret.Input = sum.Input; ret.Net = sum.Net;
            ret.FiledOn = input.FiledOn; ret.PaidOn = input.PaidOn; ret.Reference = input.Reference ?? ""; ret.Note = input.Note ?? "";
            if (newlyPaid && input.PayFrom is { } from && sum.Net > 0)
                money.AddExpense(new Expense { Date = input.PaidOn!.Value, Category = "VAT payment", Amount = sum.Net, PaidFromType = PartyType.CashBook, PaidFromId = from,
                    Note = $"VAT {input.PeriodStart:MMM}–{input.PeriodEnd:MMM yyyy}", Type = ExpenseType.VatPayment });
            await db.SaveChangesAsync();
            return Results.Ok(ret);
        });
    }
}
